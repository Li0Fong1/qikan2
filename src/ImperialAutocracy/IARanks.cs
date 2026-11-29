using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace ImperialAutocracy
{
    /// <summary>
    /// 五等爵：公 · 侯 · 伯 · 子 · 男。
    ///
    /// 旧版是「士卒→伍长→…→亲王」的十级阶梯，本质是军衔，不是爵位。
    /// 本版按唐宋制度重划：只有五等爵，加「无爵（白身）」共六级；
    /// 爵位靠军功累积，且带三条实际待遇：
    ///   1) 食俸：每日由国库支给（公爵 300 金 / 日，男爵 10 金 / 日）；
    ///   2) 开府：伯爵以上可任郡守，侯爵以上可入三省六部，公爵可开府建牙；
    ///   3) 世袭：本人身故后由长子降一等承袭，无子则爵除。
    /// 爵位数据存于角色百科元数据 <c>nrank</c>，随存档保存。
    /// </summary>
    internal static class IARanks
    {
        internal const string MetaLevel = "nrank";
        internal const string MetaSeal = "seal";      // 封号（X国公 / X侯 …）

        /// <summary>0=白身，1=男，2=子，3=伯，4=侯，5=公。</summary>
        internal static readonly string[] Names = { "白身", "男爵", "子爵", "伯爵", "侯爵", "公爵" };
        internal static readonly string[] Suffix = { "", "男", "子", "伯", "侯", "公" };
        internal static readonly int[] Thresholds = { 0, 40, 120, 300, 700, 1500 };
        internal static readonly int[] Stipend = { 0, 10, 25, 60, 150, 300 };

        /// <summary>爵位品秩说明，用于菜单展示。</summary>
        internal static readonly string[] Privilege =
        {
            "平民",
            "食俸 10 金/日",
            "食俸 25 金/日",
            "可任郡守 · 食俸 60 金/日",
            "可入三省六部 · 食俸 150 金/日",
            "开府建牙 · 食俸 300 金/日",
        };

        // ------------------------------------------------------------------
        // 读取 / 迁移
        // ------------------------------------------------------------------

        internal static int LevelOf(Hero h)
        {
            return IA.Safe("IARanks.LevelOf", () =>
            {
                if (h == null) return 0;
                string raw = IA.GetMeta(h, MetaLevel);
                int v;
                if (!string.IsNullOrEmpty(raw) && int.TryParse(raw, out v))
                    return Clamp(v);

                // 旧档迁移：老 "rank" 是 0..9 的十级军衔，折算到五等爵。
                int old = IA.GetInt(h, "rank", -1);
                if (old < 0) return 0;
                int mapped;
                if (old <= 4) mapped = 0;        // 士卒..军侯 视为白身
                else if (old == 5) mapped = 1;   // 关内侯 → 男
                else if (old == 6) mapped = 2;   // 亭侯   → 子
                else if (old == 7) mapped = 3;   // 县侯   → 伯
                else if (old == 8) mapped = 4;   // 郡王   → 侯
                else mapped = 5;                 // 亲王   → 公
                IA.SetInt(h, MetaLevel, mapped);
                return mapped;
            }, 0);
        }

        private static int Clamp(int v)
        {
            if (v < 0) return 0;
            if (v > 5) return 5;
            return v;
        }

        internal static string NameOfLevel(int level)
        {
            return Names[Clamp(level)];
        }

        internal static string RankNameOf(Hero h)
        {
            return NameOfLevel(LevelOf(h));
        }

        /// <summary>封号：优先用「X国公 / X侯」这种带地名的写法，没有封地就用姓氏。</summary>
        internal static string TitleOf(Hero h)
        {
            return IA.Safe("IARanks.TitleOf", () =>
            {
                int lv = LevelOf(h);
                if (lv <= 0) return "白身";
                string seal = IA.GetMeta(h, MetaSeal);
                if (string.IsNullOrEmpty(seal)) seal = DefaultSeal(h, lv);
                if (string.IsNullOrEmpty(seal)) return Names[lv];
                if (lv >= 3) return seal + Suffix[lv];          // 晋国公 / 陈留侯 / 平原伯
                return "开国" + seal + Suffix[lv];              // 开国县男 / 开国子
            }, "白身");
        }

        private static string DefaultSeal(Hero h, int lv)
        {
            // 有封地就用封地名的头两字，像「开封府」→「开封」。
            try
            {
                if (h != null && h.Clan != null)
                {
                    foreach (Settlement s in h.Clan.Settlements)
                    {
                        if (s == null || !s.IsFortification) continue;
                        string nm = s.Name != null ? s.Name.ToString() : "";
                        nm = StripSuffix(nm);
                        if (nm.Length >= 2) return nm.Substring(0, 2);
                        if (nm.Length == 1) return nm;
                    }
                }
            }
            catch { }
            try
            {
                string n = h != null && h.Name != null ? h.Name.ToString() : "";
                if (n.Length >= 1) return n.Substring(0, 1) + "氏";
            }
            catch { }
            return "";
        }

        private static string StripSuffix(string nm)
        {
            if (string.IsNullOrEmpty(nm)) return "";
            string[] tails = { "府", "州", "郡", "军", "堡", "关", "城", "县", "镇", "村", "寨" };
            foreach (string t in tails)
                if (nm.EndsWith(t, StringComparison.Ordinal) && nm.Length > 1)
                    return nm.Substring(0, nm.Length - t.Length);
            return nm;
        }

        // ------------------------------------------------------------------
        // 晋升
        // ------------------------------------------------------------------

        internal static int LevelForMerit(int merit)
        {
            int lv = 0;
            for (int i = 0; i < Thresholds.Length; i++)
                if (merit >= Thresholds[i]) lv = i;
            return lv;
        }

        /// <summary>按军功升爵；返回是否真的升了。</summary>
        internal static bool TryPromote(Hero h, bool notify)
        {
            return IA.Safe("IARanks.TryPromote", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) return false;
                int merit = IA.GetInt(h, "merit");
                int oldLv = LevelOf(h);
                int newLv = LevelForMerit(merit);
                if (newLv <= oldLv) return false;

                IA.SetInt(h, MetaLevel, newLv);
                IA.SetMeta(h, MetaSeal, "");         // 换爵位重新取封号
                try { h.AddPower((newLv - oldLv) * 4f); } catch { }

                if (notify)
                {
                    IA.Notify("诏封 " + Name(h) + " 为「" + TitleOf(h) + "」");
                    IA.Log("Noble rank: " + Name(h) + " -> " + Names[newLv] + " (merit " + merit + ")");
                }
                return true;
            }, false);
        }

        /// <summary>主动册封（玩家花钱买爵），每级 800 金。</summary>
        internal static bool Ennoble(Hero h, int level)
        {
            return IA.Safe("IARanks.Ennoble", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null || !IA.IsAliveAndActive(h)) return false;
                level = Clamp(level);
                int cur = LevelOf(h);
                if (level <= cur) { IA.Notify(Name(h) + " 现为" + Names[cur] + "，无须再封。"); return false; }

                int cost = 0;
                for (int i = cur + 1; i <= level; i++) cost += 600 + i * 200;
                if (p.Gold < cost)
                {
                    IA.Notify("国库不足：册封至" + Names[level] + "需 " + cost + " 金。");
                    return false;
                }
                p.ChangeHeroGold(-cost);
                IA.SetInt(h, MetaLevel, level);
                IA.SetMeta(h, MetaSeal, "");
                try { h.AddPower((level - cur) * 4f); } catch { }
                try { ChangeRelationAction.ApplyPlayerRelation(h, level - cur, true, true); } catch { }
                IA.Notify("诰封 " + Name(h) + " 为「" + TitleOf(h) + "」，赐金印紫绶。");
                IA.Log("Ennobled " + Name(h) + " to " + Names[level] + " cost=" + cost);
                return true;
            }, false);
        }

        // ------------------------------------------------------------------
        // 食俸
        // ------------------------------------------------------------------

        /// <summary>每日由国库支给爵俸；国库不足则欠俸（不扣成负数）。</summary>
        internal static void PayStipends()
        {
            IA.Safe("IARanks.PayStipends", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null || p.Clan.Kingdom == null) return;
                if (p.Clan.Kingdom.RulingClan != p.Clan) return;

                int total = 0;
                foreach (Hero h in NobleHolders(p))
                {
                    int lv = LevelOf(h);
                    if (lv <= 0) continue;
                    total += Stipend[lv];
                }
                if (total <= 0) return;

                if (total <= p.Gold)
                {
                    p.ChangeHeroGold(-total);
                    IA.Log("Stipends paid: " + total + " for " + NobleCount(p) + " nobles");
                }
                else if (IATick.Throttle("rank.stipend", 6f))
                {
                    // 国库不够：欠俸一日。只提示一次，避免每日刷屏。
                    IA.Notify("国库空虚，爵俸 " + total + " 金无从支给，诸爵欠俸一日。");
                }
            });
        }

        private static int NobleCount(Hero p)
        {
            int n = 0;
            foreach (Hero h in NobleHolders(p)) if (LevelOf(h) > 0) n++;
            return n;
        }

        internal static List<Hero> NobleHolders(Hero p)
        {
            return IAPick.Cached("ranks|holders", () =>
            {
                var list = new List<Hero>();
                if (p == null || p.Clan == null) return list;
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h != p) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h != p && !list.Contains(h)) list.Add(h);
                }
                catch { }
                return list;
            });
        }

        // ------------------------------------------------------------------
        // 世袭
        // ------------------------------------------------------------------

        /// <summary>身故后由最年长子女降一等承袭；无子女则爵除。</summary>
        internal static void Inherit(Hero dead)
        {
            IA.Safe("IARanks.Inherit", () =>
            {
                if (dead == null) return;
                int lv = LevelOf(dead);
                if (lv <= 1) return;

                Hero heir = null;
                try
                {
                    foreach (Hero c in dead.Children)
                    {
                        if (c == null || !IA.IsAliveAndActive(c)) continue;
                        if (heir == null || c.Age > heir.Age) heir = c;
                    }
                }
                catch { }
                if (heir == null) return;

                int pass = lv - 1;
                IA.SetInt(heir, MetaLevel, pass);
                IA.SetMeta(heir, MetaSeal, IA.GetMeta(dead, MetaSeal) ?? "");
                IA.SetInt(heir, "merit", Math.Max(IA.GetInt(heir, "merit"), Thresholds[pass]));
                IA.Notify(Name(heir) + " 承袭先爵，降封为「" + TitleOf(heir) + "」。");
                IA.Log("Inherit: " + Name(heir) + " <- " + Name(dead) + " level " + pass);
            });
        }

        internal static string Name(Hero h)
        {
            return IA.Safe("IARanks.Name", () => (h != null && h.Name != null) ? h.Name.ToString() : "（无名）", "（无名）");
        }

        /// <summary>菜单用一行：爵位 · 封号 · 军功。</summary>
        internal static string Line(Hero h)
        {
            int lv = LevelOf(h);
            return TitleOf(h) + "（" + Names[lv] + " · 军功 " + IA.GetInt(h, "merit") + "）";
        }
    }
}
