using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 内阁系统：六部官署 + 自创辅臣（AI 人才）+ 考课 + 国库账本 + 军令 + 封地贡赋。
    ///
    /// 设计要点：
    ///   · 六部不是摆设，每部每日产出真实效果（金、民心、兵、繁荣、吏治）。
    ///   · 辅臣由本 Mod 现场生成（HeroCreator），带成型技能与专长标签，入阁即可授官。
    ///   · 军令直接改 AI 目标，将领自主行动、只受皇帝调遣，不再尾随玩家。
    ///   · 一切写入玩家 Meta，随存档保存；所有调用包 IA.Safe。
    /// </summary>
    public class ImperialCabinetBehavior : CampaignBehaviorBase
    {
        // ================= 六部 =================
        private static readonly string[] BuKeys = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };
        private static readonly string[] BuNames = { "吏部", "户部", "礼部", "兵部", "刑部", "工部" };
        private static readonly string[] BuDuties = {
            "掌百官考课：吏治清明，百官政绩日增",
            "掌天下钱粮：国库日进百五十金",
            "掌礼乐外交：民心日增，声望渐隆",
            "掌征募调遣：每日募新兵二人入营",
            "掌刑名按劾：按月纠察贪墨之官",
            "掌工造营缮：本家城邑繁荣日增"
        };

        // ================= 辅臣原型 =================
        private const int AuxCost = 800;
        private const int AuxMax = 8;

        private class AuxType
        {
            public string Key;      // 存档标记
            public string Title;    // 谋士/猛将/能吏/匠师/说客
            public string Desc;     // 专长描述
            public string Post;     // 入阁默认授职（六部 key 或空）
        }

        private static readonly AuxType[] AuxTypes = {
            new AuxType { Key="strategist", Title="谋士", Desc="智略超群，善筹帷幄", Post="libu" },
            new AuxType { Key="warrior",    Title="猛将", Desc="万人之敌，冲锋陷阵", Post="bingbu" },
            new AuxType { Key="minister",   Title="能吏", Desc="明于治理，善理钱谷", Post="hubu" },
            new AuxType { Key="artisan",    Title="匠师", Desc="巧思绝伦，善造攻具", Post="gongbu" },
            new AuxType { Key="envoy",      Title="说客", Desc="辩才无碍，折冲樽俎", Post="libu2" }
        };

        public override void RegisterEvents()
        {
            IA.Safe("RegisterEvents.Cabinet", () =>
            {
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
                IA.Log("ImperialCabinetBehavior events registered.");
            });
        }

        public override void SyncData(IDataStore dataStore) { }

        // ==================================================================
        // 菜单
        // ==================================================================

        private void OnSessionLaunched(CampaignGameStarter s)
        {
            IA.Safe("Cabinet.RegisterMenus", () =>
            {
                AddEntry(s, "ia_dynasty");

                s.AddGameMenu("ia_cabinet", "内阁 · 六部 · 辅臣",
                    a => IAMenu.RefreshMenu("ia_cabinet"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_cab_status", () => CabinetStatusLine());
                s.AddGameMenuOption("ia_cabinet", "ia_cab_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Cab.noop", () => { }), false, 0, false, null);

                s.AddGameMenuOption("ia_cabinet", "ia_cab_aux", "招揽辅臣（自创人才）",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("Cab.toAux", () => IAMenu.Open("ia_aux_pick")), false, 1, false, null);
                s.AddGameMenuOption("ia_cabinet", "ia_cab_six", "六部官署",
                    IAMenu.Cond(() => IA.PlayerKingdom != null),
                    IAMenu.Act("Cab.toSix", () => IAMenu.Open("ia_six")), false, 2, false, null);
                s.AddGameMenuOption("ia_cabinet", "ia_cab_exam", "岁末考课：升黜百官",
                    IAMenu.Cond(() => IsRuler()),
                    IAMenu.Act("Cab.exam", () => ConductReview()), false, 3, false, null);
                s.AddGameMenuOption("ia_cabinet", "ia_cab_order", "军令诸将",
                    IAMenu.Cond(() => Commanders().Count > 0),
                    IAMenu.Act("Cab.toOrder", () => IAMenu.Open("ia_order")), false, 4, false, null);
                s.AddGameMenuOption("ia_cabinet", "ia_cab_ledger", "国库账本",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("Cab.toLedger", () => IAMenu.Open("ia_ledger")), false, 5, false, null);
                s.AddGameMenuOption("ia_cabinet", "ia_cab_leave", "返回上一步",
                    IAMenu.Cond(() => true), IAMenu.Act("Cab.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

                // ---------- 招揽辅臣 ----------
                s.AddGameMenu("ia_aux_pick", "招揽辅臣 · 自创人才",
                    a => IAMenu.RefreshMenu("ia_aux_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_aux_status", () => AuxStatusLine());
                s.AddGameMenuOption("ia_aux_pick", "ia_aux_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Aux.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < AuxTypes.Length; i++)
                {
                    int idx = i;
                    string optId = "ia_aux_" + AuxTypes[i].Key;
                    IAMenu.Text(optId, () =>
                    {
                        AuxType t = AuxTypes[idx];
                        return "招揽" + t.Title + "（" + AuxCost + " 金）· " + t.Desc + " · 现存 " + AuxOfType(t.Key).Count + " 人";
                    });
                    s.AddGameMenuOption("ia_aux_pick", optId, " ",
                        IAMenu.Cond(() => CanRecruitAux()),
                        IAMenu.Act("Aux.recruit:" + AuxTypes[i].Key, () => RecruitAux(AuxTypes[idx].Key)), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_aux_list", () => AuxListLine());
                s.AddGameMenuOption("ia_aux_pick", "ia_aux_list", " ",
                    IAMenu.Cond(() => AuxListLine() != ""), IAMenu.Act("Aux.noop2", () => { }), false, 8, false, null);
                s.AddGameMenuOption("ia_aux_pick", "ia_aux_leave", "返回上一步",
                    IAMenu.Cond(() => true), IAMenu.Act("Aux.back", () => IAMenu.Open("ia_cabinet")), false, 99, false, null);

                // ---------- 六部 ----------
                s.AddGameMenu("ia_six", "六部官署 · 尚书台",
                    a => IAMenu.RefreshMenu("ia_six"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_six_status", () => SixStatusLine());
                s.AddGameMenuOption("ia_six", "ia_six_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Six.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < BuKeys.Length; i++)
                {
                    int idx = i;
                    string optId = "ia_six_" + BuKeys[i];
                    IAMenu.Text(optId, () =>
                    {
                        Hero h = BuHolder(BuKeys[idx]);
                        return BuNames[idx] + "：" + (h != null ? NameOf(h) : "空缺") + " · " + BuDuties[idx];
                    });
                    s.AddGameMenuOption("ia_six", optId, " ",
                        IAMenu.Cond(() => IsRuler()),
                        IAMenu.Act("Six.pick:" + BuKeys[i], () =>
                        {
                            IA.SetMeta(IA.Player, "bupick", BuKeys[idx]);
                            IAPick.SetPage("bupick", 0);
                            IAMenu.Open("ia_six_pick");
                        }), false, 1 + i, false, null);
                }

                s.AddGameMenuOption("ia_six", "ia_six_auto", "按能力补授六部空缺",
                    IAMenu.Cond(() => IsRuler()),
                    IAMenu.Act("Six.auto", () => AutoFillBu(true)), false, 8, false, null);
                s.AddGameMenuOption("ia_six", "ia_six_leave", "返回上一步",
                    IAMenu.Cond(() => true), IAMenu.Act("Six.back", () => IAMenu.Open("ia_cabinet")), false, 99, false, null);

                // ---------- 六部择人 ----------
                s.AddGameMenu("ia_six_pick", "择人掌部",
                    a => IAMenu.RefreshMenu("ia_six_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_sixp_scope", () =>
                {
                    string bu = PickBu();
                    string scope = IAPick.GetScope("bupick");
                    int total = BuPickList(bu).Count;
                    int page = IAPick.ClampPage(IAPick.GetPage("bupick"), total);
                    return BuNameOf(bu) + "尚书 ｜ 人选范围：" + IAPick.ScopeLabel(scope) +
                           "（点此切换为「" + IAPick.ScopeLabel(IAPick.NextScope(scope)) + "」）· 共 " + total +
                           " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(total) + " 页";
                });
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_scope", " ",
                    IAMenu.Cond(() => true),
                    IAMenu.ActPage("ia_six_pick", "Six.scope", () =>
                    {
                        IAPick.SetScope("bupick", IAPick.NextScope(IAPick.GetScope("bupick")));
                        IAPick.SetPage("bupick", 0);
                        IAPick.Invalidate();
                    }), false, 8, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_sixp_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = BuPickList(PickBu());
                        int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        return "［" + IAPick.RelationTag(h, IA.Player) + "］拜 " + NameOf(h) + " 为" + BuNameOf(PickBu()) +
                               "尚书（才干 " + BuScore(h, PickBu()) + " · " + ClanOf(h) + "）";
                    });
                    s.AddGameMenuOption("ia_six_pick", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = BuPickList(PickBu());
                            int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.Act("Six.appoint:" + i, () =>
                        {
                            List<Hero> list = BuPickList(PickBu());
                            int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) AppointBu(PickBu(), list[at]);
                        }), false, i, false, null);
                }

                IAMenu.Text("ia_sixp_prev", () =>
                {
                    List<Hero> list = BuPickList(PickBu());
                    int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                    return "上一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
                });
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_prev", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = BuPickList(PickBu());
                        return IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count) > 0;
                    }),
                    IAMenu.ActPage("ia_six_pick", "Six.prev", () =>
                    {
                        int total = BuPickList(PickBu()).Count;
                        IAPick.SetPage("bupick", IAPick.ClampPage(IAPick.GetPage("bupick"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_sixp_next", () =>
                {
                    List<Hero> list = BuPickList(PickBu());
                    int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                    return "下一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
                });
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = BuPickList(PickBu());
                        int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_six_pick", "Six.next", () =>
                    {
                        int total = BuPickList(PickBu()).Count;
                        IAPick.SetPage("bupick", IAPick.ClampPage(IAPick.GetPage("bupick"), total) + 1);
                    }), false, 10, false, null);

                IAMenu.Text("ia_sixp_hint", () => BuPickList(PickBu()).Count == 0
                    ? "此范围暂无可任之人。点上方「人选范围」切换，或先招揽辅臣。" : "");
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_hint", " ",
                    IAMenu.Cond(() => BuPickList(PickBu()).Count == 0),
                    IAMenu.Act("Six.noop", () => { }), false, 20, false, null);
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_leave", "返回上一步（重选部院）",
                    IAMenu.Cond(() => true), IAMenu.Act("Six.backPick", () => IAMenu.Open("ia_six")), false, 99, false, null);

                // ---------- 军令 ----------
                s.AddGameMenu("ia_order", "军令诸将 · 虎符调兵",
                    a => IAMenu.RefreshMenu("ia_order"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_order_hint", () => Commanders().Count == 0
                    ? "尚无独立领兵之将。先到「王庭朝政 · 任命伙伴独立领兵」授兵建号。" : "");
                s.AddGameMenuOption("ia_order", "ia_order_hint", " ",
                    IAMenu.Cond(() => Commanders().Count == 0),
                    IAMenu.Act("Ord.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < 6; i++)
                {
                    int idx = i;
                    string optId = "ia_ord_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<MobileParty> list = Commanders();
                        if (idx >= list.Count) return "";
                        MobileParty mp = list[idx];
                        return "调遣 " + NameOf(mp.LeaderHero) + "（兵 " + TroopCount(mp) + "）· " +
                               StanceText(mp);
                    });
                    s.AddGameMenuOption("ia_order", optId, " ",
                        IAMenu.Cond(() => idx < Commanders().Count),
                        IAMenu.Act("Ord.pick:" + i, () =>
                        {
                            List<MobileParty> list = Commanders();
                            if (idx >= list.Count) return;
                            IA.SetMeta(IA.Player, "ordertarget", list[idx].StringId ?? "");
                            IAMenu.Open("ia_order_do");
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_order", "ia_order_leave", "返回上一步",
                    IAMenu.Cond(() => true), IAMenu.Act("Ord.back", () => IAMenu.Open("ia_cabinet")), false, 99, false, null);

                s.AddGameMenu("ia_order_do", "军令 · 遣使传诏",
                    a => IAMenu.RefreshMenu("ia_order_do"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_orddo_who", () =>
                {
                    MobileParty mp = OrderTarget();
                    return mp == null ? "目标已失。" :
                        "受诏之将：" + NameOf(mp.LeaderHero) + "（兵 " + TroopCount(mp) + "）· " + StanceText(mp);
                });
                s.AddGameMenuOption("ia_order_do", "ia_orddo_who", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Ord.noop2", () => { }), false, 0, false, null);

                s.AddGameMenuOption("ia_order_do", "ia_ord_attack", "急诏：进军最近敌城，见敌即击",
                    IAMenu.Cond(() => OrderTarget() != null),
                    IAMenu.Act("Ord.attack", () => GiveOrder("attack")), false, 1, false, null);
                s.AddGameMenuOption("ia_order_do", "ia_ord_defend", "固守：回防最近本家城邑",
                    IAMenu.Cond(() => OrderTarget() != null),
                    IAMenu.Act("Ord.defend", () => GiveOrder("defend")), false, 2, false, null);
                s.AddGameMenuOption("ia_order_do", "ia_ord_raid", "游击：就近劫掠敌境，断其粮道",
                    IAMenu.Cond(() => OrderTarget() != null),
                    IAMenu.Act("Ord.raid", () => GiveOrder("raid")), false, 3, false, null);
                s.AddGameMenuOption("ia_order_do", "ia_ord_free", "罢令：听其自主行事",
                    IAMenu.Cond(() => OrderTarget() != null),
                    IAMenu.Act("Ord.free", () => GiveOrder("free")), false, 4, false, null);
                s.AddGameMenuOption("ia_order_do", "ia_orddo_leave", "返回（重选将领）",
                    IAMenu.Cond(() => true), IAMenu.Act("Ord.backPick", () => IAMenu.Open("ia_order")), false, 99, false, null);

                // ---------- 账本 ----------
                s.AddGameMenu("ia_ledger", "国库账本 · 近七日出入",
                    a => IAMenu.RefreshMenu("ia_ledger"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_led_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<string> lines = LedgerLines();
                        return idx < lines.Count ? lines[idx] : "";
                    });
                    s.AddGameMenuOption("ia_ledger", optId, " ",
                        IAMenu.Cond(() => idx < LedgerLines().Count),
                        IAMenu.Act("Led.noop", () => { }), false, i, false, null);
                }
                IAMenu.Text("ia_led_hint", () => LedgerLines().Count == 0
                    ? "账本尚空：过一日即有记录（户部进项、封地贡赋、百官俸禄）。" : "");
                s.AddGameMenuOption("ia_ledger", "ia_led_hint", " ",
                    IAMenu.Cond(() => LedgerLines().Count == 0),
                    IAMenu.Act("Led.noop2", () => { }), false, 20, false, null);
                s.AddGameMenuOption("ia_ledger", "ia_led_leave", "返回上一步",
                    IAMenu.Cond(() => true), IAMenu.Act("Led.back", () => IAMenu.Open("ia_cabinet")), false, 99, false, null);

                IA.Log("Cabinet menus registered: ia_cabinet / ia_aux_pick / ia_six / ia_six_pick / ia_order / ia_order_do / ia_ledger");
                IA.Safe("Cab.SelfTest", () =>
                {
                    IA.Log("SELFTEST cabinet: aux=" + AllAux().Count +
                           " six=" + BuKeys.Count(k => BuHolder(k) != null) + "/6" +
                           " commanders=" + Commanders().Count +
                           " ledger=" + LedgerLines().Count);
                });
            });
        }

        private void AddEntry(CampaignGameStarter s, string menuId)
        {
            IA.Safe("Cabinet.AddEntry:" + menuId, () =>
            {
                if (s.GetPresumedGameMenu(menuId) == null) return;
                s.AddGameMenuOption(menuId, "ia_cab_entry", "内阁 · 六部 · 辅臣",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("Cab.open", () => IAMenu.Open("ia_cabinet")), false, 16, false, null);
            });
        }

        // ==================================================================
        // 状态文字
        // ==================================================================

        private static string CabinetStatusLine()
        {
            return IA.Safe("Cab.Status", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                int filled = BuKeys.Count(k => BuHolder(k) != null);
                return "辅臣 " + AllAux().Count + " 人 · 六部在任 " + filled + "/6 · 国库 " + Wallet() +
                       " 金 · 本月结余 " + MonthBalanceText() + "。";
            }, "");
        }

        private static string AuxStatusLine()
        {
            return IA.Safe("Cab.AuxStatus", () =>
            {
                int n = AllAux().Count;
                return "现养辅臣 " + n + "/" + AuxMax + " 人 · 每人 " + AuxCost + " 金。" +
                       (n >= AuxMax ? "已满员，需先遣散后方可再招。" : "辅臣入阁即授六部之职，可听调遣。");
            }, "");
        }

        private static string AuxListLine()
        {
            return IA.Safe("Cab.AuxList", () =>
            {
                List<Hero> list = AllAux();
                if (list.Count == 0) return "";
                var parts = new List<string>();
                foreach (Hero h in list)
                {
                    if (parts.Count >= 6) { parts.Add(" "); break; }
                    string post = BuOf(h);
                    parts.Add(NameOf(h) + "（" + AuxTitleOf(h) + (string.IsNullOrEmpty(post) ? "·待授" : "·" + BuNameOf(post)) + "）");
                }
                return "在朝辅臣：" + string.Join("、", parts.ToArray());
            }, "");
        }

        private static string SixStatusLine()
        {
            return IA.Safe("Cab.SixStatus", () =>
            {
                int filled = BuKeys.Count(k => BuHolder(k) != null);
                return "六部在任 " + filled + "/6。六部各有实效：户部进金、礼部收心、兵部募兵、工部兴城、刑部肃贪、吏部考功。";
            }, "");
        }

        // ==================================================================
        // 辅臣：生成与查询
        // ==================================================================

        private static List<Hero> AllAux()
        {
            return IA.Safe("Cab.AllAux", () =>
            {
                var list = new List<Hero>();
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    if (string.IsNullOrEmpty(IA.GetMeta(h, "aux"))) continue;
                    list.Add(h);
                }
                return list;
            }, new List<Hero>());
        }

        private static List<Hero> AuxOfType(string key)
        {
            return AllAux().Where(h => IA.GetMeta(h, "aux") == key).ToList();
        }

        private static string AuxTitleOf(Hero h)
        {
            string key = IA.GetMeta(h, "aux");
            foreach (AuxType t in AuxTypes) if (t.Key == key) return t.Title;
            return "辅臣";
        }

        private static bool CanRecruitAux()
        {
            Hero p = IA.Player;
            if (p == null) return false;
            return p.Gold >= AuxCost && AllAux().Count < AuxMax;
        }

        private void RecruitAux(string typeKey)
        {
            IA.Safe("Cab.RecruitAux", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                if (!CanRecruitAux()) { IA.Notify("金不足或辅臣已满员。"); return; }
                AuxType t = AuxTypes.FirstOrDefault(x => x.Key == typeKey) ?? AuxTypes[0];
                p.ChangeHeroGold(-AuxCost);

                string id = "ia_aux_" + t.Key + "_" + MBRandom.RandomInt(999999);
                Hero hero = null;
                bool created = false;
                try
                {
                    CharacterObject template = CharacterObject.CreateFrom(p.Clan.BasicTroop, null);
                    created = HeroCreator.CreateBasicHero(id, template, out hero, true);
                }
                catch (Exception ex) { IA.LogException("Cab.CreateBasicHero", ex); }

                if (!created || hero == null)
                {
                    p.ChangeHeroGold(AuxCost);
                    IA.Notify("招揽未成：此人不应召。");
                    IA.Log("Cab.RecruitAux failed for " + id);
                    return;
                }

                // 命名与专长
                string full = IA.RandomChineseName();
                try { hero.SetName(new TextObject(full), new TextObject(full.Substring(0, 1))); } catch { }
                try { hero.Clan = p.Clan; } catch { }
                ApplyAuxSkills(hero, t.Key);
                IA.SetMeta(hero, "aux", t.Key);
                IA.SetInt(hero, "merit", 30);
                IA.SetInt(hero, "gov", 8);

                try { AddCompanionAction.Apply(p.Clan, hero); } catch (Exception ex) { IA.LogException("Cab.AddCompanion", ex); }

                // 入阁即授部（若该部空缺）
                string post = t.Post;
                if (!string.IsNullOrEmpty(post) && BuHolder(post) == null) AppointBu(post, hero, true);

                IA.Notify(t.Title + full + "应诏而来，入阁辅政。");
                IA.Log("Aux created: " + full + " type=" + t.Key + " id=" + id);
                IAPick.Invalidate();
            });
        }

        private static void ApplyAuxSkills(Hero h, string key)
        {
            IA.Safe("Cab.ApplyAuxSkills", () =>
            {
                switch (key)
                {
                    case "strategist":
                        h.SetSkillValue(DefaultSkills.Tactics, 95);
                        h.SetSkillValue(DefaultSkills.Scouting, 80);
                        h.SetSkillValue(DefaultSkills.Medicine, 65);
                        h.SetSkillValue(DefaultSkills.Steward, 70);
                        h.SetSkillValue(DefaultSkills.Charm, 75);
                        h.SetSkillValue(DefaultSkills.Leadership, 75);
                        break;
                    case "warrior":
                        h.SetSkillValue(DefaultSkills.OneHanded, 95);
                        h.SetSkillValue(DefaultSkills.Polearm, 92);
                        h.SetSkillValue(DefaultSkills.Bow, 80);
                        h.SetSkillValue(DefaultSkills.Athletics, 85);
                        h.SetSkillValue(DefaultSkills.Leadership, 85);
                        h.SetSkillValue(DefaultSkills.Tactics, 80);
                        break;
                    case "minister":
                        h.SetSkillValue(DefaultSkills.Steward, 95);
                        h.SetSkillValue(DefaultSkills.Trade, 88);
                        h.SetSkillValue(DefaultSkills.Charm, 75);
                        h.SetSkillValue(DefaultSkills.Leadership, 70);
                        break;
                    case "artisan":
                        h.SetSkillValue(DefaultSkills.Engineering, 95);
                        h.SetSkillValue(DefaultSkills.Medicine, 72);
                        h.SetSkillValue(DefaultSkills.Steward, 65);
                        h.SetSkillValue(DefaultSkills.Crossbow, 60);
                        break;
                    case "envoy":
                        h.SetSkillValue(DefaultSkills.Charm, 95);
                        h.SetSkillValue(DefaultSkills.Trade, 80);
                        h.SetSkillValue(DefaultSkills.Roguery, 65);
                        h.SetSkillValue(DefaultSkills.Leadership, 70);
                        break;
                }
                h.SetSkillValue(DefaultSkills.Riding, 60);
            });
        }

        // ==================================================================
        // 六部：任命与效果
        // ==================================================================

        private static string PickBu()
        {
            Hero p = IA.Player;
            if (p == null) return BuKeys[0];
            string v = IA.GetMeta(p, "bupick");
            return Array.IndexOf(BuKeys, v) >= 0 ? v : BuKeys[0];
        }

        private static string BuNameOf(string key)
        {
            int i = Array.IndexOf(BuKeys, key);
            return i >= 0 ? BuNames[i] : "六部";
        }

        private static Hero BuHolder(string key)        {
            Hero p = IA.Player;
            if (p == null) return null;
            string id = IA.GetMeta(p, "bu_" + key);
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        /// <summary>供军府等外部系统查询某部尚书是否在任（不改动六部内部逻辑）。</summary>
        internal static bool HasBu(string key) { return BuHolder(key) != null; }

        private static string BuOf(Hero h)
        {
            string v = IA.GetMeta(h, "bu");
            return Array.IndexOf(BuKeys, v) >= 0 ? v : "";
        }

        private static int BuScore(Hero h, string key)
        {
            if (h == null) return 0;
            switch (key)
            {
                case "libu": return h.GetSkillValue(DefaultSkills.Charm) + h.GetSkillValue(DefaultSkills.Steward) / 2;
                case "hubu": return h.GetSkillValue(DefaultSkills.Steward) + h.GetSkillValue(DefaultSkills.Trade) / 2;
                case "libu2": return h.GetSkillValue(DefaultSkills.Charm) + h.GetSkillValue(DefaultSkills.Trade) / 3;
                case "bingbu": return h.GetSkillValue(DefaultSkills.Leadership) + h.GetSkillValue(DefaultSkills.Tactics) / 2;
                case "xingbu": return h.GetSkillValue(DefaultSkills.Roguery) + h.GetSkillValue(DefaultSkills.Steward) / 2;
                case "gongbu": return h.GetSkillValue(DefaultSkills.Engineering) + h.GetSkillValue(DefaultSkills.Steward) / 3;
            }
            return 0;
        }

        private static List<Hero> BuPickList(string key)
        {
            string scope = IAPick.GetScope("bupick");
            return IAPick.Cached("bu|" + key + "|" + scope, () =>
            {
                var pool = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return pool;
                foreach (Hero h in EligiblePool(p))
                {
                    if (BuOf(h) == key) continue;          // 已掌此部
                    if (!string.IsNullOrEmpty(BuOf(h))) continue;  // 一人不掌两部
                    pool.Add(h);
                }
                pool.Sort((a, b) => BuScore(b, key).CompareTo(BuScore(a, key)));
                return IAPick.Filter(pool, scope, p);
            });
        }

        private void AppointBu(string key, Hero h, bool silent = false)
        {
            IA.Safe("Cab.AppointBu", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                if (!IA.IsAliveAndActive(h)) { IA.Notify("此人已不在人世。"); return; }

                Hero old = BuHolder(key);
                if (old != null && old != h) IA.SetMeta(old, "bu", "");

                IA.SetMeta(p, "bu_" + key, h.StringId ?? "");
                IA.SetMeta(h, "bu", key);
                IAPick.Invalidate();

                if (!silent) IA.Notify("诏拜" + NameOf(h) + "为" + BuNameOf(key) + "尚书。");
                IA.Log("Bu appointed " + NameOf(h) + " -> " + key);
            });
        }

        private void AutoFillBu(bool notify)
        {
            IA.Safe("Cab.AutoFillBu", () =>
            {
                int n = 0;
                foreach (string key in BuKeys)
                {
                    IA.Safe("Cab.FillOne", () =>
                    {
                        if (BuHolder(key) != null) return;
                        List<Hero> list = BuPickList(key);
                        if (list.Count == 0) return;
                        AppointBu(key, list[0], true);
                        n++;
                    });
                }
                if (notify) IA.Notify(n > 0 ? "已补授 " + n + " 部尚书。" : "六部无缺可补。");
            });
        }

        // ==================================================================
        // 人选池（本族 + 伙伴 + 本国贵族）
        // ==================================================================

        private static List<Hero> EligiblePool(Hero p)
        {
            return IAPick.Cached("cab|pool", () =>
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
                Kingdom k = p.Clan != null ? p.Clan.Kingdom : null;
                if (k != null)
                    foreach (Hero h in Hero.AllAliveHeroes)
                        if (h != null && h.Clan != null && h.Clan.Kingdom == k &&
                            IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h))
                            list.Add(h);
                return list;
            });
        }

        // ==================================================================
        // 考课
        // ==================================================================

        private void ConductReview()
        {
            IA.Safe("Cab.Review", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int promoted = 0, demoted = 0, fired = 0;
                foreach (Hero h in Officials())
                {
                    IA.Safe("Cab.ReviewOne", () =>
                    {
                        int rank; int.TryParse(IA.GetMeta(h, "office2") ?? "-1", out rank);
                        if (rank < 0) return;
                        bool civil = IA.GetMeta(h, "offcivil") == "1";
                        int gov = IA.GetInt(h, "gov");
                        bool corrupt = IA.HasFlag(h, "corrupt");

                        if (corrupt)
                        {
                            IA.SetMeta(h, "office2", "");
                            IA.SetFlag(h, "corrupt", false);
                            fired++;
                            return;
                        }
                        if (gov >= 40 && rank > 0)
                        {
                            IA.SetMeta(h, "office2", (rank - 1).ToString());
                            IA.SetInt(h, "gov", gov - 25);
                            promoted++;
                        }
                        else if (gov < 8 && rank < (civil ? 2 : 1))
                        {
                            IA.SetMeta(h, "office2", (rank + 1).ToString());
                            demoted++;
                        }
                    });
                }
                IA.Notify("岁末考课：擢 " + promoted + " 人，黜 " + demoted + " 人，罢贪墨 " + fired + " 人。");
                AddLedgerNote("考课：擢" + promoted + " 黜" + demoted + " 罢" + fired);
                IA.Log("Review done: promoted=" + promoted + " demoted=" + demoted + " fired=" + fired);
            });
        }

        private static List<Hero> Officials()
        {
            return IA.Safe("Cab.Officials", () =>
            {
                var list = new List<Hero>();
                foreach (Hero h in Hero.AllAliveHeroes)
                    if (h != null && IA.IsAliveAndActive(h) && !string.IsNullOrEmpty(IA.GetMeta(h, "office2")))
                        list.Add(h);
                return list;
            }, new List<Hero>());
        }

        // ==================================================================
        // 军令
        // ==================================================================

        private static List<MobileParty> Commanders()
        {
            return IA.Safe("Cab.Commanders", () =>
            {
                var list = new List<MobileParty>();
                Hero p = IA.Player;
                if (p == null) return list;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp.LeaderHero == null) continue;
                    if (mp.LeaderHero == p) continue;
                    if (mp.StringId == null || !mp.StringId.StartsWith("ia_cmd_")) continue;
                    list.Add(mp);
                }
                return list;
            }, new List<MobileParty>());
        }

        private static MobileParty OrderTarget()
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string id = IA.GetMeta(p, "ordertarget");
            if (string.IsNullOrEmpty(id)) return null;
            foreach (MobileParty mp in Commanders()) if (mp.StringId == id) return mp;
            return null;
        }

        private static int TroopCount(MobileParty mp)
        {
            return IA.Safe("Cab.TroopCount", () => mp != null && mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0, 0);
        }

        private static string StanceText(MobileParty mp)
        {
            string s = IA.GetMeta(mp.LeaderHero, "stance");
            switch (s)
            {
                case "attack": return "奉诏进攻";
                case "defend": return "奉诏固守";
                case "raid": return "奉诏游击";
                default: return "自主行事";
            }
        }

        private static Settlement Nearest(MobileParty origin, Func<Settlement, bool> filter)
        {
            return IA.Safe("Cab.Nearest", () =>
            {
                Settlement best = null;
                float bestD = float.MaxValue;
                if (origin == null) return null;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    if (filter != null && !filter(s)) continue;
                    float d = origin.Position.Distance(s.Position);
                    if (d < bestD) { bestD = d; best = s; }
                }
                return best;
            }, null);
        }

        private void GiveOrder(string kind)
        {
            IA.Safe("Cab.GiveOrder", () =>
            {
                MobileParty mp = OrderTarget();
                Hero p = IA.Player;
                if (mp == null || mp.LeaderHero == null || p == null) { IA.Notify("受诏之将已不在。"); return; }
                Hero leader = mp.LeaderHero;
                IA.SetMeta(leader, "stance", kind);

                Kingdom k = IA.PlayerKingdom;
                try { mp.Ai.SetDoNotMakeNewDecisions(false); } catch { }

                switch (kind)
                {
                    case "attack":
                    {
                        Settlement target = Nearest(mp, s => k != null && s.MapFaction != null && k.IsAtWarWith(s.MapFaction));
                        if (target != null) { try { mp.SetMoveGoToSettlement(target, MobileParty.NavigationType.Default, false); } catch { } }
                        IA.Notify(NameOf(leader) + " 受诏：进军" + (target != null ? target.Name.ToString() : "敌境") + "。");
                        break;
                    }
                    case "defend":
                    {
                        Settlement home = Nearest(mp, s => s.OwnerClan == p.Clan || (k != null && s.MapFaction == k));
                        if (home != null) { try { mp.SetMoveGoToSettlement(home, MobileParty.NavigationType.Default, false); } catch { } }
                        IA.Notify(NameOf(leader) + " 受诏：回防" + (home != null ? home.Name.ToString() : "本境") + "。");
                        break;
                    }
                    case "raid":
                    {
                        Settlement target = Nearest(mp, s => k != null && s.MapFaction != null && k.IsAtWarWith(s.MapFaction));
                        if (target != null) { try { mp.SetMoveGoToSettlement(target, MobileParty.NavigationType.Default, false); } catch { } }
                        IA.Notify(NameOf(leader) + " 受诏：游击敌境，断其粮道。");
                        break;
                    }
                    default:
                        IA.Notify(NameOf(leader) + " 罢令：听其自主行事。");
                        break;
                }
                AddLedgerNote("军令 " + NameOf(leader) + " → " + kind);
            });
        }

        // ==================================================================
        // 账本
        // ==================================================================

        private static long Wallet()
        {
            Hero p = IA.Player;
            return p == null ? 0 : (long)p.Gold;
        }

        private static void AddLedgerNote(string note)
        {
            IA.Safe("Cab.LedgerNote", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                string raw = IA.GetMeta(p, "cabnotes") ?? "";
                var items = raw.Split('^').Where(x => !string.IsNullOrEmpty(x)).ToList();
                items.Insert(0, note);
                if (items.Count > 6) items = items.Take(6).ToList();
                IA.SetMeta(p, "cabnotes", string.Join("^", items.ToArray()));
            });
        }

        private static List<string> LedgerLines()
        {
            return IA.Safe("Cab.LedgerLines", () =>
            {
                var lines = new List<string>();
                Hero p = IA.Player;
                if (p == null) return lines;
                string raw = IA.GetMeta(p, "ledger") ?? "";
                var rows = raw.Split('^').Where(x => !string.IsNullOrEmpty(x)).ToList();
                int idx = 0;
                for (int i = rows.Count - 1; i >= 0 && idx < 7; i--, idx++)
                {
                    string[] f = rows[i].Split('|');
                    if (f.Length < 3) continue;
                    int day, inc, exp;
                    int.TryParse(f[0], out day); int.TryParse(f[1], out inc); int.TryParse(f[2], out exp);
                    lines.Add("第 " + day + " 日 ｜ 入 " + inc + " ｜ 出 " + exp + " ｜ 结余 " + (inc - exp));
                }
                string notes = IA.GetMeta(p, "cabnotes");
                if (!string.IsNullOrEmpty(notes))
                    lines.Add("近事：" + notes.Replace("^", " · "));
                if (rows.Count > 0)
                {
                    string[] last = rows[rows.Count - 1].Split('|');
                    int inc, exp;
                    int.TryParse(last.Length > 1 ? last[1] : "0", out inc);
                    int.TryParse(last.Length > 2 ? last[2] : "0", out exp);
                    lines.Add("国库现银 " + Wallet() + " 金 ｜ 昨日结余 " + (inc - exp));
                }
                return lines;
            }, new List<string>());
        }

        private static string MonthBalanceText()
        {
            return IA.Safe("Cab.MonthBalance", () =>
            {
                string raw = IA.GetMeta(IA.Player, "ledger") ?? "";
                var rows = raw.Split('^').Where(x => !string.IsNullOrEmpty(x)).ToList();
                if (rows.Count == 0) return "0";
                int sum = 0;
                foreach (string r in rows)
                {
                    string[] f = r.Split('|');
                    if (f.Length < 3) continue;
                    int inc, exp;
                    int.TryParse(f[1], out inc); int.TryParse(f[2], out exp);
                    sum += inc - exp;
                }
                return (sum >= 0 ? "+" : "") + sum;
            }, "0");
        }

        private static void AppendLedger(int income, int expense)
        {
            IA.Safe("Cab.AppendLedger", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int day = (int)CampaignTime.Now.ElapsedDaysUntilNow;
                string raw = IA.GetMeta(p, "ledger") ?? "";
                var rows = raw.Split('^').Where(x => !string.IsNullOrEmpty(x)).ToList();
                rows.Add(day + "|" + income + "|" + expense);
                if (rows.Count > 10) rows = rows.Skip(rows.Count - 10).ToList();
                IA.SetMeta(p, "ledger", string.Join("^", rows.ToArray()));
            });
        }

        // ==================================================================
        // 每日结算：六部实效 · 封地贡赋
        // ==================================================================

        private void OnDailyTick()
        {
            IA.Safe("Cab.DailyTick", () =>
            {
                // 六部实效与封地贡赋按日结算，重复触发会白刷金币。
                if (!IATick.OncePerDay("cabinet.daily")) return;
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                Kingdom k = p.Clan.Kingdom;
                if (k == null) return;

                int income = 0, expense = 0;
                // 尚书令在任时统摄六部，六部实效 ×1.5（三省制的实际收益）。
                float mult = IAInstitutionBehavior.SixBuMultiplier();

                // 户部进项
                if (BuHolder("hubu") != null) { int g = (int)(150 * mult); p.ChangeHeroGold(g); income += g; }

                // 礼部收心
                if (BuHolder("libu2") != null) AdjustMinxin(1);

                // 兵部募兵
                if (BuHolder("bingbu") != null && p.PartyBelongedTo != null && p.Clan.BasicTroop != null)
                {
                    IA.Safe("Cab.BingBu", () =>
                    {
                        p.PartyBelongedTo.AddElementToMemberRoster(p.Clan.BasicTroop, Math.Max(2, (int)(2 * mult)), false);
                    });
                }

                // 工部兴城
                if (BuHolder("gongbu") != null)
                {
                    IA.Safe("Cab.GongBu", () =>
                    {
                        foreach (Settlement s in p.Clan.Settlements)
                            if (s != null && s.Town != null) { s.Town.Prosperity += 2f * mult; break; }
                    });
                }

                // 刑部肃贪
                if (BuHolder("xingbu") != null && MBRandom.RandomFloat < 0.15f)
                {
                    IA.Safe("Cab.XingBu", () =>
                    {
                        foreach (Hero o in Officials())
                        {
                            if (!IA.HasFlag(o, "corrupt")) continue;
                            IA.SetFlag(o, "corrupt", false);
                            IA.SetMeta(o, "office2", "");
                            AddLedgerNote("刑部纠劾，罢" + NameOf(o));
                            IA.Notify("刑部纠劾：" + NameOf(o) + "贪墨，罢官夺职。");
                            break;
                        }
                    });
                }

                // 吏部考功：百官政绩 +1
                if (BuHolder("libu") != null)
                {
                    IA.Safe("Cab.LiBu", () =>
                    {
                        foreach (Hero o in Officials()) IA.SetInt(o, "gov", IA.GetInt(o, "gov") + 1);
                    });
                }

                // 封地贡赋：诸侯按封地繁荣纳贡
                IA.Safe("Cab.Tribute", () =>
                {
                    int tribute = 0;
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || !IA.IsAliveAndActive(h)) continue;
                        if (!IA.HasFlag(h, "vassal")) continue;
                        if (h.Clan == null) continue;
                        foreach (Settlement s in h.Clan.Settlements)
                        {
                            if (s == null || s.Town == null) continue;
                            tribute += Math.Max(5, (int)(s.Town.Prosperity * 0.02f));
                        }
                    }
                    if (tribute > 0)
                    {
                        p.ChangeHeroGold(tribute);
                        income += tribute;
                    }
                });

                // 俸禄支出（六部尚书）
                foreach (string key in BuKeys)
                {
                    Hero h = BuHolder(key);
                    if (h == null) continue;
                    int pay = 40;
                    if (Wallet() >= pay) p.ChangeHeroGold(-pay); else h.ChangeHeroGold(pay);
                    expense += pay;
                }

                AppendLedger(income, expense);

                // 每 30 日自动补缺六部（静默）
                int day = (int)CampaignTime.Now.ElapsedDaysUntilNow;
                if (day % 30 == 0) AutoFillBu(false);
            });
        }

        private static void AdjustMinxin(int delta)
        {
            IA.Safe("Cab.Minxin", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int cur = IA.GetInt(p, "minxin", 60);
                int next = Math.Max(0, Math.Min(100, cur + delta));
                IA.SetInt(p, "minxin", next);
            });
        }

        // ==================================================================
        // 工具
        // ==================================================================

        private static string NameOf(Hero h)
        {
            return IA.Safe("Cab.NameOf", () => (h != null && h.Name != null) ? h.Name.ToString() : "（无名）", "（无名）");
        }

        private static string ClanOf(Hero h)
        {
            return IA.Safe("Cab.ClanOf", () =>
            {
                if (h != null && h.Clan != null && h.Clan.Name != null) return h.Clan.Name.ToString();
                return "在野";
            }, "在野");
        }

        private static bool IsRuler()
        {
            return IA.Safe("Cab.IsRuler", () =>
            {
                Hero p = IA.Player;
                if (p == null) return false;
                if (p.Clan == null || p.Clan.Kingdom == null) return false;
                return p.Clan.Kingdom.RulingClan == p.Clan;
            }, false);
        }
    }
}
