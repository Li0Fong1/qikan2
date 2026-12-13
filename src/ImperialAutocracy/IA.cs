using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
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

        private static int _devMode = -1;

        /// <summary>
        /// 开发期设施（dev 指令文件轮询、相机帧钩子、地形探针）的总开关。
        /// 只有模块根目录存在 probe.on 才启用——发行包里不放这个文件，玩家侧一行都不会跑，
        /// 也就没有每帧 File.Exists 的 IO 开销。
        /// </summary>
        internal static bool DevMode
        {
            get
            {
                if (_devMode >= 0) return _devMode == 1;
                try
                {
                    string root = Path.GetDirectoryName(Path.GetDirectoryName(LogPath));
                    _devMode = root != null && File.Exists(Path.Combine(root, "probe.on")) ? 1 : 0;
                }
                catch { _devMode = 0; }
                return _devMode == 1;
            }
        }

        // 日志轮转：一个战役玩几百小时后 mod.log 会长到几十 MB，而每次写日志都要
        // 重新打开整份文件。超过 4MB 就滚一份 .1（只留一代），旧档排查仍够用。
        private const long LogRotateBytes = 4L * 1024 * 1024;

        internal static void Log(string msg)
        {
            try
            {
                var dir = Path.GetDirectoryName(LogPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > LogRotateBytes)
                {
                    string bak = LogPath + ".1";
                    try
                    {
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(LogPath, bak);
                    }
                    catch { }
                }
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

        // 通知分级：0 全部 / 1 精简（默认）/ 2 仅要闻。
        private static readonly Dictionary<string, long> NotifySeen = new Dictionary<string, long>();
        private static int NotifyBurst = 0;
        private static long NotifyBurstStart = 0;

        /// <summary>消息档位：0 详尽 / 1 精简 / 2 要闻；存玩家 meta，随存档。</summary>
        internal static int NotifyMode
        {
            get { int m = GetInt(Player, "notifymode", 1); return m < 0 || m > 2 ? 1 : m; }
            set { SetInt(Player, "notifymode", value < 0 || value > 2 ? 1 : value); }
        }

        /// <summary>要闻：诏命、战事、升降、结军等军国大事，任何档位都弹。
        /// 玩家主动操作（授官/封赏/铨叙/颁赐/兴工等）与重大政务后果一律算要闻——
        /// 按钮点了没反馈玩家就不知道数据如何，这是硬要求。</summary>
        private static bool IsVital(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            string[] keys = { "诏", "敕", "结军", "军团", "奉诏", "进讨", "攻", "陷", "捷", "败",
                              "升", "降", "罢", "废", "立", "叛", "战", "亲征", "驾崩", "袭", "捷报",
                              "不可", "未能", "不足", "失败", "无兵", "未成",
                              // 授官铨叙：授/拜/除/铨/补（补缺、补员、铨补）
                              "授", "拜", "除", "铨", "补",
                              // 封赏册立：封爵、册封、赐爵赐物、颁赐
                              "封", "册", "赐",
                              // 黜陟纠劾与考课：能者上庸者下的可见结果
                              "黜", "擢", "陟", "劾", "朝考",
                              // 赴任出镇：官员是否真到岗
                              "赴任", "出镇",
                              // 重大后果：皇嗣、工务、钱粮入库
                              "诞下", "夭折", "小产", "有孕", "完婚", "选秀",
                              "工竣", "入库", "国库", "特旨", "外戚" };
            foreach (string k in keys) if (msg.IndexOf(k, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>快讯降噪：同文 30 秒内不重弹；精简档要闻保留、琐事合并成 10 秒 1 条。</summary>
        internal static void Notify(string msg)
        {
            Log("NOTIFY: " + msg);
            try
            {
                int mode = NotifyMode;
                bool vital = IsVital(msg);
                if (mode >= 2 && !vital) return;         // 要闻档：只留军国大事
                long now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
                lock (NotifySeen)
                {
                    long last;
                    if (NotifySeen.TryGetValue(msg, out last) && now - last < 30000) return;
                    // 合并时段：清理过期键，避免字典无限增长
                    if (NotifySeen.Count > 256)
                        foreach (string k in NotifySeen.Keys.ToArray())
                            if (now - NotifySeen[k] > 60000) NotifySeen.Remove(k);
                    NotifySeen[msg] = now;
                    if (mode == 1 && !vital)
                    {
                        if (now - NotifyBurstStart > 10000) { NotifyBurstStart = now; NotifyBurst = 0; }
                        if (NotifyBurst >= 2) return;      // 琐事每 10 秒最多 2 条
                        NotifyBurst++;
                    }
                }
                MBInformationManager.AddQuickInformation(new TextObject(msg), 0, null, null, "");
            }
            catch (Exception ex) { LogException("Notify", ex); }
        }

        /// <summary>
        /// 静默改关系。引擎的 ApplyPlayerRelation 带两个「弹提示」开关，全开时
        /// 赐爵、诏令、考课这些批量操作会在屏幕中央刷出几十条
        /// 「你与某某的关系+5，现为100」——这是引擎原生快讯，绕不过去，只能不给它弹。
        /// 关系值本身照常变化，玩家在人物页随时可查。
        /// </summary>
        internal static void Rel(Hero h, int delta)
        {
            if (h == null || delta == 0) return;
            Safe("IA.Rel", () => TaleWorlds.CampaignSystem.Actions.ChangeRelationAction
                .ApplyPlayerRelation(h, delta, false, false));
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
        private static int _metaGen = -1;   // IAMetaBehavior 载入世代：变了就清缓存

        /// <summary>
        /// 元数据的正规存档容器（IAMetaBehavior，随存档自动序列化）。
        /// EncyclopediaText 只在读旧档时当一次性迁移来源，之后一律清空不再使用。
        /// </summary>
        internal static IAMetaBehavior MetaStore;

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
            // 必须循环剥掉「所有」隐藏段：旧档同一条百科可能写过多次零宽段，
            // 只剥第一处会让 MetaRef 每次缓存失效后又检测到下一处，
            // 反复迁移刷日志（10:30 实测 4 分钟刷 1128 次）。
            if (string.IsNullOrEmpty(txt)) return "";
            string s = txt;
            int guard = 0;
            while (guard++ < 64)
            {
                int i = s.IndexOf(marker, StringComparison.Ordinal);
                if (i < 0) break;
                int start = i + marker.Length;
                int j = s.IndexOf(markerEnd, start, StringComparison.Ordinal);
                s = j < 0 ? s.Substring(0, i) : s.Substring(0, i) + s.Substring(j + markerEnd.Length);
            }
            return s;
        }

        /// <summary>从 EncyclopediaText 原文解码旧版元数据（零宽编码段或明文段），无则返回空表。</summary>
        private static Dictionary<string, string> DecodeLegacy(string txt)
        {
            var result = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(txt)) return result;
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
                // 更旧的档：明文 key=value;key=value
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
            return result;
        }

        /// <summary>把 EncyclopediaText 里的元数据段剥掉，只留可见文本。</summary>
        private static void CleanEncyclopedia(Hero h, string txt)
        {
            try
            {
                if (string.IsNullOrEmpty(txt)) return;
                string clean = Strip(txt, Marker, MarkerEnd);
                clean = Strip(clean, MarkerLegacy, MarkerEndLegacy);
                if (clean != txt) h.EncyclopediaText = new TextObject(clean);
            }
            catch (Exception ex) { LogException("IA.CleanEncyclopedia " + KeyOf(h), ex); }
        }

        /// <summary>取缓存里的字典本体（内部用）。未命中则从行为容器读取，旧档数据就地迁移。</summary>
        private static Dictionary<string, string> MetaRef(Hero h)
        {
            var result = new Dictionary<string, string>();
            if (h == null) return result;

            // 读档期间可能先缓存了空表；SyncData 载入后 Generation 自增，这里必须失效，
            // 否则 SetMeta 会把刚读进来的爵位/军功/官职整份覆盖掉。
            int gen = MetaStore != null ? IAMetaBehavior.Generation : 0;
            if (gen != _metaGen) { MetaCache.Clear(); _metaGen = gen; }

            string key = KeyOf(h);
            Dictionary<string, string> cached;
            if (key.Length > 0 && MetaCache.TryGetValue(key, out cached)) return cached;

            // 1) 正规存储（IAMetaBehavior 随存档持久化）
            if (MetaStore != null && key.Length > 0) result = MetaStore.GetHero(key);

            // 2) 旧档迁移：EncyclopediaText 里还挂着零宽/明文段的，读出后并入并立刻清除。
            //    这一步做完，存档里就不再有任何超长隐藏字符串。
            string txt = RawText(h);
            var legacy = DecodeLegacy(txt);
            if (legacy.Count > 0)
            {
                if (result.Count == 0) result = legacy;
                else foreach (var kv in legacy) if (!result.ContainsKey(kv.Key)) result[kv.Key] = kv.Value;
                if (MetaStore != null && key.Length > 0) MetaStore.SetHeroGuarded(key, result);
                CleanEncyclopedia(h, txt);
                Log("IA: migrated " + legacy.Count + " meta keys of " + key + " from EncyclopediaText to save-store");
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
                string key = KeyOf(h);
                if (MetaStore != null && key.Length > 0) MetaStore.SetHeroGuarded(key, meta);

                // EncyclopediaText 从此只保留可见文本，不再承载任何元数据。
                CleanEncyclopedia(h, RawText(h));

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
            // 引擎单条字符串按有符号短整型记长（上限 32767 字节）。IAMetaBehavior 里
            // 每个键值都是一条独立字符串，日志/名册这类 string.Join 一旦超限，
            // 写档瞬间就把整个存档写坏、读档报「数组维度超过了支持的范围」。
            // 统一在入口截断到 24000 字节（中文约 8000 字），宁可丢尾部日志也不炸档。
            if (value.Length > 6000 && Encoding.UTF8.GetByteCount(value) > 24000)
            {
                // 纯二分收敛：每步 GetByteCount 全量扫描，log2(n) 次，最坏十几次。
                int lo = 1, hi = value.Length, cut = 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    if (Encoding.UTF8.GetByteCount(value.Substring(0, mid)) <= 24000) { cut = mid; lo = mid + 1; }
                    else hi = mid - 1;
                }
                // 避免截在代理对中间产生半个字符。
                while (cut > 1 && char.IsHighSurrogate(value[cut - 1]) && cut < value.Length && char.IsLowSurrogate(value[cut]))
                    cut--;
                value = value.Substring(0, cut);
            }
            // 空值等于「没有这个键」：旧版把 "" 原样存进档，实测 office2 一项就积了
            // 1178 条空值垃圾（另有 jinshi=0 等），白撑存档、拖慢读档。统一转为删键。
            if (value.Length == 0) { DropMeta(h, key); return; }
            var meta = MetaRef(h);
            string old;
            // 值没变就不要再整段重写：翻页 / 每日结算会反复写同样的键，纯属白烧 CPU。
            if (meta.TryGetValue(key, out old) && old == value) return;
            meta[key] = value;
            // 单键写入：绝不用当前缓存整份覆写该角色元数据。
            // 缓存若因读档时序而陈旧，整份覆写会抹掉爵位、军功、官职、任免等所有字段。
            string heroId = KeyOf(h);
            if (MetaStore != null && heroId.Length > 0) MetaStore.SetValue(heroId, key, value);
            else WriteMeta(h, meta);
        }

        /// <summary>
        /// 全图迁移：把所有在世领主 EncyclopediaText 里残留的旧版元数据段
        /// （零宽编码段或更旧的明文段）搬到 IAMetaBehavior 存储里，并把原文清干净。
        /// 读档自愈阶段调用一次；之后存档里不再有任何超长隐藏字符串。
        /// </summary>
        /// <summary>
        /// 兜底护栏：引擎单条字符串按有符号短整型记长（上限 32767 字节），
        /// 任何来源把百科文本写超都会让存档在保存瞬间损坏。这里把超长文本截到
        /// 24000 字节以内（中文约 8000 字），只在真超限时动手并记录日志。
        /// </summary>
        internal static int SanitizeLongEncyclopedia()
        {
            int n = 0;
            Safe("IA.SanitizeEncyclopedia", () =>
            {
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null) continue;
                    string txt = RawText(h);
                    if (string.IsNullOrEmpty(txt)) continue;
                    if (Encoding.UTF8.GetByteCount(txt) <= 24000) continue;
                    string s = txt;
                    while (s.Length > 0 && Encoding.UTF8.GetByteCount(s) > 24000)
                        s = s.Substring(0, s.Length / 2);
                    try { h.EncyclopediaText = new TextObject(s); }
                    catch { continue; }
                    Log("IA: truncated overlong EncyclopediaText of " + KeyOf(h) +
                        " (" + Encoding.UTF8.GetByteCount(txt) + " -> " + Encoding.UTF8.GetByteCount(s) + " bytes)");
                    n++;
                }
            });
            return n;
        }

        internal static void MigrateLegacyMeta()
        {
            Safe("IA.MigrateMeta", () =>
            {
                int n = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null) continue;
                    string txt = RawText(h);
                    if (string.IsNullOrEmpty(txt)) continue;
                    if (txt.IndexOf(Marker, StringComparison.Ordinal) < 0 &&
                        txt.IndexOf(MarkerLegacy, StringComparison.Ordinal) < 0) continue;
                    MetaCache.Remove(KeyOf(h));
                    MetaRef(h);   // 缓存未命中路径会自动：读旧段 → 并入存储 → 清理原文
                    n++;
                }
                if (n > 0)
                    Log("IA: migrated " + n + " heroes' meta out of EncyclopediaText; store entries=" +
                        (MetaStore != null ? MetaStore.EntryCount.ToString() : "0"));
                SanitizeLongEncyclopedia();
                PurgeDeadKeys();
            });
        }

        /// <summary>
        /// 只写不读的历史死键：早期版本写入后从未有读取路径，留着只会撑大存档。
        /// 读档自愈时统一清掉，之后新代码也不再写这些键。
        /// </summary>
        private static readonly string[] DeadKeys =
        {
            "born", "courtpost", "waiei", "wedto", "pol_next", "tianzi", "milseljie",
        };

        internal static void PurgeDeadKeys()
        {
            Safe("IA.PurgeDeadKeys", () =>
            {
                int n = 0;
                var seen = new List<Hero>();
                try { foreach (Hero h in Hero.AllAliveHeroes) if (h != null) seen.Add(h); } catch { }
                Hero me = Player;
                if (me != null && !seen.Contains(me)) seen.Add(me);
                foreach (Hero h in seen)
                {
                    foreach (string k in DeadKeys)
                    {
                        if (GetMeta(h, k) == null) continue;
                        DropMeta(h, k);
                        n++;
                    }
                }
                if (n > 0) Log("IA: purged " + n + " dead meta keys");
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
            // 关标记直接删键：旧版写 "0" 会在存档里留下大量无意义条目
            // （实测 jinshi 一项就有 1099 条 "0"），既撑大存档也拖慢读档。
            if (!on) { DropMeta(h, flag); return; }
            SetMeta(h, flag, "1");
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

        /// <summary>删掉一个键（清理失效的军令、失效任所等）。</summary>
        internal static void DropMeta(Hero h, string key)
        {
            if (h == null || string.IsNullOrEmpty(key)) return;
            try
            {
                var meta = MetaRef(h);
                if (!meta.Remove(key)) return;
                string id = KeyOf(h);
                if (MetaStore != null && id.Length > 0) MetaStore.RemoveValue(id, key);
                else WriteMeta(h, meta);
            }
            catch (Exception ex) { LogException("IA.DropMeta", ex); }
        }

        /// <summary>列出该角色在存档里的全部键（用于清理与自检）。</summary>
        internal static List<string> MetaKeys(Hero h)
        {
            var keys = new List<string>();
            if (h == null) return keys;
            foreach (var kv in MetaRef(h)) keys.Add(kv.Key);
            return keys;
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

        /// <summary>
        /// 玩家角色。开新战役的极早期 Hero.MainHero 自身会抛 NRE（Campaign 尚未建好），
        /// 这里吞掉并回 null，让所有调用方的 `if (p == null) return` 正常生效，
        /// 避免把「玩家还没登场」这种正常时序问题升级成 SetupBehaviors 初始化中断。
        /// </summary>
        internal static Hero Player
        {
            get
            {
                try { return Hero.MainHero; }
                catch { return null; }
            }
        }

        /// <summary>
        /// 玩家是否为本国君主（或其家族执掌王国）。朝堂各菜单都以此为准入门槛，
        /// 日结也必须用同一判据：否则当封臣时菜单看不见、后台却每天照发六部收入与百官俸禄。
        /// </summary>
        internal static bool IsRuler()
        {
            try
            {
                Hero p = Player;
                return p != null && p.Clan != null && p.Clan.Kingdom != null &&
                       p.Clan.Kingdom.RulingClan == p.Clan;
            }
            catch { return false; }
        }

        internal static Kingdom PlayerKingdom
        {
            get
            {
                Hero p = Player;
                if (p == null || p.Clan == null) return null;
                return p.Clan.Kingdom;
            }
        }

        // ------------------------------------------------------------------
        // 兵力上限：任何后台结算都不许把据点兵力顶破上限。
        // ------------------------------------------------------------------

        /// <summary>据点的民兵上限：城镇 400、城堡 300。</summary>
        internal static float MilitiaCap(Settlement st)
        {
            if (st == null) return 0f;
            try { return st.IsTown ? 400f : 300f; } catch { return 0f; }
        }

        /// <summary>按上限增减民兵，返回实际变化量。</summary>
        internal static float AddMilitia(Settlement st, float delta)
        {
            if (st == null || delta == 0f) return 0f;
            try
            {
                float cap = MilitiaCap(st);
                float before = st.Militia;
                float next;
                if (delta > 0f)
                {
                    // 只挡「向上增长」，绝不把已超上限的存量强行砍下来。
                    if (before >= cap) return 0f;
                    next = Math.Min(cap, before + delta);
                }
                else
                {
                    next = Math.Max(0f, before + delta);
                }
                if (next != before) st.Militia = next;
                return next - before;
            }
            catch { return 0f; }
        }

        /// <summary>守军还能再补多少人：以引擎给出的队伍上限为准，缺上限时按城镇 600、城堡 400 兜底。</summary>
        internal static int GarrisonRoom(Settlement st)
        {
            if (st == null) return 0;
            try
            {
                Town t = st.Town;
                if (t == null) return 0;
                MobileParty g = t.GarrisonParty;
                if (g == null || g.MemberRoster == null) return 0;
                int cap = 0;
                try { cap = g.Party.PartySizeLimit; } catch { }
                if (cap <= 0) cap = st.IsTown ? 600 : 400;
                return Math.Max(0, cap - g.MemberRoster.TotalManCount);
            }
            catch { return 0; }
        }
    }
}
