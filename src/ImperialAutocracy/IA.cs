using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>公共工具：日志、提示、以及利用可存档字段保存 Mod 元数据。</summary>
    internal static class IA
    {

        internal static string LogPath
        {
            get
            {
                try
                {
                    return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "..", "..", "Modules", "ImperialAutocracy", "logs", "mod.log"));
                }
                catch { return Path.Combine(Path.GetTempPath(), "ia_mod.log"); }
            }
        }

        internal static void Log(string msg)
        {
            try
            {
                var dir = Path.GetDirectoryName(LogPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(LogPath,
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + Environment.NewLine);
            }
            catch { }
        }

        internal static void LogException(string where, Exception ex)
        {
            Log("ERROR in " + where + ": " + ex.GetType().Name + " " + ex.Message + "\n" + ex.StackTrace);
        }

        /// <summary>安全执行：任何异常都被捕获并记录，绝不让异常冒泡导致游戏崩溃。</summary>
        internal static void Safe(string where, Action action)
        {
            try { if (action != null) action(); }
            catch (Exception ex) { LogException(where, ex); }
        }

        /// <summary>安全执行带返回值：失败时返回默认值。</summary>
        internal static T Safe<T>(string where, Func<T> func, T defaultValue)
        {
            try { if (func != null) return func(); }
            catch (Exception ex) { LogException(where, ex); }
            return defaultValue;
        }

        internal static void Notify(string msg)
        {
            try
            {
                MBInformationManager.AddQuickInformation(new TextObject(msg), 0, null, null, "");
                Log("NOTIFY: " + msg);
            }
            catch (Exception ex) { LogException("Notify", ex); }
        }

        internal static string RawText(Hero h)
        {
            if (h == null) return "";
            try { return h.EncyclopediaText != null ? (h.EncyclopediaText.Value ?? "") : ""; }
            catch { return ""; }
        }

        // ------------------------------------------------------------------
        // 元数据编解码
        //
        // Mod 的状态存在 Hero.EncyclopediaText 里（这是唯一随存档自动序列化的自由文本），
        // 但百科人物页会原样显示这段文字——旧版直接把 key=value 明文写进去，
        // 玩家在百科里会看到一大段 draft_xxx:24;post_xxx=... 的乱码。
        //
        // 现在把整段编成「零宽字符」：Bit0/Bit1 用 U+200B / U+200C 表示，
        // 定界符里夹一个 U+FEFF，既不可见、又不会与编码串本身撞车。
        // 旧档的明文段仍可读（ReadMeta 兼容），下次写入时自动转成不可见格式。
        // ------------------------------------------------------------------

        private const char Bit0 = '\u200B';
        private const char Bit1 = '\u200C';
        private const string Marker = "\u200B\u200C\u200B\u200C\uFEFF";
        private const string MarkerEnd = "\uFEFF\u200C\u200B\u200C\u200B";
        private const string MarkerLegacy = "||IA<<<";
        private const string MarkerEndLegacy = ">>>";

        private static readonly Dictionary<string, Dictionary<string, string>> MetaCache =
            new Dictionary<string, Dictionary<string, string>>();

        /// <summary>换档／回滚后必须清空，否则会读到上个存档的元数据。</summary>
        internal static void ClearMetaCache() { MetaCache.Clear(); }

        private static string KeyOf(Hero h)
        {
            try { return h != null ? (h.StringId ?? "") : ""; }
            catch { return ""; }
        }

        private static string Hide(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length * 16);
            foreach (char c in s)
                for (int i = 15; i >= 0; i--)
                    sb.Append(((c >> i) & 1) == 0 ? Bit0 : Bit1);
            return sb.ToString();
        }

        private static string Show(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length / 16 + 1);
            int bit = 0, val = 0;
            foreach (char c in s)
            {
                if (c == Bit0) { val <<= 1; bit++; }
                else if (c == Bit1) { val = (val << 1) | 1; bit++; }
                else if (c == '\r' || c == '\n' || c == '\uFEFF') continue;
                else return "";
                if (bit == 16) { sb.Append((char)val); bit = 0; val = 0; }
            }
            return bit == 0 ? sb.ToString() : "";
        }

        private static string Strip(string txt, string marker, string markerEnd)
        {
            if (string.IsNullOrEmpty(txt)) return "";
            int i = txt.IndexOf(marker, StringComparison.Ordinal);
            if (i < 0) return txt;
            int start = i + marker.Length;
            int j = txt.IndexOf(markerEnd, start, StringComparison.Ordinal);
            if (j < 0) return txt.Substring(0, i);
            return txt.Substring(0, i) + txt.Substring(j + markerEnd.Length);
        }

        /// <summary>取缓存里的字典本体（内部用）。未命中则解码一次。</summary>
        private static Dictionary<string, string> MetaRef(Hero h)
        {
            var result = new Dictionary<string, string>();
            if (h == null) return result;

            string key = KeyOf(h);
            Dictionary<string, string> cached;
            if (key.Length > 0 && MetaCache.TryGetValue(key, out cached)) return cached;

            string txt = RawText(h);
            string body = null;

            int i = txt.IndexOf(Marker, StringComparison.Ordinal);
            if (i >= 0)
            {
                int start = i + Marker.Length;
                int j = txt.IndexOf(MarkerEnd, start, StringComparison.Ordinal);
                if (j >= 0) body = Show(txt.Substring(start, j - start));
            }
            if (string.IsNullOrEmpty(body))
            {
                // 旧档：明文 key=value;key=value
                int li = txt.IndexOf(MarkerLegacy, StringComparison.Ordinal);
                if (li >= 0)
                {
                    int start = li + MarkerLegacy.Length;
                    int j = txt.IndexOf(MarkerEndLegacy, start, StringComparison.Ordinal);
                    if (j >= 0) body = txt.Substring(start, j - start);
                }
            }

            if (!string.IsNullOrEmpty(body))
            {
                foreach (string part in body.Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    result[part.Substring(0, eq)] = part.Substring(eq + 1);
                }
            }

            if (key.Length > 0) MetaCache[key] = result;
            return result;
        }

        internal static Dictionary<string, string> ReadMeta(Hero h)
        {
            return new Dictionary<string, string>(MetaRef(h));
        }

        internal static void WriteMeta(Hero h, Dictionary<string, string> meta)
        {
            if (h == null) return;
            try
            {
                string txt = RawText(h);
                txt = Strip(txt, Marker, MarkerEnd);
                txt = Strip(txt, MarkerLegacy, MarkerEndLegacy);
                string body = string.Join(";", meta.Select(kv => kv.Key + "=" + kv.Value));
                h.EncyclopediaText = new TextObject(txt + Marker + Hide(body) + MarkerEnd);

                string key = KeyOf(h);
                if (key.Length > 0) MetaCache[key] = new Dictionary<string, string>(meta);
            }
            catch (Exception ex) { LogException("WriteMeta", ex); }
        }

        internal static string GetMeta(Hero h, string key)
        {
            string v;
            return MetaRef(h).TryGetValue(key, out v) ? v : null;
        }

        internal static void SetMeta(Hero h, string key, string value)
        {
            if (h == null) return;
            value = value ?? "";
            var meta = MetaRef(h);
            string old;
            // 值没变就不要再整段重编码：一次写入要把整串元数据展开成 16 倍长的零宽字符，
            // 而翻页 / 每日结算会反复写同样的键（pol_day、milpool_page 之类），纯属白烧 CPU。
            if (meta.TryGetValue(key, out old) && old == value &&
                RawText(h).IndexOf(Marker, StringComparison.Ordinal) >= 0) return;
            meta[key] = value;
            WriteMeta(h, meta);
        }

        /// <summary>
        /// 旧档里以明文 <c>||IA&lt;&lt;&lt;…&gt;&gt;&gt;</c> 存放的元数据在百科人物页是**看得见**的
        /// （玩家反馈的「百科里一段 draft_xxx 乱码」就是它）。这里把全图英雄的明文段
        /// 就地转成零宽编码，只转一次，此后不再产生可见文字。
        /// </summary>
        internal static void MigrateLegacyMeta()
        {
            Safe("IA.MigrateLegacyMeta", () =>
            {
                int n = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null) continue;
                    string txt = RawText(h);
                    if (txt.Length == 0) continue;
                    if (txt.IndexOf(MarkerLegacy, StringComparison.Ordinal) < 0) continue;
                    if (txt.IndexOf(Marker, StringComparison.Ordinal) >= 0) continue;
                    var meta = ReadMeta(h);
                    if (meta.Count == 0) continue;
                    WriteMeta(h, meta);
                    n++;
                }
                if (n > 0) Log("IA: migrated " + n + " legacy plaintext meta blocks to hidden encoding");
            });
        }

        /// <summary>
        /// 清掉旧版「按兵种记功」留下的 draft_* 键（每个兵种一条，几百个）。
        /// 现在只保留单条 draftmerit，这些键纯属累赘，不清会把元数据撑得很长。
        /// </summary>
        internal static void DropLegacyDraftKeys(Hero p)
        {
            if (p == null) return;
            Safe("IA.DropLegacyDraft", () =>
            {
                var meta = ReadMeta(p);
                var dead = new List<string>();
                foreach (var kv in meta)
                    if (kv.Key != null && kv.Key.StartsWith("draft_", StringComparison.Ordinal)) dead.Add(kv.Key);
                if (dead.Count == 0) return;
                foreach (string k in dead) meta.Remove(k);
                WriteMeta(p, meta);
                Log("IA: dropped " + dead.Count + " legacy draft_* keys");
            });
        }

        internal static bool HasFlag(Hero h, string flag)
        {
            string v = GetMeta(h, flag);
            return v == "1";
        }

        internal static void SetFlag(Hero h, string flag, bool on)
        {
            SetMeta(h, flag, on ? "1" : "0");
        }

        internal static int GetInt(Hero h, string key, int defaultValue = 0)
        {
            string v = GetMeta(h, key);
            int result;
            return int.TryParse(v, out result) ? result : defaultValue;
        }

        internal static void SetInt(Hero h, string key, int value)
        {
            SetMeta(h, key, value.ToString());
        }

        internal static bool IsAliveAndActive(Hero h)
        {
            return h != null && h.IsAlive && !h.IsDisabled && !h.IsDead;
        }

        // 中文姓名生成（用于士兵升爵后获得名字）
        private static readonly string[] Surnames = { "赵", "钱", "孙", "李", "周", "吴", "郑", "王", "冯", "陈", "褚", "卫", "蒋", "沈", "韩", "杨", "朱", "秦", "尤", "许", "何", "吕", "施", "张", "孔", "曹", "严", "华", "金", "魏", "陶", "姜", "戚", "谢", "邹", "喻", "柏", "水", "窦", "章", "云", "苏", "潘", "葛", "奚", "范", "彭", "郎", "鲁", "韦", "昌", "马", "苗", "凤", "花", "方", "俞", "任", "袁", "柳", "酆", "鲍", "史", "唐" };
        private static readonly string[] GivenNames = { "勇", "忠", "义", "武", "烈", "刚", "毅", "雄", "杰", "俊", "英", "豪", "龙", "虎", "豹", "彪", "威", "猛", "胜", "利", "安", "邦", "定", "国", "兴", "旺", "福", "寿", "康", "宁", "平", "顺", "文", "德", "仁", "礼", "智", "信", "谦", "恭", "俭", "让", "贤", "良", "才", "学", "书", "谋", "略", "韬", "钺", "锋", "锐", "坚", "壁", "垒", "旗", "鼓", "角", "翎" };

        internal static string RandomChineseName()
        {
            int s = MBRandom.RandomInt(Surnames.Length);
            int g = MBRandom.RandomInt(GivenNames.Length);
            // 部分取双字名，更像古代人名
            if (MBRandom.RandomFloat < 0.45f)
            {
                int g2 = MBRandom.RandomInt(GivenNames.Length);
                if (g2 == g) g2 = (g2 + 1) % GivenNames.Length;
                return Surnames[s] + GivenNames[g] + GivenNames[g2];
            }
            return Surnames[s] + GivenNames[g];
        }

        internal static Hero Player { get { return Hero.MainHero; } }

        internal static Kingdom PlayerKingdom
        {
            get
            {
                Hero p = Player;
                if (p == null || p.Clan == null) return null;
                return p.Clan.Kingdom;
            }
        }
    }
}
