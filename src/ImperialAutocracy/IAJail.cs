using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 诏狱：把「弹劾」与「缉贪」的结果接上真正的审理。
    ///
    /// 旧版只有一条路——准奏即罢官抄没，不准即留中。既无勘问，也无轻重：
    /// 贪墨三百两与失职误国同一下场，玩家没得选，百官也不觉得怕。
    /// 这里补上司法链：立案 → 系狱 → 审拟五等（释放 / 罚金 / 夺官 / 流放 / 处斩），
    /// 每一等的皇权、民心、关系后果不同，并且全部记入本朝大事记。
    ///
    /// 案件存于玩家元数据 cases 键：`heroId~罪名~立案日`，以 ^ 分隔，最多 8 件。
    /// </summary>
    internal static class IAJail
    {
        internal const string MenuId = "ia_jail";
        internal const string CaseMenuId = "ia_jail_case";
        private const string Key = "cases";
        private const int MaxCases = 8;
        // 铨选候选池会按「职位 × 全图英雄」反复查询在案状态，必须缓存；
        // 立案/结案时显式失效。
        private static HashSet<string> _openCaseIds = null;

        internal struct Case
        {
            internal string HId;
            internal string Charge;
            internal int Day;
        }

        // ==================================================================
        // 案件存取
        // ==================================================================

        internal static List<Case> Cases()
        {
            return IA.Safe("Jail.Cases", () =>
            {
                var list = new List<Case>();
                Hero p = IA.Player;
                if (p == null) return list;
                string raw = IA.GetMeta(p, Key) ?? "";
                foreach (string item in raw.Split('^'))
                {
                    if (string.IsNullOrEmpty(item)) continue;
                    string[] f = item.Split('~');
                    if (f.Length < 3) continue;
                    int day;
                    int.TryParse(f[2], out day);
                    list.Add(new Case { HId = f[0], Charge = f[1], Day = day });
                }
                return list;
            }, new List<Case>());
        }

        private static void SaveCases(List<Case> list)
        {
            Hero p = IA.Player;
            if (p == null) return;
            var parts = new List<string>();
            foreach (Case c in list)
                parts.Add((c.HId ?? "") + "~" + (c.Charge ?? "") + "~" + c.Day);
            IA.SetMeta(p, Key, string.Join("^", parts.ToArray()));
        }

        /// <summary>立案：同一人同一罪名不重复立。</summary>
        internal static void OpenCase(Hero h, string charge)
        {
            IA.Safe("Jail.Open", () =>
            {
                if (h == null || string.IsNullOrEmpty(charge)) return;
                string id = h.StringId ?? "";
                if (string.IsNullOrEmpty(id)) return;
                var list = Cases();
                foreach (Case c in list)
                    if (c.HId == id && c.Charge == charge) return;   // 同一人同一罪名不重复立（旧版同人异罪也被吞）
                if (list.Count >= MaxCases)
                {
                    // 满案不再静默挤掉最旧案（等于悄悄放人）；明示拒绝，由玩家先结案。
                    IA.Notify("诏狱案牍已满（" + MaxCases + "），请先审结旧案，再论" + IARanks.Name(h) + "。");
                    return;
                }
                list.Add(new Case { HId = id, Charge = charge, Day = IATick.Today });
                SaveCases(list);
                _openCaseIds = null;
                IA.Log("Jail case opened: " + IARanks.Name(h) + " / " + charge);
            });
        }

        internal static int Count { get { return Cases().Count; } }

        /// <summary>案卷换了持有人（新君承统）或外部改写时显式失效。</summary>
        internal static void InvalidateCaseCache() { _openCaseIds = null; }

        /// <summary>在案者不得铨选：立案从此不只是字符串，而是真的挡住授官。</summary>
        internal static bool HasOpenCase(Hero h)
        {
            if (h == null) return false;
            string id = h.StringId ?? "";
            if (id.Length == 0) return false;
            if (_openCaseIds == null)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (Case c in Cases()) if (!string.IsNullOrEmpty(c.HId)) set.Add(c.HId);
                _openCaseIds = set;
            }
            return _openCaseIds.Contains(id);
        }

        /// <summary>流放地把人送到远离本国的一座城塞。</summary>
        private static Settlement ExileDestination()
        {
            Settlement best = null;
            float far = -1f;
            Settlement from = IA.Player != null ? IA.Player.CurrentSettlement : null;
            Kingdom mine = IA.PlayerKingdom;
            foreach (Settlement st in Settlement.All)
            {
                if (st == null || !st.IsFortification) continue;
                if (mine != null && st.OwnerClan != null && st.OwnerClan.Kingdom == mine) continue;
                float d = from != null ? st.Position.Distance(from.Position) : MBRandom.RandomFloat * 1000f;
                if (d > far) { far = d; best = st; }
            }
            return best;
        }

        // ==================================================================
        // 审拟
        // ==================================================================

        internal static readonly string[] VerdictNames =
        {
            "诏释（证据不足，免其罪）",
            "罚金（抄没赃银，留用察看）",
            "夺官（褫奪官身，罢为民）",
            "流放（远徙边州，永不叙用）",
            "处斩（明正典刑，以肃朝纲）",
        };

        internal static void Verdict(int idx, int mode)
        {
            IA.Safe("Jail.Verdict", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                var list = Cases();
                if (idx < 0 || idx >= list.Count) return;
                Case c = list[idx];
                Hero h = Hero.Find(c.HId);
                if (h == null || !h.IsAlive)
                {
                    list.RemoveAt(idx);
                    SaveCases(list);
                    IA.Notify("案中人已不在，案卷注销。");
                    return;
                }
                string who = IARanks.Name(h);
                int grade = IAEquip.OfficeGrade(h);

                switch (mode)
                {
                    case 0:   // 释放
                        IA.Rel(h, 20);
                        IA.SetFlag(h, "corrupt", false);   // 诏释即免罪：与其他判决一致清除贪墨标，否则已释者仍被标「贪墨待劾」
                        IAPolitics.BumpAuthority(-1);
                        IAPolitics.OnRelease(h);
                        ImperialDynastyBehavior.Annal("诏释" + who + "，罪疑惟轻。");
                        IA.Notify("诏释 " + who + "：证据不足，免其罪。百官称宽。");
                        break;

                    case 1:   // 罚金：从犯官本人身上扣，不足则按其实有计，不再凭空造金
                        {
                            int amount = 300 + grade * 200;
                            int take = Math.Min(amount, Math.Max(0, h.Gold));
                            if (take > 0) { h.ChangeHeroGold(-take); p.ChangeHeroGold(take); }
                            IA.Rel(h, -15);
                            IA.SetFlag(h, "corrupt", false);
                            ImperialDynastyBehavior.Annal(who + "坐" + c.Charge + "，罚金" + take + "两。");
                            IA.Notify("罚金 " + who + "：抄没 " + take + " 金入库，留用察看。");
                        }
                        break;

                    case 2:   // 夺官
                        ImperialCabinetBehavior.StripAllPosts(h);
                        IA.SetFlag(h, "corrupt", false);
                        IA.Rel(h, -30);
                        IAPolitics.BumpAuthority(1);
                        IAPolitics.OnPunished(h, 2);
                        ImperialDynastyBehavior.Annal(who + "坐" + c.Charge + "，褫官为民。");
                        IA.Notify("夺官 " + who + "：褫奪官身，罢为民。");
                        break;

                    case 3:   // 流放：真挪人 + exiled 标记参与铨选否决
                        ImperialCabinetBehavior.StripAllPosts(h);
                        IA.SetFlag(h, "corrupt", false);
                        IA.SetFlag(h, "exiled", true);
                        IA.SetMeta(h, "master", "");   // 永不叙用者不再是任何座师门生，否则「门生逾八」结党之患照算
                        try
                        {
                            Settlement exileTo = ExileDestination();
                            if (exileTo != null)
                            {
                                MobileParty mp = h.PartyBelongedTo;
                                if (mp != null && mp != MobileParty.MainParty && mp.LeaderHero == h)
                                    mp.SetMoveGoToSettlement(exileTo, MobileParty.NavigationType.Default, false);
                                else if (mp == null) h.StayingInSettlement = exileTo;
                            }
                        }
                        catch (Exception ex) { IA.LogException("Jail.Exile", ex); }
                        IA.Rel(h, -60);
                        IAPolitics.BumpAuthority(2);
                        IAPolitics.OnPunished(h, 3);
                        ImperialCabinetBehavior.AdjustMinxin(-1);
                        ImperialDynastyBehavior.Annal(who + "坐" + c.Charge + "，流岭南，永不叙用。");
                        IA.Notify("流放 " + who + "：远徙边州，永不叙用。");
                        break;

                    case 4:   // 处斩
                        ImperialCabinetBehavior.StripAllPosts(h);
                        IA.SetFlag(h, "corrupt", false);
                        IA.Rel(h, -100);
                        IAPolitics.BumpAuthority(3);
                        IAPolitics.OnPunished(h, 4);
                        ImperialCabinetBehavior.AdjustMinxin(-3);
                        ImperialDynastyBehavior.Annal(who + "坐" + c.Charge + "，明正典刑。");
                        // 先执行、成功后再落 executed 标记：旧版先标后杀，一旦 ApplyByExecution 失败，
                        // 会留下「活着的死人」（亡者归宗被标记挡住，案卷却已删，无法再审）。
                        try
                        {
                            KillCharacterAction.ApplyByExecution(h, p, true, true);
                            IA.SetFlag(h, "executed", true);   // 防本部「亡者归宗」把他救回来
                        }
                        catch (Exception ex) { IA.LogException("Jail.Execute", ex); IA.Notify("行刑未果，" + who + " 暂收诏狱。"); }
                        IA.Notify("处斩 " + who + "：明正典刑，朝野肃然。");
                        break;
                }

                list.RemoveAt(idx);
                SaveCases(list);
                _openCaseIds = null;
                IAPick.Invalidate();
            });
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Jail.Register", () =>
            {
                s.AddGameMenu(MenuId, "诏狱 · 勘问与审拟",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_jail_status", () =>
                {
                    int n = Count;
                    return n == 0 ? "诏狱空无一人。" : "在狱 " + n + " 人 · 择一案勘问。";
                });
                s.AddGameMenuOption(MenuId, "ia_jail_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jail.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < MaxCases; i++)
                {
                    int idx = i;
                    string optId = "ia_jail_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        var list = Cases();
                        if (idx >= list.Count) return "";
                        Case c = list[idx];
                        Hero h = Hero.Find(c.HId);
                        string who = h != null ? IARanks.Name(h) : "（已故）";
                        return (idx + 1) + ". " + who + " — " + c.Charge + " · 第 " + c.Day + " 日系狱";
                    });
                    s.AddGameMenuOption(MenuId, optId, " ",
                        IAMenu.Cond(() => idx < Cases().Count),
                        IAMenu.Act("jail.pick" + idx, () =>
                        {
                            IA.SetInt(IA.Player, "jailpick", idx);
                            IAMenu.Open(CaseMenuId);
                        }), false, 1 + i, false, null);
                }

                s.AddGameMenuOption(MenuId, "ia_jail_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jail.leave", () => IAMenu.SettlementBack()), true, 99, false, null);

                // ---- 单案勘问 ----
                s.AddGameMenu(CaseMenuId, "诏狱 · 勘问",
                    a => IAMenu.RefreshMenu(CaseMenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_jailcase_info", () =>
                {
                    int idx = IA.GetInt(IA.Player, "jailpick", -1);
                    var list = Cases();
                    if (idx < 0 || idx >= list.Count) return "";
                    Case c = list[idx];
                    Hero h = Hero.Find(c.HId);
                    if (h == null) return "案中人已不在。";
                    var sb = new System.Text.StringBuilder();
                    sb.Append(IARanks.Name(h)).Append(" —— ").Append(c.Charge);
                    sb.Append('\n').Append("官品 ").Append(IAEquip.OfficeGrade(h));
                    sb.Append(" ｜ 政绩 ").Append(IA.GetInt(h, "gov"));
                    sb.Append(" ｜ 军功 ").Append(IA.GetInt(h, "merit"));
                    if (IA.HasFlag(h, "corrupt")) sb.Append(" ｜ 有贪墨实据");
                    return sb.ToString();
                });
                s.AddGameMenuOption(CaseMenuId, "ia_jailcase_info", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jailcase.noop", () => { }), false, 0, false, null);

                for (int m = 0; m < VerdictNames.Length; m++)
                {
                    int mode = m;
                    string optId = "ia_jailcase_" + m;
                    s.AddGameMenuOption(CaseMenuId, optId, VerdictNames[m],
                        IAMenu.Cond(() =>
                        {
                            int idx2 = IA.GetInt(IA.Player, "jailpick", -1);
                            return idx2 >= 0 && idx2 < Cases().Count;
                        }),
                        IAMenu.Act("jail.verdict" + m, () =>
                        {
                            int idx2 = IA.GetInt(IA.Player, "jailpick", -1);
                            Verdict(idx2, mode);
                            IAMenu.Open(MenuId);
                        }), false, 1 + m, false, null);
                }

                s.AddGameMenuOption(CaseMenuId, "ia_jailcase_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jailcase.leave", () => IAMenu.Open(MenuId)), true, 99, false, null);
            });
        }
    }
}
