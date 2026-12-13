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

                s.AddGameMenuOption("ia_cabinet", "ia_cab_aux", "招揽辅臣",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("Cab.toAux", () => { AutoAssignIdleAux(); IAMenu.Open("ia_aux_pick"); }), false, 1, false, null);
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
                s.AddGameMenuOption("ia_cabinet", "ia_cab_dx", "内阁学士",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("Cab.toDx", () => IAMenu.Open("ia_cab_dx")), false, 6, false, null);
                s.AddGameMenuOption("ia_cabinet", "ia_cab_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Cab.back", () => IAMenu.Open("ia_dynasty")), false, 99, false, null);

                // ---------- 内阁大学士 ----------
                s.AddGameMenu("ia_cab_dx", "内阁学士 · 票拟政务",
                    a => IAMenu.RefreshMenu("ia_cab_dx"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_dx_status", () =>
                {
                    int n = 0;
                    for (int i = 0; i < 4; i++) if (DxHolder(i) != null) n++;
                    return "大学士 " + n + "/4 · 首辅" +
                           (IAInstitutionBehavior.PostHolderOf("shoufu") != null ? "在任" : "缺");
                });
                s.AddGameMenuOption("ia_cab_dx", "ia_dx_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Dx.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < 4; i++)
                {
                    int idx = i;
                    string optId = "ia_dx_" + idx;
                    IAMenu.Text(optId, () =>
                    {
                        Hero h = DxHolder(idx);
                        return "大学士" + (idx + 1) + " " + (h != null ? NameOf(h) : "缺");
                    });
                    s.AddGameMenuOption("ia_cab_dx", optId, " ",
                        IAMenu.Cond(() => IA.Player != null),
                        IAMenu.Act("Dx.pick:" + idx, () =>
                        {
                            IA.SetMeta(IA.Player, "instpick_back", "ia_cab_dx");
                            IAInstitutionBehavior.BeginPick("daxue:" + idx);
                        }), false, 1 + idx, false, null);
                }

                s.AddGameMenuOption("ia_cab_dx", "ia_dx_rm", "罢免一员大学士",
                    IAMenu.Cond(() => true), IAMenu.Act("Dx.toRm", () => IAMenu.Open("ia_dx_rm")), false, 8, false, null);
                s.AddGameMenuOption("ia_cab_dx", "ia_dx_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Dx.back", () => IAMenu.Open("ia_cabinet")), false, 99, false, null);

                // 罢免大学士
                s.AddGameMenu("ia_dx_rm", "罢免大学士",
                    a => IAMenu.RefreshMenu("ia_dx_rm"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                for (int i = 0; i < 4; i++)
                {
                    int idx = i;
                    string optId = "ia_dxrm_" + idx;
                    IAMenu.Text(optId, () =>
                    {
                        Hero h = DxHolder(idx);
                        return "罢免·第" + (idx + 1) + "员：" + (h != null ? NameOf(h) : "（空缺）");
                    });
                    s.AddGameMenuOption("ia_dx_rm", optId, " ",
                        IAMenu.Cond(() => DxHolder(idx) != null),
                        IAMenu.Act("DxRm.fire:" + idx, () => { DismissDx(idx); IAMenu.Reopen("ia_dx_rm"); }), false, 1 + idx, false, null);
                }
                s.AddGameMenuOption("ia_dx_rm", "ia_dxrm_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("DxRm.back", () => IAMenu.Open("ia_cab_dx")), false, 99, false, null);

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
                        return "招揽" + t.Title + " " + AuxCost + "金 · 现存" + AuxOfType(t.Key).Count + "人";
                    });
                    s.AddGameMenuOption("ia_aux_pick", optId, " ",
                        IAMenu.Cond(() => CanRecruitAux()),
                        IAMenu.Act("Aux.recruit:" + AuxTypes[i].Key, () => RecruitAux(AuxTypes[idx].Key)), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_aux_list", () => AuxListLine());
                s.AddGameMenuOption("ia_aux_pick", "ia_aux_list", " ",
                    IAMenu.Cond(() => AuxListLine() != ""), IAMenu.Act("Aux.noop2", () => { }), false, 8, false, null);
                s.AddGameMenuOption("ia_aux_pick", "ia_aux_leave", "返回",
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
                            IA.SetMeta(IA.Player, "bumode", "s");
                            IAPick.SetPage("bupick", 0);
                            IAMenu.Open("ia_six_pick");
                        }), false, 1 + i, false, null);
                }

                // 侍郎（六部副贰）：全配 ×1.3，尚书缺位时侍郎代行 ×0.6。
                for (int i = 0; i < BuKeys.Length; i++)
                {
                    int idx = i;
                    string optId = "ia_sixf_" + BuKeys[i];
                    IAMenu.Text(optId, () =>
                    {
                        Hero h = BuFuHolder(BuKeys[idx]);
                        float m = BuMult(BuKeys[idx]);
                        string eff = m >= 1.3f ? "×1.3" : (m >= 0.9f ? "×1.0" : (m > 0f ? "代行×0.6" : "停摆"));
                        return BuNames[idx] + "侍郎 " + (h != null ? NameOf(h) : "缺") + " " + eff;
                    });
                    s.AddGameMenuOption("ia_six", optId, " ",
                        IAMenu.Cond(() => IsRuler()),
                        IAMenu.Act("SixF.pick:" + BuKeys[i], () =>
                        {
                            IA.SetMeta(IA.Player, "bupick", BuKeys[idx]);
                            IA.SetMeta(IA.Player, "bumode", "f");
                            IAPick.SetPage("bupick", 0);
                            IAMenu.Open("ia_six_pick");
                        }), false, 20 + i, false, null);
                }

                s.AddGameMenuOption("ia_six", "ia_six_auto", "按能力补授六部空缺",
                    IAMenu.Cond(() => IsRuler()),
                    IAMenu.ActPage("ia_six", "Six.auto", () => AutoFillBu(true)), false, 8, false, null);
                s.AddGameMenuOption("ia_six", "ia_six_leave", "返回",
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
                        return BuNameOf(bu) + (FuMode() ? "侍郎" : "尚书") + " · " +
                               IAPick.ScopeLabel(scope) + " " + total + "人 " +
                               (page + 1) + "/" + IAPick.PageCount(total);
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
                        List<Hero> list = ModePickList(PickBu());
                        int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        return IAPick.RelationTag(h, IA.Player) + "·" + NameOf(h) + " 拜" + BuNameOf(PickBu()) +
                               (FuMode() ? "侍郎" : "尚书") + "（爵" + IARanks.RankNameOf(h) +
                               " · 才干 " + BuScore(h, PickBu()) + " · " + ClanOf(h) + "）";
                    });
                    s.AddGameMenuOption("ia_six_pick", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = ModePickList(PickBu());
                            int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.Act("Six.appoint:" + i, () =>
                        {
                            List<Hero> list = ModePickList(PickBu());
                            int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count)
                            {
                                if (FuMode()) AppointBuFu(PickBu(), list[at]);
                                else AppointBu(PickBu(), list[at]);
                            }
                        }), false, i, false, null);
                }

                IAMenu.Text("ia_sixp_prev", () => "上一页");
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_prev", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = ModePickList(PickBu());
                        return IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count) > 0;
                    }),
                    IAMenu.ActPage("ia_six_pick", "Six.prev", () =>
                    {
                        int total = ModePickList(PickBu()).Count;
                        IAPick.SetPage("bupick", IAPick.ClampPage(IAPick.GetPage("bupick"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_sixp_next", () => "下一页");
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = ModePickList(PickBu());
                        int page = IAPick.ClampPage(IAPick.GetPage("bupick"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_six_pick", "Six.next", () =>
                    {
                        int total = ModePickList(PickBu()).Count;
                        IAPick.SetPage("bupick", IAPick.ClampPage(IAPick.GetPage("bupick"), total) + 1);
                    }), false, 10, false, null);

                IAMenu.Text("ia_sixp_hint", () => ModePickList(PickBu()).Count == 0
                    ? "此范围暂无可任之人。点上方「人选范围」切换，或先招揽辅臣。" : "");
                s.AddGameMenuOption("ia_six_pick", "ia_sixp_hint", " ",
                    IAMenu.Cond(() => ModePickList(PickBu()).Count == 0),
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
                        return "调遣 " + NameOf(mp.LeaderHero) + " 兵" + TroopCount(mp) + " " + StanceText(mp);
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
                s.AddGameMenuOption("ia_order", "ia_order_leave", "返回",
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

                s.AddGameMenuOption("ia_order_do", "ia_ord_attack", "急诏进兵",
                    IAMenu.Cond(() => OrderTarget() != null),
                    IAMenu.Act("Ord.attack", () => GiveOrder("attack")), false, 1, false, null);
                s.AddGameMenuOption("ia_order_do", "ia_ord_defend", "固守：回防最近本家城邑",
                    IAMenu.Cond(() => OrderTarget() != null),
                    IAMenu.Act("Ord.defend", () => GiveOrder("defend")), false, 2, false, null);
                s.AddGameMenuOption("ia_order_do", "ia_ord_raid", "游击袭扰",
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
                s.AddGameMenuOption("ia_ledger", "ia_led_leave", "返回",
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

        /// <summary>把尚无六部之职的辅臣补入空缺六部；满员则留给一键铨叙补其他朝职。</summary>
        private void AutoAssignIdleAux()
        {
            IA.Safe("Cab.AutoAssignIdleAux", () =>
            {
                foreach (Hero h in AllAux())
                {
                    if (string.IsNullOrEmpty(IA.GetMeta(h, "aux"))) continue;
                    if (!string.IsNullOrEmpty(BuOf(h))) continue;
                    string bestKey = null;
                    int bestScore = -1;
                    foreach (string k in BuKeys)
                    {
                        if (BuHolder(k) != null) continue;
                        int sc = BuScore(h, k);
                        if (sc > bestScore) { bestScore = sc; bestKey = k; }
                    }
                    if (!string.IsNullOrEmpty(bestKey))
                    {
                        AppointBu(bestKey, h, true);
                        IA.Log("Aux appointed: " + h.Name + " -> " + bestKey);
                    }
                }
            });
        }

        private static string SixStatusLine()
        {
            return IA.Safe("Cab.SixStatus", () =>
            {
                int filled = BuKeys.Count(k => BuHolder(k) != null);
                return "六部在任 " + filled + "/6 · 户金 礼心 兵募 工城 刑贪 吏考";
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
                IAHeroNames.Stamp(hero, full);   // 命名 + 名册同步 + cn 标志
                // 门客不是家人：只入伙伴名录，不进玩家宗族。
                try { AddCompanionAction.Apply(p.Clan, hero); } catch (Exception ex) { IA.LogException("Cab.AddCompanion", ex); }
                IAClan.MarkChenzi(hero);   // 2026-12-13：辅臣是臣子，不是酒馆伙伴
                ApplyAuxSkills(hero, t.Key);
                IA.SetMeta(hero, "aux", t.Key);
                IA.SetInt(hero, "merit", 30);
                IA.SetInt(hero, "gov", 8);

                // 入阁即授部：本型专部空缺先补；若专部已满，则择优补任一空缺六部。
                string post = t.Post;
                if (!string.IsNullOrEmpty(post) && BuHolder(post) == null)
                    AppointBu(post, hero, true);
                else
                {
                    string bestKey = null;
                    int bestScore = -1;
                    foreach (string k in BuKeys)
                    {
                        if (BuHolder(k) != null) continue;
                        int sc = BuScore(hero, k);
                        if (sc > bestScore) { bestScore = sc; bestKey = k; }
                    }
                    if (!string.IsNullOrEmpty(bestKey)) AppointBu(bestKey, hero, true);
                }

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

        /// <summary>取某部尚书（座师门生、部务等处需要）。</summary>
        internal static Hero HolderOfBu(string key) { return BuHolder(key); }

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

        private static bool FuMode()
        {
            return IA.GetMeta(IA.Player, "bumode") == "f";
        }

        private static List<Hero> ModePickList(string key)
        {
            return FuMode() ? BuFuPickList(key) : BuPickList(key);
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

                // 任官唯才，不设爵位门槛：爵位是恩荣，官职凭才干。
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
        // 侍郎（六部副贰）
        // ==================================================================

        private static Hero BuFuHolder(string key)
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string id = IA.GetMeta(p, "buz_" + key);
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        private static string BuFuOf(Hero h)
        {
            string v = IA.GetMeta(h, "buz");
            return Array.IndexOf(BuKeys, v) >= 0 ? v : "";
        }

        private void AppointBuFu(string key, Hero h)
        {
            IA.Safe("Cab.AppointBuFu", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                if (!IA.IsAliveAndActive(h)) { IA.Notify("此人已不在人世。"); return; }

                Hero old = BuFuHolder(key);
                if (old != null && old != h) IA.SetMeta(old, "buz", "");

                IA.SetMeta(p, "buz_" + key, h.StringId ?? "");
                IA.SetMeta(h, "buz", key);
                IAPick.Invalidate();
                IA.Notify("诏拜" + NameOf(h) + "为" + BuNameOf(key) + "侍郎。");
                IA.Log("BuFu appointed " + NameOf(h) + " -> " + key);
            });
        }

        private static List<Hero> BuFuPickList(string key)
        {
            string scope = IAPick.GetScope("bupick");
            return IAPick.Cached("bufu|" + key + "|" + scope, () =>
            {
                var pool = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return pool;
                foreach (Hero h in EligiblePool(p))
                {
                    if (BuOf(h) == key || BuFuOf(h) == key) continue;   // 已在此部
                    if (!string.IsNullOrEmpty(BuOf(h)) || !string.IsNullOrEmpty(BuFuOf(h))) continue; // 一人一职
                    pool.Add(h);
                }
                pool.Sort((a, b) => BuScore(b, key).CompareTo(BuScore(a, key)));
                return IAPick.Filter(pool, scope, p);
            });
        }

        /// <summary>某部实效乘数：尚书+侍郎全 ×1.3；尚书缺、侍郎代行 ×0.6；仅尚书 ×1；全缺 ×0。</summary>
        private static float BuMult(string key)
        {
            Hero sh = BuHolder(key);
            Hero fz = BuFuHolder(key);
            if (sh != null && fz != null) return 1.3f;
            if (sh == null && fz != null) return 0.6f;
            if (sh != null) return 1f;
            return 0f;
        }

        // ==================================================================
        // 内阁大学士（4 员）
        // ==================================================================

        internal static Hero DxHolder(int idx)
        {
            return IA.Safe("Cab.DxHolder", () =>
            {
                if (idx < 0 || idx > 3) return null;
                Hero p = IA.Player;
                if (p == null) return null;
                string id = IA.GetMeta(p, "post_daxue" + idx);
                if (string.IsNullOrEmpty(id)) return null;
                Hero h = Hero.Find(id);
                return IA.IsAliveAndActive(h) ? h : null;
            }, null);
        }

        private static void DismissDx(int idx)
        {
            IA.Safe("Cab.DismissDx", () =>
            {
                Hero h = DxHolder(idx);
                if (h == null) { IA.Notify("此员大学士本就空缺。"); return; }
                IA.SetMeta(IA.Player, "post_daxue" + idx, "");
                IA.Notify("罢 " + NameOf(h) + " 大学士，赐金放还。");
                IA.Log("DaXueShi dismissed slot " + idx + ": " + NameOf(h));
            });
        }

        // ==================================================================
        // 纠劾 / 剥夺官职
        // ==================================================================

        /// <summary>纠劾一名贪墨官员并剥夺其一切官职（含三省六部/侍郎/大学士挂名）。</summary>
        private static void ImpeachCorrupt(string dept)
        {
            IA.Safe("Cab.ImpeachCorrupt", () =>
            {
                foreach (Hero o in Officials())
                {
                    if (!IA.HasFlag(o, "corrupt")) continue;
                    IA.SetFlag(o, "corrupt", false);
                    StripAllPosts(o);
                    AddLedgerNote(dept + "纠劾，罢" + NameOf(o));
                    IA.Notify(dept + "纠劾：" + NameOf(o) + "贪墨，罢官夺职。");
                    break;
                }
            });
        }

        /// <summary>
        /// 剥夺某人的**全部**官职标记——枚举所有可能的键一次性清除。
        ///
        /// 本函数是官职剥离的**唯一真相源**。旧版 StripAllPosts / StripOffice / StripPosts
        /// / VacatePost / Suppress 各自维护不同的键集合，导致"罢官了但还占俸禄"这种脏状态。
        /// 所有"剥去全部官职"的调用路径都应该走这里。
        ///
        /// 人物侧清除清单：
        ///   office2, offcivil, instpost, bu, buz, dep, jd, jy,
        ///   xunfu, xunfucarr, xunfuday, kcf, kcarr, kcg, kcneg,
        ///   zgrole, zgplace, zgday, zgcarr
        /// 玩家侧清除清单（凡值等于 h.StringId 的键）：
        ///   三省: post_zhongshu/menxia/shangshu
        ///   首辅/御史: post_shoufu, post_yushi
        ///   大学士: post_daxue0..3
        ///   六部: bu_*/buz_*（全部 6 部）
        ///   三师: post_taishi/taifu/taibao
        ///   九卿: post_taichang/zongzheng/guanglu/weiwei/taipu/dali/honglu/sinong/taifusi
        ///   节度使: post_jd0..2, post_jdfu0..2, post_jdpg0..2
        ///   锦衣卫: post_jy
        ///   巡抚: xunfu_*（按行省）
        ///   太守: jx_*（按郡）
        ///   枢密/殿前: post_shumi, post_dianqian
        /// </summary>
        internal static void StripAllOfficials(Hero h)
        {
            IA.Safe("Cab.StripAllOfficials", () =>
            {
                if (h == null) return;
                // 记录此人原本是否真有官职：无职可夺的例行清理不必刷日志。
                bool hadPost =
                    !string.IsNullOrEmpty(IA.GetMeta(h, "office2")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "offcivil")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "bu")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "buz")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "dep")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "kcf")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "jd")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "jy")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"));
                // 军职也要走统一出口：先按 jzpow 扣回授职所加权望并清掉军阶，
                // 否则经考成/夺官罢免的人权望虚高、军阶残留在册。
                IA.Safe("StripAll.junzhi", () => { if (IAJunZhi.LevelOf(h) > 0) IAJunZhi.Strip(h); });
                // 同时收回其城镇知事席位，避免去职后仍挂着 C 级 Governor 权限。
                IA.Safe("StripAll.governor", () =>
                {
                    try { if (h.GovernorOf != null) ChangeGovernorAction.RemoveGovernorOf(h); } catch { }
                });
                Hero p = IA.Player;
                string hid = h.StringId ?? "";

                // ===== 人物侧 =====
                IA.SetMeta(h, "office2", "");
                IA.SetMeta(h, "offcivil", "");
                IA.SetMeta(h, "instpost", "");
                IA.SetMeta(h, "bu", "");
                IA.SetMeta(h, "buz", "");
                IA.SetMeta(h, "dep", "");
                IA.SetMeta(h, "jd", "");
                IA.SetMeta(h, "jdfu", "");
                IA.SetMeta(h, "jdpg", "");
                IA.SetMeta(h, "jy", "");
                IA.SetMeta(h, "xunfu", "");
                IA.SetMeta(h, "xunfucarr", "");
                IA.SetMeta(h, "xunfuday", "");
                IA.SetMeta(h, "kcf", "");
                IA.SetMeta(h, "kcarr", "");
                IA.SetMeta(h, "kcg", "");
                IA.SetInt(h, "kcneg", 0);
                IA.SetMeta(h, "zgrole", "");
                IA.SetMeta(h, "zgplace", "");
                IA.SetMeta(h, "zgday", "");
                IA.SetMeta(h, "zgcarr", "");

                if (p == null || hid.Length == 0) return;

                // ===== 玩家侧 =====
                foreach (string k in IAInstitutionBehavior.SSKeys) ClearPostKey(p, "post_" + k, hid);
                ClearPostKey(p, "post_shoufu", hid);
                ClearPostKey(p, "post_yushi", hid);
                for (int i = 0; i < 4; i++) ClearPostKey(p, "post_daxue" + i, hid);
                foreach (string k in BuKeys) { ClearPostKey(p, "bu_" + k, hid); ClearPostKey(p, "buz_" + k, hid); }
                // 节度使三档
                for (int i = 0; i < 3; i++)
                {
                    ClearPostKey(p, "post_jd" + i, hid);
                    ClearPostKey(p, "post_jdfu" + i, hid);
                    ClearPostKey(p, "post_jdpg" + i, hid);
                }
                ClearPostKey(p, "post_jy", hid);
                ClearPostKey(p, "post_shumi", hid);
                ClearPostKey(p, "post_dianqian", hid);
                IASanGong.StripPlayerKeys(p, hid);

                // 巡抚 / 太守：遍历全部行省/郡清除
                IA.Safe("StripAll.loopSettlements", () =>
                {
                    // 巡抚用行省 StringId 作后缀
                    foreach (var pv in IAProvinces.All())
                    {
                        string capId = pv.Capital != null ? (pv.Capital.StringId ?? "") : "";
                        if (string.IsNullOrEmpty(capId)) continue;
                        ClearPostKey(p, "xunfu_" + capId, hid);
                    }
                    // 太守用郡 StringId 作后缀
                    foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                    {
                        if (st == null) continue;
                        string sid = st.StringId ?? "";
                        if (string.IsNullOrEmpty(sid)) continue;
                        ClearPostKey(p, "jx_" + sid, hid);
                    }
                });

                IAPick.Invalidate();
                if (hadPost) IA.Log("StripAllOfficials: " + IARanks.Name(h));
            });
        }

        /// <summary>剥夺某人的全部官职标记（旧版入口，转发到 StripAllOfficials 保持兼容）。</summary>
        internal static void StripAllPosts(Hero h)
        {
            StripAllOfficials(h);
        }

        private static void ClearPostKey(Hero p, string key, string heroId)
        {
            string v = IA.GetMeta(p, key);
            if (!string.IsNullOrEmpty(v) && v == heroId) IA.SetMeta(p, key, "");
        }

        /// <summary>发一人俸禄：从玩家私库扣除、实发到官；国库不足则欠俸（不造钱）。返回实付数。</summary>
        private static int PaySalary(Hero h, int pay, Hero payer)
        {
            return IA.Safe("Cab.PaySalary", () =>
            {
                if (h == null || pay <= 0 || payer == null) return 0;
                if (payer.Gold < pay) { IA.SetMeta(payer, "qianfu_note", "1"); return 0; }
                payer.ChangeHeroGold(-pay);
                h.ChangeHeroGold(pay);
                return pay;
            }, 0);
        }

        private static int PaySalaries(Hero p, Hero yushi)
        {
            return IA.Safe("Cab.PaySalaries", () =>
            {
                // 欠俸标志改由 IABudget.BeginDay 在日界重置，此处不再清除
                // （否则内阁发薪晚于 Dynasty 时会把当天的欠俸状态抹掉）。
                int total = 0;
                total += PaySalary(IAInstitutionBehavior.PostHolderOf("shoufu"), 100, p);
                total += PaySalary(yushi, 80, p);
                foreach (string key in BuKeys)
                {
                    total += PaySalary(BuHolder(key), 40, p);
                    total += PaySalary(BuFuHolder(key), 20, p);
                }
                for (int i = 0; i < 4; i++) total += PaySalary(DxHolder(i), 60, p);
                total += IASanGong.PayAll(p);       // 三师 100/日 · 九卿 40/日
                if (IA.GetMeta(p, "qianfu_note") == "1" && IATick.Throttle("cab.qianfu", 6f))
                    IA.Notify("国库空虚，百官欠俸一日。");
                return total;
            }, 0);
        }

        /// <summary>
        /// 此人的俸禄是否已由内阁 PaySalaries 覆盖（首辅/御史/六部尚书侍郎/大学士/三师九卿）。
        /// Dynasty 日结按 office2 普发俸禄前必须先查这里，否则同一官员一天领两份俸。
        /// </summary>
        internal static bool IsCabinetSalaried(Hero h)
        {
            return IA.Safe("Cab.IsSalaried", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return false;
                string hid = h.StringId ?? "";
                if (hid.Length == 0) return false;
                if (IA.GetMeta(p, "post_shoufu") == hid || IA.GetMeta(p, "post_yushi") == hid) return true;
                foreach (string key in BuKeys)
                    if (IA.GetMeta(p, "bu_" + key) == hid || IA.GetMeta(p, "buz_" + key) == hid) return true;
                for (int i = 0; i < 4; i++) if (IA.GetMeta(p, "post_daxue" + i) == hid) return true;
                string[] sg =
                {
                    "post_taishi", "post_taifu", "post_taibao",
                    "post_taichang", "post_zongzheng", "post_guanglu", "post_weiwei",
                    "post_taipu", "post_dali", "post_honglu", "post_sinong", "post_taifusi"
                };
                foreach (string k in sg) if (IA.GetMeta(p, k) == hid) return true;
                return false;
            }, false);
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
                // 岁末考课一年一次：旧版按钮可以连点，一天把半个朝廷提成丞相。
                int today = IATick.Today;
                int last = IA.GetInt(p, "cab_review_day", -10000);
                if (today - last < 300)
                {
                    IA.Notify("岁末考课一年一举，下次尚需 " + (300 - (today - last)) + " 日。");
                    return;
                }
                IA.SetInt(p, "cab_review_day", today);

                int promoted = 0, demoted = 0, fired = 0;
                // 首辅/三师/九卿等有具体官职者由各自体系管理，不参与普升。
                var named = new HashSet<string>();
                try
                {
                    foreach (var kv in IA.ReadMeta(p))
                    {
                        if (kv.Key != null && (kv.Key.StartsWith("post_", StringComparison.Ordinal) ||
                                               kv.Key.StartsWith("bu_", StringComparison.Ordinal) ||
                                               kv.Key.StartsWith("buz_", StringComparison.Ordinal)) &&
                            !string.IsNullOrEmpty(kv.Value)) named.Add(kv.Value);
                    }
                }
                catch { }
                foreach (Hero h in Officials())
                {
                    IA.Safe("Cab.ReviewOne", () =>
                    {
                        int rank; int.TryParse(IA.GetMeta(h, "office2") ?? "-1", out rank);
                        if (rank < 0 || named.Contains(h.StringId ?? "")) return;
                        // 只在本国官员中考课；别国领主即便带着 office2 也不归朕黜陟。
                        if (h.Clan == null || h.Clan.Kingdom != IA.PlayerKingdom) return;
                        bool civil = IA.GetMeta(h, "offcivil") == "1";
                        int gov = IA.GetInt(h, "gov");
                        bool corrupt = IA.HasFlag(h, "corrupt");

                        if (corrupt)
                        {
                            // 只清 office2 会留下 kcf/dep/offcivil/bu 等残键：
                            // 人已罢官，席位却仍被占着，考成补员永远补不上。走统一出口全清。
                            StripAllOfficials(h);
                            IA.SetFlag(h, "corrupt", false);
                            fired++;
                            return;
                        }
                        if (gov >= 60 && rank > 0 && rank < 4)
                        {
                            int next = rank - 1;
                            // 员额制：左/右丞相各一，超员者宁可留任原阶也不滥授。
                            if (ImperialDynastyBehavior.FreeSlots(civil, next) <= 0) return;
                            // 一年只升一阶，杜绝「一次考课连升数品」。
                            IA.SetMeta(h, "office2", next.ToString());
                            IA.SetInt(h, "gov", gov - 40);
                            promoted++;
                        }
                        else if (gov < 8 && rank < (civil ? 2 : 1))
                        {
                            // 2026-12-13 工单G：降职流入的下一档也要看员额，否则"贬进超额档
                            // → 次日 Normalize 罢免 → 再补"空转。无空额则留任原阶（政绩惩罚已生效）。
                            if (ImperialDynastyBehavior.FreeSlots(civil, rank + 1) <= 0) return;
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

        /// <summary>
        /// 每日自愈：只清「已经没有任何实职标记、却残留任所/任命键」的幽灵。
        ///
        /// 旧版判据是「office2 空 + 任一职位键非空」，实测一档就误伤 1220 人：
        /// 郡丞/县丞按设计写 dep + 空 office2（IAKaoCheng.AssignSeat），
        /// 职官志京官只写 zgrole（IAOfficials.Assign），六部/巡抚/军职同理。
        /// 这些都不是幽灵。真正要清的是既无 office2、也无 offcivil/dep/zgrole 等
        /// 任何实职标记、只剩 kcf/kcarr 残键的人（实测 1017 人）。
        /// 清残键不走 StripAllOfficials：那是罢官出口，会连带剥军阶与总督，
        /// 对「本就无官」的残键属于误伤。
        /// </summary>
        private static void RepairOrphanOffices()
        {
            IA.Safe("Cab.RepairOrphans", () =>
            {
                int n = 0;
                Hero p = IA.Player;
                // 玩家侧任命键（post_/bu_/buz_/xunfu_/jx_）的值是英雄 StringId。
                // 预先按值建索引，避免对全图英雄逐个线性扫玩家表。
                var appointed = new List<KeyValuePair<string, string>>();
                if (p != null)
                {
                    foreach (var kv in IA.ReadMeta(p))
                    {
                        string k = kv.Key ?? "";
                        string v = kv.Value ?? "";
                        if (v.Length == 0) continue;
                        if (k.StartsWith("post_", StringComparison.Ordinal) ||
                            k.StartsWith("bu_", StringComparison.Ordinal) ||
                            k.StartsWith("buz_", StringComparison.Ordinal) ||
                            k.StartsWith("xunfu_", StringComparison.Ordinal) ||
                            k.StartsWith("jx_", StringComparison.Ordinal)) appointed.Add(kv);
                    }
                }
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "office2"))) continue;
                    // 以下任何一个键非空，都说明当事人仍有实职，只是不靠 office2 表达。
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "offcivil"))) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "dep"))) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"))) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) ||
                        !string.IsNullOrEmpty(IA.GetMeta(h, "buz"))) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "instpost"))) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "jd")) ||
                        !string.IsNullOrEmpty(IA.GetMeta(h, "jy"))) continue;
                    if (!string.IsNullOrEmpty(IAOfficials.RoleOf(h))) continue;
                    // 藩王爵职记在 feoff/vassal 上，与 office2 无关。
                    if (IA.HasFlag(h, "vassal") || !string.IsNullOrEmpty(IA.GetMeta(h, "feoff"))) continue;

                    string hid = h.StringId ?? "";
                    bool orphan = !string.IsNullOrEmpty(IA.GetMeta(h, "kcf")) ||
                                  !string.IsNullOrEmpty(IA.GetMeta(h, "kcarr"));
                    if (!orphan && hid.Length > 0)
                        foreach (var kv in appointed) if (kv.Value == hid) { orphan = true; break; }
                    if (!orphan) continue;

                    // 只摘任所残键，保留军阶/总督/人物关系。
                    IA.SetMeta(h, "kcf", "");
                    IA.SetMeta(h, "kcarr", "");
                    IA.SetMeta(h, "kcg", "");
                    IA.SetInt(h, "kcneg", 0);
                    if (p != null && hid.Length > 0)
                        foreach (var kv in appointed)
                            if (kv.Value == hid) ClearPostKey(p, kv.Key, hid);
                    n++;
                }
                if (n > 0)
                {
                    IAPick.Invalidate();
                    IA.Log("RepairOrphanOffices: cleaned " + n);
                }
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
                        // 游击与进攻分道：游击专掠敌境乡野村落，断其粮饷，不碰坚城。
                        Settlement target = Nearest(mp, s => k != null && s.MapFaction != null &&
                                                             s.Village != null && k.IsAtWarWith(s.MapFaction));
                        if (target != null)
                        {
                            bool moved = false;
                            try { mp.SetMoveRaidSettlement(target, MobileParty.NavigationType.Default, false); moved = true; } catch { }
                            if (!moved) { try { mp.SetMoveGoToSettlement(target, MobileParty.NavigationType.Default, false); } catch { } }
                        }
                        IA.Notify(NameOf(leader) + " 受诏：游击敌境" + (target != null ? target.Name.ToString() : "") + "，断其粮道。");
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
                int day = IATick.Today;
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
                // 度支总账与王国无关：先归档昨日、重置欠俸标志，再判断是否君主。
                // 旧版把 BeginDay 放在王国门槛之后，一旦失国，总账与欠俸标志就永久停摆。
                IABudget.BeginDay();
                // 清理「品级已空、职位键还在」的幽灵官：多条路径只清 office2，
                // 会留下 kcf/dep/xunfu/bu 等键占着席位，考成补员永远补不上。
                RepairOrphanOffices();
                Kingdom k = p.Clan.Kingdom;
                if (k == null) return;
                // 与朝堂菜单同一门槛：非该国君主不得在后台领六部实效与百官俸禄。
                if (k.RulingClan != p.Clan) return;
                AutoAssignIdleAux();

                int income = 0, expense = 0;
                // 尚书令在任时统摄六部，六部实效 ×1.5；首辅在任再 ×1.15（三省制的实际收益）。
                float mult = IAInstitutionBehavior.SixBuMultiplier();
                Hero ys = IAInstitutionBehavior.PostHolderOf("yushi");

                // 户部进项（侍郎全配 ×1.3；尚书缺、侍郎代行 ×0.6）
                float bm = BuMult("hubu");
                if (bm > 0) { int g = (int)(150 * mult * bm); p.ChangeHeroGold(g); income += g; IABudget.Add("hubu", g); }

                // 礼部收心
                bm = BuMult("libu2");
                if (bm > 0) AdjustMinxin(bm >= 1.3f ? 2 : 1);

                // 兵部募兵：不再往玩家队伍空投兵员，改拨京师守军（受守军上限约束）
                bm = BuMult("bingbu");
                if (bm > 0)
                {
                    IA.Safe("Cab.BingBu", () =>
                    {
                        IADuty.AddGarrison(IAOfficials.Capital(), Math.Max(2, (int)(2 * mult * bm)));
                    });
                }

                // 工部兴城
                bm = BuMult("gongbu");
                if (bm > 0)
                {
                    IA.Safe("Cab.GongBu", () =>
                    {
                        foreach (Settlement s in p.Clan.Settlements)
                            if (s != null && s.Town != null) { s.Town.Prosperity += 2f * mult * bm; break; }
                    });
                }

                // 刑部肃贪（侍郎全配概率更高；御史大夫在任再 +10%）
                bm = BuMult("xingbu");
                float xChance = 0.15f * bm + (ys != null ? 0.10f : 0f);
                if (bm > 0 && MBRandom.RandomFloat < xChance) ImpeachCorrupt("刑部");

                // 御史台自劾：御史大夫在任，每日一成概率再纠劾一名贪官。
                if (ys != null && MBRandom.RandomFloat < 0.10f) ImpeachCorrupt("御史台");

                // 吏部考功：百官政绩 +1（侍郎全配 +2）
                bm = BuMult("libu");
                if (bm > 0)
                {
                    IA.Safe("Cab.LiBu", () =>
                    {
                        int add = bm >= 1.3f ? 2 : 1;
                        foreach (Hero o in Officials()) IA.SetInt(o, "gov", IA.GetInt(o, "gov") + add);
                    });
                }

                // 内阁大学士：每员每日 15% 概率免费票拟一诏（首辅在任方可）。
                IA.Safe("Cab.DaXueShi", () =>
                {
                    for (int i = 0; i < 4; i++)
                    {
                        Hero dx = DxHolder(i);
                        if (dx == null) continue;
                        if (MBRandom.RandomFloat < 0.15f && IAInstitutionBehavior.AutoDraftOnce())
                        {
                            IA.Notify("大学士" + NameOf(dx) + "票拟一诏，待御笔批红。");
                            break;
                        }
                    }
                });

                // 封地贡赋：诸侯按封地繁荣纳贡
                IA.Safe("Cab.Tribute", () =>
                {
                    int tribute = 0;
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || !IA.IsAliveAndActive(h)) continue;
                        if (!IA.HasFlag(h, "vassal")) continue;
                        if (h.Clan == null) continue;
                        int own = 0;
                        foreach (Settlement s in h.Clan.Settlements)
                        {
                            if (s == null || s.Town == null) continue;
                            own += Math.Max(5, (int)(s.Town.Prosperity * 0.02f));
                        }
                        // 贡赋取自藩王家财：有多少纳多少，穷藩欠贡，不再凭空造钱。
                        if (own <= 0) continue;
                        int paid = Math.Min(own, Math.Max(0, h.Gold));
                        if (paid > 0)
                        {
                            h.ChangeHeroGold(-paid);
                            tribute += paid;
                        }
                    }
                    if (tribute > 0)
                    {
                        p.ChangeHeroGold(tribute);
                        income += tribute;
                        IABudget.Set("tribute", tribute);
                    }
                });

                // 俸禄支出：六部尚书 40 · 侍郎 20 · 首辅 100 · 御史大夫 80 · 大学士 60。
                // 俸禄实发到官（旧版国库不足时凭空造钱；现改为欠俸一日，不发给）。
                expense += PaySalaries(p, ys);
                // 用 Add 而非 Set：Dynasty 的百官俸禄（按 office2 普发）在它之前已 Add 过一笔，
                // 此处 Set 会把那笔直接覆盖掉——钱确实扣了，度支账本却少记一份。
                IABudget.Add("salary", expense);
                if (!string.IsNullOrEmpty(IA.GetMeta(p, "post_jy"))) IABudget.Set("jy", 20);

                // 六部部务（工程推进 / 盐铁 / 牧监）、后宫（用度 / 分娩 / 事件）、师门（结党之患）
                IABuWu.OnDaily();
                IAHarem.OnDaily();
                IAMendi.OnDaily();
                IADuty.OnDaily();

                AppendLedger(income, expense);

                // 每 30 日自动补缺六部（静默）
                int day = (int)CampaignTime.Now.ElapsedDaysUntilNow;
                if (day % 30 == 0) AutoFillBu(false);
            });
        }

        internal static void AdjustMinxin(int delta)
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
