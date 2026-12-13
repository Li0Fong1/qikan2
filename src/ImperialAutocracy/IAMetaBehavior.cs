using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// Mod 元数据的正规存档容器。
    ///
    /// 旧版把全部状态拼成一条零宽字符串塞进 Hero.EncyclopediaText。引擎写档时
    /// 单条字符串按「编码后总长」用 16 位有符号短整型记录，一旦超过 32767
    /// （零宽编码会把每个字符放大 48 倍，元数据约 682 个真实字符就触顶）长度
    /// 回绕，读档错位，直接报「数组维度超过了支持的范围」——档在写下的瞬间
    /// 就已经坏了。
    ///
    /// 这里改用行为可保存字段逐条存储：每条记录是独立的小字符串
    /// 「heroId \u0001 key \u0001 value」，不存在任何单条长度上限。
    /// EncyclopediaText 从此不再承载任何元数据（读档时旧数据自动迁移并清除）。
    /// </summary>
    public class IAMetaBehavior : CampaignBehaviorBase
    {
        private List<string> _entries = new List<string>();
        private const char Sep = '\u0001';
        private readonly object _lock = new object();

        // 内存索引：heroId → (key → value)。旧版每次读都 foreach 全部条目线性扫描、
        // 每次写都 RemoveAll 全表——2.4 万条条目下，菜单刷新与日结的成千上万次读写
        // 直接把帧率拖垮（实测卡顿主因）。索引后读 O(1)、写 O(1)，_entries 只在存盘时
        // 由索引重建一次（顺带剔除空值，条目数可降三成）。
        private Dictionary<string, Dictionary<string, string>> _index =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        /// <summary>
        /// 存档载入了新条目就自增。IA 的静态缓存必须据此失效：
        /// 读档期间若先缓存了空表，之后任何 SetMeta 都会把整份玩家元数据覆盖掉。
        /// </summary>
        internal static int Generation;

        /// <summary>
        /// 容器是否已完成一次 SyncData。true 之前（读档的 SyncData 还没跑）
        /// _entries 只是空表——这期间的任何写入都会被随后的反序列化直接顶掉，
        /// 等于写了个寂寞，还会让调用方误以为已存档。所以一律挡下并记日志。
        /// </summary>
        internal static bool DataReady;

        /// <summary>
        /// 存档键版本号。字段/键名有破坏性改动时加一，读档时据此判断要不要跑迁移。
        /// 存在保留角色 "__ia__" 的 schema 键里：老档没有这个键 → 视为 v1。
        /// 列表：
        ///   v1 零宽串时代（EncyclopediaText）
        ///   v2 IA_MetaEntries 单键存储 + 磁盘快照（当前）
        /// </summary>
        internal const int SchemaVersion = 2;
        private const string SchemaOwner = "__ia__";
        private const string SchemaKey = "schema";

        public override void RegisterEvents() { }

        public override void SyncData(IDataStore dataStore)
        {
            try
            {
                // 存盘前把索引摊平回 _entries（剔除空值，条目更小），否则写进档的还是旧列表。
                try { if (dataStore.IsSaving) _entries = Flatten(); } catch { }
                dataStore.SyncData("IA_MetaEntries", ref _entries);
                // 极端情况下存档字段可能为 null（损坏的存档或引擎未初始化），
                // 后续所有 foreach (_entries) 都会 NRE，IA.Safe 虽然吞掉异常但会导致
                // 元数据系统整体静默瘫痪。直接补一份空表即可安全降级。
                if (_entries == null) { _entries = new List<string>(); IA.Log("IAMetaBehavior: _entries was null, repaired to empty list."); }
                if (dataStore.IsLoading)
                {
                    DataReady = true;
                    RebuildIndex();     // 灌入内存索引后，后续所有读都走 O(1)
                    // 先补快照（若存档里的玩家状态被清空过），再抬世代号把缓存清掉，
                    // 这样任何后续读都能看到补回来的爵位/军功/官职。
                    IA.Safe("meta.restore", () => RestoreFromSnapshot());
                    Generation++;
                    IA.Safe("meta.schema", () => CheckSchema());
                    IA.Log("IAMetaBehavior loaded entries=" + _entries.Count + " gen=" + Generation);
                    try
                    {
                        var raw = new System.Text.StringBuilder();
                        for (int i = 0; i < _entries.Count && i < 3; i++)
                            raw.Append("[" + (_entries[i] ?? "null").Replace(Sep, '|') + "]");
                        IA.Log("meta load sample: " + raw);
                        var pk = GetHero("main_hero");
                        var keys = new System.Text.StringBuilder();
                        foreach (var kv in pk) keys.Append(kv.Key).Append('=').Append(kv.Value).Append(' ');
                        IA.Log("meta load main_hero (" + pk.Count + "): " + keys);
                    }
                    catch (Exception ex2) { IA.LogException("meta load sample", ex2); }
                }
                else
                {
                    DataReady = true;
                    string pth = SnapshotPath;
                    IA.Safe("meta.snapshot", () => SaveSnapshot(pth));
                    IA.Log("IAMetaBehavior saved entries=" + _entries.Count);
                }
            }
            catch (Exception ex) { IA.LogException("IAMetaBehavior.SyncData", ex); }
        }

        private static string[] Parts(string e)
        {
            return e.Split(Sep);
        }

        /// <summary>
        /// 读档时核对存档键版本：老档没有版本号就按 v1 记一笔，然后打上当前版本。
        /// 将来若某次改动不能向后兼容，就在这里按 have 分支跑迁移，而不是散在各处猜。
        /// </summary>
        private void CheckSchema()
        {
            var meta = GetHero(SchemaOwner);
            string raw;
            meta.TryGetValue(SchemaKey, out raw);
            int have;
            int.TryParse(raw, out have);
            if (have == SchemaVersion) return;
            if (have <= 0) IA.Log("meta schema: 旧档无版本号，按 v1 处理 → 升到 v" + SchemaVersion);
            else IA.Log("meta schema: v" + have + " → v" + SchemaVersion);
            SetValue(SchemaOwner, SchemaKey, SchemaVersion.ToString());
        }

        /// <summary>由 _entries 重建内存索引（读档后调用一次）。同一键后写覆盖先写。</summary>
        private void RebuildIndex()
        {
            lock (_lock)
            {
                _index = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                foreach (string e in _entries)
                {
                    if (string.IsNullOrEmpty(e)) continue;
                    string[] p = e.Split(Sep);
                    if (p.Length != 3) continue;
                    Dictionary<string, string> m;
                    if (!_index.TryGetValue(p[0], out m)) { m = new Dictionary<string, string>(StringComparer.Ordinal); _index[p[0]] = m; }
                    m[p[1]] = p[2];
                }
            }
        }

        /// <summary>把索引摊平成条目列表（存盘用）。空值不入档：占 27% 且无意义。</summary>
        private List<string> Flatten()
        {
            lock (_lock)
            {
                var list = new List<string>();
                foreach (var hm in _index)
                {
                    if (string.IsNullOrEmpty(hm.Key)) continue;
                    foreach (var kv in hm.Value)
                        if (!string.IsNullOrEmpty(kv.Value))
                            list.Add(hm.Key + Sep + kv.Key + Sep + kv.Value);
                }
                return list;
            }
        }

        internal Dictionary<string, string> GetHero(string heroId)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(heroId)) return result;
            lock (_lock)
            {
                Dictionary<string, string> m;
                if (_index.TryGetValue(heroId, out m))
                    foreach (var kv in m) result[kv.Key] = kv.Value;
            }
            return result;
        }

        internal void SetHero(string heroId, Dictionary<string, string> meta)
        {
            if (string.IsNullOrEmpty(heroId)) return;
            int before = CountFor(heroId);
            // 整份覆写是清空风险的唯一来源，逐次留痕：谁把 40 个键写成 3 个，一眼可见。
            IA.Log("meta bulk write " + heroId + ": " + before + " -> " + (meta != null ? meta.Count : 0));
            lock (_lock)
            {
                var m = new Dictionary<string, string>(StringComparer.Ordinal);
                if (meta != null) foreach (var kv in meta) m[kv.Key] = kv.Value ?? "";
                _index[heroId] = m;
            }
        }

        /// <summary>只写一个键：绝不整份覆写该角色的其它元数据（爵位/军功/官职/任免并存）。</summary>
        internal void SetValue(string heroId, string key, string value)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(key)) return;
            if (!DataReady)
            {
                // 读档尚未灌入时写入必被覆盖，直接丢弃（读档窗口内不该有正规写入，
                // 迁移/补丁类工作全部挪到 OnSessionLaunched）。
                IA.Log("meta write skipped (before load): " + heroId + "." + key + "=" + (value ?? ""));
                return;
            }
            lock (_lock)
            {
                Dictionary<string, string> m;
                if (!_index.TryGetValue(heroId, out m)) { m = new Dictionary<string, string>(StringComparer.Ordinal); _index[heroId] = m; }
                m[key] = value ?? "";
            }
        }

        /// <summary>删掉一个键（元数据清理用）。</summary>
        internal void RemoveValue(string heroId, string key)
        {
            if (string.IsNullOrEmpty(heroId) || string.IsNullOrEmpty(key)) return;
            if (!DataReady) return;
            lock (_lock)
            {
                Dictionary<string, string> m;
                if (_index.TryGetValue(heroId, out m)) m.Remove(key);
            }
        }

        /// <summary>整份写入（仅迁移与清键使用）：同样受「容器未就绪」保护。</summary>
        internal void SetHeroGuarded(string heroId, Dictionary<string, string> meta)
        {
            if (!DataReady) { IA.Log("meta bulk write skipped (before load): " + heroId); return; }
            SetHero(heroId, meta);
        }

        internal int CountFor(string heroId)
        {
            if (string.IsNullOrEmpty(heroId)) return 0;
            lock (_lock)
            {
                Dictionary<string, string> m;
                return _index.TryGetValue(heroId, out m) ? m.Count : 0;
            }
        }

        /// <summary>读档自检：条目数写进日志，便于确认 SyncData 真的持久化了。</summary>
        internal int EntryCount
        {
            get { lock (_lock) { return _index.Values.Sum(m => m.Count); } }
        }

        // ------------------------------------------------------------------
        // 磁盘快照：存档之外的第二份账本
        //
        // 存档一旦被清（历史 bug 已修，但玩家档已经坏过），就读不回来了。
        // 这里每次存盘顺手把全部条目写一份到模块目录，读档时：
        //   · 快照里有、存档里没有的键 → 补回
        //   · merit / xun / nrank 这类只增不减的计数 → 存档低于快照就取快照
        // 只补不覆盖，同名键的较新值永远以存档为准。
        // ------------------------------------------------------------------

        private static readonly string[] Monotone = { "merit", "xun", "nrank" };

        internal static string SnapshotPath
        {
            get
            {
                try
                {
                    string dir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "..", "..", "Modules", "ImperialAutocracy"));
                    // 按 UniqueGameId 分文件：每个战役独立快照，避免跨存档覆盖。
                    string tag = CampaignTag();
                    if (string.IsNullOrEmpty(tag) || tag == "?")
                    {
                        // 极端早期 Campaign.Current 还没初始化，回退到固定文件名。
                        return Path.Combine(dir, "ia_meta_snapshot.b64");
                    }
                    // UniqueGameId 含无路径安全问题的 hex 字符，但稳妥起见过滤一下
                    foreach (char c in Path.GetInvalidFileNameChars()) tag = tag.Replace(c, '_');
                    return Path.Combine(dir, "ia_meta_snapshot_" + tag + ".b64");
                }
                catch { return null; }
            }
        }

        private static string CampaignTag()
        {
            try { return Campaign.Current != null ? (Campaign.Current.UniqueGameId ?? "?") : "?"; }
            catch { return "?"; }
        }

        private string ValueOf(string heroId, string key)
        {
            lock (_lock)
            {
                Dictionary<string, string> m;
                string v;
                if (_index.TryGetValue(heroId, out m) && m.TryGetValue(key, out v)) return v;
            }
            return null;
        }

        private void SaveSnapshot(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var sb = new StringBuilder();
            sb.Append("#ia1 ").Append(CampaignTag()).Append('\n');
            var flat = Flatten();
            foreach (string e in flat)
            {
                if (string.IsNullOrEmpty(e)) continue;
                sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(e))).Append('\n');
            }
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            IA.Log("meta snapshot: wrote " + flat.Count + " entries");
        }

        private void RestoreFromSnapshot()
        {
            string path = SnapshotPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                IA.Log("meta restore: no snapshot at " + (path ?? "-"));
                return;
            }
            string[] lines = File.ReadAllLines(path);
            int start = 0;
            string tag = CampaignTag();
            if (lines.Length > 0 && lines[0].StartsWith("#ia1 ", StringComparison.Ordinal))
            {
                string snapTag = lines[0].Substring(5).Trim();
                if (tag != "?" && snapTag != "?" && snapTag != tag)
                {
                    IA.Log("meta restore: snapshot belongs to " + snapTag + ", current " + tag + " -> skipped");
                    return;
                }
                start = 1;
            }

            var have = new HashSet<string>(StringComparer.Ordinal);
            lock (_lock)
            {
                foreach (string e in _entries)
                {
                    if (e == null) continue;
                    int a = e.IndexOf(Sep);
                    if (a <= 0) continue;
                    int b = e.IndexOf(Sep, a + 1);
                    if (b < 0) continue;
                    have.Add(e.Substring(0, b));
                }
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();   // 工单D：还原耗时
            int added = 0, raised = 0;
            for (int i = start; i < lines.Length; i++)
            {
                string raw = lines[i];
                if (string.IsNullOrEmpty(raw)) continue;
                string entry;
                try { entry = Encoding.UTF8.GetString(Convert.FromBase64String(raw)); }
                catch { continue; }
                string[] p = entry.Split(Sep);
                if (p.Length != 3) continue;
                string id = p[0], key = p[1], val = p[2];
                string hk = id + Sep + key;
                if (!have.Contains(hk))
                {
                    SetValue(id, key, val);
                    have.Add(hk);
                    added++;
                    continue;
                }
                if (Array.IndexOf(Monotone, key) < 0) continue;
                int cur, old;
                if (int.TryParse(ValueOf(id, key), out cur) && int.TryParse(val, out old) && old > cur)
                {
                    SetValue(id, key, val);
                    raised++;
                }
            }
            IA.Log("meta restore: added=" + added + " raised=" + raised + " total=" + EntryCount
                + " cost=" + sw.ElapsedMilliseconds + "ms");
        }
    }
}
