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
        private const string Marker = "||IA<<<";
        private const string MarkerEnd = ">>>";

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

        internal static Dictionary<string, string> ReadMeta(Hero h)
        {
            var result = new Dictionary<string, string>();
            string txt = RawText(h);
            int i = txt.IndexOf(Marker, StringComparison.Ordinal);
            if (i < 0) return result;
            int start = i + Marker.Length;
            int j = txt.IndexOf(MarkerEnd, start, StringComparison.Ordinal);
            if (j < 0) return result;
            string body = txt.Substring(start, j - start);
            foreach (string part in body.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                result[part.Substring(0, eq)] = part.Substring(eq + 1);
            }
            return result;
        }

        internal static void WriteMeta(Hero h, Dictionary<string, string> meta)
        {
            if (h == null) return;
            try
            {
                string txt = RawText(h);
                int i = txt.IndexOf(Marker, StringComparison.Ordinal);
                if (i >= 0)
                {
                    int start = i + Marker.Length;
                    int j = txt.IndexOf(MarkerEnd, start, StringComparison.Ordinal);
                    if (j >= 0) txt = txt.Substring(0, i) + txt.Substring(j + MarkerEnd.Length);
                }
                string body = string.Join(";", meta.Select(kv => kv.Key + "=" + kv.Value));
                h.EncyclopediaText = new TextObject(txt + Marker + body + MarkerEnd);
            }
            catch (Exception ex) { LogException("WriteMeta", ex); }
        }

        internal static string GetMeta(Hero h, string key)
        {
            string v;
            return ReadMeta(h).TryGetValue(key, out v) ? v : null;
        }

        internal static void SetMeta(Hero h, string key, string value)
        {
            var meta = ReadMeta(h);
            meta[key] = value ?? "";
            WriteMeta(h, meta);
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
