using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.SaveSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 王朝纵深系统：称帝开国、朝会奏折、储君世袭、税赋粮草、官制品级、
    /// 烽火补给、科举招贤、阵前单挑与军师献计、年号纪年与史官大事记。
    /// 全部使用游戏公开 API，无 Harmony。
    /// </summary>
    public class ImperialDynastyBehavior : CampaignBehaviorBase
    {
        private const int MaxOptions = 8;

        private static readonly string[] EraNames = { "永昌", "天启", "景和", "崇宁", "开泰", "乾元" };
        private static readonly string[] DynastyNames = { "大夏", "大玄", "大燕", "大楚" };

        // 文官品级：0 丞相 / 1 尚书 / 2 郡守 / 3 县令；武官：0 大将军 / 1 都督 / 2 校尉
        private static readonly int[] CivilSalary = { 200, 120, 60, 25 };
        private static readonly int[] MilitarySalary = { 180, 100, 50 };

        public override void RegisterEvents()
        {
            IA.Safe("Dynasty.RegisterEvents", () =>
            {
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
                CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, OnHourlyTick);
                CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, OnHeroKilled);
                CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
                IA.Log("ImperialDynastyBehavior events registered.");
            });
        }

        public override void SyncData(IDataStore dataStore)
        {
            // 状态存于角色百科元数据，随存档自动序列化。
        }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            IA.Safe("Dynasty.RegisterMenus", () => RegisterMenus(starter));
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        private void RegisterMenus(CampaignGameStarter s)
        {
            s.AddGameMenu("ia_dynasty", "国祚社稷 · 帝王朝廷",
                a => IAMenu.RefreshMenu("ia_dynasty"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            // 状态一览（动态文字，由 IAMenu 每帧写入 GameMenuOption.Text）
            IAMenu.Text("ia_dyn_status", () =>
            {
                Hero p = IA.Player;
                return p != null && IsEmpire(p) ? StatusLine(p) : "";
            });
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_status", " ",
                IAMenu.Cond(() => { Hero p = IA.Player; return p != null && IsEmpire(p); }),
                IAMenu.Act("Dyn.status", () => { }), false, 0, false, null);

            // 开国（未称帝时）
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_found", "揭竿自立，建国称帝",
                IAMenu.Cond(() =>
                {
                    Hero p = IA.Player;
                    return p != null && p.Clan != null && !IsEmpire(p) &&
                           (p.Clan.Kingdom == null || p.Clan.Kingdom.RulingClan != p.Clan);
                }),
                IAMenu.Act("Dyn.found", () => IAMenu.Open("ia_founding")), false, 1, false, null);

            // 改元（称帝后）
            for (int i = 0; i < EraNames.Length; i++)
            {
                int idx = i;
                string optId = "ia_dyn_era_" + i;
                IAMenu.Text(optId, () =>
                {
                    Hero p = IA.Player;
                    string cur = p != null ? EraOf(p) : "";
                    return "改元：" + EraNames[idx] + (cur == EraNames[idx] ? "（本朝现行）" : "");
                });
                s.AddGameMenuOption("ia_dynasty", optId, " ",
                    IAMenu.Cond(() =>
                    {
                        Hero p = IA.Player;
                        return p != null && IsEmpire(p) && EraOf(p) != EraNames[idx];
                    }),
                    IAMenu.Act("Dyn.era:" + i, () =>
                    {
                        Hero p = IA.Player;
                        IA.SetMeta(p, "era", EraNames[idx]);
                        IA.SetInt(p, "eraYear", CampaignTime.Now.GetYear);
                        AddAnnal(p, "改元「" + EraNames[idx] + "」");
                        IA.Notify("诏告天下：改元「" + EraNames[idx] + "」。");
                    }), false, 2 + i, false, null);
            }

            // 移都
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_capital", "移都于此（须此地为朕所有）",
                IAMenu.Cond(() =>
                {
                    Hero p = IA.Player;
                    return p != null && IsEmpire(p) && Settlement.CurrentSettlement != null &&
                           Settlement.CurrentSettlement.OwnerClan == p.Clan;
                }),
                IAMenu.Act("Dyn.capital", () =>
                {
                    Hero p = IA.Player;
                    Settlement s0 = Settlement.CurrentSettlement;
                    IA.SetMeta(p, "capital", s0.StringId ?? "");
                    AddAnnal(p, "迁都" + s0.Name + "。");
                    IA.Notify("定" + s0.Name + "为国都。");
                }), false, 10, false, null);

            // 子菜单入口
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_congress", "召开朝会（御览奏折）",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Dyn.congress", () => IAMenu.Open("ia_congress")), false, 11, false, null);
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_heir", "储君与皇嗣",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Dyn.heir", () => IAMenu.Open("ia_heir")), false, 12, false, null);
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_exam", "开科取士与招贤纳士",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Dyn.exam", () => IAMenu.Open("ia_exam")), false, 13, false, null);
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_finance", "内政财税",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Dyn.finance", () => IAMenu.Open("ia_finance")), false, 14, false, null);
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_official", "官制品级",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Dyn.official", () => IAMenu.Open("ia_official")), false, 15, false, null);
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_annals", "太史馆（本朝大事记）",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Dyn.annals", () => IAMenu.Open("ia_annals")), false, 16, false, null);
            s.AddGameMenuOption("ia_dynasty", "ia_dyn_leave", "退朝",
                IAMenu.Cond(() => true), IAMenu.Act("Dyn.leave", () => GameMenu.ExitToLast()), true, 99, false, null);

            // 开国定鼎
            s.AddGameMenu("ia_founding", "建国称帝 —— 定国号，即皇帝位",
                a => IAMenu.RefreshMenu("ia_founding"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < DynastyNames.Length; i++)
            {
                int idx = i;
                string optId = "ia_found_" + i;
                IAMenu.Text(optId, () => "定国号为「" + DynastyNames[idx] + "」，即皇帝位");
                s.AddGameMenuOption("ia_founding", optId, " ",
                    IAMenu.Cond(() => { Hero p = IA.Player; return p != null && HasCapitalFor(p); }),
                    IAMenu.Act("Found.act:" + i, () => FoundEmpire(DynastyNames[idx])), false, i, false, null);
            }
            s.AddGameMenuOption("ia_founding", "ia_found_hint", "（需先据有一座城镇或城堡，在此定都）",
                IAMenu.Cond(() => { Hero p = IA.Player; return p != null && !HasCapitalFor(p); }),
                IAMenu.Act("Found.hint", () => { }), false, 20, false, null);
            s.AddGameMenuOption("ia_founding", "ia_found_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("Found.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

            // 朝会奏折
            s.AddGameMenu("ia_congress", "朝会御览 —— 诸司奏折，请陛下圣裁",
                a => IAMenu.RefreshMenu("ia_congress"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_cg_count", () => "现有奏折 " + Memos().Count + " 份。批准即施行；不批可驳回。");
            s.AddGameMenuOption("ia_congress", "ia_cg_count", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Cg.count", () => { }), false, 0, false, null);
            for (int i = 0; i < MaxOptions; i++)
            {
                int idx = i;
                string optId = "ia_cg_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Memo> list = Memos();
                    if (idx >= list.Count) return "";
                    return "【批准】" + list[idx].Title;
                });
                s.AddGameMenuOption("ia_congress", optId, " ",
                    IAMenu.Cond(() => idx < Memos().Count),
                    IAMenu.ActPage("ia_congress", "Cg.act:" + i, () => ApproveMemo(idx)), false, 1 + i, false, null);
            }
            s.AddGameMenuOption("ia_congress", "ia_cg_reject_all", "全部驳回（留中不发）",
                IAMenu.Cond(() => Memos().Count > 0),
                IAMenu.ActPage("ia_congress", "Cg.reject", () =>
                {
                    IA.SetMeta(IA.Player, "memos", "");
                    IA.Notify("诸奏留中不发。");
                }), false, 30, false, null);
            s.AddGameMenuOption("ia_congress", "ia_cg_leave", "返回上一步",
                a => true, a => IA.Safe("Cg.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

            // 储君与皇嗣
            s.AddGameMenu("ia_heir", "储君与皇嗣",
                a => IAMenu.RefreshMenu("ia_heir"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_heir_cur", () =>
            {
                Hero heir = HeirOf(IA.Player);
                return "当今储君：" + (heir != null ? NameOf(heir) : "（未册立）");
            });
            s.AddGameMenuOption("ia_heir", "ia_heir_cur", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Heir.cur", () => { }), false, 0, false, null);
            for (int i = 0; i < MaxOptions; i++)
            {
                int idx = i;
                string optId = "ia_heir_set_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = HeirCandidates();
                    if (idx >= list.Count) return "";
                    return "册立为储：" + NameOf(list[idx]) + "（" + (int)list[idx].Age + " 岁）";
                });
                s.AddGameMenuOption("ia_heir", optId, " ",
                    IAMenu.Cond(() => idx < HeirCandidates().Count),
                    IAMenu.Act("Heir.set:" + i, () => AppointHeir(idx)), false, 1 + i, false, null);
            }
            s.AddGameMenuOption("ia_heir", "ia_heir_edu", "延太傅教导储君（500 金）",
                IAMenu.Cond(() => HeirOf(IA.Player) != null && IA.Player != null && IA.Player.Gold >= 500),
                IAMenu.Act("Heir.edu", () => EducateHeir()), false, 20, false, null);
            s.AddGameMenuOption("ia_heir", "ia_heir_abdicate", "禅位：传大位于储君",
                IAMenu.Cond(() =>
                {
                    Hero heir = HeirOf(IA.Player);
                    return heir != null && heir.Age >= 16;
                }),
                IAMenu.Act("Heir.abdicate", () => Abdicate(false)), false, 21, false, null);
            s.AddGameMenuOption("ia_heir", "ia_heir_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("Heir.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

            // 科举与招贤
            s.AddGameMenu("ia_exam", "开科取士 · 招贤纳士",
                a => IAMenu.RefreshMenu("ia_exam"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            s.AddGameMenuOption("ia_exam", "ia_ex_wen", "开科取士：擢文臣入仕（1500 金）",
                IAMenu.Cond(() => IA.Player != null && IA.Player.Gold >= 1500),
                IAMenu.Act("Ex.wen", () => CreateExamHero(true)), false, 0, false, null);
            s.AddGameMenuOption("ia_exam", "ia_ex_wu", "武举取士：擢武将入营（1000 金）",
                IAMenu.Cond(() => IA.Player != null && IA.Player.Gold >= 1000),
                IAMenu.Act("Ex.wu", () => CreateExamHero(false)), false, 1, false, null);
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                string optId = "ia_ex_recruit_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = Wanderers();
                    if (idx >= list.Count) return "";
                    return "招贤令：礼聘在野名士 " + NameOf(list[idx]) + "（500 金）";
                });
                s.AddGameMenuOption("ia_exam", optId, " ",
                    IAMenu.Cond(() => idx < Wanderers().Count && IA.Player != null && IA.Player.Gold >= 500),
                    IAMenu.Act("Ex.rec:" + i, () => RecruitWanderer(idx)), false, 2 + i, false, null);
            }
            s.AddGameMenuOption("ia_exam", "ia_ex_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("Ex.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

            // 内政财税
            s.AddGameMenu("ia_finance", "内政财税 · 国库民生日用",
                a => IAMenu.RefreshMenu("ia_finance"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_fin_wallet", () => "国库存银：" + Wallet() + " 金 · 民心：" + Minxin() + " / 100" +
                        (TaxCut() ? "（税赋已减半，民心日增）" : ""));
            s.AddGameMenuOption("ia_finance", "ia_fin_wallet", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Fin.wallet", () => { }), false, 0, false, null);
            s.AddGameMenuOption("ia_finance", "ia_fin_withdraw", "支取国库 1000 金",
                IAMenu.Cond(() => Wallet() >= 1000),
                IAMenu.Act("Fin.withdraw", () =>
                {
                    SetWallet(Wallet() - 1000);
                    IA.Player.ChangeHeroGold(1000);
                    IA.Notify("内库支银一千两。");
                }), false, 1, false, null);
            s.AddGameMenuOption("ia_finance", "ia_fin_donate", "内帑捐输国库 1000 金",
                IAMenu.Cond(() => IA.Player != null && IA.Player.Gold >= 1000),
                IAMenu.Act("Fin.donate", () =>
                {
                    IA.Player.ChangeHeroGold(-1000);
                    SetWallet(Wallet() + 1000);
                    IA.Notify("捐内帑一千两入国库。");
                }), false, 2, false, null);
            IAMenu.Text("ia_fin_taxcut", () => TaxCut() ? "恢复原税（民心增势停止）" : "减免税赋（税入减半，民心日增）");
            s.AddGameMenuOption("ia_finance", "ia_fin_taxcut", " ",
                IAMenu.Cond(() => IsRuler()),
                IAMenu.Act("Fin.taxcut", () =>
                {
                    SetTaxCut(!TaxCut());
                    IA.Notify(TaxCut() ? "诏减天下赋税。民大悦。" : "诏复原税。");
                }), false, 3, false, null);
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                string optId = "ia_fin_relief_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Disaster> list = Disasters();
                    if (idx >= list.Count) return "";
                    return "赈济" + list[idx].Name + "（1500 金，安民）";
                });
                s.AddGameMenuOption("ia_finance", optId, " ",
                    IAMenu.Cond(() => idx < Disasters().Count &&
                        (Wallet() >= 1500 || (IA.Player != null && IA.Player.Gold >= 1500))),
                    IAMenu.Act("Fin.relief:" + i, () => Relieve(idx)), false, 4 + i, false, null);
            }
            s.AddGameMenuOption("ia_finance", "ia_fin_recruit", "征募兵马（1000 金，得 20 兵）",
                IAMenu.Cond(() =>
                {
                    Hero p = IA.Player;
                    return p != null && p.Gold >= 1000 && p.PartyBelongedTo != null && p.Clan != null && p.Clan.BasicTroop != null;
                }),
                IAMenu.Act("Fin.recruit", () => RecruitTroops()), false, 10, false, null);
            s.AddGameMenuOption("ia_finance", "ia_fin_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("Fin.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

            // 官制品级
            s.AddGameMenu("ia_official", "官制品级 · 朝堂百官",
                a => IAMenu.RefreshMenu("ia_official"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            // 官制品级：先看各职现任，再进入群臣名单择人
            IAMenu.Text("ia_of_status", () => OfficialStatusLine());
            s.AddGameMenuOption("ia_official", "ia_of_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Of.noop", () => { }), false, 0, false, null);

            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                bool civil = i < 3;
                int rank = civil ? i : i - 3;
                string optId = "ia_of_" + (civil ? "c" : "m") + rank;
                IAMenu.Text(optId, () =>
                {
                    Hero cur = OfficialAt(civil, rank);
                    return PostLabel(civil, rank) + "：现任 " + (cur != null ? NameOf(cur) : "空缺") +
                           " ｜ 可择 " + OfficialCandidates(civil, rank).Count + " 人";
                });
                s.AddGameMenuOption("ia_official", optId, " ",
                    IAMenu.Cond(() => IsRuler()),
                    IAMenu.Act("Of.open:" + i, () =>
                    {
                        Hero p = IA.Player;
                        if (p == null) return;
                        IA.SetMeta(p, "postpick", (civil ? "c" : "m") + rank);
                        IAPick.SetPage("postpick", 0);
                        IAMenu.Open("ia_official_pick");
                    }), false, 1 + i, false, null);
            }

            s.AddGameMenu("ia_official_pick", "择群臣授官",
                a => IAMenu.RefreshMenu("ia_official_pick"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            // 人数与分页提示
            IAMenu.Text("ia_ofp_scope", () =>
            {
                int rank; bool civil;
                if (!ParsePostKey(PickPostKey(), out civil, out rank)) return " ";
                string scope = IAPick.GetScope("postpick");
                int total = OfficialPickList(civil, rank).Count;
                int page = IAPick.ClampPage(IAPick.GetPage("postpick"), total);
                return "人选范围：" + IAPick.ScopeLabel(scope) +
                       "（点此切换为「" + IAPick.ScopeLabel(IAPick.NextScope(scope)) + "」）" +
                       " ｜ 共 " + total + " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(total) + " 页";
            });
            s.AddGameMenuOption("ia_official_pick", "ia_ofp_scope", " ",
                IAMenu.Cond(() => true),
                IAMenu.ActPage("ia_official_pick", "Of.scope", () =>
                {
                    IAPick.SetScope("postpick", IAPick.NextScope(IAPick.GetScope("postpick")));
                    IAPick.SetPage("postpick", 0);
                }), false, 8, false, null);

            for (int i = 0; i < IAPick.PageSize; i++)
            {
                int idx = i;
                string optId = "ia_ofp_" + i;
                IAMenu.Text(optId, () =>
                {
                    int rank; bool civil;
                    if (!ParsePostKey(PickPostKey(), out civil, out rank)) return "";
                    List<Hero> list = OfficialPickList(civil, rank);
                    int page = IAPick.ClampPage(IAPick.GetPage("postpick"), list.Count);
                    int at = page * IAPick.PageSize + idx;
                    if (at >= list.Count) return "";
                    Hero h = list[at];
                    return IAPick.RelationTag(h, IA.Player) + "·" + NameOf(h) + " 拜" + PostLabel(civil, rank) +
                           "（" + PostScoreText(h, civil) + " · " + ClanNameOf(h) + "）";
                });
                s.AddGameMenuOption("ia_official_pick", optId, " ",
                    IAMenu.Cond(() =>
                    {
                        int rank; bool civil;
                        if (!ParsePostKey(PickPostKey(), out civil, out rank)) return false;
                        List<Hero> list = OfficialPickList(civil, rank);
                        int page = IAPick.ClampPage(IAPick.GetPage("postpick"), list.Count);
                        return page * IAPick.PageSize + idx < list.Count;
                    }),
                    IAMenu.Act("Of.appoint:" + i, () =>
                    {
                        int rank; bool civil;
                        if (!ParsePostKey(PickPostKey(), out civil, out rank)) return;
                        List<Hero> list = OfficialPickList(civil, rank);
                        int page = IAPick.ClampPage(IAPick.GetPage("postpick"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at < list.Count) AppointOfficialTo(civil, rank, list[at]);
                    }), false, i, false, null);
            }

            IAMenu.Text("ia_ofp_prev", () =>
            {
                int rank; bool civil;
                if (!ParsePostKey(PickPostKey(), out civil, out rank)) return "";
                List<Hero> list = OfficialPickList(civil, rank);
                int page = IAPick.ClampPage(IAPick.GetPage("postpick"), list.Count);
                return "上一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
            });
            s.AddGameMenuOption("ia_official_pick", "ia_ofp_prev", " ",
                IAMenu.Cond(() =>
                {
                    int rank; bool civil;
                    if (!ParsePostKey(PickPostKey(), out civil, out rank)) return false;
                    List<Hero> list = OfficialPickList(civil, rank);
                    return IAPick.ClampPage(IAPick.GetPage("postpick"), list.Count) > 0;
                }),
                IAMenu.ActPage("ia_official_pick", "Of.prev", () =>
                {
                    int rank; bool civil;
                    if (!ParsePostKey(PickPostKey(), out civil, out rank)) return;
                    int total = OfficialPickList(civil, rank).Count;
                    IAPick.SetPage("postpick", IAPick.ClampPage(IAPick.GetPage("postpick"), total) - 1);
                }), false, 9, false, null);

            IAMenu.Text("ia_ofp_next", () =>
            {
                int rank; bool civil;
                if (!ParsePostKey(PickPostKey(), out civil, out rank)) return "";
                List<Hero> list = OfficialPickList(civil, rank);
                int page = IAPick.ClampPage(IAPick.GetPage("postpick"), list.Count);
                return "下一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
            });
            s.AddGameMenuOption("ia_official_pick", "ia_ofp_next", " ",
                IAMenu.Cond(() =>
                {
                    int rank; bool civil;
                    if (!ParsePostKey(PickPostKey(), out civil, out rank)) return false;
                    List<Hero> list = OfficialPickList(civil, rank);
                    int page = IAPick.ClampPage(IAPick.GetPage("postpick"), list.Count);
                    return page + 1 < IAPick.PageCount(list.Count);
                }),
                IAMenu.ActPage("ia_official_pick", "Of.next", () =>
                {
                    int rank; bool civil;
                    if (!ParsePostKey(PickPostKey(), out civil, out rank)) return;
                    int total = OfficialPickList(civil, rank).Count;
                    IAPick.SetPage("postpick", IAPick.ClampPage(IAPick.GetPage("postpick"), total) + 1);
                }), false, 10, false, null);

            IAMenu.Text("ia_ofp_hint", () => OfficialPickHint());
            s.AddGameMenuOption("ia_official_pick", "ia_ofp_hint", " ",
                IAMenu.Cond(() =>
                {
                    int rank; bool civil;
                    if (!ParsePostKey(PickPostKey(), out civil, out rank)) return true;
                    return OfficialPickList(civil, rank).Count == 0;
                }),
                IAMenu.Act("Of.pick.noop", () => { }), false, 20, false, null);
            s.AddGameMenuOption("ia_official_pick", "ia_ofp_leave", "返回上一步（重选职位）",
                IAMenu.Cond(() => true), IAMenu.Act("Of.backPick", () => IAMenu.Open("ia_official")), false, 99, false, null);

            s.AddGameMenuOption("ia_official", "ia_of_promote", "按政绩普升百官",
                IAMenu.Cond(() => IsRuler()),
                IAMenu.Act("Of.promote", () => PromoteOfficials()), false, 5, false, null);
            s.AddGameMenuOption("ia_official", "ia_of_purge", "清退贪墨官员",
                IAMenu.Cond(() => Officials().Any(o => IA.HasFlag(o, "corrupt"))),
                IAMenu.Act("Of.purge", () => PurgeCorrupt()), false, 6, false, null);
            IAMenu.Text("ia_of_list", () => OfficialListLine());
            s.AddGameMenuOption("ia_official", "ia_of_list", " ",
                IAMenu.Cond(() => OfficialListLine() != ""), IAMenu.Act("Of.list", () => { }), false, 7, false, null);
            s.AddGameMenuOption("ia_official", "ia_of_stratagem", "军师献计：锦囊妙计（500 金，下一战军功 +100）",
                IAMenu.Cond(() => IA.Player != null && IA.Player.Gold >= 500 && IA.GetMeta(IA.Player, "stratagem") != "1"),
                IAMenu.Act("Of.stratagem", () =>
                {
                    IA.Player.ChangeHeroGold(-500);
                    IA.SetMeta(IA.Player, "stratagem", "1");
                    IA.Notify("军师献锦囊一条：待来战破敌，军功倍增。");
                }), false, 8, false, null);
            s.AddGameMenuOption("ia_official", "ia_of_duel", "阵前搦战：与大将单挑",
                IAMenu.Cond(() =>
                {
                    Hero p = IA.Player;
                    if (p == null || p.PartyBelongedTo == null) return false;
                    MobileParty enemy = NearestEnemyParty(p, 15f);
                    return enemy != null && enemy.LeaderHero != null;
                }),
                IAMenu.Act("Of.duel", () => Duel()), false, 9, false, null);
            s.AddGameMenuOption("ia_official", "ia_of_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("Of.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

            // 太史馆
            s.AddGameMenu("ia_annals", "太史馆 · 本朝大事记",
                a => IAMenu.RefreshMenu("ia_annals"),
                (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < 12; i++)
            {
                int idx = i;
                string optId = "ia_an_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<string> list = Annals();
                    return idx < list.Count ? list[idx] : "";
                });
                s.AddGameMenuOption("ia_annals", optId, " ",
                    IAMenu.Cond(() => idx < Annals().Count),
                    IAMenu.Act("An.noop", () => { }), false, i, false, null);
            }
            IAMenu.Text("ia_an_hint", () => Annals().Count == 0
                ? "本朝尚无大事可记。称帝、改元、迁都、册封、科举等皆会自动录入。"
                : "");
            s.AddGameMenuOption("ia_annals", "ia_an_hint", " ",
                IAMenu.Cond(() => Annals().Count == 0),
                IAMenu.Act("An.noop", () => { }), false, 20, false, null);
            s.AddGameMenuOption("ia_annals", "ia_an_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("An.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

            IA.Log("Dynasty menus registered: ia_dynasty / ia_founding / ia_congress / ia_heir / ia_exam / ia_finance / ia_official / ia_annals");
            IA.Safe("Dyn.SelfTest", () =>
            {
                IA.Log("SELFTEST dynasty: ruler=" + IsRuler() + " officials=" + Officials().Count +
                       " civCand=" + OfficialCandidates(true, 0).Count +
                       " milCand=" + OfficialCandidates(false, 0).Count +
                       " annal=" + Annals().Count);
                IA.Safe("Dyn.SelfTest.Scopes", () =>
                {
                    Hero p = IA.Player;
                    string old = IAPick.GetScope("postpick");
                    string line = "";
                    foreach (string sc in IAPick.Scopes)
                    {
                        IAPick.SetScope("postpick", sc);
                        IAPick.Invalidate();
                        line += " " + sc + "=" + OfficialPickList(true, 0).Count;
                    }
                    IAPick.SetScope("postpick", old);
                    IAPick.Invalidate();
                    IA.Log("SELFTEST dynasty-scopes:" + line);
                    IA.Log("SELFTEST dynasty-clan-members: " + ClanMembersBrief(p));
                });
                IA.Log("SELFTEST dynasty-status: " + OfficialStatusLine());
            });
        }

        // ==================================================================
        // 开国称帝
        // ==================================================================

        private static bool IsEmpire(Hero p) { return IA.HasFlag(p, "empire"); }

        private static string EraOf(Hero p)
        {
            string e = IA.GetMeta(p, "era");
            return string.IsNullOrEmpty(e) ? "永昌" : e;
        }

        private static int Minxin()
        {
            int v = IA.GetInt(IA.Player, "minxin", -1);
            if (v < 0) v = 50;
            return v;
        }

        private static void SetMinxin(int v) { IA.SetInt(IA.Player, "minxin", Math.Max(0, Math.Min(100, v))); }

        private static bool TaxCut() { return IA.GetMeta(IA.Player, "taxcut") == "1"; }
        private static void SetTaxCut(bool v) { IA.SetMeta(IA.Player, "taxcut", v ? "1" : "0"); }

        private static int Wallet()
        {
            Kingdom k = IA.PlayerKingdom;
            if (k != null) return Math.Max(0, k.KingdomBudgetWallet);
            return IA.GetInt(IA.Player, "wallet");
        }

        private static void SetWallet(int v)
        {
            Kingdom k = IA.PlayerKingdom;
            if (k != null) { try { k.KingdomBudgetWallet = v; } catch (Exception ex) { IA.LogException("SetWallet", ex); } }
            else IA.SetInt(IA.Player, "wallet", v);
        }

        private static bool IsRuler()
        {
            Hero p = IA.Player;
            return p != null && p.Clan != null && p.Clan.Kingdom != null && p.Clan.Kingdom.RulingClan == p.Clan;
        }

        private static bool HasCapitalFor(Hero p)
        {
            return IA.Safe("Dyn.HasCapital", () =>
            {
                if (p == null || p.Clan == null) return false;
                if (Settlement.CurrentSettlement != null && Settlement.CurrentSettlement.IsFortification &&
                    Settlement.CurrentSettlement.OwnerClan == p.Clan) return true;
                foreach (Settlement s in Settlement.All)
                    if (s != null && s.IsFortification && s.OwnerClan == p.Clan) return true;
                return false;
            }, false);
        }

        private void FoundEmpire(string dynastyName)
        {
            IA.Safe("Dyn.FoundEmpire", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null || IsEmpire(p)) return;
                if (p.Clan.Kingdom != null && p.Clan.Kingdom.RulingClan == p.Clan)
                {
                    IA.Notify("陛下已是九五之尊。");
                    return;
                }

                Settlement capital = null;
                if (Settlement.CurrentSettlement != null && Settlement.CurrentSettlement.IsFortification &&
                    Settlement.CurrentSettlement.OwnerClan == p.Clan)
                    capital = Settlement.CurrentSettlement;
                if (capital == null)
                    foreach (Settlement s in Settlement.All)
                        if (s != null && s.IsFortification && s.OwnerClan == p.Clan) { capital = s; break; }
                if (capital == null) { IA.Notify("须先据有一座城镇或城堡，方足以定鼎。"); return; }

                Kingdom k = Kingdom.CreateKingdom("ia_empire_" + dynastyName);
                k.InitializeKingdom(
                    new TextObject(dynastyName), new TextObject(dynastyName), p.Culture,
                    p.ClanBanner, 4294967295u, 4278190080u, capital,
                    new TextObject(dynastyName + "乃新朝，皇帝陛下开基立业。"),
                    new TextObject(dynastyName + "帝国"), new TextObject("皇帝"),
                    null, null);
                ChangeKingdomAction.ApplyByCreateKingdom(p.Clan, k, true);
                k.RulingClan = p.Clan;

                IA.SetFlag(p, "empire", true);
                IA.SetMeta(p, "era", EraNames[0]);
                IA.SetInt(p, "eraYear", CampaignTime.Now.GetYear);
                IA.SetInt(p, "minxin", 60);
                IA.SetMeta(p, "capital", capital.StringId ?? "");
                AddAnnal(p, EraNames[0] + "元年，皇帝即位，定都" + capital.Name + "，国号「" + dynastyName + "」。");
                IA.Notify("朕承天命，即皇帝位！国号「" + dynastyName + "」，建元" + EraNames[0] + "，定都" + capital.Name + "。");
                IA.Log("Empire founded: " + dynastyName + " capital=" + capital.Name);
            });
        }

        // ==================================================================
        // 朝会奏折
        // ==================================================================

        private class Memo { public string Type, HeroId, SetId, Title; }

        private static List<Memo> Memos()
        {
            return IA.Safe("Dyn.Memos", () =>
            {
                var list = new List<Memo>();
                string raw = IA.GetMeta(IA.Player, "memos") ?? "";
                foreach (string item in raw.Split('^'))
                {
                    if (string.IsNullOrEmpty(item)) continue;
                    var parts = item.Split('~');
                    if (parts.Length < 4) continue;
                    list.Add(new Memo { Type = parts[0], HeroId = parts[1], SetId = parts[2], Title = parts[3] });
                }
                return list;
            }, new List<Memo>());
        }

        private static void SaveMemos(List<Memo> list)
        {
            IA.SetMeta(IA.Player, "memos", string.Join("^", list.Select(m => m.Type + "~" + m.HeroId + "~" + m.SetId + "~" + m.Title)));
        }

        private static void AddMemo(Memo m)
        {
            var list = Memos();
            if (list.Count >= 8) list.RemoveAt(0);
            list.Add(m);
            SaveMemos(list);
        }

        private void ApproveMemo(int idx)
        {
            IA.Safe("Dyn.ApproveMemo", () =>
            {
                List<Memo> list = Memos();
                if (idx >= list.Count) return;
                Memo m = list[idx];
                list.RemoveAt(idx);
                SaveMemos(list);
                Hero p = IA.Player;

                switch (m.Type)
                {
                    case "intel": // 敌情：遣最近友军驰援
                        {
                            Settlement s = !string.IsNullOrEmpty(m.SetId) ? Settlement.Find(m.SetId) : null;
                            if (s == null) { IA.Notify("敌情有变，暂缓驰援。"); return; }
                            MobileParty nearest = NearestFriendlyLordParty(p, s.Position);
                            if (nearest != null)
                            {
                                nearest.SetMoveDefendSettlement(s, false, MobileParty.NavigationType.Default);
                                IA.Notify("准奏：敕" + NameOf(nearest.LeaderHero) + "驰援" + s.Name + "。");
                            }
                            else IA.Notify("准奏，然诸军皆远，暂无援可遣。");
                        }
                        break;

                    case "war": // 请战：犒赏该将领
                        {
                            Hero h = !string.IsNullOrEmpty(m.HeroId) ? Hero.Find(m.HeroId) : null;
                            if (!IA.IsAliveAndActive(h)) return;
                            h.AddInfluenceWithKingdom(20);
                            if (h.PartyBelongedTo != null)
                            {
                                try { h.PartyBelongedTo.RecentEventsMorale += 3f; } catch { }
                            }
                            IA.SetInt(h, "merit", IA.GetInt(h, "merit") + 20);
                            IA.Notify("准奏：敕许" + NameOf(h) + "出战，赐钱犒军。");
                        }
                        break;

                    case "impeach": // 弹劾：罢官抄没
                        {
                            Hero h = !string.IsNullOrEmpty(m.HeroId) ? Hero.Find(m.HeroId) : null;
                            if (h == null) return;
                            IA.SetMeta(h, "office2", "");
                            IA.SetMeta(h, "corrupt", "0");
                            SetWallet(Wallet() + 300);
                            AddAnnal(p, NameOf(h) + "坐贪墨免官。");
                            IA.Notify("准奏：" + NameOf(h) + "罢官，抄没赃银三百两。");
                        }
                        break;

                    case "disaster": // 灾情：即行赈济
                        {
                            Settlement s = !string.IsNullOrEmpty(m.SetId) ? Settlement.Find(m.SetId) : null;
                            if (s == null || s.Town == null) return;
                            if (Wallet() < 1500 && p.Gold < 1500) { IA.Notify("国库空虚，赈济暂缓。"); return; }
                            if (Wallet() >= 1500) SetWallet(Wallet() - 1500); else p.ChangeHeroGold(-1500);
                            try { s.Town.Loyalty += 10f; s.Town.Prosperity += 30f; } catch { }
                            SetMinxin(Minxin() + 2);
                            RemoveDisaster(m.SetId);
                            AddAnnal(p, "诏赈" + s.Name + "。");
                            IA.Notify("准奏：发帑赈济" + s.Name + "，民心大安。");
                        }
                        break;
                }
            });
        }

        // ==================================================================
        // 储君与世袭
        // ==================================================================

        private static Hero HeirOf(Hero p)
        {
            if (p == null) return null;
            string id = IA.GetMeta(p, "heir");
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        private static List<Hero> HeirCandidates()
        {
            return IA.Safe("Dyn.HeirCandidates", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return list;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == p || h.Age < 16) continue;
                    if (h.Father != p && h.Mother != p) continue;
                    if (!list.Contains(h)) list.Add(h);
                }
                foreach (Hero h in p.Clan.Heroes)
                    if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16 && !list.Contains(h) && !h.IsFemale)
                        list.Add(h);
                return list;
            }, new List<Hero>());
        }

        private void AppointHeir(int idx)
        {
            IA.Safe("Dyn.AppointHeir", () =>
            {
                List<Hero> list = HeirCandidates();
                if (idx >= list.Count) return;
                Hero h = list[idx];
                IA.SetMeta(IA.Player, "heir", h.StringId ?? "");
                AddAnnal(IA.Player, "册立" + NameOf(h) + "为储君。");
                IA.Notify("诏立" + NameOf(h) + "为储君。");
            });
        }

        private void EducateHeir()
        {
            IA.Safe("Dyn.EducateHeir", () =>
            {
                Hero p = IA.Player;
                Hero heir = HeirOf(p);
                if (heir == null) { IA.Notify("尚未册立储君。"); return; }
                if (p.Gold < 500) { IA.Notify("国库不足五百金，请先筹措束脩。"); return; }
                // 太傅每游戏日只授课一次，防止连点重复扣钱刷经验。
                if (!IATick.OncePerDay("dynasty.heir.edu"))
                {
                    IA.Notify("今日已授课，请明日再请太傅。");
                    return;
                }
                p.ChangeHeroGold(-500);
                heir.AddSkillXp(DefaultSkills.Leadership, 100f);
                heir.AddSkillXp(DefaultSkills.Steward, 100f);
                heir.AddSkillXp(DefaultSkills.Tactics, 80f);
                heir.AddSkillXp(DefaultSkills.OneHanded, 60f);
                IA.Notify("太傅入府授业，" + NameOf(heir) + "学业精进。");
            });
        }

        private void Abdicate(bool byDeath)
        {
            IA.Safe("Dyn.Abdicate", () =>
            {
                Hero p = IA.Player;
                Hero heir = HeirOf(p);
                if (heir == null || heir.Age < 16) return;
                try
                {
                    if (byDeath) ApplyHeirSelectionAction.ApplyByDeath(heir);
                    else ApplyHeirSelectionAction.ApplyByRetirement(heir);
                }
                catch (Exception ex)
                {
                    IA.LogException("ApplyHeirSelection", ex);
                    ChangePlayerCharacterAction.Apply(heir);
                }
                // 国祚转移
                string era = IA.GetMeta(p, "era");
                int eraYear = IA.GetInt(p, "eraYear");
                int minxin = IA.GetInt(p, "minxin", 50);
                bool empire = IA.HasFlag(p, "empire");
                IA.SetMeta(heir, "era", era ?? "");
                IA.SetInt(heir, "eraYear", eraYear);
                IA.SetInt(heir, "minxin", minxin);
                IA.SetFlag(heir, "empire", empire);
                IA.SetMeta(heir, "heir", "");
                IA.SetMeta(p, "heir", "");
                AddAnnal(heir, (byDeath ? "先帝驾崩，" : "皇帝禅位，") + "储君践祚，改明年为新君元年。");
                IA.Notify(byDeath ? "先帝驾崩！太子" + NameOf(heir) + "即皇帝位。"
                                  : "朕今禅位于" + NameOf(heir) + "。");
                IA.Log("Succession: new player=" + NameOf(heir) + " byDeath=" + byDeath);
            });
        }

        private void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail, bool showNotification)
        {
            IA.Safe("Dyn.OnHeroKilled", () =>
            {
                if (victim == null || victim != IA.Player) return;
                Hero heir = HeirOf(victim);
                if (heir == null)
                {
                    IA.Log("Player died without heir.");
                    return;
                }
                Abdicate(true);
            });
        }

        // ==================================================================
        // 科举与招贤
        // ==================================================================

        private static List<Hero> Wanderers()
        {
            return IA.Safe("Dyn.Wanderers", () =>
            {
                var list = new List<Hero>();
                foreach (Hero h in Hero.AllAliveHeroes)
                    if (h != null && h.IsWanderer && h.Clan != null && h.Clan.Kingdom == null)
                        list.Add(h);
                return list;
            }, new List<Hero>());
        }

        private void CreateExamHero(bool civil)
        {
            IA.Safe("Dyn.CreateExamHero", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                if (p.Gold < (civil ? 1500 : 1000)) return;
                p.ChangeHeroGold(civil ? -1500 : -1000);

                string id = "ia_exam_" + (civil ? "wen" : "wu") + "_" + MBRandom.RandomInt(100000);
                Hero hero = null;
                bool created = false;
                try
                {
                    CharacterObject template = CharacterObject.CreateFrom(p.Clan.BasicTroop, null);
                    created = HeroCreator.CreateBasicHero(id, template, out hero, true);
                }
                catch { created = false; }
                if (!created || hero == null)
                {
                    IA.Log("CreateExamHero: failed for " + id);
                    p.ChangeHeroGold(civil ? 1500 : 1000);
                    return;
                }

                string full = IA.RandomChineseName();
                try { hero.SetName(new TextObject(full), new TextObject(full.Substring(0, 1))); } catch { }
                try { hero.Clan = p.Clan; } catch { }
                if (civil)
                {
                    hero.SetSkillValue(DefaultSkills.Steward, 80);
                    hero.SetSkillValue(DefaultSkills.Trade, 60);
                    hero.SetSkillValue(DefaultSkills.Charm, 70);
                    hero.SetSkillValue(DefaultSkills.Leadership, 50);
                    IA.SetInt(hero, "gov", 10);
                }
                else
                {
                    hero.SetSkillValue(DefaultSkills.OneHanded, 70);
                    hero.SetSkillValue(DefaultSkills.Polearm, 70);
                    hero.SetSkillValue(DefaultSkills.Bow, 40);
                    hero.SetSkillValue(DefaultSkills.Leadership, 60);
                    hero.SetSkillValue(DefaultSkills.Tactics, 50);
                    IA.SetInt(hero, "merit", 20);
                }
                try { AddCompanionAction.Apply(p.Clan, hero); } catch (Exception ex) { IA.LogException("AddCompanion", ex); }

                IA.Notify(civil ? "科举放榜：" + full + "高中入仕，拜于陛下阶前。"
                                : "武举放榜：" + full + "武艺超群，入营听用。");
                AddAnnal(p, (civil ? "开科取士，擢" : "武举取士，擢") + full + "。");
                IA.Log("Exam hero created: " + full + " civil=" + civil);
            });
        }

        private void RecruitWanderer(int idx)
        {
            IA.Safe("Dyn.RecruitWanderer", () =>
            {
                List<Hero> list = Wanderers();
                if (idx >= list.Count) return;
                Hero p = IA.Player;
                if (p == null || p.Gold < 500) return;
                Hero h = list[idx];
                p.ChangeHeroGold(-500);
                try { AddCompanionAction.Apply(p.Clan, h); } catch (Exception ex) { IA.LogException("AddCompanionWanderer", ex); }
                IA.Notify("招贤令下：" + NameOf(h) + "来投，愿效犬马之劳。");
                AddAnnal(p, "招贤纳士，" + NameOf(h) + "来投。");
            });
        }

        // ==================================================================
        // 内政财税 · 民心 · 灾荒
        // ==================================================================

        private class Disaster { public string Id, Name; }

        private static List<Disaster> Disasters()
        {
            return IA.Safe("Dyn.Disasters", () =>
            {
                var list = new List<Disaster>();
                string raw = IA.GetMeta(IA.Player, "disasters") ?? "";
                foreach (string item in raw.Split('^'))
                {
                    if (string.IsNullOrEmpty(item)) continue;
                    var parts = item.Split('~');
                    if (parts.Length < 2) continue;
                    list.Add(new Disaster { Id = parts[0], Name = parts[1] });
                }
                return list;
            }, new List<Disaster>());
        }

        private static void SaveDisasters(List<Disaster> list)
        {
            IA.SetMeta(IA.Player, "disasters", string.Join("^", list.Select(d => d.Id + "~" + d.Name)));
        }

        private static void RemoveDisaster(string id)
        {
            var list = Disasters();
            list.RemoveAll(d => d.Id == id);
            SaveDisasters(list);
        }

        private void Relieve(int idx)
        {
            IA.Safe("Dyn.Relieve", () =>
            {
                List<Disaster> list = Disasters();
                if (idx >= list.Count) return;
                Settlement s = Settlement.Find(list[idx].Id);
                if (s == null || s.Town == null) { list.RemoveAt(idx); SaveDisasters(list); return; }
                Hero p = IA.Player;
                if (Wallet() >= 1500) SetWallet(Wallet() - 1500); else if (p.Gold >= 1500) p.ChangeHeroGold(-1500); else return;
                try { s.Town.Loyalty += 10f; s.Town.Prosperity += 30f; } catch { }
                SetMinxin(Minxin() + 2);
                list.RemoveAt(idx);
                SaveDisasters(list);
                AddAnnal(p, "诏赈" + s.Name + "，活民甚众。");
                IA.Notify("赈济" + s.Name + "，民心大悦。");
            });
        }

        private void RecruitTroops()
        {
            IA.Safe("Dyn.RecruitTroops", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.PartyBelongedTo == null || p.Clan == null || p.Clan.BasicTroop == null) return;
                if (p.Gold < 1000) return;
                if (Minxin() < 30) { IA.Notify("民心低靡，恐生民变，不宜强征。"); return; }
                p.ChangeHeroGold(-1000);
                p.PartyBelongedTo.AddElementToMemberRoster(p.Clan.BasicTroop, 20, false);
                SetMinxin(Minxin() - 1);
                IA.Notify("征募新兵二十员入营。");
            });
        }

        private void OnDailyTick()
        {
            IA.Safe("Dyn.DailyTick", () =>
            {
                // 税收与考课都不能重复结算，一天只放行一次。
                if (!IATick.OncePerDay("dynasty.daily")) return;
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                Kingdom k = p.Clan.Kingdom;
                bool ruler = IsRuler();

                // ---- 税赋：国库入账 ----
                if (ruler && k != null)
                {
                    int tax = 0;
                    foreach (Settlement s in k.Settlements)
                    {
                        IA.Safe("Dyn.Tax.Settlement", () =>
                        {
                            if (s == null || s.Town == null) return;
                            int t = Math.Max(10, (int)(s.Town.Prosperity * (TaxCut() ? 0.08f : 0.15f)));
                            tax += t;
                            if (s.OwnerClan == p.Clan)
                            {
                                int personal = Math.Max(5, (int)(s.Town.Prosperity * 0.1f));
                                p.ChangeHeroGold(personal);
                            }
                        });
                    }
                    SetWallet(Wallet() + tax);
                    if (TaxCut()) SetMinxin(Minxin() + 1);
                }

                // ---- 灾荒 ----
                if (ruler && k != null && MBRandom.RandomFloat < 0.10f)
                {
                    var towns = k.Settlements.Where(s0 => s0 != null && s0.Town != null).ToList();
                    if (towns.Count > 0)
                    {
                        Settlement hit = towns[MBRandom.RandomInt(towns.Count)];
                        IA.Safe("Dyn.Disaster", () =>
                        {
                            try { hit.Town.Loyalty -= 10f; hit.Town.Prosperity -= 30f; } catch { }
                            var list = Disasters();
                            string name = hit.Name.ToString();
                            if (!list.Any(d => d.Id == (hit.StringId ?? "")))
                            {
                                list.Add(new Disaster { Id = hit.StringId ?? "", Name = name });
                                SaveDisasters(list);
                                AddMemo(new Memo
                                {
                                    Type = "disaster", HeroId = "", SetId = hit.StringId ?? "",
                                    Title = "灾情急奏：" + name + "值灾，请发帑赈济。"
                                });
                            }
                            SetMinxin(Minxin() - 3);
                            AddAnnal(p, name + "值灾，民有饥色。");
                            IA.Notify("急报：" + name + "值灾，请陛下速赈！");
                        });
                    }
                }

                // ---- 官员俸禄 · 政绩 · 贪腐 ----
                foreach (Hero o in Officials())
                {
                    IA.Safe("Dyn.Official", () =>
                    {
                        int rank;
                        int.TryParse(IA.GetMeta(o, "office2") ?? "-1", out rank);
                        bool civil = IA.GetMeta(o, "offcivil") == "1";
                        int pay = civil ? (rank >= 0 && rank < CivilSalary.Length ? CivilSalary[rank] : 0)
                                        : (rank >= 0 && rank < MilitarySalary.Length ? MilitarySalary[rank] : 0);
                        if (pay > 0)
                        {
                            if (Wallet() >= pay) SetWallet(Wallet() - pay);
                            else o.ChangeHeroGold(pay);
                        }
                        int gov = IA.GetInt(o, "gov") + 1 + MBRandom.RandomInt(civil ? 3 : 2);
                        IA.SetInt(o, "gov", gov);
                        if (gov > 30 && rank >= 0 && MBRandom.RandomFloat < 0.04f && !IA.HasFlag(o, "corrupt"))
                        {
                            IA.SetFlag(o, "corrupt", true);
                            AddMemo(new Memo
                            {
                                Type = "impeach", HeroId = o.StringId ?? "", SetId = "",
                                Title = "御史弹劾" + NameOf(o) + "：贪墨渎职，请罢官抄没。"
                            });
                        }
                    });
                }

                // ---- 大军补给 ----
                if (k != null)
                {
                    int day = (int)CampaignTime.Now.ElapsedDaysUntilNow;
                    foreach (MobileParty party in MobileParty.All)
                    {
                    IA.Safe("Dyn.Supply", () =>
                    {
                        if (party == null || !party.IsActive || party.LeaderHero == null || party.LeaderHero == p) return;
                        Hero leader = party.LeaderHero;
                        if (leader.Clan == null || leader.Clan.Kingdom != k) return;
                        if (party.IsDisorganized) return;
                        int days = party.GetNumDaysForFoodToLast();
                        if (days < 2 && IA.GetInt(p, "supply_" + SafeId(leader.StringId)) != day)
                        {
                            IA.SetInt(p, "supply_" + SafeId(leader.StringId), day);
                                try { party.SetDisorganized(true); } catch { }
                                IA.Notify("军报：" + NameOf(leader) + "部粮尽，全军溃散待济！");
                            }
                            else if (days >= 3 && FarFromFriendlySettlement(k, party))
                            {
                                try { party.RecentEventsMorale -= 1f; } catch { }
                            }
                        });
                    }
                }
            });
        }

        private static bool FarFromFriendlySettlement(Kingdom k, MobileParty party)
        {
            return IA.Safe("Dyn.FarFrom", () =>
            {
                foreach (Settlement s in k.Settlements)
                    if (s != null && party.Position.Distance(s.Position) < 70f) return false;
                return true;
            }, false);
        }

        // ==================================================================
        // 烽火预警（每小时）
        // ==================================================================

        private void OnHourlyTick()
        {
            IA.Safe("Dyn.HourlyTick", () =>
            {
                Hero p = IA.Player;
                Kingdom k = IA.PlayerKingdom;
                if (p == null || k == null) return;
                int hour = (int)CampaignTime.Now.ElapsedHoursUntilNow;
                foreach (Settlement s in k.Settlements)
                {
                    IA.Safe("Dyn.Beacon", () =>
                    {
                        if (s == null) return;
                        foreach (MobileParty party in MobileParty.All)
                        {
                            if (party == null || !party.IsActive || party.LeaderHero == null) continue;
                            Hero leader = party.LeaderHero;
                            if (leader.Clan == null || leader.Clan.Kingdom == null) continue;
                            if (!k.IsAtWarWith(leader.Clan.Kingdom)) continue;
                            if (party.Position.Distance(s.Position) > 25f) continue;
                            string key = "beacon_" + SafeId(leader.StringId);
                            if (IA.GetInt(p, key) == hour) continue;
                            IA.SetInt(p, key, hour);
                            IA.Notify("烽火狼烟：敌将" + NameOf(leader) + "兵临" + s.Name + "城下！");
                            AddMemo(new Memo
                            {
                                Type = "intel", HeroId = leader.StringId ?? "", SetId = s.StringId ?? "",
                                Title = "边关急报：敌将" + NameOf(leader) + "犯境，兵锋直指" + s.Name + "。"
                            });
                        }
                    });
                }
            });
        }

        // ==================================================================
        // 官制品级
        // ==================================================================

        private static List<Hero> Officials()
        {
            return IA.Safe("Dyn.Officials", () =>
            {
                var list = new List<Hero>();
                foreach (Hero h in Hero.AllAliveHeroes)
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "office2"))) list.Add(h);
                return list;
            }, new List<Hero>());
        }

        private static string OfficialListLine()
        {
            return IA.Safe("Dyn.OfficialList", () =>
            {
                var parts = new List<string>();
                foreach (Hero o in Officials())
                {
                    int rank;
                    int.TryParse(IA.GetMeta(o, "office2") ?? "-1", out rank);
                    bool civil = IA.GetMeta(o, "offcivil") == "1";
                    string[] names = civil ? new[] { "丞相", "尚书", "郡守", "县令" } : new[] { "大将军", "都督", "校尉" };
                    string title = rank >= 0 && rank < names.Length ? names[rank] : "官员";
                    if (IA.HasFlag(o, "corrupt")) title += "（贪墨待劾）";
                    parts.Add(title + "：" + NameOf(o));
                }
                return string.Join(" · ", parts);
            }, "");
        }

        private static string PostLabel(bool civil, int rank)
        {
            string[] c = { "丞相", "尚书", "郡守" };
            string[] m = { "大将军", "都督" };
            if (civil) return rank >= 0 && rank < c.Length ? c[rank] : "文官";
            return rank >= 0 && rank < m.Length ? m[rank] : "武官";
        }

        private static string PickPostKey()
        {
            Hero p = IA.Player;
            if (p == null) return "c0";
            string v = IA.GetMeta(p, "postpick");
            return string.IsNullOrEmpty(v) ? "c0" : v;
        }

        private static bool ParsePostKey(string key, out bool civil, out int rank)
        {
            civil = true; rank = 0;
            if (string.IsNullOrEmpty(key) || key.Length < 2) return false;
            civil = key[0] == 'c';
            return int.TryParse(key.Substring(1), out rank);
        }

        private static Hero OfficialAt(bool civil, int rank)
        {
            foreach (Hero h in Officials())
            {
                if (!IA.IsAliveAndActive(h)) continue;
                int r; int.TryParse(IA.GetMeta(h, "office2") ?? "-1", out r);
                if (r != rank) continue;
                if ((IA.GetMeta(h, "offcivil") == "1") != civil) continue;
                return h;
            }
            return null;
        }

        private static int PostScore(Hero h, bool civil)
        {
            if (h == null) return 0;
            return civil
                ? h.GetSkillValue(DefaultSkills.Steward) + h.GetSkillValue(DefaultSkills.Trade) / 2
                : h.GetSkillValue(DefaultSkills.Leadership) + h.GetSkillValue(DefaultSkills.Tactics) +
                  h.GetSkillValue(DefaultSkills.Polearm) / 2;
        }

        private static string PostScoreText(Hero h, bool civil)
        {
            return (civil ? "治政 " : "统兵 ") + PostScore(h, civil) +
                   " · 政绩 " + IA.GetInt(h, "gov");
        }

        /// <summary>全部可授职者（不含已授职之人），按该职能力从高到低排序。</summary>
        private static List<Hero> OfficialCandidates(bool civil, int rank)
        {
            return IAPick.Cached("post|all|" + (civil ? "c" : "m"), () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return list;
                foreach (Hero h in EligiblePool(p))
                {
                    if (!IA.IsAliveAndActive(h)) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "office2"))) continue;  // 一人不兼数职
                    list.Add(h);
                }
                list.Sort((a, b) => PostScore(b, civil).CompareTo(PostScore(a, civil)));
                return list;
            });
        }

        /// <summary>当前「范围」筛选后的名单（授官界面真正展示的名单）。</summary>
        private static List<Hero> OfficialPickList(bool civil, int rank)
        {
            string scope = IAPick.GetScope("postpick");
            return IAPick.Cached("post|pick|" + (civil ? "c" : "m") + "|" + scope, () =>
            {
                var all = OfficialCandidates(civil, rank);
                return IAPick.Filter(all, scope, IA.Player);
            });
        }

        /// <summary>自检用：列出本族成年成员，确认他们确实进了授官名单。</summary>
        private static string ClanMembersBrief(Hero p)
        {
            if (p == null || p.Clan == null) return "-";
            var parts = new List<string>();
            foreach (Hero h in p.Clan.Heroes)
            {
                if (!IA.IsAliveAndActive(h) || h == p || h.Age < 16f) continue;
                if (parts.Count >= 20) { parts.Add(" "); break; }
                string post = IA.GetMeta(h, "office2");
                string tag = IAPick.RelationTag(h, p);
                if (string.IsNullOrEmpty(post)) parts.Add(NameOf(h) + "(" + tag + ",待授)");
                else
                {
                    int r; int.TryParse(post, out r);
                    parts.Add(NameOf(h) + "(" + tag + ",已授" + PostLabel(IA.GetMeta(h, "offcivil") == "1", r) + ")");
                }
            }
            return parts.Count == 0 ? "无成年族亲" : string.Join("、", parts.ToArray());
        }

        private static string ClanNameOf(Hero h)
        {
            try
            {
                if (h != null && h.Clan != null && h.Clan.Name != null) return h.Clan.Name.ToString();
            }
            catch { }
            return "在野";
        }

        private static string OfficialStatusLine()
        {
            var parts = new List<string>();
            for (int i = 0; i < 3; i++) parts.Add(PostLabel(true, i) + "：" + (OfficialAt(true, i) != null ? NameOf(OfficialAt(true, i)) : "缺"));
            for (int i = 0; i < 2; i++) parts.Add(PostLabel(false, i) + "：" + (OfficialAt(false, i) != null ? NameOf(OfficialAt(false, i)) : "缺"));

            // 待授职人数按归属拆分：让「本族可用几人」一眼可见
            string extra = "";
            Hero p = IA.Player;
            if (p != null)
            {
                List<Hero> all = OfficialCandidates(true, 0);
                int clan = 0, comp = 0, army = 0;
                foreach (Hero h in all)
                {
                    string tag = IAPick.RelationTag(h, p);
                    if (tag == "族") clan++;
                    else if (tag == "伴") comp++;
                    else if (tag == "军") army++;
                }
                extra = " ｜ 待授职：本族 " + clan + " · 伙伴 " + comp + " · 军中 " + army + " · 合计 " + all.Count;
            }
            return "朝堂现状 —— " + string.Join("　", parts.ToArray()) + "。" + extra;
        }

        private static string OfficialPickHint()
        {
            Hero p = IA.Player;
            if (p == null) return "";
            int rank; bool civil;
            if (!ParsePostKey(PickPostKey(), out civil, out rank)) return "";
            if (OfficialPickList(civil, rank).Count > 0) return "";

            string scope = IAPick.GetScope("postpick");
            if (scope != "all")
                return "「" + IAPick.ScopeLabel(scope) + "」中暂无可授职之人（或皆已授职）。点上方「人选范围」切回「全体」。";
            return EligiblePool(p).Count == 0
                ? "朝中无人可用：需本族成年成员、伙伴或本国贵族。"
                : "群臣皆已授职。可先清退贪墨官员，或等新人来投。";
        }

        private static void AppointOfficialTo(bool civil, int rank, Hero h)
        {
            IA.Safe("Dyn.AppointOfficialTo", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                if (!IA.IsAliveAndActive(h)) { IA.Notify("此人已不在人世。"); return; }

                // 同一职位只留一人
                foreach (Hero o in Officials())
                {
                    if (o == h) continue;
                    int r; int.TryParse(IA.GetMeta(o, "office2") ?? "-1", out r);
                    if (r != rank) continue;
                    if ((IA.GetMeta(o, "offcivil") == "1") != civil) continue;
                    IA.SetMeta(o, "office2", "");
                    IA.SetMeta(o, "offcivil", "");
                }

                IA.SetMeta(h, "office2", rank.ToString());
                IA.SetMeta(h, "offcivil", civil ? "1" : "0");
                IA.SetFlag(h, "corrupt", false);
                IAPick.Invalidate();
                AddAnnal(p, "拜" + NameOf(h) + "为" + PostLabel(civil, rank) + "。");
                IA.Notify("诏拜" + NameOf(h) + "为" + PostLabel(civil, rank) + "，位列朝班。");
                IA.Log("Appointed official " + NameOf(h) + " to " + PostLabel(civil, rank));
            });
        }

        private static Hero BestCandidate(bool civil, int rank)
        {
            return IA.Safe("Dyn.BestCandidate", () =>
            {
                List<Hero> list = OfficialCandidates(civil, rank);
                return list.Count > 0 ? list[0] : null;
            }, null);
        }

        private void AppointOfficial(bool civil, int rank)
        {
            IA.Safe("Dyn.AppointOfficial", () =>
            {
                Hero h = BestCandidate(civil, rank);
                if (h == null) { IA.Notify("朝中暂无合适人选。"); return; }
                AppointOfficialTo(civil, rank, h);
            });
        }

        /// <summary>
        /// 授官人选底池：本族子弟 → 伙伴 → 本国全体成年贵族。
        /// 三者都收，顺序上本族与伙伴在前，保证「自家人都能用」。
        /// </summary>
        private static List<Hero> EligiblePool(Hero p)
        {
            return IAPick.Cached("pool|elig", () =>
            {
                var list = new List<Hero>();
                if (p == null) return list;
                if (p.Clan != null)
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                }
                if (p.Clan != null && p.Clan.Kingdom != null)
                    foreach (Hero h in Hero.AllAliveHeroes)
                        if (h != null && h.Clan != null && h.Clan.Kingdom == p.Clan.Kingdom &&
                            IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h))
                            list.Add(h);
                return list;
            });
        }

        private void PromoteOfficials()
        {
            IA.Safe("Dyn.PromoteOfficials", () =>
            {
                bool any = false;
                foreach (Hero o in Officials())
                {
                    if (IA.HasFlag(o, "corrupt")) continue;
                    int rank;
                    int.TryParse(IA.GetMeta(o, "office2") ?? "-1", out rank);
                    bool civil = IA.GetMeta(o, "offcivil") == "1";
                    int maxRank = civil ? 0 : 0;
                    if (rank > maxRank && IA.GetInt(o, "gov") >= 25)
                    {
                        IA.SetMeta(o, "office2", (rank - 1).ToString());
                        string[] names = civil ? new[] { "丞相", "尚书", "郡守", "县令" } : new[] { "大将军", "都督", "校尉" };
                        IA.Notify("擢升" + NameOf(o) + "为" + names[rank - 1] + "。");
                        any = true;
                    }
                }
                if (!any) IA.Notify("诸臣政绩尚浅，暂无可擢者。");
            });
        }

        private void PurgeCorrupt()
        {
            IA.Safe("Dyn.PurgeCorrupt", () =>
            {
                var removed = new List<string>();
                foreach (Hero o in Officials())
                {
                    if (!IA.HasFlag(o, "corrupt")) continue;
                    IA.SetMeta(o, "office2", "");
                    IA.SetFlag(o, "corrupt", false);
                    SetWallet(Wallet() + 300);
                    removed.Add(NameOf(o));
                }
                IA.Notify(removed.Count > 0 ? "罢" + string.Join("、", removed) + "之官，抄没赃银入国库。" : "朝无贪墨。");
            });
        }

        // ==================================================================
        // 阵前搦战
        // ==================================================================

        private static MobileParty NearestEnemyParty(Hero p, float maxDist)
        {
            return IA.Safe("Dyn.NearestEnemy", () =>
            {
                if (p == null || p.PartyBelongedTo == null || IA.PlayerKingdom == null) return null;
                MobileParty best = null;
                float bestDist = maxDist;
                foreach (MobileParty party in MobileParty.All)
                {
                    if (party == null || !party.IsActive || party.LeaderHero == null || party.IsDisorganized) continue;
                    Hero leader = party.LeaderHero;
                    if (leader == null || leader.Clan == null || leader.Clan.Kingdom == null) continue;
                    if (!IA.PlayerKingdom.IsAtWarWith(leader.Clan.Kingdom)) continue;
                    float d = party.Position.Distance(p.PartyBelongedTo.Position);
                    if (d < bestDist) { bestDist = d; best = party; }
                }
                return best;
            }, null);
        }

        private static MobileParty NearestFriendlyLordParty(Hero p, CampaignVec2 pos)
        {
            return IA.Safe("Dyn.NearestFriendly", () =>
            {
                Kingdom k = IA.PlayerKingdom;
                if (k == null) return null;
                MobileParty best = null;
                float bestDist = float.MaxValue;
                foreach (MobileParty party in MobileParty.All)
                {
                    if (party == null || !party.IsActive || party.LeaderHero == null || party.LeaderHero == p) continue;
                    Hero leader = party.LeaderHero;
                    if (leader.Clan == null || leader.Clan.Kingdom != k) continue;
                    float d = party.Position.Distance(pos);
                    if (d < bestDist) { bestDist = d; best = party; }
                }
                return best;
            }, null);
        }

        private void Duel()
        {
            IA.Safe("Dyn.Duel", () =>
            {
                Hero p = IA.Player;
                MobileParty enemy = NearestEnemyParty(p, 15f);
                if (enemy == null || enemy.LeaderHero == null || p.PartyBelongedTo == null) return;
                Hero foe = enemy.LeaderHero;
                if (IA.GetInt(p, "duelDay") == (int)CampaignTime.Now.ElapsedDaysUntilNow)
                {
                    IA.Notify("今日已搦战一场，兵家忌频战。");
                    return;
                }
                IA.SetInt(p, "duelDay", (int)CampaignTime.Now.ElapsedDaysUntilNow);

                int mine = p.GetSkillValue(DefaultSkills.OneHanded) + p.GetSkillValue(DefaultSkills.TwoHanded) + p.GetSkillValue(DefaultSkills.Polearm);
                int theirs = foe.GetSkillValue(DefaultSkills.OneHanded) + foe.GetSkillValue(DefaultSkills.TwoHanded) + foe.GetSkillValue(DefaultSkills.Polearm);
                float winChance = (float)(mine + 20) / (mine + theirs + 40);

                if (MBRandom.RandomFloat < winChance)
                {
                    IA.SetInt(p, "merit", IA.GetInt(p, "merit") + 50);
                    IA.Safe("Dyn.Duel.Casualty", () =>
                    {
                        var roster = enemy.MemberRoster;
                        foreach (var el in roster.GetTroopRoster().ToList())
                        {
                            if (el.Character == null || el.Character.IsHero) continue;
                            roster.AddToCounts(el.Character, -Math.Min(el.Number, Math.Max(1, el.Number / 3)), false, 0, 0, true, -1);
                            break;
                        }
                    });
                    AddAnnal(p, "阵前搦战，斩" + NameOf(foe) + "麾下锐士，敌军夺气。");
                    IA.Notify("阵前搦战胜！陛下武威震敌，敌军折损三成。军功 +50。");
                }
                else
                {
                    IA.Safe("Dyn.Duel.Lose", () =>
                    {
                        var roster = p.PartyBelongedTo.MemberRoster;
                        foreach (var el in roster.GetTroopRoster().ToList())
                        {
                            if (el.Character == null || el.Character.IsHero) continue;
                            roster.AddToCounts(el.Character, -Math.Min(el.Number, Math.Max(1, el.Number / 10)), false, 0, 0, true, -1);
                            break;
                        }
                    });
                    try { p.PartyBelongedTo.RecentEventsMorale -= 5f; } catch { }
                    AddAnnal(p, "搦战不利于" + NameOf(foe) + "，收兵回阵。");
                    IA.Notify("搦战不利！陛下收兵回阵，士卒折损。");
                }
            });
        }

        // ==================================================================
        // 锦囊结算（战斗胜利）
        // ==================================================================

        private void OnMapEventEnded(MapEvent mapEvent)
        {
            IA.Safe("Dyn.MapEventEnded", () =>
            {
                Hero p = IA.Player;
                if (mapEvent == null || !mapEvent.HasWinner || p == null) return;
                if (mapEvent.PlayerSide != mapEvent.WinningSide) return;
                if (IA.GetMeta(p, "stratagem") == "1")
                {
                    IA.SetMeta(p, "stratagem", "0");
                    IA.SetInt(p, "merit", IA.GetInt(p, "merit") + 100);
                    IA.Notify("锦囊应验：此战胜果倍增，军功 +100！");
                }
            });
        }

        // ==================================================================
        // 史官大事记
        // ==================================================================

        private static List<string> Annals()
        {
            return IA.Safe("Dyn.Annals", () =>
            {
                string raw = IA.GetMeta(IA.Player, "annals") ?? "";
                return raw.Split('^').Where(x => !string.IsNullOrEmpty(x)).ToList();
            }, new List<string>());
        }

        private static void AddAnnal(Hero p, string text)
        {
            IA.Safe("Dyn.AddAnnal", () =>
            {
                if (p == null || string.IsNullOrEmpty(text)) return;
                int year = CampaignTime.Now.GetYear;
                string era = IA.GetMeta(p, "era");
                int eraYear = IA.GetInt(p, "eraYear", year);
                string stamp = string.IsNullOrEmpty(era) ? ("公元" + year) : (era + (year - eraYear + 1) + "年");
                var list = Annals();
                list.Insert(0, "【" + stamp + "】" + text);
                if (list.Count > 12) list.RemoveAt(list.Count - 1);
                IA.SetMeta(p, "annals", string.Join("^", list));
            });
        }

        private static string StatusLine(Hero p)
        {
            return IA.Safe("Dyn.StatusLine", () =>
            {
                string era = EraOf(p);
                int year = CampaignTime.Now.GetYear;
                int eraYear = IA.GetInt(p, "eraYear", year);
                string capital = IA.GetMeta(p, "capital");
                string capName = "（未定）";
                if (!string.IsNullOrEmpty(capital))
                {
                    Settlement s = Settlement.Find(capital);
                    if (s != null) capName = s.Name.ToString();
                }
                return "年号" + era + "（在位 " + (year - eraYear + 1) + " 年） · 国都：" + capName +
                       " · 国库 " + Wallet() + " 金 · 民心 " + Minxin() + "/100";
            }, "");
        }

        // ==================================================================
        // 小工具
        // ==================================================================

        private static string NameOf(Hero h)
        {
            return h != null && h.Name != null ? h.Name.ToString() : "（无名）";
        }

        private static string SafeId(string s)
        {
            if (string.IsNullOrEmpty(s)) s = "unknown";
            return new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        }
    }
}
