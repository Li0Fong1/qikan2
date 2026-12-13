using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.SaveSystem;

namespace ImperialAutocracy
{
    // 说明：原先自定义的 WarPartyComponent 子类会在 WarPartyComponent.OnInitialize()
    // 里调用 Clan.OnWarPartyAdded()，而自定义组件没有实现 Clan（返回 null），
    // 导致 NullReferenceException —— 这就是「授兵」按钮一直没反应的原因。
    // 现在统一改用游戏内置的 LordPartyComponent，既不会再崩，也不会破坏存档序列化。

    /// <summary>
    /// 封建专制朝政系统：军令、分封、伙伴领兵、宗室婚配与一夫多妻。
    /// 全部使用游戏公开 API，不注入 Harmony 补丁。
    /// </summary>
    public class ImperialCourtBehavior : CampaignBehaviorBase
    {
        private const int MaxOptions = 8;

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
            CampaignEvents.HeroCreated.AddNonSerializedListener(this, OnHeroCreated);
            CampaignEvents.OnGivenBirthEvent.AddNonSerializedListener(this, OnGivenBirth);
            CampaignEvents.TickEvent.AddNonSerializedListener(this, dt => { IAMenu.OnTick(dt); IAEncounterHeal.Tick(dt); IADevJump.Tick(dt); });
            // 诸将征战 AI：每整点纠偏一次，防止引擎把家族部队拉回玩家身边当护卫。
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, ImperialWarAi.OnHourlyTick);
            IA.Log("ImperialCourtBehavior events registered.");
        }

        public override void SyncData(IDataStore dataStore)
        {
            // 所有状态都保存在角色的 EncyclopediaText 元数据中，随存档自动序列化。
        }

        // ------------------------------------------------------------------
        // 菜单
        // ------------------------------------------------------------------

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try { RegisterMenus(starter); }
            catch (Exception ex) { IA.LogException("RegisterMenus", ex); }
            IA.Safe("Court.SanitizeVassals", SanitizeVassalClans);
        }

        /// <summary>
        /// 存档自愈：旧版允许未成年子女立藩，而引擎在处理「未成年族长」的领主 tick 时会崩。
        /// 读档时把这类藩国的族长换成族中成年成员，避免一进游戏就崩。
        /// </summary>
        private static void SanitizeVassalClans()
        {
            // 先做结构性自愈：补族名/文化/旗帜/首府，解除残留的伙伴身份，
            // 把还躺在玩家队伍里的藩王请出来并配上部队。
            // 这一步做完，家族界面才不会再因为空族名、空旗帜而崩。
            IA.Safe("Court.Sanitize.Struct", IAClan.RepairAll);
            IA.Safe("Court.Sanitize.Status", () => IA.Log("SELFTEST vassals: " + IAClan.StatusLine()));

            IA.Safe("Court.Sanitize", () =>
            {
                int fixedCount = 0;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c.Leader == null) continue;
                    if (c.StringId == null || !c.StringId.StartsWith("ia_vassal_")) continue;
                    if (c.Leader.Age >= 18f) continue;
                    Hero adult = null;
                    foreach (Hero h in c.Heroes)
                    {
                        if (h == null || h == c.Leader || !IA.IsAliveAndActive(h) || h.Age < 18f) continue;
                        adult = h;
                        break;
                    }
                    if (adult != null)
                    {
                        string oldName = c.Leader.Name.ToString();
                        c.SetLeader(adult);
                        fixedCount++;
                        IA.Log("Sanitize: vassal clan " + c.Name + " leader " + oldName +
                               " was underage, switched to " + adult.Name);
                    }
                    else
                    {
                        IA.Log("WARN Sanitize: vassal clan " + c.Name + " has only underage leader (" +
                               c.Leader.Name + ", age=" + c.Leader.Age + ")");
                    }
                }
                if (fixedCount > 0) IA.Log("Sanitize: fixed " + fixedCount + " underage vassal leaders.");
            });
        }

        private void AddEntry(CampaignGameStarter s, string menuId)
        {
            try
            {
                if (s.GetPresumedGameMenu(menuId) == null) return;
                s.AddGameMenuOption(menuId, "ia_court_entry", "王庭朝政",
                    IAMenu.Cond(() => IA.Player != null && IA.Player.Clan != null),
                    IAMenu.Act("Court.openCourt", () => IAMenu.Open("ia_court")),
                    false, 1, false, null);
            }
            catch (Exception ex) { IA.LogException("AddEntry:" + menuId, ex); }
        }

        private void RegisterMenus(CampaignGameStarter s)
        {
            AddEntry(s, "town");
            AddEntry(s, "castle");
            AddEntry(s, "village");

            s.AddGameMenu("ia_court", "王庭朝政 · 封建专制",
                a => IAMenu.Track("ia_court"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            s.AddGameMenuOption("ia_court", "ia_cmd_follow", "奉诏：诸军随朕而行",
                IAMenu.Cond(() => IA.Player != null && IA.PlayerKingdom != null),
                IAMenu.Act("Court.cmd.follow", () => SetCommand(1, null)), false, 0, false, null);
            s.AddGameMenuOption("ia_court", "ia_cmd_attack", "奉诏：诸军合围此地",
                IAMenu.Cond(() =>
                {
                    Settlement cur = Settlement.CurrentSettlement;
                    if (cur == null || cur.MapFaction == null) return false;
                    Kingdom pk = IA.PlayerKingdom;
                    if (pk == null) return false;
                    if (cur.MapFaction == pk) return false;
                    // 只允许对交战中的敌方城镇下围攻令：对盟友/中立国下令会触发不宣而战的外交惩罚。
                    if (cur.MapFaction is Kingdom targetKing && !pk.IsAtWarWith(targetKing)) return false;
                    return true;
                }),
                IAMenu.Act("Court.cmd.attack", () => SetCommand(2, Settlement.CurrentSettlement)), false, 1, false, null);
            s.AddGameMenuOption("ia_court", "ia_cmd_defend", "奉诏：诸军回防疆土",
                IAMenu.Cond(() => IA.Player != null && IA.PlayerKingdom != null),
                IAMenu.Act("Court.cmd.defend", () => SetCommand(3, null)), false, 2, false, null);
            s.AddGameMenuOption("ia_court", "ia_cmd_offensive", "奉诏：诸军战略进攻",
                IAMenu.Cond(() => IA.Player != null && IA.PlayerKingdom != null),
                IAMenu.Act("Court.cmd.offensive", () => SetCommand(4, null)), false, 3, false, null);
            s.AddGameMenuOption("ia_court", "ia_cmd_free", "罢令：恢复将领自主",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Court.cmd.free", () => SetCommand(0, null)), false, 4, false, null);

            s.AddGameMenuOption("ia_court", "ia_to_mobil", "调兵遣将",
                IAMenu.Cond(() => IA.Player != null && IA.PlayerKingdom != null),
                IAMenu.Act("Court.toMobil", () => { IAPick.SetPage("mobpage", 0); IAMenu.Open("ia_mobil"); }), false, 5, false, null);

            s.AddGameMenuOption("ia_court", "ia_to_enfeoff", "册封诸侯王／赐予采邑",
                IAMenu.Cond(() => true),
                IAMenu.Act("Court.toEnfeoff", () => IAMenu.Open("ia_enfeoff")), false, 5, false, null);
            s.AddGameMenuOption("ia_court", "ia_to_commander", "军府",
                IAMenu.Cond(() => true),
                IAMenu.Act("Court.toCommander", () => IAMenu.Open("ia_mil")), false, 6, false, null);
            s.AddGameMenuOption("ia_court", "ia_to_harem", "后宫与宗室婚配",
                IAMenu.Cond(() => true),
                IAMenu.Act("Court.toHarem", () => IAMenu.Open("ia_harem")), false, 7, false, null);
            s.AddGameMenuOption("ia_court", "ia_to_dynasty", "国祚社稷",
                IAMenu.Cond(() => true),
                IAMenu.Act("Court.toDynasty", () => IAMenu.Open("ia_dynasty")), false, 8, false, null);
            s.AddGameMenuOption("ia_court", "ia_to_politics", "朝堂党争",
                IAMenu.Cond(() => true),
                IAMenu.Act("Court.toPolitics", () => { IAPolitics.SetBack("ia_court"); IAMenu.Open("ia_pol"); }), false, 9, false, null);
            s.AddGameMenuOption("ia_court", "ia_leave", "退朝",
                IAMenu.Cond(() => true), IAMenu.Act("Court.leave", () => IAMenu.SettlementBack()), true, 99, false, null);

            IAArmy.RegisterMenus(s);

            s.AddGameMenu("ia_enfeoff", "册封诸侯王 —— 第一步：择人",
                a => IAMenu.RefreshMenu("ia_enfeoff"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < IAPick.PageSize; i++)
            {
                int idx = i;
                string optId = "ia_enfeoff_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = EnfeoffCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("enfpage"), list.Count);
                    int at = page * IAPick.PageSize + idx;
                    if (at >= list.Count) return "";
                    Hero h = list[at];
                    string fiefs = FiefNamesOf(h);
                    int cut = fiefs.IndexOf('、');
                    if (cut > 0) fiefs = fiefs.Substring(0, cut) + "…";
                    return "赐封 " + NameOf(h) + " ｜ " + RelationLabel(h) +
                           " ｜ " + (fiefs.Length > 0 ? fiefs : "无封地");
                });
                s.AddGameMenuOption("ia_enfeoff", optId, " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = EnfeoffCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("enfpage"), list.Count);
                        return page * IAPick.PageSize + idx < list.Count;
                    }),
                    IAMenu.Act("Court.enfeoff.pick:" + i, () =>
                    {
                        List<Hero> list = EnfeoffCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("enfpage"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        Hero p = IA.Player;
                        if (at < list.Count && p != null)
                        {
                            IA.SetMeta(p, "enfeoffhero", list[at].StringId ?? "");
                            IAMenu.Open("ia_enfeoff_fief");
                        }
                    }), false, i, false, null);
            }
            IAMenu.Text("ia_enfeoff_status", () =>
            {
                int n = EnfeoffCandidates().Count;
                if (n == 0) return EnfeoffStatus();
                int page = IAPick.ClampPage(IAPick.GetPage("enfpage"), n);
                return "共 " + n + " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(n) + " 页 · 点人名择定";
            });
            s.AddGameMenuOption("ia_enfeoff", "ia_enfeoff_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Court.enfeoff.noop", () => { }),
                false, 9, false, null);
            IAMenu.Text("ia_enfeoff_note", () => "※ 裂土除授，唯朕独断；受封者须先为宗室亲王，群臣荐举不代圣裁。");
            s.AddGameMenuOption("ia_enfeoff", "ia_enfeoff_note", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Court.enfeoff.noop2", () => { }),
                false, 20, false, null);
            s.AddGameMenuOption("ia_enfeoff", "ia_enfeoff_prev", "上一页",
                IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("enfpage"), EnfeoffCandidates().Count) > 0),
                IAMenu.ActPage("ia_enfeoff", "Court.enfeoff.prev", () =>
                {
                    int total = EnfeoffCandidates().Count;
                    IAPick.SetPage("enfpage", IAPick.ClampPage(IAPick.GetPage("enfpage"), total) - 1);
                }), false, 10, false, null);
            s.AddGameMenuOption("ia_enfeoff", "ia_enfeoff_next", "下一页",
                IAMenu.Cond(() =>
                {
                    int total = EnfeoffCandidates().Count;
                    int page = IAPick.ClampPage(IAPick.GetPage("enfpage"), total);
                    return page + 1 < IAPick.PageCount(total);
                }),
                IAMenu.ActPage("ia_enfeoff", "Court.enfeoff.next", () =>
                {
                    int total = EnfeoffCandidates().Count;
                    IAPick.SetPage("enfpage", IAPick.ClampPage(IAPick.GetPage("enfpage"), total) + 1);
                }), false, 11, false, null);
            s.AddGameMenuOption("ia_enfeoff", "ia_enfeoff_grant", "御笔专授",
                IAMenu.Cond(() => true),
                IAMenu.Act("Court.enfeoff.grantpool", () =>
                {
                    IAPolitics.SetGrantBack("ia_enfeoff");
                    IAPick.SetPage("polgrant", 0);
                    IAMenu.Open("ia_pol_grant");
                }), false, 12, false, null);
            s.AddGameMenuOption("ia_enfeoff", "ia_enfeoff_leave", "返回王庭",
                IAMenu.Cond(() => true), IAMenu.Act("Court.backToCourt", () => IAMenu.Open("ia_court")), false, 99, false, null);

            // 第二步：选择可封之地（列出玩家家族名下所有城镇/城堡，不再局限于当前所在城）
            s.AddGameMenu("ia_enfeoff_fief", "册封诸侯王 —— 第二步：择地",
                a => IAMenu.RefreshMenu("ia_enfeoff_fief"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < 12; i++)
            {
                int idx = i;
                string optId = "ia_fief_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Settlement> list = GrantableFiefs();
                    Hero h = EnfeoffTarget();
                    if (idx >= list.Count || h == null) return "";
                    Hero p0 = IA.Player;
                    string extra = p0 != null && list[idx].OwnerClan != p0.Clan
                        ? " · 收归本家" : "";
                    return "命 " + NameOf(h) + " 出镇 " + list[idx].Name + extra;
                });
                s.AddGameMenuOption("ia_enfeoff_fief", optId, " ",
                    IAMenu.Cond(() => idx < GrantableFiefs().Count && EnfeoffTarget() != null),
                    IAMenu.ActPage("ia_enfeoff", "Court.enfeoff.grant:" + i, () =>
                    {
                        List<Settlement> list = GrantableFiefs();
                        Hero h = EnfeoffTarget();
                        if (idx < list.Count && h != null) GrantFiefTo(h, list[idx]);
                    }), false, i, false, null);
            }
            IAMenu.Text("ia_fief_status", () => FiefStatusLine());
            s.AddGameMenuOption("ia_enfeoff_fief", "ia_fief_status", " ",
                IAMenu.Cond(() => GrantableFiefs().Count == 0), IAMenu.Act("Court.fief.noop", () => { }),
                false, 20, false, null);
            IAMenu.Text("ia_fief_note", () =>
            {
                Hero h = EnfeoffTarget();
                string rec = h != null ? IAPolitics.RecommendationTag(h) : "";
                return rec.Length > 0 ? "※ 择地之权在朕 ｜ 此人" + rec : "※ 择地之权在朕，群臣不得定夺。";
            });
            s.AddGameMenuOption("ia_enfeoff_fief", "ia_fief_note", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Court.fief.noop2", () => { }),
                false, 21, false, null);
            s.AddGameMenuOption("ia_enfeoff_fief", "ia_fief_leave", "返回上一步（重择人选）",
                IAMenu.Cond(() => true), IAMenu.Act("Court.backToEnfeoff", () => IAMenu.Open("ia_enfeoff")), false, 99, false, null);

            s.AddGameMenu("ia_commander", "任命伙伴独立领兵",
                a => IAMenu.RefreshMenu("ia_commander"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < MaxOptions; i++)
            {
                int idx = i;
                string optId = "ia_commander_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = CommanderCandidates();
                    if (idx >= list.Count) return "";
                    return "授兵：" + NameOf(list[idx]);
                });
                s.AddGameMenuOption("ia_commander", optId, " ",
                    IAMenu.Cond(() => idx < CommanderCandidates().Count),
                    IAMenu.ActPage("ia_commander", "Court.commander:" + i, () =>
                    {
                        List<Hero> list = CommanderCandidates();
                        if (idx < list.Count) CreateCommanderParty(list[idx]);
                    }), false, i, false, null);
            }
            IAMenu.Text("ia_commander_hint", () => CommanderCandidates().Count == 0
                ? "暂无可授兵之人：需先在城镇酒馆招募伙伴，且该伙伴尚未入队。"
                : "");
            s.AddGameMenuOption("ia_commander", "ia_commander_hint", " ",
                IAMenu.Cond(() => CommanderCandidates().Count == 0),
                IAMenu.Act("Court.commander.noop", () => { }), false, 20, false, null);
            IAMenu.Text("ia_war_posture", () =>
            {
                int cur = ImperialWarAi.Posture;
                int next = (cur + 1) % 3;
                return "诸将姿态：" + ImperialWarAi.PostureLabel(cur) +
                       "　（点击改为「" + ImperialWarAi.PostureLabel(next) + "」）";
            });
            s.AddGameMenuOption("ia_commander", "ia_war_posture", " ",
                IAMenu.Cond(() => ImperialWarAi.CommanderParties().Count > 0),
                IAMenu.Act("Court.warPosture", () =>
                {
                    ImperialWarAi.SetPosture((ImperialWarAi.Posture + 1) % 3);
                }), false, 30, false, null);

            IAMenu.Text("ia_cmd_overview", () =>
            {
                string c = IAGameRules.CompanionLimitText();
                string w = ImperialWarAi.StatusLine();
                return w.Length == 0 ? c : c + "　｜　" + w;
            });
            s.AddGameMenuOption("ia_commander", "ia_cmd_overview", " ",
                IAMenu.Cond(() => true),
                IAMenu.Act("Court.cmdOverview", () => { }), false, 31, false, null);

            s.AddGameMenuOption("ia_commander", "ia_commander_leave", "返回王庭",
                IAMenu.Cond(() => true), IAMenu.Act("Court.backToCourt2", () => IAMenu.Open("ia_court")), false, 99, false, null);

            s.AddGameMenu("ia_harem", "后宫与宗室婚配",
                a => IAMenu.RefreshMenu("ia_harem"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < MaxOptions; i++)
            {
                int idx = i;
                string optId = "ia_harem_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = HaremCandidates();
                    if (idx >= list.Count) return "";
                    return "纳为侧室：" + NameOf(list[idx]);
                });
                s.AddGameMenuOption("ia_harem", optId, " ",
                    IAMenu.Cond(() => idx < HaremCandidates().Count),
                    IAMenu.Act("Court.harem:" + i, () =>
                    {
                        List<Hero> list = HaremCandidates();
                        if (idx < list.Count) TakeConcubine(list[idx]);
                    }), false, i, false, null);
            }
            IAMenu.Text("ia_harem_hint", () => HaremCandidates().Count == 0
                ? "本国暂无可纳之人：需本国贵族中 18–45 岁的未婚女子（且非你血亲）。可先攻灭敌国、招降领主以增人口。"
                : "");
            s.AddGameMenuOption("ia_harem", "ia_harem_hint", " ",
                IAMenu.Cond(() => HaremCandidates().Count == 0),
                IAMenu.Act("Court.harem.noop", () => { }), false, 19, false, null);
            s.AddGameMenuOption("ia_harem", "ia_harem_wife", "将侧室中最年长者立为正妻",
                IAMenu.Cond(() => EffectiveHarem().Count > 0),
                IAMenu.Act("Court.promoteWife", () => PromoteWife()), false, 20, false, null);
            s.AddGameMenuOption("ia_harem", "ia_harem_marry", "皇子皇女指婚",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Court.autoMarry", () =>
                {
                    // 成婚结果由 AutoArrangeMarriages 统一汇总播报，此处只在无事可办时提示。
                    if (AutoArrangeMarriages() == 0)
                        IA.Notify("暂无适婚的成年皇嗣，或均已成家。");
                }), false, 21, false, null);
            s.AddGameMenuOption("ia_harem", "ia_harem_offspring", "宗室子嗣",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Court.offspring", () => IAMenu.Open("ia_offspring")), false, 22, false, null);
            s.AddGameMenuOption("ia_harem", "ia_harem_leave", "返回王庭",
                IAMenu.Cond(() => true), IAMenu.Act("Court.backToCourt3", () => IAMenu.Open("ia_court")), false, 99, false, null);

            // ---- 宗室子嗣：婚后台自动生育，皇子至少三子、皇女至少二子 ----
            s.AddGameMenu("ia_offspring", "宗室子嗣 · 皇嗣开枝",
                a => IAMenu.RefreshMenu("ia_offspring"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_off_status", () => OffspringStatus());
            s.AddGameMenuOption("ia_offspring", "ia_off_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("Court.off.noop", () => { }), false, 0, false, null);

            for (int i = 0; i < 12; i++)
            {
                int idx = i;
                string optId = "ia_off_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = OffspringCandidates();
                    if (idx >= list.Count) return "";
                    Hero c = list[idx];
                    return "赐嗣：" + NameOf(c) + "（已育 " + OffspringCount(c) + "/" + ChildTargetOf(c) + " 子）";
                });
                s.AddGameMenuOption("ia_offspring", optId, " ",
                    IAMenu.Cond(() => idx < OffspringCandidates().Count),
                    IAMenu.Act("Court.offspring:" + i, () =>
                    {
                        List<Hero> list = OffspringCandidates();
                        if (idx < list.Count) ForceChild(list[idx]);
                    }), false, 1 + i, false, null);
            }

            s.AddGameMenuOption("ia_offspring", "ia_off_all",
                "一键赐嗣：补足所有未达标的成年皇嗣（皇子三子·皇女二子）",
                IAMenu.Cond(() => OffspringCandidates().Count > 0),
                IAMenu.Act("Court.offspringAll", () => FillAllOffspring()), false, 20, false, null);
            s.AddGameMenuOption("ia_offspring", "ia_off_marry",
                "先为未婚成年皇嗣指婚（无婚配则无从生育）",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Court.offspringMarry", () => { AutoArrangeMarriages(); FillAllOffspring(); }), false, 21, false, null);
            s.AddGameMenuOption("ia_offspring", "ia_off_recall",
                "召回子嗣随驾：所有成年儿女收入御营亲随，削藩散队，随驾同行",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("Court.offspringRecall", () =>
                {
                    int n = IAClan.RecallChildren();
                    IA.Notify(n > 0 ? "已召回 " + n + " 名子嗣入御营随驾。" : "诸子嗣皆已随驾或无可召回。");
                    IAMenu.Reopen("ia_offspring");
                }), false, 22, false, null);
            s.AddGameMenuOption("ia_offspring", "ia_off_leave", "返回",
                IAMenu.Cond(() => true), IAMenu.Act("Court.backToHarem", () => IAMenu.Open("ia_harem")), false, 99, false, null);

            IA.Log("Menus registered: ia_court / ia_enfeoff / ia_commander / ia_harem / ia_offspring");
            IA.Safe("Court.SelfTest", () =>
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("SELFTEST court: kingdom=");
                sb.Append(IA.PlayerKingdom != null ? IA.PlayerKingdom.Name.ToString() : "none");
                sb.Append(" children=").Append(PlayerChildren().Count);
                sb.Append(" enfeoff=").Append(EnfeoffCandidates().Count);
                sb.Append(" fiefs=").Append(GrantableFiefs().Count);
                sb.Append(" commanders=").Append(CommanderCandidates().Count);
                sb.Append(" 秀女可选=").Append(HaremCandidates().Count)
                  .Append(" 后宫=").Append(EffectiveHarem().Count);
                sb.Append(" repro=").Append(OffspringCandidates().Count);
                IA.Log(sb.ToString());
                foreach (Hero c in PlayerChildren())
                {
                    IA.Log("SELFTEST child: " + NameOf(c) + " female=" + c.IsFemale + " age=" + (int)c.Age +
                           " spouse=" + (c.Spouse != null ? NameOf(c.Spouse) : "none") +
                           " offspring=" + OffspringCount(c) + "/" + ChildTargetOf(c) +
                           " vassal=" + IA.HasFlag(c, "vassal"));
                }
                IA.Log("SELFTEST court-status: " + OffspringStatus());
                IA.Log("SELFTEST war: " + ImperialWarAi.StatusLine() + " | " + IAGameRules.CompanionLimitText());
                var cmdParties = ImperialWarAi.CommanderParties();
                int cmdTotalMen = 0;
                var cmdSample = new System.Text.StringBuilder();
                for (int ci = 0; ci < cmdParties.Count; ci++)
                {
                    MobileParty mp2 = cmdParties[ci];
                    int men2 = mp2.MemberRoster != null ? mp2.MemberRoster.TotalManCount : 0;
                    cmdTotalMen += men2;
                    if (ci < 5)
                    {
                        if (cmdSample.Length > 0) cmdSample.Append(" | ");
                        cmdSample.Append(mp2.Name).Append(" ").Append(men2).Append("人/")
                                 .Append(mp2.DefaultBehavior);
                    }
                }
                IA.Log("SELFTEST cmd-party: 共 " + cmdParties.Count + " 军 · 总兵 " + cmdTotalMen +
                       " · 均 " + (cmdParties.Count > 0 ? cmdTotalMen / cmdParties.Count : 0) +
                       " 人 · 示例 " + (cmdSample.Length > 0 ? cmdSample.ToString() : "无"));
            });
        }

        // ------------------------------------------------------------------
        // 军令（一次性下发大方向战略，不再每小时重申）
        // ------------------------------------------------------------------

        private void SetCommand(int mode, Settlement target)
        {
            try
            {
                Hero p = IA.Player;
                if (p == null) return;
                Kingdom pk = p.Clan != null ? p.Clan.Kingdom : null;
                // 模式2（合围）必须对交战中的敌方城镇，防止菜单条件被绕过或未来有非菜单调用。
                if (mode == 2 && target != null && target.MapFaction is Kingdom targetKing)
                {
                    if (pk == null || targetKing == pk || !pk.IsAtWarWith(targetKing))
                    {
                        IA.Notify("然非交战之国，不可轻动干戈。");
                        return;
                    }
                }
                IA.SetMeta(p, "cmd", mode.ToString());
                IA.SetMeta(p, "cmdtarget", target != null ? (target.StringId ?? "") : "");
                // 奉诏不再驱使散兵各自为战：先按门槛编成御令军团，再逐军下旨。
                IAArmy.GlobalMobilize(mode, target);
                IA.Log("SetCommand: mode=" + mode + " -> army mobilization" +
                       (mode == 2 ? " @" + (target != null ? target.Name.ToString() : "?") : ""));
            }
            catch (Exception ex) { IA.LogException("SetCommand", ex); }
        }

        private void ApplyArmyOrders()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return;
            int mode;
            if (!int.TryParse(IA.GetMeta(p, "cmd") ?? "0", out mode)) mode = 0;

            Kingdom myKingdom = p.Clan.Kingdom;

            // 罢令：解除管制，恢复将领自主决策。
            if (mode == 0)
            {
                foreach (MobileParty party in MobileParty.All)
                {
                    IA.Safe("ReleaseParty", () =>
                    {
                        if (party == null || !party.IsActive || party.LeaderHero == null) return;
                        Hero leader = party.LeaderHero;
                        if (leader == p) return;
                        if (leader.Clan == null) return;
                        if (IA.HasFlag(leader, "iaarmy")) return;   // 御令军团另由「军团号令」节制
                        if (myKingdom != null ? leader.Clan.Kingdom != myKingdom : leader.Clan != p.Clan) return;
                        if (party.Army == null && !party.IsLordParty) return;
                        party.Ai.SetDoNotMakeNewDecisions(false);
                        party.Ai.RethinkAtNextHourlyTick = true;
                    });
                }
                IA.SetMeta(p, "cmdlog", "0");
                IA.Log("Army orders lifted; lords released.");
                return;
            }

            Settlement target = null;
            if (mode == 2)
            {
                string id = IA.GetMeta(p, "cmdtarget");
                if (!string.IsNullOrEmpty(id)) target = Settlement.Find(id);
                if (target == null) { IA.Notify("合围目标已失效。"); return; }
            }

            MobileParty playerParty = p.PartyBelongedTo;
            CampaignVec2 origin = playerParty != null ? playerParty.Position : CampaignVec2.Zero;
            int affected = 0;
            foreach (MobileParty party in MobileParty.All)
            {
                IA.Safe("ApplyOrder.Party", () =>
                {
                    if (party == null || !party.IsActive || party.LeaderHero == null) return;
                    Hero leader = party.LeaderHero;
                    if (leader == p) return;
                    if (leader.Clan == null) return;
                    // 全阵营本国领主 + 玩家家族（伙伴/大臣领兵）一体受军令节制
                    if (myKingdom != null ? leader.Clan.Kingdom != myKingdom : leader.Clan != p.Clan) return;
                    if (IA.HasFlag(leader, "iaarmy")) return;   // 御令军团另由「军团号令」节制
                    if (party.Army == null && !party.IsLordParty) return;

                    bool isArmyLeader = party.Army != null && party.Army.LeaderParty == party;
                    bool isAttached = party.Army != null && !isArmyLeader;

                    // 附属于军团的部队跟随军团本身，不下发独立移动令。
                    if (isAttached) return;

                    // 冻结引擎 AI 决策：否则下一次每小时决策就会把军令改掉。
                    // 「随朕征伐」的接敌/回队形由 ImperialWarAi.MaintainStandingOrder 每小时维持。
                    party.Ai.SetDoNotMakeNewDecisions(true);
                    party.Ai.RethinkAtNextHourlyTick = true;

                    switch (mode)
                    {
                        case 1: // 随朕征伐：跟着朕走，遇敌立即投入战斗
                            if (playerParty != null && playerParty.IsActive)
                            {
                                MobileParty foe = ImperialWarAi.EnemyNearPlayer(playerParty, 30f);
                                if (foe != null) party.SetMoveEngageParty(foe, MobileParty.NavigationType.Default);
                                else party.SetMoveEscortParty(playerParty, MobileParty.NavigationType.Default, false);
                            }
                            else if (Settlement.CurrentSettlement != null)
                                party.SetMoveGoToSettlement(Settlement.CurrentSettlement, MobileParty.NavigationType.Default, false);
                            break;

                        case 2: // 合围此地：围攻指定敌城
                            if (target == null) return;
                            party.SetMoveBesiegeSettlement(target, MobileParty.NavigationType.Default);
                            if (isArmyLeader) party.Army.AiBehaviorObject = target;
                            break;

                        case 3: // 回防疆土：打跑入侵者（围我城者最优先、犯我境者次之），无敌情才各自回镇
                            {
                                MobileParty invader = FindInvader(myKingdom, origin);
                                if (invader != null)
                                {
                                    party.SetMoveEngageParty(invader, MobileParty.NavigationType.Default);
                                }
                                else
                                {
                                    Settlement fort = FindNearestFriendlyFortification(p);
                                    if (fort == null) return;
                                    party.SetMoveDefendSettlement(fort, false, MobileParty.NavigationType.Default);
                                    if (isArmyLeader) party.Army.AiBehaviorObject = fort;
                                }
                            }
                            break;

                        case 4: // 战略进攻：各自寻找最近的敌人交战或攻城
                            {
                                MobileParty enemyParty = FindNearestEnemyParty(myKingdom, origin);
                                Settlement enemyFort = FindNearestEnemyFortification(myKingdom, origin);
                                if (enemyParty != null && (enemyFort == null ||
                                    party.Position.Distance(enemyParty.Position) <= party.Position.Distance(enemyFort.Position)))
                                {
                                    party.SetMoveEngageParty(enemyParty, MobileParty.NavigationType.Default);
                                }
                                else if (enemyFort != null)
                                {
                                    party.SetMoveBesiegeSettlement(enemyFort, MobileParty.NavigationType.Default);
                                    if (isArmyLeader) party.Army.AiBehaviorObject = enemyFort;
                                }
                            }
                            break;
                    }
                    affected++;
                });
            }
            string logKey = mode + "/" + (target != null ? target.StringId ?? "" : "");
            if (affected > 0 && IA.GetMeta(p, "cmdlog") != logKey)
            {
                IA.SetMeta(p, "cmdlog", logKey);
                IA.Log("Strategic order (one-shot) applied to " + affected + " parties, mode=" + mode);
            }
        }

        /// <summary>
        /// 入侵者：正在围攻我方城塞之敌最优先（权重 0.3），
        /// 其次深入我境（距我方城塞 60 里内）之敌正规军（权重 0.7），取加权最近者。
        /// </summary>
        private static MobileParty FindInvader(Kingdom myKingdom, CampaignVec2 origin)
        {
            if (myKingdom == null) return null;
            MobileParty best = null;
            float bestScore = float.MaxValue;
            foreach (MobileParty mp in MobileParty.All)
            {
                IA.Safe("FindInvader", () =>
                {
                    if (mp == null || !mp.IsActive || mp.LeaderHero == null || mp.IsDisorganized) return;
                    if (mp.MapFaction == null || !myKingdom.IsAtWarWith(mp.MapFaction)) return;
                    if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) return;
                    if (!mp.IsLordParty && mp.MemberRoster.TotalManCount < 60) return;   // 忽略小股流寇

                    // 围我城者：直击其围城之军
                    if (mp.BesiegedSettlement != null && mp.BesiegedSettlement.MapFaction == myKingdom)
                    {
                        float d = mp.Position.Distance(origin) * 0.3f;
                        if (d < bestScore) { bestScore = d; best = mp; }
                        return;
                    }
                    // 犯我境者：距任一我方城塞 60 里以内
                    foreach (Settlement st in Settlement.All)
                    {
                        if (st == null || !st.IsFortification || st.MapFaction != myKingdom) continue;
                        if (mp.Position.Distance(st.Position) <= 60f)
                        {
                            float d2 = mp.Position.Distance(origin) * 0.7f;
                            if (d2 < bestScore) { bestScore = d2; best = mp; }
                            break;
                        }
                    }
                });
            }
            return best;
        }

        private static MobileParty FindNearestEnemyParty(Kingdom myKingdom, CampaignVec2 origin)
        {
            MobileParty best = null;
            float bestDist = float.MaxValue;
            foreach (MobileParty party in MobileParty.All)
            {
                IA.Safe("FindEnemyParty", () =>
                {
                    if (party == null || !party.IsActive || party.LeaderHero == null || party.IsDisorganized) return;
                    Hero leader = party.LeaderHero;
                    if (leader == null || leader.Clan == null || leader.Clan.Kingdom == null) return;
                    if (myKingdom == null || !myKingdom.IsAtWarWith(leader.Clan.Kingdom)) return;
                    float d = party.Position.Distance(origin);
                    if (d < bestDist) { bestDist = d; best = party; }
                });
            }
            return best;
        }

        private static Settlement FindNearestEnemyFortification(Kingdom myKingdom, CampaignVec2 origin)
        {
            Settlement best = null;
            float bestDist = float.MaxValue;
            foreach (Settlement s in Settlement.All)
            {
                IA.Safe("FindEnemyFort", () =>
                {
                    if (s == null || !s.IsFortification || s.MapFaction == null) return;
                    if (myKingdom == null || !myKingdom.IsAtWarWith(s.MapFaction)) return;
                    float d = s.Position.Distance(origin);
                    if (d < bestDist) { bestDist = d; best = s; }
                });
            }
            return best;
        }

        private static Settlement FindNearestFriendlyFortification(Hero p)
        {
            Settlement best = null;
            float bestDist = float.MaxValue;
            foreach (Settlement s in Settlement.All)
            {
                if (s == null || !s.IsFortification || s.MapFaction == null) continue;
                if (s.MapFaction != p.Clan.Kingdom) continue;
                float d = s.Position.Distance(p.PartyBelongedTo != null ? p.PartyBelongedTo.Position : s.Position);
                if (d < bestDist) { bestDist = d; best = s; }
            }
            return best;
        }

        // ------------------------------------------------------------------
        // 分封与诸侯王
        // ------------------------------------------------------------------

        private static List<Hero> EnfeoffCandidates()
        {
            var result = new List<Hero>();
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return result;

            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (h == p) continue;
                if (h.Age < 18f) continue;                       // 未成年不可立藩（引擎会在其领主 tick 上崩）
                if (h.Father == p || h.Mother == p)
                    if (!result.Contains(h)) result.Add(h);
            }
            foreach (Hero h in p.Clan.Companions)
            {
                if (IA.IsAliveAndActive(h) && h != p && h.Age >= 18f && !result.Contains(h)) result.Add(h);
            }
            foreach (Hero h in p.Clan.Heroes)
            {
                if (IA.IsAliveAndActive(h) && h != p && h.Age >= 18f && h.IsLord && !result.Contains(h)) result.Add(h);
            }
            // 军中将领：本国所有带兵领主（不只是自家儿女）
            foreach (MobileParty mp in MobileParty.All)
            {
                Hero lh = mp != null ? mp.LeaderHero : null;
                if (lh == null || lh == p || !IA.IsAliveAndActive(lh) || lh.Age < 18f) continue;
                if (IA.PlayerKingdom == null || lh.Clan == null || lh.Clan.Kingdom != IA.PlayerKingdom) continue;
                if (!result.Contains(lh)) result.Add(lh);
            }
            // 裂土封王以亲王为门槛：先由「爵位」页封宗室近属为亲王，方可裂土出镇。
            // 旧版把任意伙伴、任何带兵领主都列进来，随便点一下就成了藩王，
            // 与「异姓不得封王」的古代制度完全相悖。
            result.RemoveAll(h => IARanks.LevelOf(h) < IARanks.PrinceLevel);
            // 归宗封藩只收「本家」「在野」「独门小族」三种人；族中尚有多人的别家领主夺不过来，
            // 列出来也只会得到一句「不可夺宗」，不如不列。
            result.RemoveAll(h => !IAClan.CanJoinFamily(h, p));
            return result;
        }

        /// <summary>玩家家族名下的全部城镇与城堡（可作封地）。</summary>
        private static List<Settlement> OwnedFiefs()
        {
            var result = new List<Settlement>();
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return result;
            foreach (Settlement s in Settlement.All)
            {
                if (s == null || !s.IsFortification) continue;
                if (s.OwnerClan == p.Clan) result.Add(s);
            }
            result.Sort((a, b) => string.Compare(a.Name.ToString(), b.Name.ToString(), StringComparison.Ordinal));
            return result;
        }

        /// <summary>此人现镇何处（归宗之后族人共有家业，不能再按「族产」列，只认本人藩地）。</summary>
        private static string FiefNamesOf(Hero h)
        {
            Settlement f = IAClan.FeoffOf(h);
            return f != null && f.Name != null ? "镇 " + f.Name.ToString() : "";
        }

        private static Hero EnfeoffTarget()
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string id = IA.GetMeta(p, "enfeoffhero");
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        private static string EnfeoffStatus()
        {
            Hero p = IA.Player;
            if (p == null) return "";
            if (EnfeoffCandidates().Count > 0) return "";
            if (IA.PlayerKingdom == null)
                return "尚无王国：请先在「国祚社稷」中建国称帝，方能裂土封王。";
            return "暂无可封之人：须先将宗室近属（成年）封为亲王，方能裂土出镇。";
        }

        /// <summary>可封之地：优先本国君主名下所有城镇城堡（可夺地改封），否则只列自家封地。</summary>
        private static List<Settlement> GrantableFiefs()
        {
            var own = OwnedFiefs();
            Hero p = IA.Player;
            Kingdom k = IA.PlayerKingdom;
            if (p == null || k == null) return own;
            try
            {
                if (k.RulingClan != p.Clan) return own;   // 非君主只能封自己名下之地
                foreach (Settlement s in k.Settlements)
                {
                    if (s == null || !s.IsFortification) continue;
                    if (own.Contains(s)) continue;
                    own.Add(s);
                }
            }
            catch (Exception ex) { IA.LogException("GrantableFiefs", ex); }
            return own;
        }

        private static string ClanNameOf(Clan c)
        {
            try { return c != null && c.Name != null ? c.Name.ToString() : "他人"; }
            catch { return "他人"; }
        }

        private static string FiefStatusLine()
        {
            Hero p = IA.Player;
            if (p == null) return "";
            int n = GrantableFiefs().Count;
            if (n > 0)
                return "可封之地共 " + n + " 处。封出一处即转归藩王；若为君主，亦可夺他族之地改封。";
            return IA.PlayerKingdom == null
                ? "你尚未建国，无地可封。请先在「国祚社稷」称帝，并据有城镇或城堡。"
                : "本国名下暂无城镇或城堡可封。请先攻取一座城镇／城堡。";
        }

        /// <summary>把指定封地赐给指定人选；若其尚未立藩，先为其建藩国。</summary>
        private void GrantFiefTo(Hero h, Settlement s)
        {
            try
            {
                Hero p = IA.Player;
                if (p == null || h == null || s == null) return;
                if (!s.IsFortification) { IA.Notify("此地不是城镇或城堡，不能封。"); return; }
                Kingdom k0 = IA.PlayerKingdom;
                bool mine = s.OwnerClan == p.Clan;
                bool canTake = k0 != null && k0.RulingClan == p.Clan &&
                               s.OwnerClan != null && s.OwnerClan.Kingdom == k0;
                if (!mine && !canTake)
                {
                    // 连点同一无效项时只提示一次，避免刷屏。
                    if (IATick.Throttle("grant.notmine", 2.5f))
                        IA.Notify("「" + s.Name + "」不在你手中，无法赐封。");
                    return;
                }
                if (IA.PlayerKingdom == null)
                {
                    if (IATick.Throttle("grant.nokingdom", 2.5f))
                        IA.Notify("你尚未建国，无宗藩可立。请先在「国祚社稷」称帝。");
                    return;
                }

                if (h == null || !IA.IsAliveAndActive(h)) { IA.Notify("此人已不在。"); return; }
                if (h.Age < 18f)
                {
                    if (IATick.Throttle("grant.minor", 2.5f))
                        IA.Notify("未成年不可出镇：" + NameOf(h) + " 年方 " + (int)h.Age + "。");
                    return;
                }
                if (h == p) { IA.Notify("朕躬不必自封。"); return; }
                // 最后一道闸：从「御笔专授」等其他名单进来的人也必须是亲王。
                if (IARanks.LevelOf(h) < IARanks.PrinceLevel)
                {
                    if (IATick.Throttle("grant.notprince", 2.5f))
                        IA.Notify(NameOf(h) + " 尚未封亲王，不得裂土。请先于「爵位」页封其为亲王。");
                    return;
                }

                // 新制：不另立家族。受封者归入本家宗籍，封地仍归本家，只由他出镇听调。
                Settlement oldFeoff = IAClan.FeoffOf(h);
                string reason;
                if (!IAClan.KinEnfeoff(h, s, out reason))
                {
                    IA.Notify("未封：" + reason + "。");
                    return;
                }

                IA.SetMeta(p, "enfeoffhero", "");
                if (oldFeoff != null && oldFeoff != s)
                    IA.Notify("改镇：" + NameOf(h) + "自" + oldFeoff.Name + "移镇" + s.Name + "，仍隶宗籍，听朕调令。");
                else
                    IA.Notify("命" + NameOf(h) + "出镇" + s.Name + "，仍隶宗籍，兵听调遣。");
                IA.Log("Enfeoffed (kin) " + NameOf(h) + " -> " + s.Name);
                IAPolitics.OnFiefGranted(h);
            }
            catch (Exception ex)
            {
                IA.LogException("GrantFiefTo", ex);
                IA.Notify("册封失败：" + ex.GetType().Name + "，详见 mod.log。");
            }
        }

        // ------------------------------------------------------------------
        // 伙伴独立领兵
        // ------------------------------------------------------------------

        /// <summary>本会话已授兵的将领（StringId）。</summary>
        private static readonly HashSet<string> CmdLock = new HashSet<string>();

        /// <summary>
        /// 是否已经独立领兵。
        /// 元数据里的 cmdparty 必须先验证「这支队真的还存在」才算数：
        /// 队伍被引擎裁掉/战殁后若只信元数据，这个人就永远无法重新授兵。
        /// </summary>
        private static bool AlreadyCommands(Hero h)
        {
            if (h == null) return false;
            string id = h.StringId ?? "";
            if (id.Length > 0 && CmdLock.Contains(id)) return true;

            string pid = IA.GetMeta(h, "cmdparty");
            if (!string.IsNullOrEmpty(pid))
            {
                bool alive = false;
                try
                {
                    foreach (MobileParty mp in MobileParty.All)
                        if (mp != null && mp.StringId == pid) { alive = true; break; }
                }
                catch { }
                if (alive) return true;
                IA.SetMeta(h, "cmdparty", "");
                IA.Log("Stale cmdparty cleared for " + NameOf(h) + " (id=" + pid + " gone)");
            }

            try
            {
                foreach (MobileParty mp in MobileParty.All)
                    if (mp != null && mp.LeaderHero == h) return true;
            }
            catch (Exception ex) { IA.LogException("AlreadyCommands", ex); }
            return false;
        }

        private static List<Hero> CommanderCandidates()
        {
            var result = new List<Hero>();
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return result;
            foreach (Hero h in p.Clan.Companions)
            {
                if (!IA.IsAliveAndActive(h)) continue;
                if (h.PartyBelongedTo != null) continue;
                if (IA.HasFlag(h, "vassal")) continue;
                if (AlreadyCommands(h)) continue;
                if (!result.Contains(h)) result.Add(h);
            }
            return result;
        }

        internal static MobileParty CreateCommanderParty(Hero h, int troops)
        {
            try
            {
                Hero p = IA.Player;
                MobileParty pp = p != null ? p.PartyBelongedTo : null;
                if (pp == null) { IA.Notify("你需要在大地图上才能授兵。"); return null; }
                if (h == null || !IA.IsAliveAndActive(h)) { IA.Notify("此人不在了。"); return null; }
                if (h.PartyBelongedTo != null) { IA.Notify(NameOf(h) + "已在军中效力。"); return null; }
                if (p.Clan == null || p.Clan.DefaultPartyTemplate == null)
                { IA.Notify("家族兵源未就绪，无法组建部队。"); return null; }
                if (AlreadyCommands(h))
                {
                    IA.Notify(NameOf(h) + "已领一军，无需再授。");
                    return null;
                }

                // 爵位-藩镇联动：领藩镇者须有开国伯爵（3）以上爵位。
                // 无爵者不挡人——特旨超授开国伯，保证「授兵必有爵」的闭环。
                // 已至亲王（8）而未持节者，特旨给节（都督），亲王领藩镇必给节钺。
                IA.Safe("Court.FiefRankLink", () =>
                {
                    int rank = IARanks.LevelOf(h);
                    if (rank < 3)
                    {
                        string nm = NameOf(h);
                        if (IARanks.Ennoble(h, 3))
                            IA.Notify(nm + " 本为白身（或爵卑），特旨超授开国伯，俾领藩镇。");
                    }
                    else if (rank >= 8 && IAMil.Jie(h) < 2)
                    {
                        IAMil.SetJie(h, 2);
                        IA.Notify(NameOf(h) + " 以亲王之尊领藩镇，特旨给节（持节）。");
                        IA.Log("Prince jie granted: " + NameOf(h));
                    }
                });

                var init = new LordPartyComponent.InitializationArgs(pp.Position, 1f, p.Clan.HomeSettlement);
                var component = NewLordComponent(h, init);
                if (component == null) { IA.Notify("授兵失败：无法组建藩镇部队。"); return null; }
                MobileParty party = MobileParty.CreateParty("ia_cmd_" + SafeId(h), component);
                if (party == null) { IA.Notify("授兵失败：无法创建部队。"); return null; }

                party.InitializeMobilePartyAtPosition(p.Clan.DefaultPartyTemplate, pp.Position);
                // 兵员构成：七成新募（基础兵），三成锐士（文化精锐兵）。
                if (troops < 1) troops = 30;
                int elite = 0;
                try
                {
                    if (p.Clan.Culture != null && p.Clan.Culture.EliteBasicTroop != null) elite = troops * 3 / 10;
                }
                catch { elite = 0; }
                int basic = troops - elite;
                if (basic > 0 && p.Clan.BasicTroop != null)
                    party.AddElementToMemberRoster(p.Clan.BasicTroop, basic, false);
                if (elite > 0)
                {
                    try { party.AddElementToMemberRoster(p.Clan.Culture.EliteBasicTroop, elite, false); }
                    catch (Exception ex) { IA.LogException("Cmd.Elite", ex); }
                }

                // 关键：标记为「任务占用」。
                // 玩家家族的 WarPartyLimit 很小，多出来的家族部队会被每日结算自动裁掉，
                // 表现为「授了兵，读档后诸将全军消失」。SetPartyUsedByQuest 让这支队伍
                // 免于被家族 AI 合并/裁撤，但仍可接受我们的移动与交战指令。
                try { party.SetPartyUsedByQuest(true); }
                catch (Exception ex) { IA.LogException("Cmd.SetQuest", ex); }
                try { party.ActualClan = p.Clan; }
                catch (Exception ex) { IA.LogException("Cmd.ActualClan", ex); }
                // 独立领军：不再尾随玩家。交给征战 AI 立刻指派目标（最近敌军/敌城），
                // 此后每整点纠偏一次，引擎的「家族部队护卫玩家」行为会被覆盖。
                party.Ai.SetDoNotMakeNewDecisions(false);
                party.Ai.RethinkAtNextHourlyTick = true;
                ImperialWarAi.ApplyToParty(party);
                IA.SetMeta(h, "cmdparty", party.StringId ?? "");
                string hid = h.StringId ?? "";
                if (hid.Length > 0) CmdLock.Add(hid);
                IA.Log("Created commander party for " + NameOf(h) + " id=" + party.StringId +
                       " troops=" + troops + " active=" + party.IsActive +
                       " clan=" + (party.ActualClan != null ? party.ActualClan.Name.ToString() : "null"));
                return party;
            }
            catch (Exception ex)
            {
                IA.LogException("CreateCommanderParty", ex);
                IA.Notify("授兵失败：" + ex.GetType().Name + "，详见 mod.log。");
                return null;
            }
        }

        /// <summary>旧接口：默认拨兵三十（保留给内部调用）。</summary>
        private void CreateCommanderParty(Hero h)
        {
            CreateCommanderParty(h, 30);
        }

        /// <summary>
        /// 用游戏内置 LordPartyComponent（其构造器非公开，用反射取一次并缓存）。
        /// 优点：类型属于游戏本体，存档序列化完全安全；不会像自定义组件那样在
        /// OnInitialize 里因为 Clan 为 null 而空引用崩溃。
        /// </summary>
        private static LordPartyComponent NewLordComponent(Hero owner, LordPartyComponent.InitializationArgs args)
        {
            try
            {
                if (_lordCtor == null)
                {
                    _lordCtor = typeof(LordPartyComponent)
                        .GetConstructors(System.Reflection.BindingFlags.Instance |
                                         System.Reflection.BindingFlags.Public |
                                         System.Reflection.BindingFlags.NonPublic)
                        .FirstOrDefault(c => c.GetParameters().Length == 3);
                }
                if (_lordCtor == null) return null;
                return _lordCtor.Invoke(new object[] { owner, owner, args }) as LordPartyComponent;
            }
            catch (Exception ex) { IA.LogException("NewLordComponent", ex); return null; }
        }

        private static System.Reflection.ConstructorInfo _lordCtor;

        // ------------------------------------------------------------------
        // 一夫多妻与宗室婚配
        // ------------------------------------------------------------------

        private static List<Hero> HaremCandidates()
        {
            var result = new List<Hero>();
            Hero p = IA.Player;
            if (p == null) return result;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (!h.IsFemale || h == p || h.Age < 18 || h.Age > 45) continue;
                if (h.Father == p || h.Mother == p) continue;       // 不纳亲生子女
                if (p.Father == h || p.Mother == h) continue;       // 不纳亲生父母
                if (h.Clan == null || IA.PlayerKingdom == null || h.Clan.Kingdom != IA.PlayerKingdom) continue;
                if (!result.Contains(h)) result.Add(h);
            }
            return result;
        }

        private static List<Hero> EffectiveHarem()
        {
            var result = new List<Hero>();
            Hero p = IA.Player;
            if (p == null) return result;
            string raw = IA.GetMeta(p, "harem") ?? "";
            foreach (string id in raw.Split(','))
            {
                if (string.IsNullOrEmpty(id)) continue;
                Hero h = Hero.Find(id);
                if (IA.IsAliveAndActive(h) && !result.Contains(h)) result.Add(h);
            }
            if (IA.IsAliveAndActive(p.Spouse) && !result.Contains(p.Spouse)) result.Add(p.Spouse);
            return result;
        }

        private void TakeConcubine(Hero h)
        {
            try
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                var meta = IA.ReadMeta(p);
                string raw = meta.ContainsKey("harem") ? meta["harem"] : "";
                var ids = raw.Split(',').Where(x => !string.IsNullOrEmpty(x)).ToList();
                string id = SafeId(h);
                if (!ids.Contains(id)) ids.Add(id);
                meta["harem"] = string.Join(",", ids);
                IA.WriteMeta(p, meta);
                // SafeChangeClan: 候选可能是玩家伙伴或属别的家族，
                // 先自动 DetachFromPlayer 再赋 Clan，防止 Clan getter 读到旧值。
                IAClan.JoinFamilyByMarriage(h);
                // 先断前缘：此女若另有夫婿，须解除双向配偶链（只改一边会让原夫的
                // Spouse 悬空指向，读档后引擎遍历配偶关系可能出错）。
                try
                {
                    Hero ex = h.Spouse;
                    if (ex != null && ex != p)
                    {
                        if (ex.Spouse == h) ex.Spouse = null;
                        h.Spouse = null;
                        IA.Log("Concubine prior marriage dissolved: " + NameOf(h) + " <-> " + NameOf(ex));
                    }
                }
                catch (Exception ex2) { IA.LogException("DissolveConcubineMarriage", ex2); }
                try { h.Spouse = p; } catch (Exception ex) { IA.LogException("SetConcubineSpouse", ex); }
                IA.Notify("已纳" + NameOf(h) + "为侧室，入我宗族。");
                IA.Log("Concubine added: " + NameOf(h));
            }
            catch (Exception ex) { IA.LogException("TakeConcubine", ex); }
        }

        private void PromoteWife()
        {
            try
            {
                Hero p = IA.Player;
                var list = EffectiveHarem().Where(h => h != p.Spouse).OrderByDescending(h => h.Age).ToList();
                if (list.Count == 0) { IA.Notify("尚无侧室可立。"); return; }
                Hero h = list[0];
                if (p.Spouse != null && p.Spouse != h) TakeConcubine(p.Spouse);
                p.Spouse = h;
                h.Spouse = p;
                IAClan.JoinFamilyByMarriage(h);
                IA.Notify("立" + NameOf(h) + "为正妻。");
            }
            catch (Exception ex) { IA.LogException("PromoteWife", ex); }
        }

        private void OnDailyTick()
        {
            try
            {
                // 一天只结算一次：DailyTickEvent 在快进/等待时同日会重复触发多次。
                if (!IATick.OncePerDay("court.daily")) return;
                Hero p = IA.Player;
                if (p == null) return;
                if (!IA.HasFlag(p, "welcomed"))
                {
                    IA.SetFlag(p, "welcomed", true);
                    IA.Notify("【帝国朝政】已启用：进入任意城镇、城堡或村庄，菜单里选择「王庭朝政」与「军功爵位」。");
                }
                KeepDaughtersInClan(p);
                AutoArrangeMarriages();
                ImpregnateConcubines();
                AutoReproduce();
                // 后宫日结不依赖王国：无王国的玩家也要结算用度/分娩/事件（内部有 harem.daily 幂等闸门）。
                IAHarem.OnDaily();
            }
            catch (Exception ex) { IA.LogException("DailyTick", ex); }
        }

        private static void KeepDaughtersInClan(Hero p)
        {
            if (p.Clan == null) return;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (!h.IsFemale || h == p) continue;
                if (h.Father != p && h.Mother != p) continue;
                if (IA.HasFlag(h, "vassal")) continue;      // 已受封的诸侯王之女另论
                if (h.Clan != p.Clan)
                {
                    try { IAClan.SafeChangeClan(h, p.Clan); IA.Log("Kept daughter in clan: " + NameOf(h)); }
                    catch (Exception ex) { IA.LogException("KeepDaughter", ex); }
                }
            }
        }

        /// <summary>本会话已处理过的婚配对象（StringId）。存档元数据之外的第二道闸门。</summary>
        private static readonly HashSet<string> WedLock = new HashSet<string>();

        internal static void ResetSessionLocks()
        {
            WedLock.Clear();
            CmdLock.Clear();
        }

        /// <summary>已有配偶、已标记成婚、或本会话已处理过，都视作成家，不再重复配对。</summary>
        private static bool AlreadyWed(Hero h)
        {
            if (h == null) return true;
            if (h.Spouse != null) return true;
            if (IA.HasFlag(h, "married")) return true;
            string id = h.StringId ?? "";
            return id.Length > 0 && WedLock.Contains(id);
        }

        /// <summary>为皇嗣择偶；返回本次成婚的对数。</summary>
        private static int AutoArrangeMarriages()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return 0;
            var usedThisPass = new HashSet<Hero>();
            var done = new List<string>();
            foreach (Hero child in Hero.AllAliveHeroes)
            {
                if (child == p || child.Age < 18) continue;
                if (child.Father != p && child.Mother != p) continue;
                if (IA.HasFlag(child, "vassal")) continue;
                if (AlreadyWed(child)) continue;

                Hero spouse = null;
                // 优先在本家族内择偶
                foreach (Hero c in p.Clan.Heroes)
                {
                    if (!IA.IsAliveAndActive(c) || c == child) continue;
                    if (AlreadyWed(c) || usedThisPass.Contains(c)) continue;
                    if (c.IsFemale == child.IsFemale) continue;
                    if (c.Age < 18 || c.Age > 50) continue;
                    if (c.Father == p || c.Mother == p || child.Father == c || child.Mother == c) continue;
                    spouse = c;
                    break;
                }
                // 其次在本国贵族中择偶
                if (spouse == null && IA.PlayerKingdom != null)
                {
                    foreach (Hero c in Hero.AllAliveHeroes)
                    {
                        if (!IA.IsAliveAndActive(c) || c == child) continue;
                        if (AlreadyWed(c) || usedThisPass.Contains(c)) continue;
                        if (c.IsFemale == child.IsFemale) continue;
                        if (c.Age < 18 || c.Age > 45) continue;
                        if (c.Clan == null || c.Clan.Kingdom != IA.PlayerKingdom) continue;
                        if (c.Father == p || c.Mother == p || child.Father == c || child.Mother == c) continue;
                        spouse = c;
                        break;
                    }
                }
                if (spouse == null) continue;

                // 择定后再验一次（前一轮可能刚把对方嫁掉）
                if (AlreadyWed(spouse) || usedThisPass.Contains(spouse)) continue;

                usedThisPass.Add(spouse);
                try
                {
                    MarriageAction.Apply(child, spouse, true);
                }
                catch (Exception ex) { IA.LogException("ArrangeMarriage", ex); }

                // 只有引擎完全没写上、且双方都无配偶时才手工补绑；
                // 绝不做单边绑定——那会造出「一人两嫁」的脏状态。
                bool ok = false;
                try
                {
                    if (child.Spouse == spouse && spouse.Spouse == child)
                    {
                        ok = true;
                    }
                    else if (child.Spouse == null && spouse.Spouse == null)
                    {
                        child.Spouse = spouse;
                        spouse.Spouse = child;
                        ok = true;
                    }
                    else
                    {
                        // 状态冲突（对方已被他人娶走/引擎只写了一边）：放弃这桩婚事，
                        // 双方都锁进 WedLock，本会话不再尝试，避免重婚。
                        IA.Log("Marriage state conflict: " + NameOf(child) + " x " + NameOf(spouse) +
                               " childSpouse=" + NameOf(child.Spouse) + " spouseSpouse=" + NameOf(spouse.Spouse));
                    }
                }
                catch (Exception ex) { IA.LogException("ArrangeMarriage.bind", ex); }

                if (!ok)
                {
                    string sid0 = spouse.StringId ?? "";
                    string cid0 = child.StringId ?? "";
                    if (sid0.Length > 0) WedLock.Add(sid0);
                    if (cid0.Length > 0) WedLock.Add(cid0);
                    continue;
                }

                IAClan.JoinFamilyByMarriage(spouse);   // 成婚即入宗（伙伴配偶先解契再入族）
                IA.SetFlag(child, "married", true);
                IA.SetFlag(spouse, "married", true);

                string cid = child.StringId ?? "";
                string sid = spouse.StringId ?? "";
                if (cid.Length > 0) WedLock.Add(cid);
                if (sid.Length > 0) WedLock.Add(sid);
                IA.SetFlag(child, "married", true);
                IA.SetFlag(spouse, "married", true);
                done.Add(NameOf(child) + " 与 " + NameOf(spouse));
                IA.Log("Married " + NameOf(child) + " with " + NameOf(spouse));
            }

            // 一次只发一条汇总，避免同屏刷出十几条「奉旨完婚」。
            if (done.Count == 1) IA.Notify("奉旨完婚：" + done[0]);
            else if (done.Count > 1) IA.Notify("奉旨完婚 " + done.Count + " 对：" + string.Join("；", done.ToArray()));
            return done.Count;
        }

        private static void ImpregnateConcubines()
        {
            Hero p = IA.Player;
            if (p == null) return;
            if (IAInstitutionBehavior.ModHeroesCapped("ImpregnateConcubines")) return;   // 2026-12-13 存档瘦身总闸
            foreach (Hero w in EffectiveHarem())
            {
                if (!IA.IsAliveAndActive(w) || w.Age < 18 || w.Age > 42) continue;
                if (w.IsPregnant) continue;
                if (w.Spouse == null) { try { w.Spouse = p; } catch (Exception ex) { IA.LogException("HaremSpouseFix", ex); } }
                if (MBRandom.RandomFloat < 0.06f)
                {
                    try
                    {
                        // 必须走 MakePregnantAction：它会同时设置 IsPregnant 并触发
                        // OnChildConceived，游戏的 PregnancyCampaignBehavior 才会登记预产期。
                        // 直接写 IsPregnant = true 会在下一次日结算时被清掉，永远不会生。
                        MakePregnantAction.Apply(w);
                        IA.Notify("后宫报喜：" + NameOf(w) + "有孕。");
                        IA.Log("Concubine pregnant: " + NameOf(w));
                    }
                    catch (Exception ex) { IA.LogException("Impregnate", ex); }
                }
            }
        }

        // ------------------------------------------------------------------
        // 宗室生育：皇子至少三子，皇女至少二子
        // ------------------------------------------------------------------

        private const int SonChildTarget = 3;       // 皇子（男）至少三子
        private const int DaughterChildTarget = 2;  // 皇女（女）至少二子
        private const int ChildBirthIntervalDays = 90;

        private static int ChildTargetOf(Hero child)
        {
            return child != null && child.IsFemale ? DaughterChildTarget : SonChildTarget;
        }

        /// <summary>玩家所有存活的亲生子女。</summary>
        private static List<Hero> PlayerChildren()
        {
            var list = new List<Hero>();
            Hero p = IA.Player;
            if (p == null) return list;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (!IA.IsAliveAndActive(h) || h == p) continue;
                if (h.Father == p || h.Mother == p) list.Add(h);
            }
            return list;
        }

        /// <summary>该角色现有的存活子女数（不论婚生与否）。</summary>
        private static int OffspringCount(Hero parent)
        {
            if (parent == null) return 0;
            int n = 0;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (!IA.IsAliveAndActive(h)) continue;
                if (h.Father == parent || h.Mother == parent) n++;
            }
            return n;
        }

        /// <summary>玩家尚未育足的成年已婚子女（受封诸侯王者不在此列）。</summary>
        private static List<Hero> OffspringCandidates()
        {
            var result = new List<Hero>();
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return result;
            foreach (Hero child in Hero.AllAliveHeroes)
            {
                if (!IA.IsAliveAndActive(child) || child == p) continue;
                if (child.Father != p && child.Mother != p) continue;
                if (child.Age < 18) continue;
                if (IA.HasFlag(child, "vassal")) continue;
                if (child.Spouse == null) continue;
                if (OffspringCount(child) >= ChildTargetOf(child)) continue;
                result.Add(child);
            }
            return result;
        }

        private static string OffspringStatus()
        {
            Hero p = IA.Player;
            if (p == null) return "";
            int sons = 0, daughters = 0, grand = 0;
            foreach (Hero child in Hero.AllAliveHeroes)
            {
                if (!IA.IsAliveAndActive(child) || child == p) continue;
                if (child.Father != p && child.Mother != p) continue;
                if (child.Age < 18) continue;
                if (child.IsFemale) daughters++; else sons++;
                grand += OffspringCount(child);
            }
            return "皇嗣情况：皇子 " + sons + " 人（各至少 3 子）、皇女 " + daughters +
                   " 人（各至少 2 子），现有孙辈 " + grand + " 人。婚后台每 90 日自动求子。";
        }

        /// <summary>每日自动：已婚成年子女未达子嗣定额者，令其配偶受孕。</summary>
        private static void AutoReproduce()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return;
            if (IAInstitutionBehavior.ModHeroesCapped("AutoReproduce")) return;   // 2026-12-13 存档瘦身总闸
            double now = CampaignTime.Now.ToDays;
            foreach (Hero child in Hero.AllAliveHeroes)
            {
                if (!IA.IsAliveAndActive(child) || child == p) continue;
                if (child.Father != p && child.Mother != p) continue;
                if (child.Age < 18) continue;
                if (IA.HasFlag(child, "vassal")) continue;

                Hero spouse = child.Spouse;
                if (spouse == null) continue;
                if (OffspringCount(child) >= ChildTargetOf(child)) continue;

                Hero mother = child.IsFemale ? child : spouse;
                Hero father = child.IsFemale ? spouse : child;
                if (!IA.IsAliveAndActive(mother) || !IA.IsAliveAndActive(father)) continue;
                if (mother.Age < 18 || mother.Age > 42) continue;
                if (mother.IsPregnant) continue;
                if (mother.Spouse == null) continue;

                int next = IA.GetInt(child, "nextBirth", 0);
                if ((int)now < next) continue;
                IA.SetInt(child, "nextBirth", (int)now + ChildBirthIntervalDays);

                try
                {
                    MakePregnantAction.Apply(mother);
                    IA.Notify("宗室报喜：" + (child.IsFemale ? "皇女" : "皇子") + NameOf(child) +
                              " 有后，配偶" + NameOf(mother) + "有孕。");
                    IA.Log("Imperial offspring conceived: child=" + NameOf(child) +
                           " mother=" + NameOf(mother) + " count=" + OffspringCount(child) +
                           "/" + ChildTargetOf(child));
                }
                catch (Exception ex) { IA.LogException("AutoReproduce", ex); }
            }
        }

        /// <summary>立即为某个子女添一子（相当于催生，用于菜单手动补足）。</summary>
        private void ForceChild(Hero child)
        {
            try
            {
                Hero p = IA.Player;
                if (p == null || child == null) return;
                Hero spouse = child.Spouse;
                if (spouse == null) { IA.Notify(NameOf(child) + "尚未婚配，无从生育。"); return; }

                Hero mother = child.IsFemale ? child : spouse;
                Hero father = child.IsFemale ? spouse : child;
                if (!IA.IsAliveAndActive(mother) || !IA.IsAliveAndActive(father))
                { IA.Notify("配偶已故，无法添嗣。"); return; }
                if (mother.Age < 16) { IA.Notify("配偶年幼，尚不宜生育。"); return; }

                int have = OffspringCount(child);
                int target = ChildTargetOf(child);
                if (have >= target) { IA.Notify(NameOf(child) + "已育 " + have + " 子，已足额。"); return; }
                if (IAInstitutionBehavior.ModHeroesCapped("ForceChild"))
                { IA.Notify("宗室生息已达硬顶，赐嗣暂停（只拦新增，不删已有宗亲）。"); return; }

                bool female = MBRandom.RandomFloat < 0.5f;
                Hero baby = HeroCreator.DeliverOffSpring(mother, father, female);
                if (baby == null) { IA.Notify("生育失败，请查看日志。"); return; }

                // 出生即名：按父姓（父系不在宗族则随母姓）取汉名，清除模板随机名与外号。
                IAHeroNames.NameNewborn(baby);

                try
                {
                    if (!mother.Children.Contains(baby)) mother.Children.Add(baby);
                    if (!father.Children.Contains(baby)) father.Children.Add(baby);
                    if (baby.Clan != p.Clan) IAClan.MoveClan(baby, p.Clan);
                }
                catch (Exception ex) { IA.LogException("ForceChild.bind", ex); }

                IA.SetInt(child, "nextBirth", (int)CampaignTime.Now.ToDays + ChildBirthIntervalDays);
                IA.Notify("宗室添丁：" + NameOf(child) + " 得" + (baby.IsFemale ? "女" : "子") +
                          " " + NameOf(baby) + "（现有 " + (have + 1) + "/" + target + " 子）。");
                IA.Log("ForceChild born: parent=" + NameOf(child) + " baby=" + NameOf(baby));
            }
            catch (Exception ex) { IA.LogException("ForceChild", ex); }
        }

        private void FillAllOffspring()
        {
            try
            {
                if (IAInstitutionBehavior.ModHeroesCapped("FillAllOffspring"))
                { IA.Notify("宗室生息已达硬顶，一键赐嗣暂停。"); return; }
                AutoArrangeMarriages();
                List<Hero> list = OffspringCandidates();
                if (list.Count == 0) { IA.Notify("皇嗣均已育足，或尚无已婚成年子女。"); return; }
                int born = 0;
                foreach (Hero child in list)
                {
                    int guard = 0;
                    while (OffspringCount(child) < ChildTargetOf(child) && guard < 6)
                    {
                        int before = OffspringCount(child);
                        ForceChild(child);
                        guard++;
                        if (OffspringCount(child) <= before) break;   // 生育失败，避免死循环
                    }
                    born++;
                }
                IA.Notify("已为 " + born + " 位皇嗣补足子嗣。");
            }
            catch (Exception ex) { IA.LogException("FillAllOffspring", ex); }
        }

        /// <summary>游戏自然分娩回调：皇嗣添丁时告知玩家。</summary>
        private void OnGivenBirth(Hero mother, List<Hero> babies, int stillbornCount)
        {
            try
            {
                Hero p = IA.Player;
                if (p == null || mother == null || babies == null) return;
                Hero father = mother.Spouse;
                if (father == null) return;

                bool isOurLine = father == p || mother == p ||
                                 father.Father == p || father.Mother == p ||
                                 mother.Father == p || mother.Mother == p;
                if (!isOurLine) return;

                foreach (Hero baby in babies)
                {
                    if (baby == null) continue;
                    try
                    {
                        if (baby.Clan != p.Clan && !baby.IsFemale) IAClan.MoveClan(baby, p.Clan);
                    }
                    catch (Exception ex) { IA.LogException("OnGivenBirth.clan", ex); }
                    // 出生即名：宗室血脉立即按父姓取汉名，清除模板随机名与外号。
                    IAHeroNames.NameNewborn(baby);
                }
                if (babies.Count > 0)
                {
                    var names = new List<string>();
                    foreach (Hero b in babies) names.Add(NameOf(b));
                    IA.Notify("皇嗣降生：" + string.Join("、", names.ToArray()) + "。");
                    IA.Log("Birth in imperial line: mother=" + NameOf(mother) +
                           " babies=" + string.Join(",", names.ToArray()) + " stillborn=" + stillbornCount);
                }
            }
            catch (Exception ex) { IA.LogException("OnGivenBirth", ex); }
        }

        private void OnHeroCreated(Hero hero, bool isBornNaturally)
        {
            try
            {
                Hero p = IA.Player;
                if (p == null || hero == null) return;
                Hero mother = hero.Mother;
                if (mother == null || hero.Father != null) return;
                if (!EffectiveHarem().Contains(mother)) return;

                hero.Father = p;
                if (!p.Children.Contains(hero)) p.Children.Add(hero);
                if (!mother.Children.Contains(hero)) mother.Children.Add(hero);
                IAClan.MoveClan(hero, p.Clan);
                // 出生即名：后宫所出同样立即取汉名。
                IAHeroNames.NameNewborn(hero);
                IA.Notify("皇嗣降生：" + NameOf(hero));
                IA.Log("Imperial child born: " + NameOf(hero) + " mother=" + NameOf(mother));
            }
            catch (Exception ex) { IA.LogException("OnHeroCreated", ex); }
        }

        // ------------------------------------------------------------------
        // 小工具
        // ------------------------------------------------------------------

        private static string NameOf(Hero h)
        {
            return h != null && h.Name != null ? h.Name.ToString() : "（无名）";
        }

        private static string RelationLabel(Hero h)
        {
            Hero p = IA.Player;
            if (p == null) return "将领";
            if (h.Father == p || h.Mother == p) return "皇嗣";
            if (h.IsPlayerCompanion || h.CompanionOf != null) return "心腹伙伴";
            if (p.Clan != null && h.Clan == p.Clan) return "宗室";
            if (h.PartyBelongedTo != null && h.PartyBelongedTo.LeaderHero == h) return "军中将领";
            return "外臣";
        }

        private static string SafeId(Hero h)
        {
            string s = h != null ? h.StringId : "unknown";
            if (string.IsNullOrEmpty(s)) s = NameOf(h);
            return new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        }
    }
}
