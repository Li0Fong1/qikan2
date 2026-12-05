using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 人选名单的通用「范围筛选 + 分页 + 归类标签」层。
    ///
    /// 为什么需要它：菜单每个只能铺固定几行选项，早先直接把「按能力排序后的前 12 名」
    /// 一次性列出来，结果分数偏低的本族子弟、伙伴永远挤不进前 12 行 —— 看起来就像
    /// 「授官不包含家族成员」。现在改为：范围可切（全体／本族／伙伴／军中）、每页 8 人、
    /// 可前后翻页，并给每人打上归属标签，任何一类人都一定能被翻到。
    /// </summary>
    internal static class IAPick
    {
        internal const int PageSize = 8;

        /// <summary>范围循环顺序：全体 → 本族 → 伙伴 → 军中 → 全体。</summary>
        internal static readonly string[] Scopes = { "all", "clan", "companion", "army" };

        internal static string ScopeLabel(string s)
        {
            switch (s)
            {
                case "clan": return "本族";
                case "companion": return "伙伴";
                case "army": return "军中";
                default: return "全体";
            }
        }

        internal static string NextScope(string s)
        {
            int i = Array.IndexOf(Scopes, s);
            if (i < 0) i = 0;
            return Scopes[(i + 1) % Scopes.Length];
        }

        // ------------------------------------------------------------------
        // 状态存取（挂在玩家身上，随存档保存）
        // ------------------------------------------------------------------

        internal static string GetScope(string key)
        {
            Hero p = IA.Player;
            if (p == null) return "all";
            string v = IA.GetMeta(p, key + "_scope");
            return Array.IndexOf(Scopes, v) >= 0 ? v : "all";
        }

        internal static void SetScope(string key, string v)
        {
            Hero p = IA.Player;
            if (p == null) return;
            IA.SetMeta(p, key + "_scope", Array.IndexOf(Scopes, v) >= 0 ? v : "all");
        }

        internal static int GetPage(string key)
        {
            Hero p = IA.Player;
            if (p == null) return 0;
            int v = IA.GetInt(p, key + "_page");
            return v < 0 ? 0 : v;
        }

        internal static void SetPage(string key, int v)
        {
            Hero p = IA.Player;
            if (p == null) return;
            IA.SetInt(p, key + "_page", v < 0 ? 0 : v);
        }

        internal static int PageCount(int total)
        {
            if (total <= 0) return 1;
            return (total + PageSize - 1) / PageSize;
        }

        internal static int ClampPage(int page, int total)
        {
            int last = PageCount(total) - 1;
            if (page > last) return last;
            return page < 0 ? 0 : page;
        }

        // ------------------------------------------------------------------
        // 归属归类
        // ------------------------------------------------------------------

        internal static bool IsCompanion(Hero h, Hero p)
        {
            if (h == null || p == null || p.Clan == null) return false;
            try
            {
                foreach (Hero c in p.Clan.Companions)
                    if (c == h) return true;
            }
            catch { }
            return false;
        }

        /// <summary>归属标签：伴（伙伴）／族（本族）／军（在外带兵）／臣（本国贵族）／客（在野）。</summary>
        internal static string RelationTag(Hero h, Hero p)
        {
            if (h == null) return "？";
            try
            {
                if (p != null && p.Clan != null)
                {
                    if (IsCompanion(h, p)) return "伴";
                    if (h.Clan != null && h.Clan == p.Clan) return "族";
                }
                if (h.PartyBelongedTo != null) return "军";
                if (p != null && p.Clan != null && p.Clan.Kingdom != null &&
                    h.Clan != null && h.Clan.Kingdom == p.Clan.Kingdom) return "臣";
            }
            catch { }
            return "客";
        }

        /// <summary>按范围过滤。all 原样返回（保留调用方已排好的顺序）。</summary>
        internal static List<Hero> Filter(List<Hero> src, string scope, Hero p)
        {
            var result = new List<Hero>();
            if (src == null) return result;
            if (string.IsNullOrEmpty(scope) || scope == "all") return src;

            foreach (Hero h in src)
            {
                if (h == null) continue;
                bool ok = false;
                switch (scope)
                {
                    case "clan":
                        ok = p != null && p.Clan != null && h.Clan != null && h.Clan == p.Clan &&
                             !IsCompanion(h, p);
                        break;
                    case "companion":
                        ok = IsCompanion(h, p);
                        break;
                    case "army":
                        ok = h.PartyBelongedTo != null;
                        break;
                }
                if (ok && !result.Contains(h)) result.Add(h);
            }
            return result;
        }

        // ------------------------------------------------------------------
        // 名单缓存：菜单刷新每 0.3s 一次、且每行都会重算一遍名单，
        // 全量遍历英雄列表开销不小，这里按 key 缓存 0.6 秒。
        // ------------------------------------------------------------------

        private class Entry
        {
            internal List<Hero> List;
            internal DateTime At;
        }

        private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>();
        private const double CacheMs = 600;

        internal static List<Hero> Cached(string key, Func<List<Hero>> build)
        {
            Entry e;
            DateTime now = DateTime.UtcNow;
            if (Cache.TryGetValue(key, out e) && e != null && (now - e.At).TotalMilliseconds < CacheMs)
                return new List<Hero>(e.List);   // 返回副本：调用方常会原地 Sort，不能污染缓存本体

            var list = new List<Hero>();
            try
            {
                List<Hero> built = build != null ? build() : null;
                if (built != null) list = built;
            }
            catch (Exception ex) { IA.LogException("IAPick.Cached:" + key, ex); }

            Cache[key] = new Entry { List = list, At = now };

            // 简单防膨胀：条目过多时清掉过期的
            if (Cache.Count > 48)
            {
                var stale = new List<string>();
                foreach (var kv in Cache)
                    if ((now - kv.Value.At).TotalMilliseconds > CacheMs * 4) stale.Add(kv.Key);
                foreach (string k in stale) Cache.Remove(k);
            }
            return new List<Hero>(list);   // 同上：缓存与调用方各持一份
        }

        internal static void Invalidate()
        {
            Cache.Clear();
        }

        /// <summary>「范围：全体 · 共 42 人 · 第 1/6 页」</summary>
        internal static string StatusLine(string scope, int total, int page)
        {
            return "范围 " + ScopeLabel(scope) + " · 共 " + total + " 人 · 第 " +
                   (page + 1) + "/" + PageCount(total) + " 页";
        }
    }
}
