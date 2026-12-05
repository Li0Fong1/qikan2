using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;

namespace ImperialAutocracy
{
    /// <summary>
    /// 度支总账：把原先散在九处的钱粮并到一张表上。
    ///
    /// 为什么需要它：户部常课在内阁日结里加钱、军饷在军府日结里扣钱、武阶寄禄在另一处、
    /// 缇骑月费、后宫用度、封地贡赋、盐铁工费……各扣各的，玩家只知道「钱在变」，
    /// 不知道钱从哪来、往哪去，也就无从判断该裁哪一项。这里不改任何一处的收支逻辑，
    /// 只让各处在花钱/进钱时登记一笔，日结时由本账汇总。
    ///
    /// 记法：分项写在玩家 meta（bd_&lt;key&gt;），每次 BeginDay 归档昨日合计进 bd_hist 再清零。
    /// 归档发生在「昨日之末、今日之初」，因此哪怕某部门在 cabinet 日结之后才扣款，
    /// 也一定被记进次日归档，不会漏账。
    /// </summary>
    internal static class IABudget
    {
        internal const string MenuId = "ia_budget";

        private static readonly string[] IncKeys = { "hubu", "tribute", "salt", "land", "trade", "xunfu", "other" };
        private static readonly string[] IncNames = { "户部常课", "封地贡赋", "盐铁官营", "清丈田亩", "通商岁入", "藩镇贡课", "杂项" };
        private static readonly string[] ExpKeys = { "salary", "milpay", "wujie", "jy", "harem", "works", "misc" };
        private static readonly string[] ExpNames = { "百官俸禄", "军饷", "武阶寄禄", "缇骑月费", "后宫用度", "营缮工费", "杂项支给" };

        private static string K(string key) { return "bd_" + key; }

        // ==================================================================
        // 登记
        // ==================================================================

        internal static void Set(string key, int v)
        {
            Hero p = IA.Player;
            if (p == null || string.IsNullOrEmpty(key)) return;
            IA.SetInt(p, K(key), Math.Max(0, v));
        }

        internal static void Add(string key, int v)
        {
            Hero p = IA.Player;
            if (p == null || string.IsNullOrEmpty(key)) return;
            IA.SetInt(p, K(key), Math.Max(0, IA.GetInt(p, K(key)) + v));
        }

        internal static int Get(string key)
        {
            Hero p = IA.Player;
            if (p == null) return 0;
            return IA.GetInt(p, K(key));
        }

        private static int Sum(string[] keys)
        {
            int s = 0;
            foreach (string k in keys) s += Get(k);
            return s;
        }

        internal static int Income { get { return IA.Safe("Budget.Income", () => Sum(IncKeys), 0); } }
        internal static int Expense { get { return IA.Safe("Budget.Expense", () => Sum(ExpKeys), 0); } }

        /// <summary>日结开头调用：先把昨日合计归档，再清零今日分项。</summary>
        internal static void BeginDay()
        {
            IA.Safe("Budget.BeginDay", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                // 幂等闸门：内阁与职官志日结都会调用本方法，同一游戏日只归档一次。
                if (!IATick.OncePerDay("budget.beginday")) return;
                int inc = Sum(IncKeys), exp = Sum(ExpKeys);
                if (inc > 0 || exp > 0)
                {
                    string raw = IA.GetMeta(p, "bd_hist") ?? "";
                    var rows = raw.Split('^').Where(x => !string.IsNullOrEmpty(x)).ToList();
                    rows.Add(IATick.Today + "|" + inc + "|" + exp);
                    if (rows.Count > 7) rows = rows.Skip(rows.Count - 7).ToList();
                    IA.SetMeta(p, "bd_hist", string.Join("^", rows.ToArray()));
                }
                // 欠俸/欠饷标志在「日界」清除：旧版放在发薪函数开头，若别的日结先置了 1，
                // 随后内阁发薪又会把它抹成 0（顺序不同则结果不同）。日界统一清最稳。
                IA.SetMeta(p, "qianfu_note", "0");
                IA.SetInt(p, "jyunpaid", 0);
                foreach (string k in IncKeys) Set(k, 0);
                foreach (string k in ExpKeys) Set(k, 0);
            });
        }

        // ==================================================================
        // 展示
        // ==================================================================

        internal static string IncomeLine()
        {
            return IA.Safe("Budget.IncLine", () =>
            {
                var parts = new List<string>();
                for (int i = 0; i < IncKeys.Length; i++)
                {
                    int v = Get(IncKeys[i]);
                    if (v > 0) parts.Add(IncNames[i] + " " + v);
                }
                if (parts.Count == 0) return "收入：今日尚无进项";
                return "收入 " + Sum(IncKeys) + " 金 ｜ " + string.Join(" · ", parts.ToArray());
            }, "收入：—");
        }

        internal static string ExpenseLine()
        {
            return IA.Safe("Budget.ExpLine", () =>
            {
                var parts = new List<string>();
                for (int i = 0; i < ExpKeys.Length; i++)
                {
                    int v = Get(ExpKeys[i]);
                    if (v > 0) parts.Add(ExpNames[i] + " " + v);
                }
                if (parts.Count == 0) return "支出：今日尚未出账";
                return "支出 " + Sum(ExpKeys) + " 金 ｜ " + string.Join(" · ", parts.ToArray());
            }, "支出：—");
        }

        internal static string BalanceLine()
        {
            return IA.Safe("Budget.BalLine", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                int bal = Income - Expense;
                var sb = new System.Text.StringBuilder();
                sb.Append("今日结余 ").Append(bal >= 0 ? "+" : "").Append(bal).Append(" 金");
                sb.Append(" ｜ 内库 ").Append(p.Gold).Append(" 金");

                int week = 0;
                string raw = IA.GetMeta(p, "bd_hist") ?? "";
                foreach (string r in raw.Split('^'))
                {
                    if (string.IsNullOrEmpty(r)) continue;
                    string[] f = r.Split('|');
                    int inc, exp;
                    if (f.Length < 3) continue;
                    int.TryParse(f[1], out inc); int.TryParse(f[2], out exp);
                    week += inc - exp;
                }
                sb.Append(" ｜ 近 ").Append(raw.Split('^').Count(x => !string.IsNullOrEmpty(x))).Append(" 日累计 ")
                  .Append(week >= 0 ? "+" : "").Append(week);
                return sb.ToString();
            }, "");
        }

        internal static string ArrearsLine()
        {
            return IA.Safe("Budget.Arrears", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                var items = new List<string>();
                if (IA.GetMeta(p, "qianfu_note") == "1") items.Add("百官欠俸");
                if (IA.GetInt(p, "jyunpaid") == 1) items.Add("缇骑欠饷");
                if (items.Count == 0) return "俸饷：诸项如数支给。";
                return "俸饷：" + string.Join(" · ", items.ToArray()) + "（内库不足，宜开源或裁汰冗员）";
            }, "");
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Budget.Register", () =>
            {
                s.AddGameMenu(MenuId, "度支总账 · 钱粮所出",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                Row(s, "ia_bd_inc", 0, () => IncomeLine());
                Row(s, "ia_bd_exp", 1, () => ExpenseLine());
                Row(s, "ia_bd_bal", 2, () => BalanceLine());
                Row(s, "ia_bd_arr", 3, () => ArrearsLine());

                // 七日流水
                for (int i = 0; i < 5; i++)
                {
                    int idx = i;
                    Row(s, "ia_bd_h" + i, 10 + i, () => HistLine(idx));
                }

                s.AddGameMenuOption(MenuId, "ia_bd_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Budget.leave", () => IAMenu.Open(IAEmpire.MenuId)),
                    true, 99, false, null);
            });
        }

        private static void Row(CampaignGameStarter s, string optId, int order, Func<string> text)
        {
            IAMenu.Text(optId, text);
            s.AddGameMenuOption(MenuId, optId, " ",
                IAMenu.Cond(() => IA.Player != null && !string.IsNullOrEmpty(text())),
                IAMenu.Act("Budget.noop." + optId, () => { }), false, order, false, null);
        }

        private static string HistLine(int idx)
        {
            return IA.Safe("Budget.Hist", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                string raw = IA.GetMeta(p, "bd_hist") ?? "";
                var rows = raw.Split('^').Where(x => !string.IsNullOrEmpty(x)).ToList();
                if (idx >= rows.Count) return "";
                string[] f = rows[rows.Count - 1 - idx].Split('|');
                if (f.Length < 3) return "";
                int day, inc, exp;
                int.TryParse(f[0], out day); int.TryParse(f[1], out inc); int.TryParse(f[2], out exp);
                return "第 " + day + " 日 ｜ 入 " + inc + " ｜ 出 " + exp + " ｜ 结余 " + (inc - exp);
            }, "");
        }
    }
}
