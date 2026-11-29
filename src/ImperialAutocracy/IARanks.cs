using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace ImperialAutocracy
{
    /// <summary>
    /// 宋代爵制。
    ///
    /// 宋承唐制而更细，爵分十二等（王、嗣王、郡王、国公、郡公、县公、侯、伯、子、男）；
    /// 落到本 Mod 取其中用得上的八等（另加「白身」），次序一依宋制：
    ///   开国男 → 开国子 → 开国伯 → 开国侯 → 开国县公 → 开国郡公 → 开国国公 → 亲王
    /// 宋制异姓生前封王极罕（童贯以收复燕山之功封广阳郡王，为北宋唯一显例），
    /// 故异姓功臣止于国公；亲王唯宗室近属与朕之亲子得之。
    ///
    /// 三条实际待遇：
    ///   1) 食俸：每日由国库支给（亲王 600 金/日，开国男 10 金/日）；
    ///   2) 开府：开国侯以上可任郡守，国公以上可入三省六部，亲王可开府建牙；
    ///   3) 世袭：本人身故后由最年长子女降一等承袭，无子女则爵除。
    ///
    /// 爵位存于角色百科元数据 <c>nrank</c>；<c>nrv</c> 记录爵制版本，用于旧档折算。
    /// </summary>
    internal static class IARanks
    {
        internal const string MetaLevel = "nrank";
        internal const string MetaSeal = "seal";       // 封号（开封 / 陈留 …）
        internal const string MetaVer = "nrv";         // 爵制版本

        /// <summary>
        /// 0=白身，1..8 依宋制爵等：男 → 子 → 伯 → 侯 → 县公 → 郡公 → 国公 → 亲王。
        /// 宋爵十二级（王、嗣王、郡王、国公、郡公、县公、侯、伯、子、男），异姓生前封王极罕，
        /// 故异姓文武功臣止于国公，唯宗室与朕之亲子得封亲王。
        /// </summary>
        internal static readonly string[] Names =
        {
            "白身", "开国男", "开国子", "开国伯", "开国侯", "开国县公", "开国郡公", "开国国公", "亲王",
        };

        /// <summary>封号后缀，用于拼「开封开国男」「开封县公」「开封亲王」。</summary>
        internal static readonly string[] Suffix = { "", "男", "子", "伯", "侯", "公", "公", "公", "王" };

        /// <summary>晋爵所需军功。军功由军职按日累积（见 IAJunZhi），战功另有加成。</summary>
        internal static readonly int[] Thresholds = { 0, 60, 180, 420, 900, 1600, 2600, 4000, 6000 };

        /// <summary>食俸（金 / 日）。</summary>
        internal static readonly int[] Stipend = { 0, 10, 20, 40, 80, 140, 220, 350, 600 };

        /// <summary>食邑（户），仅作门第显示。</summary>
        internal static readonly int[] Shiyi = { 0, 300, 500, 700, 1000, 1500, 2000, 3000, 5000 };

        /// <summary>爵位待遇说明，用于菜单展示。</summary>
        internal static readonly string[] Privilege =
        {
            "平民",
            "食邑三百户 · 食俸 10 金/日",
            "食邑五百户 · 食俸 20 金/日",
            "食邑七百户 · 食俸 40 金/日",
            "食邑千户 · 可任郡守 · 食俸 80 金/日",
            "食邑千五百户 · 可入三省六部 · 食俸 140 金/日",
            "食邑二千户 · 开府置僚 · 食俸 220 金/日",
            "食邑三千户 · 领一州事 · 食俸 350 金/日",
            "食邑五千户 · 亲王之尊 · 食俸 600 金/日",
        };

        internal const int MaxLevel = 8;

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
                {
                    if (IA.GetMeta(h, MetaVer) == null) v = UpgradeFromFive(v, h);
                    return Clamp(v);
                }

                // 更早的旧档：老 "rank" 是 0..9 的十级军衔，先折成五等爵。
                int old = IA.GetInt(h, "rank", -1);
                if (old < 0) return 0;
                int mapped;
                if (old <= 4) mapped = 0;        // 士卒..军侯 视为白身
                else if (old == 5) mapped = 1;   // 关内侯 → 开国男
                else if (old == 6) mapped = 2;   // 亭侯   → 开国子
                else if (old == 7) mapped = 3;   // 县侯   → 开国伯
                else if (old == 8) mapped = 7;   // 郡王   → 开国国公
                else mapped = 8;                 // 亲王   → 亲王
                IA.SetInt(h, MetaLevel, mapped);
                IA.SetMeta(h, MetaVer, "2");
                return mapped;
            }, 0);
        }

        /// <summary>1.7 的五等爵（公侯伯子男）折算到宋制八等；同时把军功补到门槛。</summary>
        private static int UpgradeFromFive(int old, Hero h)
        {
            int mapped;
            switch (old)
            {
                case 1: mapped = 1; break;   // 男 → 开国男
                case 2: mapped = 2; break;   // 子 → 开国子
                case 3: mapped = 3; break;   // 伯 → 开国伯
                case 4: mapped = 4; break;   // 侯 → 开国侯
                case 5: mapped = 6; break;   // 公 → 郡公
                default: mapped = 0; break;
            }
            if (h != null)
            {
                IA.SetInt(h, MetaLevel, mapped);
                IA.SetMeta(h, MetaVer, "2");
                int merit = IA.GetInt(h, "merit");
                if (merit < Thresholds[mapped]) IA.SetInt(h, "merit", Thresholds[mapped]);
            }
            return mapped;
        }

        private static int Clamp(int v)
        {
            if (v < 0) return 0;
            if (v > MaxLevel) return MaxLevel;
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

        /// <summary>封号：有封地用封地首二字（开封开国男 / 开封国公），无封地用姓氏。</summary>
        internal static string TitleOf(Hero h)
        {
            return IA.Safe("IARanks.TitleOf", () =>
            {
                int lv = LevelOf(h);
                if (lv <= 0) return "白身";
                string seal = IA.GetMeta(h, MetaSeal);
                if (string.IsNullOrEmpty(seal)) seal = DefaultSeal(h, lv);
                if (string.IsNullOrEmpty(seal)) return Names[lv];

                if (lv <= 4) return seal + "开国" + Suffix[lv];        // 开封开国男
                if (lv == 5) return seal + "县公";                     // 开封县公
                if (lv == 6) return seal + "郡公";                     // 开封郡公
                if (lv == 7) return seal + "国公";                     // 开封国公
                return seal + "亲王";                                  // 开封亲王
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
                IA.SetMeta(h, MetaVer, "2");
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

        /// <summary>主动册封（玩家花钱买爵），逐级累加费用。</summary>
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
                for (int i = cur + 1; i <= level; i++) cost += 500 + i * 250;
                if (p.Gold < cost)
                {
                    IA.Notify("国库不足：册封至" + Names[level] + "需 " + cost + " 金。");
                    return false;
                }
                p.ChangeHeroGold(-cost);
                IA.SetInt(h, MetaLevel, level);
                IA.SetMeta(h, MetaVer, "2");
                IA.SetMeta(h, MetaSeal, "");
                // 册封即视为功及此爵，军功补到门槛，免得下一日又被「按军功普升」顶回去
                int merit = IA.GetInt(h, "merit");
                if (merit < Thresholds[level]) IA.SetInt(h, "merit", Thresholds[level]);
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
                IA.SetMeta(heir, MetaVer, "2");
                IA.SetMeta(heir, MetaSeal, IA.GetMeta(dead, MetaSeal) ?? "");
                int merit = IA.GetInt(heir, "merit");
                if (merit < Thresholds[pass]) IA.SetInt(heir, "merit", Thresholds[pass]);
                IA.Notify(Name(heir) + " 承袭先爵，降封为「" + TitleOf(heir) + "」。");
                IA.Log("Inherit: " + Name(heir) + " <- " + Name(dead) + " level " + pass);
            });
        }

        internal static string Name(Hero h)
        {
            return IA.Safe("IARanks.Name", () => (h != null && h.Name != null) ? h.Name.ToString() : "（无名）", "（无名）");
        }

        /// <summary>菜单用一行：封号 · 爵等 · 军功。</summary>
        internal static string Line(Hero h)
        {
            int lv = LevelOf(h);
            return TitleOf(h) + " · " + Names[lv] + " · 军功 " + IA.GetInt(h, "merit");
        }
    }
}
