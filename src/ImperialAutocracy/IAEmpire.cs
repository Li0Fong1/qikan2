using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 帝国总览：一屏看清国情，并从这一屏直达各司。
    ///
    /// 为什么需要：本 Mod 至今已有近八十个菜单（三省六部、军府、枢密院、锦衣卫、
    /// 考成、科举、爵位、后宫、党争……），各系统各自开菜单，玩家进据点只能看到
    /// 「王庭朝政」那一扇门，进了之后还要记得每个子系统藏在哪一层；一旦缺官、
    /// 欠俸、有灾、有奏折压着，也没有任何地方集中提示。这里把「看」和「去」合成一处：
    /// 上半屏是国情与待办，下半屏是去各司的直通车。
    ///
    /// 全部只读，不写任何状态（写状态一律在各自系统里做），因此可以每 0.3 秒刷新。
    /// </summary>
    internal static class IAEmpire
    {
        internal const string MenuId = "ia_empire";
        internal const string HubId = "ia_neiting";

        internal static void Register(CampaignGameStarter starter)
        {
            IA.Safe("Empire.Register", () =>
            {
                starter.AddGameMenu(MenuId, "帝国总览 · 一屏知天下",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                // ---------- 四行国情 ----------
                AddRow(starter, "ia_emp_status", 0, () => StatusLine());
                AddRow(starter, "ia_emp_court", 1, () => CourtLine());
                AddRow(starter, "ia_emp_army", 2, () => ArmyLine());

                // ---------- 待办直接可点，点了就跳去该办的页面 ----------
                for (int i = 0; i < 3; i++)
                {
                    int idx = i;
                    string oid = "ia_emp_todo" + i;
                    IAMenu.Text(oid, () => TodoLabel(idx));
                    starter.AddGameMenuOption(MenuId, oid, " ",
                        IAMenu.Cond(() => IA.Player != null && TodoLabel(idx).Length > 0),
                        IAMenu.Act("Empire.todo." + idx, () =>
                        {
                            string target = TodoTarget(idx);
                            if (!string.IsNullOrEmpty(target) && IAMenu.GetMenu(target) != null) IAMenu.Open(target);
                        }), false, 3 + i, false, null);
                }

                // ---------- 直达各司 ----------
                Nav(starter, "ia_emp_nav_dyn", "国祚社稷", "ia_dynasty", 10);
                Nav(starter, "ia_emp_nav_inst", "朝廷制度", "ia_inst", 11);
                Nav(starter, "ia_emp_nav_court", "朝会御览", "ia_congress", 12);
                Nav(starter, "ia_emp_nav_cab", "内阁六部", "ia_cabinet", 13);
                Nav(starter, "ia_emp_nav_mil", "军府", "ia_mil", 14);
                Nav(starter, "ia_emp_nav_mobil", "调兵遣将", "ia_mobil", 15);
                Nav(starter, "ia_emp_nav_kao", "考成法", "ia_kao", 16);
                Nav(starter, "ia_emp_nav_pol", "朝堂党争", "ia_pol", 17);
                Nav(starter, "ia_emp_nav_jy", "锦衣卫", "ia_jy", 18);
                Nav(starter, "ia_emp_nav_rank", "爵位与百官", "ia_rank", 19);
                // 新增各司一律收进「内廷庶务」：游戏菜单面板最多铺 18 行，平铺会把
                // 后宫/师门/度支连同「返回」一起挤出面板（实测），故此处只留一个入口。
                Nav(starter, "ia_emp_nav_extra", "内廷庶务 · 部务 后宫 师门 度支 指引", HubId, 22);
                RegisterHub(starter);

                starter.AddGameMenuOption(MenuId, "ia_emp_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Empire.leave", () => IAMenu.SettlementBack()),
                    true, 99, false, null);
            });
        }

        /// <summary>内廷庶务：部务 / 后宫 / 师门 / 度支四处的汇集入口。</summary>
        private static void RegisterHub(CampaignGameStarter starter)
        {
            IA.Safe("Empire.Hub", () =>
            {
                starter.AddGameMenu(HubId, "内廷庶务 · 部务 · 后宫 · 师门 · 度支",
                    a => IAMenu.RefreshMenu(HubId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_hub_tip", () => HubTip());
                starter.AddGameMenuOption(HubId, "ia_hub_tip", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Hub.noop", () => { }), false, 0, false, null);

                NavIn(starter, HubId, "ia_hub_bu", "六部部务", "ia_bu", 10);
                NavIn(starter, HubId, "ia_hub_duty", "百官履职", IADuty.MenuId, 11);
                NavIn(starter, HubId, "ia_hub_offices", "职官志", IAOfficials.MenuId, 12);
                NavIn(starter, HubId, "ia_hub_prov", "节度使领", IAProvinces.MenuId, 13);
                NavIn(starter, HubId, "ia_hub_harem", "后宫", "ia_harem", 14);
                NavIn(starter, HubId, "ia_hub_mendi", "师门", "ia_mendi", 15);
                NavIn(starter, HubId, "ia_hub_budget", "度支总账", "ia_budget", 16);
                NavIn(starter, HubId, "ia_hub_guide", "御前指引", "ia_guide", 17);
                NavIn(starter, HubId, "ia_hub_power", "御用天资", "ia_power", 18);
                NavIn(starter, HubId, "ia_hub_foreign", "鸿胪寺", "ia_foreign", 19);
                NavIn(starter, HubId, "ia_hub_annals", "太史馆", "ia_annals", 20);

                starter.AddGameMenuOption(HubId, "ia_hub_back", "返回帝国总览",
                    IAMenu.Cond(() => true), IAMenu.Act("Hub.back", () => IAMenu.Open(MenuId)),
                    true, 99, false, null);
            });
        }

        private static string HubTip()
        {
            return IA.Safe("Empire.HubTip", () =>
            {
                if (IA.Player == null) return "";
                return "六部部务 ｜ 后宫 " + IAHarem.Roster().Count + " 人 ｜ 师门 " + IAMendi.Masters().Count +
                       " 座师 ｜ " + IABudget.BalanceLine();
            }, "");
        }


        /// <summary>只读展示行：不可点，仅提供文字。</summary>
        private static void AddRow(CampaignGameStarter starter, string optId, int order, Func<string> text)
        {
            IAMenu.Text(optId, text);
            starter.AddGameMenuOption(MenuId, optId, " ",
                IAMenu.Cond(() => IA.Player != null && !string.IsNullOrEmpty(text())),
                IAMenu.Act("Empire.noop." + optId, () => { }), false, order, false, null);
        }

        private static void Nav(CampaignGameStarter starter, string optId, string label, string target, int order)
        {
            NavIn(starter, MenuId, optId, label, target, order);
        }

        /// <summary>往任意菜单挂一个「去往某司」的行。</summary>
        private static void NavIn(CampaignGameStarter starter, string menuId, string optId, string label,
                                  string target, int order)
        {
            starter.AddGameMenuOption(menuId, optId, label,
                IAMenu.Cond(() => IA.Player != null && IAMenu.GetMenu(target) != null),
                IAMenu.Act("Empire.nav." + target, () => IAMenu.Open(target)), false, order, false, null);
        }

        // ==================================================================
        // 国情各行
        // ==================================================================

        /// <summary>「天祐三年 · 开国县公 · 中书令 · 军功 12613 · 国库 20700 · 民心 100/100 · 皇权 42」</summary>
        internal static string StatusLine()
        {
            return IA.Safe("Empire.Status", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                string era = "";
                try { era = ImperialDynastyBehavior.EraText(); } catch { }
                string rank = IARanks.Name(p);
                string post = PostText(p);
                int merit = IA.GetInt(p, "merit");
                int xun = IA.GetInt(p, "xun");
                int gold = ImperialDynastyBehavior.Treasury;
                int minxin = ImperialDynastyBehavior.PublicSupport;
                var sb = new System.Text.StringBuilder();
                if (!string.IsNullOrEmpty(era)) sb.Append(era).Append(" ｜ ");
                sb.Append("爵 ").Append(rank);
                if (!string.IsNullOrEmpty(post)) sb.Append(" ｜ 职 ").Append(post);
                sb.Append(" ｜ 军功 ").Append(merit).Append(" / 勋 ").Append(xun);
                sb.Append('\n').Append("国库 ").Append(gold).Append(" 金 ｜ 民心 ").Append(minxin).Append("/100");
                return sb.ToString();
            }, "");
        }

        /// <summary>「三省 3/3 · 六部 6/6 · 大学士 2/4 · 台谏在任 · 待批诏书 1」</summary>
        internal static string CourtLine()
        {
            return IA.Safe("Empire.Court", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                int ss = 0, ssCap = 3;
                foreach (string k in new[] { "zhongshu", "menxia", "shangshu" })
                    if (IAInstitutionBehavior.PostHolderOf(k) != null) ss++;
                // 六部实际存储键是 bu_libu/bu_hubu…（不是 post_bu_libu），必须走内阁的查询接口
                int bu = 0, buCap = 6;
                foreach (string k in new[] { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" })
                    if (ImperialCabinetBehavior.HasBu(k)) bu++;
                int dx = 0;
                for (int i = 0; i < 4; i++)
                    if (!string.IsNullOrEmpty(IA.GetMeta(p, "post_daxue" + i))) dx++;
                int drafts = IAInstitutionBehavior.DraftCount();
                var sb = new System.Text.StringBuilder();
                sb.Append("三省 ").Append(ss).Append('/').Append(ssCap)
                  .Append(" ｜ 六部 ").Append(bu).Append('/').Append(buCap)
                  .Append(" ｜ 大学士 ").Append(dx).Append("/4");
                if (drafts > 0) sb.Append(" ｜ 待批诏书 ").Append(drafts);
                // 行省与巡抚一并在国情行显示，玩家一眼能看到行政单位规模。
                var pvs = IAProvinces.All();
                if (pvs != null && pvs.Count > 0)
                {
                    int pg = 0;
                    foreach (var pv in pvs) if (pv.Governor != null) pg++;
                    sb.Append(" ｜ 藩镇 ").Append(pvs.Count)
                      .Append(" · 节度使 ").Append(pg).Append('/').Append(pvs.Count);
                }
                return sb.ToString();
            }, "");
        }

        /// <summary>「御令军团 2 支 · 共 1247 人 · 军府 3 军 兵 2100/3000」</summary>
        internal static string ArmyLine()
        {
            return IA.Safe("Empire.Army", () =>
            {
                string army = IAArmy.StatusLine();
                string mil = IAMil.StatusLine();
                if (string.IsNullOrEmpty(army) && string.IsNullOrEmpty(mil)) return "尚无军旅。";
                if (string.IsNullOrEmpty(army)) return mil;
                if (string.IsNullOrEmpty(mil)) return army;
                return army + "\n" + mil;
            }, "");
        }

        private struct Todo
        {
            public string Label;
            public string Target;
        }

        /// <summary>把未办理的朝政收成一张清单，每一项都带上该去办理的菜单。</summary>
        private static List<Todo> TodoItems()
        {
            return IA.Safe("Empire.TodoItems", () =>
            {
                var list = new List<Todo>();
                Hero p = IA.Player;
                if (p == null) return list;
                int memos = ImperialDynastyBehavior.PendingMemos;
                if (memos > 0) list.Add(new Todo { Label = "奏折 " + memos + " 件", Target = "ia_congress" });
                int missing = MissingPosts();
                if (missing > 0) list.Add(new Todo { Label = "缺官 " + missing + " 员", Target = "ia_inst" });
                int dis = ImperialDynastyBehavior.ActiveDisasters;
                if (dis > 0) list.Add(new Todo { Label = "灾害 " + dis + " 处", Target = "ia_finance" });
                if (IA.GetInt(p, "jyunpaid") == 1) list.Add(new Todo { Label = "缇骑欠饷", Target = "ia_jy" });
                if (string.IsNullOrEmpty(IA.GetMeta(p, "heir"))) list.Add(new Todo { Label = "未立储君", Target = "ia_heir" });
                if (IAHarem.HasPendingEvent()) list.Add(new Todo { Label = "宫闱待裁", Target = "ia_harem" });
                int seats = IAKaoCheng.VacantSeats();
                if (seats > 0) list.Add(new Todo { Label = "城/堡缺守令 " + seats + " 处", Target = "ia_offices" });
                return list;
            }, new List<Todo>());
        }

        /// <summary>第 i 项待办的可点击文字；无待办时首行显示「诸事已毕」。</summary>
        private static string TodoLabel(int i)
        {
            return IA.Safe("Empire.TodoLabel", () =>
            {
                var list = TodoItems();
                if (list.Count == 0) return i == 0 ? "待办 · 诸事已毕" : "";
                if (i < 0 || i >= list.Count) return "";
                string s = list[i].Label + " · 去办理";
                if (i == 2 && list.Count > 3) s += " · 另 " + (list.Count - 3) + " 项";
                return s;
            }, "");
        }

        private static string TodoTarget(int i)
        {
            return IA.Safe("Empire.TodoTarget", () =>
            {
                var list = TodoItems();
                return i >= 0 && i < list.Count ? (list[i].Target ?? "") : "";
            }, "");
        }

        /// <summary>「待办：奏折 2 件 · 缺官 4 员 · 灾害 1 处 · 另 2 项」；无事则显示「诸事已毕」。</summary>
        internal static string TodoLine()
        {
            return IA.Safe("Empire.Todo", () =>
            {
                var list = TodoItems();
                if (list.Count == 0) return "待办：诸事已毕。";
                var names = new List<string>();
                int shown = Math.Min(3, list.Count);
                for (int i = 0; i < shown; i++) names.Add(list[i].Label);
                string head = "待办：" + string.Join(" · ", names.ToArray());
                if (list.Count > shown) head += " · 另 " + (list.Count - shown) + " 项";
                return head;
            }, "");
        }

        /// <summary>三省 + 六部 + 三师九卿 + 节度使的空缺总数。</summary>
        private static int MissingPosts()
        {
            return IA.Safe("Empire.Missing", () =>
            {
                Hero p = IA.Player;
                if (p == null) return 0;
                int n = 0;
                foreach (string k in new[] { "zhongshu", "menxia", "shangshu", "shoufu", "yushi" })
                    if (IAInstitutionBehavior.PostHolderOf(k) == null) n++;
                foreach (string k in new[] { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" })
                    if (!ImperialCabinetBehavior.HasBu(k)) n++;
                for (int i = 0; i < 4; i++)
                    if (string.IsNullOrEmpty(IA.GetMeta(p, "post_daxue" + i))) n++;
                for (int i = 0; i < 3; i++)
                    if (string.IsNullOrEmpty(IA.GetMeta(p, "post_jd" + i))) n++;
                return n;
            }, 0);
        }

        /// <summary>玩家现职（有具体官职则用之，否则按品级档位）。</summary>
        private static string PostText(Hero p)
        {
            return IA.Safe("Empire.Post", () =>
            {
                if (p == null) return "";
                foreach (string k in new[] { "shoufu", "zhongshu", "menxia", "shangshu" })
                    if (IAInstitutionBehavior.PostHolderOf(k) == p) return IAInstitutionBehavior.PostName(k);
                // 六部存键是 bu_<部>（不是 post_bu_<部>）：PostHolderOf 会再拼 post_ 前缀，永远查不到。
                // 直接读任命键比对，并给出准确部名。
                var buNames = new System.Collections.Generic.Dictionary<string, string>
                { { "libu", "吏部尚书" }, { "hubu", "户部尚书" }, { "libu2", "礼部尚书" },
                  { "bingbu", "兵部尚书" }, { "xingbu", "刑部尚书" }, { "gongbu", "工部尚书" } };
                foreach (var kv in buNames)
                    if (IA.GetMeta(p, "bu_" + kv.Key) == p.StringId) return kv.Value;
                for (int i = 0; i < 4; i++)
                    if (IA.GetMeta(p, "post_daxue" + i) == p.StringId) return "内阁大学士";
                string o2 = IA.GetMeta(p, "office2");
                if (string.IsNullOrEmpty(o2)) return "";
                if (o2 == "0") return "丞相";
                if (o2 == "1") return "尚书";
                if (o2 == "2") return "郡守";
                if (o2 == "3") return "县令";
                if (o2 == "4") return "加官";
                return "";
            }, "");
        }
    }
}
