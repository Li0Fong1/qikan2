using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 皇权 · 党争 · 廷议 · 荐举。
    ///
    /// 制度原则（贴合宋制与专制皇权的现实）：
    ///   1) **裂土除授，唯朕独断**：封地与官职只能由玩家下旨；群臣只能「荐举」，
    ///      任何百分比、附议、廷议结果都只是参考，绝不自动生效（无自动表决通过）。
    ///   2) **一票否决**：每件议案都必须圣裁；「朱批不准」即否决，议案作废。
    ///   3) **中旨独断**：皇帝可绕过廷议直接处分，代价是群臣怨望。
    ///   4) **党争**：新党 / 旧党 / 清流 / 武勋 / 帝党五派，各有势力、领袖、怨望、主张；
    ///      互相攻讦、争缺、弹劾；朋党把持朝政会削弱六部实效与皇权。
    ///   5) **文武之争**：重文轻武 / 文武并重 / 重武轻文，直接影响繁荣与民兵。
    ///
    /// 所有状态存于玩家百科元数据，随存档保存；所有回调都包 IA.Safe。
    /// </summary>
    internal static class IAPolitics
    {
        // ==================================================================
        // 党派定义
        // ==================================================================

        internal static readonly string[] FacIds = { "xin", "jiu", "qing", "wu", "di" };
        internal static readonly string[] FacNames = { "新党", "旧党", "清流", "武勋", "帝党" };

        private static readonly string[] FacStance =
        {
            "变法理财，通商整军",
            "守祖宗法，轻徭兴学",
            "台谏风闻，肃贪清狱",
            "军功起家，主战扩军",
            "宗室外戚，唯命是从",
        };

        /// <summary>各党偏好的诏令（索引对应 IAInstitutionBehavior 的 DecreeName）。</summary>
        private static readonly int[][] FacFavors =
        {
            new[] { 1, 2, 5 },      // 新党：劝农、整军、通商
            new[] { 0, 3, 7 },      // 旧党：轻徭、兴学、赈济
            new[] { 3, 4, 0 },      // 清流：兴学、清狱、轻徭
            new[] { 2, 6 },         // 武勋：整军、修城
            new int[0],             // 帝党：无主张
        };

        /// <summary>两党对立度（0 无怨 … 9 死敌）。</summary>
        private static int Antagonism(int a, int b)
        {
            if (a == b) return 0;
            if (a == 4 || b == 4) return 1;             // 帝党不结怨
            int x = Math.Min(a, b), y = Math.Max(a, b);
            if (x == 0 && y == 1) return 9;             // 新 ↔ 旧：熙宁党争
            if (x == 2 && y == 3) return 7;             // 清流 ↔ 武勋：文武之争
            if (x == 1 && y == 2) return 5;             // 旧 ↔ 清流：争清议
            if (x == 0 && y == 2) return 4;             // 新 ↔ 清流
            if (x == 0 && y == 3) return 3;             // 新 ↔ 武勋
            if (x == 1 && y == 3) return 2;
            return 1;
        }

        // ==================================================================
        // 官职表（与三省六部共用同一批元数据键）
        // ==================================================================

        private static readonly string[] PostKeys =
        {
            "post_shoufu", "post_zhongshu", "post_menxia", "post_shangshu",
            "bu_libu", "bu_hubu", "bu_libu2", "bu_bingbu", "bu_xingbu", "bu_gongbu",
        };

        private static readonly string[] PostNames =
        {
            "内阁首辅", "中书令", "门下侍中", "尚书令",
            "吏部尚书", "户部尚书", "礼部尚书", "兵部尚书", "刑部尚书", "工部尚书",
        };

        /// <summary>去职：清玩家侧任命键；若此人不再兼任何职，则一并清其身上的 office2，
        /// 免得每日官僚结算把已去职者照旧点名（考功/俸禄残留）。</summary>
        private static void VacatePost(Hero p, string key, Hero h)
        {
            IA.SetMeta(p, key, "");
            IA.Safe("Pol.VacatePost", () =>
            {
                if (h == null) return;
                string hid = h.StringId ?? "";
                foreach (string k in PostKeys)
                {
                    string id = IA.GetMeta(p, k);
                    if (!string.IsNullOrEmpty(id) && id == hid) return;   // 仍兼他职
                }
                for (int i = 0; i < 4; i++)
                {
                    string id = IA.GetMeta(p, "post_daxue" + i);
                    if (!string.IsNullOrEmpty(id) && id == hid) return;
                }
                // 兼任检查必须覆盖全部任职键：旧版漏了御史/侍郎/三师九卿/节度/锦衣卫/枢密/太守，
                // 会误判「不再兼任何职」而把仍任他职者的 office2 清掉（或留任者被当成无官）。
                string[] extra =
                {
                    "post_yushi", "post_jy", "post_shumi", "post_dianqian",
                    "post_taishi", "post_taifu", "post_taibao",
                    "post_taichang", "post_zongzheng", "post_guanglu", "post_weiwei",
                    "post_taipu", "post_dali", "post_honglu", "post_sinong", "post_taifusi",
                    "buz_libu", "buz_hubu", "buz_libu2", "buz_bingbu", "buz_xingbu", "buz_gongbu",
                    "post_jd0", "post_jd1", "post_jd2", "post_jdfu0", "post_jdfu1", "post_jdfu2"
                };
                foreach (string k in extra)
                {
                    string id = IA.GetMeta(p, k);
                    if (!string.IsNullOrEmpty(id) && id == hid) return;
                }
                // 人物侧的地方/军职标记也算在职
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "jd")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "jy")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "dep")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "xunfu")) ||
                    !string.IsNullOrEmpty(IAOfficials.RoleOf(h))) return;
                IA.SetMeta(h, "office2", "");
                IA.SetMeta(h, "offcivil", "");   // 去职即脱文官标记，免得残留被按文官档发俸/考课
                IA.Log("VacatePost: office2 cleared for " + IARanks.Name(h));
            });
        }

        internal static string PostNameOf(string key)
        {
            int i = Array.IndexOf(PostKeys, key);
            return i >= 0 ? PostNames[i] : "官职";
        }

        /// <summary>授三省/首辅/六部实职：写任命键、入尚书品级（office2=1）、标文官，
        /// 并清被替换旧任的品级（旧任若不再兼他职）。</summary>
        private static void GrantCivilPost(Hero p, string key, Hero h)
        {
            if (p == null || h == null || string.IsNullOrEmpty(key)) return;
            string old = IA.GetMeta(p, key);
            if (!string.IsNullOrEmpty(old) && old != (h.StringId ?? ""))
            {
                Hero oh = Hero.Find(old);
                if (oh != null && oh != h) VacatePost(p, key, oh);   // 清键，并视其是否兼他职收回 office2
            }
            IA.SetMeta(p, key, h.StringId ?? "");
            IA.SetMeta(h, "office2", "1");
            IA.SetMeta(h, "offcivil", "1");
            OnAppointed(h);
        }

        // 罪名
        private static readonly string[] Charges = { "贪墨", "渎职", "结党", "怠政", "害民", "交通外邦" };

        // ==================================================================
        // 基础状态
        // ==================================================================

        private static Hero P { get { return IA.Player; } }

        internal static int Authority()
        {
            return IA.Safe("Pol.Authority", () =>
            {
                Hero p = P;
                if (p == null) return 60;
                int v = IA.GetInt(p, "hw", 60);
                return v < 0 ? 0 : (v > 100 ? 100 : v);
            }, 60);
        }

        private static void AddAuthority(int d)
        {
            Hero p = P;
            if (p == null) return;
            int v = Authority() + d;
            IA.SetInt(p, "hw", v < 0 ? 0 : (v > 100 ? 100 : v));
        }

        // 供军府、兵权等外部系统调用（内部接口保持 private，避免误用）。
        internal static void BumpAuthority(int d) { AddAuthority(d); }

        internal static void BumpAnger(string fac, int d)
        {
            if (IsValidFac(fac)) AddAnger(fac, d);
        }

        internal static void BumpMom(string fac, int d)
        {
            if (IsValidFac(fac)) AddMom(fac, d);
        }

        internal static int Mom(string fac)
        {
            Hero p = P;
            if (p == null) return 0;
            int v = IA.GetInt(p, "fac_" + fac + "_m");
            return v < -40 ? -40 : (v > 60 ? 60 : v);
        }

        private static void AddMom(string fac, int d)
        {
            Hero p = P;
            if (p == null) return;
            int v = Mom(fac) + d;
            IA.SetInt(p, "fac_" + fac + "_m", v < -40 ? -40 : (v > 60 ? 60 : v));
        }

        internal static int Anger(string fac)
        {
            Hero p = P;
            if (p == null) return 0;
            int v = IA.GetInt(p, "fac_" + fac + "_a");
            return v < 0 ? 0 : (v > 100 ? 100 : v);
        }

        private static void AddAnger(string fac, int d)
        {
            Hero p = P;
            if (p == null) return;
            int v = Anger(fac) + d;
            IA.SetInt(p, "fac_" + fac + "_a", v < 0 ? 0 : (v > 100 ? 100 : v));
        }

        internal static int WenWu()
        {
            Hero p = P;
            if (p == null) return 1;
            int v = IA.GetInt(p, "pol_wenwu", 1);
            return (v < 0 || v > 2) ? 1 : v;
        }

        internal static string WenWuName()
        {
            switch (WenWu())
            {
                case 0: return "重文轻武";
                case 2: return "重武轻文";
                default: return "文武并重";
            }
        }

        internal static void CycleWenWu()
        {
            IA.Safe("Pol.CycleWenWu", () =>
            {
                Hero p = P;
                if (p == null) return;
                int v = (WenWu() + 1) % 3;
                IA.SetInt(p, "pol_wenwu", v);
                string nm = v == 0 ? "重文轻武" : (v == 2 ? "重武轻文" : "文武并重");
                IA.Notify("诏定国策：" + nm + "。");
                AddLog("诏定国策：" + nm);
                IA.Log("WenWu -> " + nm);
            });
        }

        // ==================================================================
        // 人物归党
        // ==================================================================

        internal static bool IsValidFac(string f)
        {
            return !string.IsNullOrEmpty(f) && Array.IndexOf(FacIds, f) >= 0;
        }

        internal static string FacName(string f)
        {
            int i = Array.IndexOf(FacIds, f);
            return i >= 0 ? FacNames[i] : "无党";
        }

        // 本会话归党缓存：百科元数据每次读取都要做字符串查找，菜单每 0.3 秒刷新一次，
        // 全朝数百人反复解析开销太大。归党结果一旦写档就不该再变，这里加一层会话缓存。
        private static readonly Dictionary<string, string> FacCache = new Dictionary<string, string>();

        /// <summary>换档/开新档时清空会话缓存，避免旧档党派标签误用到新档。</summary>
        internal static void ResetSession()
        {
            FacCache.Clear();
            _snapAt = DateTime.MinValue;
            _postAt = DateTime.MinValue;
        }

        /// <summary>英雄归党：首次访问时按门第、才具、性情判定并写档，此后固定。</summary>
        internal static string FacOf(Hero h)
        {
            if (h == null) return null;
            string sid = h.StringId ?? "";
            if (sid.Length > 0)
            {
                string c;
                if (FacCache.TryGetValue(sid, out c)) return c;
            }
            return IA.Safe("Pol.FacOf", () =>
            {
                string v = IA.GetMeta(h, "fac");
                string a = IsValidFac(v) ? v : Classify(h);
                if (!IsValidFac(v)) IA.SetMeta(h, "fac", a);
                if (sid.Length > 0) FacCache[sid] = a;
                return a;
            }, "di");
        }

        private static string Classify(Hero h)
        {
            Hero p = P;
            try
            {
                // 伙伴挂 CompanionOf 时 h.Clan 就是玩家家族，按帝党算。
                if (p != null && p.Clan != null && h.Clan == p.Clan) return "di";
                int honor = h.GetTraitLevel(DefaultTraits.Honor);
                int valor = h.GetTraitLevel(DefaultTraits.Valor);
                int calc = h.GetTraitLevel(DefaultTraits.Calculating);
                int tactics = h.GetSkillValue(DefaultSkills.Tactics);
                int lead = h.GetSkillValue(DefaultSkills.Leadership);
                int steward = h.GetSkillValue(DefaultSkills.Steward);
                int trade = h.GetSkillValue(DefaultSkills.Trade);
                int charm = h.GetSkillValue(DefaultSkills.Charm);
                int age = (int)h.Age;
                int tier = h.Clan != null ? h.Clan.Tier : 0;

                if (tactics + lead >= 230 || valor >= 1) return "wu";
                if (honor >= 1 && charm >= 70 && calc <= 0) return "qing";
                if (age >= 48 || tier >= 5) return "jiu";
                if (steward >= 100 || trade >= 80 || calc >= 1 || age <= 30) return "xin";
                if (honor >= 1) return "qing";
                return "di";
            }
            catch { return "di"; }
        }

        /// <summary>本国在朝之人：玩家家族、伙伴、本国各家族的领主。</summary>
        private static List<Hero> RealmHeroes()
        {
            return IAPick.Cached("pol|realm", () =>
            {
                var list = new List<Hero>();
                Hero p = P;
                if (p == null || p.Clan == null) return list;
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    if (p.Clan.Kingdom != null)
                    {
                        foreach (Clan c in p.Clan.Kingdom.Clans)
                        {
                            if (c == null || c == p.Clan) continue;
                            foreach (Hero h in c.Heroes)
                                if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                        }
                    }
                }
                catch (Exception ex) { IA.LogException("Pol.RealmHeroes", ex); }
                return list;
            });
        }

        private static List<Hero> MembersRaw(string fac)
        {
            return IAPick.Cached("pol|mem|" + fac, () =>
            {
                var list = new List<Hero>();
                foreach (Hero h in RealmHeroes()) if (FacOf(h) == fac) list.Add(h);
                // 只按便宜字段排序（爵位 / 权势），真正的权重在势力快照里一次算清。
                list.Sort((a, b) =>
                {
                    int r = IARanks.LevelOf(b).CompareTo(IARanks.LevelOf(a));
                    return r != 0 ? r : b.Power.CompareTo(a.Power);
                });
                return list;
            });
        }

        internal static List<Hero> Members(string fac)
        {
            return MembersRaw(fac);
        }

        // 当前据要职者的 StringId 集合：每 0.8 秒重建一次，供权重计算 O(1) 查询。
        private static readonly HashSet<string> PostIds = new HashSet<string>();
        private static DateTime _postAt = DateTime.MinValue;

        private static void RefreshPostIds()
        {
            DateTime now = DateTime.UtcNow;
            if (_postAt != DateTime.MinValue && (now - _postAt).TotalMilliseconds < 800) return;
            _postAt = now;
            PostIds.Clear();
            Hero p = P;
            if (p == null) return;
            foreach (string k in PostKeys)
            {
                string id = IA.GetMeta(p, k);
                if (!string.IsNullOrEmpty(id)) PostIds.Add(id);
            }
        }

        private static float WeightOf(Hero h)
        {
            if (h == null) return 0f;
            return IA.Safe("Pol.Weight", () =>
            {
                float w = 3f;
                w += IARanks.LevelOf(h) * 1.2f;
                RefreshPostIds();
                if (PostIds.Contains(h.StringId ?? "")) w += 9f;
                if (h.IsClanLeader) w += 5f;
                if (h.PartyBelongedTo != null) w += 2f;
                try { if (h.Clan != null) w += h.Clan.Tier * 1.5f; } catch { }
                w += Math.Min(6f, h.Power * 0.08f);
                return w;
            }, 3f);
        }

        internal static bool IsKeyPostHolder(Hero h)
        {
            if (h == null) return false;
            string id = h.StringId ?? "";
            if (id.Length == 0) return false;
            RefreshPostIds();
            return PostIds.Contains(id);
        }

        internal static string KeyPostOf(Hero h)
        {
            if (h == null) return null;
            string id = h.StringId ?? "";
            Hero p = P;
            if (p == null || id.Length == 0) return null;
            foreach (string k in PostKeys)
                if (IA.GetMeta(p, k) == id) return PostNameOf(k);
            return null;
        }

        // ==================================================================
        // 势力快照
        // ==================================================================

        private static readonly int[] Inf = new int[5];
        private static readonly string[] LeaderId = new string[5];
        private static DateTime _snapAt = DateTime.MinValue;

        private static void EnsureSnap()
        {
            DateTime now = DateTime.UtcNow;
            if (_snapAt != DateTime.MinValue && (now - _snapAt).TotalMilliseconds < 1000) return;
            _snapAt = now;

            var raw = new float[5];
            for (int i = 0; i < 5; i++)
            {
                string fac = FacIds[i];
                raw[i] = 8f + Mom(fac) * 1.5f;
                LeaderId[i] = null;
                float best = -1f;
                foreach (Hero h in MembersRaw(fac))
                {
                    float w = WeightOf(h);
                    raw[i] += w;
                    if (w > best) { best = w; LeaderId[i] = h.StringId; }
                }
                if (raw[i] < 2f) raw[i] = 2f;
            }

            float total = 0f;
            for (int i = 0; i < 5; i++) total += raw[i];
            if (total <= 0f) total = 1f;

            // 最大余数法分配 100：先取整、再把差额按余数从大到小补给各党。
            // 旧版「逐项 round + 钳下限1 + 差额全塞帝党」在 acc>100 时会把帝党减成负数再钳回1，
            // 导致五党之和变成 101+，连带 SupportPercent/DominantFac 判定失真。
            var exact = new float[5];
            var rem = new float[5];
            int acc = 0;
            for (int i = 0; i < 5; i++)
            {
                exact[i] = raw[i] / total * 100f;
                Inf[i] = (int)Math.Floor(exact[i]);
                rem[i] = exact[i] - Inf[i];
                acc += Inf[i];
            }
            int need = 100 - acc;   // 0..4
            var order = new[] { 0, 1, 2, 3, 4 };
            Array.Sort(order, (a, b) => rem[b].CompareTo(rem[a]));
            for (int i = 0; i < need && i < 5; i++) Inf[order[i]]++;
        }

        internal static int Influence(string fac)
        {
            EnsureSnap();
            int i = Array.IndexOf(FacIds, fac);
            return i >= 0 ? Inf[i] : 0;
        }

        internal static Hero Leader(string fac)
        {
            EnsureSnap();
            int i = Array.IndexOf(FacIds, fac);
            if (i < 0 || string.IsNullOrEmpty(LeaderId[i])) return null;
            Hero h = Hero.Find(LeaderId[i]);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        /// <summary>朋党专权：某党势力过半且据半数要职（不含帝党）。</summary>
        internal static string DominantFac()
        {
            return IA.Safe("Pol.Dominant", () =>
            {
                EnsureSnap();
                int filled = 0;
                var hold = new int[5];
                Hero p = P;
                if (p == null) return null;
                foreach (string k in PostKeys)
                {
                    string id = IA.GetMeta(p, k);
                    if (string.IsNullOrEmpty(id)) continue;
                    Hero h = Hero.Find(id);
                    if (!IA.IsAliveAndActive(h)) continue;
                    filled++;
                    int fi = Array.IndexOf(FacIds, FacOf(h));
                    if (fi >= 0) hold[fi]++;
                }
                if (filled < 5) return null;
                for (int i = 0; i < 4; i++)
                    if (Inf[i] >= 50 && hold[i] * 2 >= filled) return FacIds[i];
                return null;
            }, null);
        }

        /// <summary>
        /// 廷议能否被在朝对立诸党阻挠：反对势力压过支持势力，则由最强敌党出面封驳。
        /// 支持＝主议党＋与其无怨之党；反对＝与其对立度≥6 之党。
        /// </summary>
        private static bool ProposalBlocked(int pro, out string blocker, out int support, out int oppose)
        {
            blocker = null; support = 0; oppose = 0;
            if (pro < 0 || pro > 3) return false;
            EnsureSnap();
            support = Inf[pro];
            int bi = -1;
            for (int i = 0; i < 4; i++)
            {
                if (i == pro) continue;
                int ant = Antagonism(pro, i);
                if (ant <= 2) support += Inf[i];
                else if (ant >= 6) { oppose += Inf[i]; if (bi < 0 || Inf[i] > Inf[bi]) bi = i; }
            }
            if (oppose < 30 || oppose <= support) return false;
            blocker = bi >= 0 ? FacName(FacIds[bi]) : "群臣";
            return true;
        }

        /// <summary>
        /// 任命能否被敌党阻挠：所任之人所属党派，若被势力更大、怨望已深的对立党所恶，
        /// 则其任命会被封驳（皇帝仍可改走御笔专授）。
        /// </summary>
        private static bool AppointBlocked(Hero cand, out string blocker)
        {
            blocker = null;
            if (cand == null) return false;
            int ci = Array.IndexOf(FacIds, FacOf(cand));
            if (ci < 0 || ci == 4) return false;         // 无党或帝党不遭阻挠
            EnsureSnap();
            int bi = -1, best = -1;
            for (int i = 0; i < 4; i++)
            {
                if (i == ci || Antagonism(ci, i) < 6) continue;
                if (Inf[i] > best) { best = Inf[i]; bi = i; }
            }
            if (bi < 0 || best < 25) return false;
            if (best < Inf[ci] + 10) return false;
            if (Anger(FacIds[bi]) < 50) return false;
            blocker = FacName(FacIds[bi]);
            return true;
        }

        /// <summary>廷议态势一行：支持／阻挠比例，若可被封驳则注明须中旨。</summary>
        internal static string ProposalBalance()
        {
            return IA.Safe("Pol.Balance", () =>
            {
                if (string.IsNullOrEmpty(PropType())) return "";
                string blocker; int support, oppose;
                bool blocked = ProposalBlocked(PropFac(), out blocker, out support, out oppose);
                string s = " · 拥 " + support + "% ／ 阻 " + oppose + "%";
                if (blocked) s += "（" + blocker + "可封驳，须中旨强推）";
                return s;
            }, "");
        }

        internal static int KeyPostsHeld(string fac)
        {
            return IA.Safe("Pol.KeyPostsHeld", () =>
            {
                Hero p = P;
                if (p == null) return 0;
                int n = 0;
                foreach (string k in PostKeys)
                {
                    string id = IA.GetMeta(p, k);
                    if (string.IsNullOrEmpty(id)) continue;
                    Hero h = Hero.Find(id);
                    if (IA.IsAliveAndActive(h) && FacOf(h) == fac) n++;
                }
                return n;
            }, 0);
        }

        /// <summary>六部实效修正：朋党专权 ×0.8，皇权威望极高 +0.15，极低 -0.2。</summary>
        internal static float CabinetMultiplier()
        {
            return IA.Safe("Pol.CabinetMult", () =>
            {
                float m = 1f;
                if (DominantFac() != null) m *= 0.8f;
                int hw = Authority();
                if (hw >= 80) m += 0.15f;
                else if (hw < 25) m -= 0.2f;
                if (m < 0.5f) m = 0.5f;
                if (m > 1.6f) m = 1.6f;
                return m;
            }, 1f);
        }

        // ==================================================================
        // 纪事
        // ==================================================================

        internal static void AddLog(string line)
        {
            IA.Safe("Pol.AddLog", () =>
            {
                Hero p = P;
                if (p == null || string.IsNullOrEmpty(line)) return;
                string raw = IA.GetMeta(p, "pollog") ?? "";
                var parts = new List<string>();
                foreach (string s in raw.Split('^')) if (!string.IsNullOrEmpty(s)) parts.Add(s);
                parts.Insert(0, IATick.Today + "日 " + line);
                while (parts.Count > 6) parts.RemoveAt(parts.Count - 1);
                IA.SetMeta(p, "pollog", string.Join("^", parts.ToArray()));
            });
        }

        internal static List<string> LogLines()
        {
            var list = new List<string>();
            Hero p = P;
            if (p == null) return list;
            string raw = IA.GetMeta(p, "pollog") ?? "";
            foreach (string s in raw.Split('^')) if (!string.IsNullOrEmpty(s)) list.Add(s);
            return list;
        }

        // ==================================================================
        // 议案
        // ==================================================================

        internal static string PropType()
        {
            Hero p = P;
            return p == null ? "" : (IA.GetMeta(p, "pol_type") ?? "");
        }

        internal static string PropA()
        {
            Hero p = P;
            return p == null ? "" : (IA.GetMeta(p, "pol_a") ?? "");
        }

        internal static string PropB()
        {
            Hero p = P;
            return p == null ? "" : (IA.GetMeta(p, "pol_b") ?? "");
        }

        internal static int PropFac()
        {
            Hero p = P;
            if (p == null) return 0;
            int v = IA.GetInt(p, "pol_fac");
            return (v < 0 || v > 4) ? 0 : v;
        }

        private static void SaveProp(string type, string a, string b, int fac)
        {
            Hero p = P;
            if (p == null) return;
            IA.SetMeta(p, "pol_type", type ?? "");
            IA.SetMeta(p, "pol_a", a ?? "");
            IA.SetMeta(p, "pol_b", b ?? "");
            IA.SetInt(p, "pol_fac", fac);
            IA.SetInt(p, "pol_day", IATick.Today);
        }

        private static void ClearProp()
        {
            SaveProp("", "", "", 0);
        }

        internal static bool HasProp()
        {
            return !string.IsNullOrEmpty(PropType());
        }

        internal static string PropTitle()
        {
            return IA.Safe("Pol.PropTitle", () =>
            {
                string t = PropType();
                if (string.IsNullOrEmpty(t)) return "今无待议之事";
                string fac = FacNames[PropFac()];
                switch (t)
                {
                    case "impeach":
                        {
                            Hero h = Hero.Find(PropA());
                            string who = IA.IsAliveAndActive(h) ? IARanks.Name(h) : "某官";
                            string ch = Charges[Math.Min(Charges.Length - 1, Math.Max(0, PropBInt()))];
                            return fac + "劾" + who + "：" + ch + "，请罢官";
                        }
                    case "pack":
                        {
                            Hero h = Hero.Find(PropA());
                            string who = IA.IsAliveAndActive(h) ? IARanks.Name(h) : "某臣";
                            return fac + "请以" + who + "补" + PostNameOf(PropB()) + "之缺";
                        }
                    case "policy":
                        return fac + "请行「" + IAInstitutionBehavior.DecreeNameOf(PropAInt()) + "」";
                    case "military":
                        return "武勋请增军费九百万，以固边圉";
                    case "omen":
                        return "清流以天变入谏：请罢新法、黜新党";
                }
                return "朝议一事";
            }, "");
        }

        private static int PropAInt()
        {
            int v;
            return int.TryParse(PropA(), out v) ? v : 0;
        }

        private static int PropBInt()
        {
            int v;
            return int.TryParse(PropB(), out v) ? v : 0;
        }

        /// <summary>群臣附议成数：只作参考，绝不自动生效。</summary>
        internal static int SupportPercent()
        {
            return IA.Safe("Pol.Support", () =>
            {
                EnsureSnap();
                string t = PropType();
                int pro = PropFac();
                float num = 0f, den = 0f;
                for (int i = 0; i < 5; i++)
                {
                    float w = Inf[i];
                    float st = StanceOn(i, t, pro);
                    num += w * st;
                    den += w;
                }
                if (den <= 0f) return 50;
                float pct = (num / den) * 50f + 50f;
                if (pct < 5f) pct = 5f;
                if (pct > 95f) pct = 95f;
                return (int)Math.Round(pct);
            }, 50);
        }

        private static float StanceOn(int fac, string type, int proFac)
        {
            if (fac == proFac) return 1f;
            if (fac == 4) return 0.3f;
            if (type == "military")
            {
                if (fac == 3) return 1f;
                if (fac == 2) return -0.8f;
                if (fac == 1) return -0.3f;
                return 0.2f;
            }
            if (type == "omen")
            {
                if (fac == 0) return -1f;
                if (fac == 1 || fac == 2) return 0.8f;
                return 0f;
            }
            if (type == "policy")
            {
                int d = PropAInt();
                if (Array.IndexOf(FacFavors[fac], d) >= 0) return 0.8f;
                if (Array.IndexOf(FacFavors[proFac], d) >= 0) return -0.5f;
                return 0f;
            }
            int ant = Antagonism(fac, proFac);
            if (ant >= 7) return -1f;
            if (ant >= 4) return -0.6f;
            if (ant >= 2) return -0.2f;
            return 0.4f;
        }

        internal static string SupportLine()
        {
            var sb = new StringBuilder();
            sb.Append("附议 ").Append(SupportPercent()).Append("% · 仅供圣鉴，不代圣裁");
            return sb.ToString();
        }

        internal static string CompactInfluence()
        {
            EnsureSnap();
            return FacNames[0] + Inf[0] + " " + FacNames[1] + Inf[1] + " " +
                   FacNames[2] + Inf[2] + " " + FacNames[3] + Inf[3] + " " + FacNames[4] + Inf[4];
        }

        // ==================================================================
        // 议案生成
        // ==================================================================

        internal static void EnsureProposal(bool force)
        {
            IA.Safe("Pol.EnsureProposal", () =>
            {
                if (!force && HasProp()) return;
                Hero p = P;
                if (p == null) return;
                EnsureSnap();

                // 择一有势之党主议（帝党不主动生事）
                int pro = -1;
                int best = -1;
                for (int i = 0; i < 4; i++)
                {
                    if (MembersRaw(FacIds[i]).Count == 0) continue;
                    int score = Inf[i] + MBRandom.RandomInt(20);
                    if (score > best) { best = score; pro = i; }
                }
                if (pro < 0) return;

                string t = PickType(pro);
                BuildProposal(t, pro);
            });
        }

        private static string PickType(int pro)
        {
            switch (FacIds[pro])
            {
                case "wu": return MBRandom.RandomFloat < 0.6f ? "military" : "impeach";
                case "qing": return MBRandom.RandomFloat < 0.55f ? "impeach" : "omen";
                case "xin": return MBRandom.RandomFloat < 0.55f ? "policy" : "pack";
                case "jiu": return MBRandom.RandomFloat < 0.45f ? "pack" : (MBRandom.RandomFloat < 0.5f ? "omen" : "impeach");
                default: return "policy";
            }
        }

        private static void BuildProposal(string type, int pro)
        {
            switch (type)
            {
                case "impeach":
                    {
                        Hero target = PickImpeachTarget(pro);
                        if (target == null) { BuildProposal("policy", pro); return; }
                        SaveProp("impeach", target.StringId ?? "", MBRandom.RandomInt(Charges.Length).ToString(), pro);
                        NotifyProposal();
                    }
                    break;
                case "pack":
                    {
                        Hero cand = PickPackCandidate(pro);
                        string post = PickPackPost(pro);
                        if (cand == null || string.IsNullOrEmpty(post)) { BuildProposal("policy", pro); return; }
                        SaveProp("pack", cand.StringId ?? "", post, pro);
                        NotifyProposal();
                    }
                    break;
                case "policy":
                    {
                        int[] fav = FacFavors[pro];
                        if (fav.Length == 0) { SaveProp("military", "", "", 3); NotifyProposal(); return; }
                        int d = fav[MBRandom.RandomInt(fav.Length)];
                        SaveProp("policy", d.ToString(), "", pro);
                        NotifyProposal();
                    }
                    break;
                case "military":
                    SaveProp("military", "", "", 3);
                    NotifyProposal();
                    break;
                case "omen":
                    SaveProp("omen", "", "", 2);
                    NotifyProposal();
                    break;
            }
        }

        private static void NotifyProposal()
        {
            if (!IATick.Throttle("pol.prop", 3f)) return;
            IA.Notify("朝议：" + PropTitle() + "。请圣裁。");
            IA.Log("Proposal: " + PropTitle());
        }

        private static Hero PickImpeachTarget(int pro)
        {
            Hero p = P;
            if (p == null) return null;
            var list = new List<Hero>();
            foreach (string k in PostKeys)
            {
                string id = IA.GetMeta(p, k);
                if (string.IsNullOrEmpty(id)) continue;
                Hero h = Hero.Find(id);
                if (!IA.IsAliveAndActive(h) || h == p) continue;
                if (FacOf(h) == FacIds[pro]) continue;
                if (!list.Contains(h)) list.Add(h);
            }
            if (list.Count == 0) return null;
            return list[MBRandom.RandomInt(list.Count)];
        }

        private static Hero PickPackCandidate(int pro)
        {
            var list = new List<Hero>();
            foreach (Hero h in MembersRaw(FacIds[pro]))
            {
                if (!IA.IsAliveAndActive(h)) continue;
                if (IsKeyPostHolder(h)) continue;
                if (h.Age < 20f) continue;
                list.Add(h);
            }
            if (list.Count == 0) return null;
            return list[MBRandom.RandomInt(Math.Min(5, list.Count))];
        }

        private static string PickPackPost(int pro)
        {
            Hero p = P;
            if (p == null) return null;
            var vacant = new List<string>();
            var heldByOther = new List<string>();
            foreach (string k in PostKeys)
            {
                string id = IA.GetMeta(p, k);
                if (string.IsNullOrEmpty(id)) { vacant.Add(k); continue; }
                Hero h = Hero.Find(id);
                if (!IA.IsAliveAndActive(h) || FacOf(h) != FacIds[pro]) heldByOther.Add(k);
            }
            if (vacant.Count > 0) return vacant[MBRandom.RandomInt(vacant.Count)];
            if (heldByOther.Count > 0 && MBRandom.RandomFloat < 0.35f)
                return heldByOther[MBRandom.RandomInt(heldByOther.Count)];
            return null;
        }

        // ==================================================================
        // 圣裁：准奏 / 朱批不准 / 中旨独断 / 留中
        // ==================================================================

        /// <summary>准奏：受在朝党争约束，敌党势大可封驳；中旨独断（force=true）则强推。</summary>
        internal static void Approve() { ApproveCore(false); }

        private static void ApproveCore(bool force)
        {
            IA.Safe("Pol.Approve", () =>
            {
                Hero p = P;
                if (p == null) return;
                string t = PropType();
                if (string.IsNullOrEmpty(t)) return;
                string a = PropA(), b = PropB();
                int pro = PropFac();
                string title = PropTitle();

                if (!force)
                {
                    string blocker; int support, oppose;
                    if (ProposalBlocked(pro, out blocker, out support, out oppose))
                    {
                        AddAnger(FacIds[pro], 6);
                        IA.Notify("廷议受阻：" + blocker + "联结诸党力持异议（阻 " + oppose + "%／持 " + support +
                                  "%），此议不果。可行「中旨独断」强推。");
                        AddLog("廷议受阻：" + blocker + "阻" + FacNames[pro] + "所请。");
                        IA.Log("Proposal blocked: " + title + " by " + blocker);
                        return;   // 保留议案，可改日中旨
                    }
                }

                switch (t)
                {
                    case "impeach":
                        {
                            Hero h = Hero.Find(a);
                            if (IA.IsAliveAndActive(h))
                            {
                                StripPosts(h);
                                // 罢官只是行政处分；刑责另立案，移诏狱勘问，由玩家决定罚金/流放/处斩。
                                string charge = Charges[Math.Min(Charges.Length - 1, Math.Max(0, PropBInt()))];
                                IAJail.OpenCase(h, string.IsNullOrEmpty(charge) ? "贪墨" : charge);
                                AddMom(FacIds[pro], 5);
                                AddMom(FacOf(h) ?? "di", -4);
                                AddAuthority(1);
                                p.ChangeHeroGold(300);
                                AddLog(FacNames[pro] + "劾罢" + IARanks.Name(h) + "，抄没三百金，移交诏狱。");
                                IA.Notify("准奏：" + IARanks.Name(h) + "罢官，抄没赃银三百两，移交诏狱勘问。");
                            }
                        }
                        break;
                    case "pack":
                        {
                            Hero h = Hero.Find(a);
                            if (IA.IsAliveAndActive(h) && !string.IsNullOrEmpty(b))
                            {
                                string old = IA.GetMeta(p, b);
                                GrantCivilPost(p, b, h);   // 写任命键，并入品级/标文官，清旧任品级
                                if (!string.IsNullOrEmpty(old))
                                {
                                    Hero oh = Hero.Find(old);
                                    if (IA.IsAliveAndActive(oh)) AddMom(FacOf(oh) ?? "di", -2);
                                }
                                AddMom(FacIds[pro], 4);
                                AddAuthority(1);
                                AddLog(FacNames[pro] + "荐" + IARanks.Name(h) + "为" + PostNameOf(b) + "。");
                                IA.Notify("准奏：授" + IARanks.Name(h) + "为" + PostNameOf(b) + "。");
                            }
                        }
                        break;
                    case "policy":
                        {
                            int d = PropAInt();
                            IAInstitutionBehavior.ApplyDecree(d, 1.2f);
                            OnDecree(d);
                            AddAuthority(1);
                            AddLog("准" + FacNames[pro] + "所请，行「" + IAInstitutionBehavior.DecreeNameOf(d) + "」。");
                            IA.Notify("准奏：" + IAInstitutionBehavior.DecreeNameOf(d) + " 依议施行。");
                        }
                        break;
                    case "military":
                        {
                            if (p.Gold < 900) { IA.Notify("国库不足九百金，军费无从筹措。"); return; }
                            p.ChangeHeroGold(-900);
                            foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                                IA.Safe("pol.mil", () => { if (st.IsFortification) IA.AddMilitia(st, 35f); });
                            AddMom("wu", 6);
                            AddAuthority(2);
                            AddLog("准武勋所请，增军费九百万，诸城镇补民兵。");
                            IA.Notify("准奏：发军费九百万，诸城补民兵。");
                        }
                        break;
                    case "omen":
                        {
                            AddMom("xin", -12);
                            AddMom("qing", 8);
                            AddAnger("xin", 15);
                            AddAnger("qing", -10);
                            AddAuthority(2);
                            // 旧版只改党争数字，文案说「罢新法」却不动 decree：
                            // 这里真的撤回中书待批之诏；已批红施行者不可逆，只能撤回未行者。
                            int pending = IA.GetInt(p, "decree", -1);
                            string revoked = "";
                            if (pending >= 0)
                            {
                                revoked = IAInstitutionBehavior.DecreeNameOf(pending);
                                IA.SetInt(p, "decree", -1);
                            }
                            AddLog("清流以天变入谏，诏罢新法之议。" +
                                   (revoked.Length > 0 ? "撤回「" + revoked + "」。" : "时无待批新法。"));
                            IA.Notify(revoked.Length > 0
                                ? "准奏：撤回「" + revoked + "」，以答天谴。"
                                : "准奏：时无待批新法，天变之议留中。");
                        }
                        break;
                }

                ClearProp();
                IAPick.Invalidate();
                IA.Log("Proposal approved: " + title);
            });
        }

        /// <summary>朱批不准 —— 一票否决。议案作废，皇权立威，言者怨望。</summary>
        internal static void Veto()
        {
            IA.Safe("Pol.Veto", () =>
            {
                Hero p = P;
                if (p == null || !HasProp()) return;
                string title = PropTitle();
                int pro = PropFac();
                AddAuthority(3);
                AddAnger(FacIds[pro], 12);
                AddMom(FacIds[pro], -4);
                AddLog("朱批：不准。" + FacNames[pro] + "所请留中。");
                IA.Notify("朱批：不准。此事毋庸再议。");
                IA.Log("Proposal vetoed: " + title);
                ClearProp();
            });
        }

        /// <summary>中旨独断：不经廷议，朕自处分。群臣皆怨，皇权愈重。</summary>
        internal static void ZhongZhi()
        {
            IA.Safe("Pol.ZhongZhi", () =>
            {
                Hero p = P;
                if (p == null || !HasProp()) return;
                string title = PropTitle();
                ApproveCore(true);   // 强推：绕过党争封驳，照准施行（含劾罢、授官、施政、军费）
                AddAuthority(5);
                for (int i = 0; i < 4; i++) { AddAnger(FacIds[i], 4); AddMom(FacIds[i], -2); }
                AddLog("中旨独断：" + title + "，诸司不得再议。");
                IA.Notify("中旨：此事朕自处分，诸司不得再议。");
                IA.Log("Proposal zhongzhi: " + title);
                ClearProp();
            });
        }

        internal static void Hold()
        {
            IA.Safe("Pol.Hold", () =>
            {
                Hero p = P;
                if (p == null || !HasProp()) return;
                AddAnger(FacIds[PropFac()], 2);
                IA.SetInt(p, "pol_day", IATick.Today);
                IA.Notify("留中不发，以待后议。");
            });
        }

        internal static void Summon()
        {
            IA.Safe("Pol.Summon", () =>
            {
                Hero p = P;
                if (p == null) return;
                if (p.Gold < 200) { IA.Notify("国库不足二百金，无从召对。"); return; }
                p.ChangeHeroGold(-200);
                ClearProp();
                EnsureProposal(true);
                IA.Notify("召对群臣，另议一事。");
                AddLog("召对群臣，另议朝政。");
            });
        }

        // ==================================================================
        // 党争日常
        // ==================================================================

        internal static void OnDecree(int decreeIdx)
        {
            IA.Safe("Pol.OnDecree", () =>
            {
                for (int i = 0; i < 4; i++)
                {
                    if (Array.IndexOf(FacFavors[i], decreeIdx) >= 0)
                    { AddMom(FacIds[i], 3); AddAnger(FacIds[i], -3); }
                    else
                    { AddMom(FacIds[i], -1); AddAnger(FacIds[i], 1); }
                }
            });
        }

        internal static void OnFiefGranted(Hero h)
        {
            IA.Safe("Pol.OnFiefGranted", () =>
            {
                if (h == null) return;
                // 归宗之后他已是宗籍中人，不再算原来那一党：重新按身份归党（本家 = 帝党）。
                string sid = h.StringId ?? "";
                if (sid.Length > 0) FacCache.Remove(sid);
                IA.SetMeta(h, "fac", "");
                string f = FacOf(h);
                if (IsValidFac(f)) { AddMom(f, 5); AddAnger(f, -8); }
                AddAuthority(1);
                AddLog("出镇封" + IARanks.Name(h) + "，仍隶宗籍，兵听调遣。");
                // 群臣见有地可封，皆生觊觎
                for (int i = 0; i < 4; i++) if (FacIds[i] != f) AddAnger(FacIds[i], 1);
                IAPick.Invalidate();   // 归党已变，人选/派系缓存必须失效，否则短时期内仍按旧党算势力
            });
        }

        internal static void OnAppointed(Hero h)
        {
            IA.Safe("Pol.OnAppointed", () =>
            {
                if (h == null) return;
                string f = FacOf(h);
                if (IsValidFac(f)) { AddMom(f, 3); AddAnger(f, -5); }
            });
        }

        /// <summary>诏狱释放：其党羽感恩，清流称宽。</summary>
        internal static void OnRelease(Hero h)
        {
            IA.Safe("Pol.OnRelease", () =>
            {
                if (h == null) return;
                string f = FacOf(h);
                if (IsValidFac(f)) { AddMom(f, 4); AddAnger(f, -6); }
                AddMom("qing", 1);
                AddLog("诏释" + IARanks.Name(h) + "，其党德之。");
            });
        }

        /// <summary>
        /// 诏狱问罪：level 2 夺官 / 3 流放 / 4 处斩。
        /// 同党寒心，异党称快；刑愈重则朝野愈畏，皇权愈固。
        /// </summary>
        internal static void OnPunished(Hero h, int level)
        {
            IA.Safe("Pol.OnPunished", () =>
            {
                if (h == null) return;
                if (level < 0) level = 0;
                if (level > 4) level = 4;
                string f = FacOf(h);
                if (IsValidFac(f)) { AddMom(f, -3 * level); AddAnger(f, 4 * level); }
                // 其余各党见之，皆生戒惧
                for (int i = 0; i < 4; i++)
                {
                    if (FacIds[i] == f) continue;
                    AddAnger(FacIds[i], level);
                }
                AddLog("诏狱问" + IARanks.Name(h) + "罪，中外肃然。");
            });
        }

        /// <summary>开科取士：新进士人归心，清流得势，旧党亦稍安。</summary>
        internal static void OnExamHeld()
        {
            IA.Safe("Pol.OnExamHeld", () =>
            {
                AddMom("qing", 4);
                AddMom("jiu", 1);
                AddAnger("qing", -4);
                AddAnger("jiu", -2);
                AddAuthority(1);
                AddLog("开科取士，新进归心，清流之势稍长。");
            });
        }

        private static void FactionClash()
        {
            EnsureSnap();
            int a = -1, b = -1, best = -1;
            for (int i = 0; i < 4; i++)
                for (int j = i + 1; j < 4; j++)
                {
                    int score = Antagonism(i, j) * 10 + Inf[i] + Inf[j];
                    if (Antagonism(i, j) >= 4 && score > best) { best = score; a = i; b = j; }
                }
            if (a < 0 || b < 0) return;

            int pa = Inf[a] + Mom(FacIds[a]) + MBRandom.RandomInt(35);
            int pb = Inf[b] + Mom(FacIds[b]) + MBRandom.RandomInt(35);
            int win = pa >= pb ? a : b;
            int lose = win == a ? b : a;

            AddMom(FacIds[win], 4);
            AddMom(FacIds[lose], -4);
            AddAnger(FacIds[lose], 6);
            string line = FacNames[win] + "攻讦" + FacNames[lose] + "，气焰稍长。";
            AddLog(line);
            if (IATick.Throttle("pol.clash", 5f)) IA.Notify("党争：" + line);
            IA.Log("Faction clash: " + line);
        }

        internal static void Praise(string fac)
        {
            IA.Safe("Pol.Praise", () =>
            {
                Hero p = P;
                if (p == null) return;
                if (p.Gold < 500) { IA.Notify("国库不足五百金。"); return; }
                p.ChangeHeroGold(-500);
                AddMom(fac, 6);
                AddAnger(fac, -15);
                AddAuthority(1);
                Hero l = Leader(fac);
                if (l != null) IA.Safe("pol.praise.rel", () => IA.Rel(l, 3));
                AddLog("颁内帑五百金褒奖" + FacName(fac) + "，以结其心。");
                IA.Notify("赐" + FacName(fac) + "五百金，众心稍安。");
            });
        }

        internal static void Reprimand(string fac)
        {
            IA.Safe("Pol.Reprimand", () =>
            {
                Hero p = P;
                if (p == null) return;
                int day = IATick.Today;
                int last = IA.GetInt(p, "repri_" + fac + "_day", -999);
                if (day - last < 7)
                { IA.Notify("申饬诏书不宜频下（七日内已申饬过" + FacName(fac) + "）。"); return; }
                IA.SetInt(p, "repri_" + fac + "_day", day);
                AddMom(fac, -6);
                AddAnger(fac, 10);
                AddAuthority(2);
                AddLog("下诏申饬" + FacName(fac) + "，令其自省。");
                IA.Notify("申饬" + FacName(fac) + "：各安其位，毋得结党。");
            });
        }

        internal static void Pacify(string fac)
        {
            IA.Safe("Pol.Pacify", () =>
            {
                Hero p = P;
                if (p == null) return;
                if (p.Gold < 300) { IA.Notify("国库不足三百金。"); return; }
                p.ChangeHeroGold(-300);
                AddAnger(fac, -20);
                AddLog("遣使安抚" + FacName(fac) + "，赍金三百。");
                IA.Notify(FacName(fac) + "怨望稍解。");
            });
        }

        /// <summary>查禁朋党：重手清洗，皇权大振，然结怨极深。</summary>
        internal static void Suppress(string fac)
        {
            IA.Safe("Pol.Suppress", () =>
            {
                Hero p = P;
                if (p == null) return;
                if (p.Gold < 1000) { IA.Notify("查禁朋党需一千金。"); return; }
                p.ChangeHeroGold(-1000);
                AddMom(fac, -20);
                AddAnger(fac, 25);
                AddAuthority(6);

                // 罢黜该党一名要职
                string victim = null;
                foreach (string k in PostKeys)
                {
                    string id = IA.GetMeta(p, k);
                    if (string.IsNullOrEmpty(id)) continue;
                    Hero h = Hero.Find(id);
                    if (!IA.IsAliveAndActive(h)) continue;
                    if (FacOf(h) != fac) continue;
                    // 查罢要职必须走 VacatePost：它会清任命键并在其不再兼他职时清 office2，
                    // 直接清任命键会让当事人继续被日结当作在任官（俸禄/考功残留）。
                    VacatePost(p, k, h);
                    victim = IARanks.Name(h) + "（" + PostNameOf(k) + "）";
                    break;
                }
                if (victim != null)
                {
                    AddLog("诏禁" + FacName(fac) + "朋党，" + victim + "罢职。");
                    IA.Notify("诏禁" + FacName(fac) + "朋党，" + victim + "罢职。");
                }
                else
                {
                    AddLog("诏禁" + FacName(fac) + "朋党，其党无据要职者。");
                    IA.Notify("诏禁" + FacName(fac) + "朋党，朝野震动。");
                }
                IAPick.Invalidate();
            });
        }

        internal static void PromoteMember(string fac)
        {
            IA.Safe("Pol.PromoteMember", () =>
            {
                Hero p = P;
                if (p == null) return;
                string post = null;
                foreach (string k in PostKeys)
                    if (string.IsNullOrEmpty(IA.GetMeta(p, k))) { post = k; break; }
                if (post == null) { IA.Notify("三省六部无缺可补。"); return; }

                Hero cand = null;
                float best = -1f;
                foreach (Hero h in MembersRaw(fac))
                {
                    if (!IA.IsAliveAndActive(h) || h.Age < 20f) continue;
                    if (IsKeyPostHolder(h)) continue;
                    float sc = h.GetSkillValue(DefaultSkills.Steward) + h.GetSkillValue(DefaultSkills.Charm) +
                               IARanks.LevelOf(h) * 10f;
                    if (sc > best) { best = sc; cand = h; }
                }
                if (cand == null) { IA.Notify(FacName(fac) + "无可擢之人。"); return; }

                GrantCivilPost(p, post, cand);   // 写任命键，并入品级/标文官
                AddMom(fac, 5);
                AddAnger(fac, -8);
                AddAuthority(1);
                AddLog("擢" + FacName(fac) + "人" + IARanks.Name(cand) + "为" + PostNameOf(post) + "。");
                IA.Notify("擢" + IARanks.Name(cand) + "为" + PostNameOf(post) + "。");
                IAPick.Invalidate();
            });
        }

        /// <summary>御笔专授：不问党派荐举，径以最优者补最高空缺。</summary>
        internal static void ArbitraryAppoint()
        {
            IA.Safe("Pol.ArbitraryAppoint", () =>
            {
                Hero p = P;
                if (p == null) return;
                string post = null;
                foreach (string k in PostKeys)
                    if (string.IsNullOrEmpty(IA.GetMeta(p, k))) { post = k; break; }
                if (post == null) { IA.Notify("三省六部无缺可补。"); return; }

                Hero cand = null;
                float best = -1f;
                foreach (Hero h in RealmHeroes())
                {
                    if (!IA.IsAliveAndActive(h) || h.Age < 20f) continue;
                    if (IsKeyPostHolder(h)) continue;
                    float sc = h.GetSkillValue(DefaultSkills.Steward) * 1.2f +
                               h.GetSkillValue(DefaultSkills.Charm) + IARanks.LevelOf(h) * 12f + h.Power * 0.2f;
                    if (sc > best) { best = sc; cand = h; }
                }
                if (cand == null) { IA.Notify("朝中无人可授。"); return; }

                GrantCivilPost(p, post, cand);   // 写任命键，并入品级/标文官
                AddAuthority(2);
                AddLog("御笔专授" + IARanks.Name(cand) + "为" + PostNameOf(post) + "，不问群臣。");
                IA.Notify("御笔专授：" + IARanks.Name(cand) + "为" + PostNameOf(post) + "。");
                IAPick.Invalidate();
            });
        }

        private static void StripPosts(Hero h)
        {
            // 廷议弹劾罢官：统一走官职剥离唯一真相源，避免旧版只清 PostKeys/office2/jx_
            // 导致大学士/御史/三师九卿/节度/锦衣卫等键残留、继续领俸的脏状态。
            ImperialCabinetBehavior.StripAllOfficials(h);
            IAPick.Invalidate();
        }

        // ==================================================================
        // 荐举
        // ==================================================================

        internal static int RecCount()
        {
            Hero p = P;
            if (p == null) return 0;
            int n = IA.GetInt(p, "recn");
            return n < 0 ? 0 : (n > 3 ? 3 : n);
        }

        internal static string RecAt(int i)
        {
            Hero p = P;
            if (p == null) return null;
            return IA.GetMeta(p, "rec_" + i);
        }

        internal static void GenerateRecs()
        {
            IA.Safe("Pol.GenerateRecs", () =>
            {
                Hero p = P;
                if (p == null || p.Clan == null || p.Clan.Kingdom == null) return;
                var recs = new List<string>();
                var vacant = new List<string>();
                foreach (string k in PostKeys)
                    if (string.IsNullOrEmpty(IA.GetMeta(p, k))) vacant.Add(k);

                List<Clan> clans = null;
                try { clans = new List<Clan>(p.Clan.Kingdom.Clans); } catch { }
                if (clans == null) return;

                foreach (Clan c in clans)
                {
                    if (recs.Count >= 3) break;
                    if (c == null || c == p.Clan || c.Leader == null) continue;
                    if (!IA.IsAliveAndActive(c.Leader)) continue;

                    Hero cand = null;
                    float best = -1f;
                    foreach (Hero h in c.Heroes)
                    {
                        if (!IA.IsAliveAndActive(h) || h == c.Leader || h.Age < 20f) continue;
                        if (IsKeyPostHolder(h)) continue;
                        float sc = h.GetSkillValue(DefaultSkills.Steward) + h.GetSkillValue(DefaultSkills.Charm) +
                                   IARanks.LevelOf(h) * 8f;
                        if (sc > best) { best = sc; cand = h; }
                    }
                    if (cand == null) continue;

                    string candId = cand.StringId ?? "";
                    if (candId.Length == 0) continue;

                    if (vacant.Count > 0 && MBRandom.RandomFloat < 0.7f)
                    {
                        string post = vacant[MBRandom.RandomInt(vacant.Count)];
                        vacant.Remove(post);
                        recs.Add("post~" + post + "~" + candId + "~" + (c.StringId ?? ""));
                    }
                    else if (HasGrantableFief(p))
                    {
                        recs.Add("fief~~" + candId + "~" + (c.StringId ?? ""));
                    }
                }

                IA.SetInt(p, "recn", recs.Count);
                for (int i = 0; i < 3; i++)
                    IA.SetMeta(p, "rec_" + i, i < recs.Count ? recs[i] : "");
                if (recs.Count > 0) IA.Log("Recommendations: " + recs.Count);
            });
        }

        private static bool HasGrantableFief(Hero p)
        {
            try
            {
                if (p == null || p.Clan == null) return false;
                foreach (Settlement s in Settlement.All)
                    if (s != null && s.IsFortification && s.OwnerClan == p.Clan) return true;
            }
            catch { }
            return false;
        }

        private static string RecClanName(string clanId)
        {
            if (string.IsNullOrEmpty(clanId)) return "群臣";
            Clan c = null;
            try { c = Clan.FindFirst(x => x.StringId == clanId); } catch { }
            if (c == null) return "群臣";
            try { return c.Name != null ? c.Name.ToString() : "群臣"; } catch { return "群臣"; }
        }

        internal static string RecLine(int i)
        {
            return IA.Safe("Pol.RecLine", () =>
            {
                string raw = RecAt(i);
                if (string.IsNullOrEmpty(raw)) return "";
                string[] p = raw.Split('~');
                if (p.Length < 4) return "";
                Hero cand = Hero.Find(p[2]);
                if (!IA.IsAliveAndActive(cand)) return "";
                string clan = RecClanName(p[3]);
                if (p[0] == "post") return clan + "荐 " + IARanks.Name(cand) + " 任" + PostNameOf(p[1]);
                return clan + "荐 " + IARanks.Name(cand) + " 受封裂土";
            }, "");
        }

        internal static void AdoptRec(int i)
        {
            IA.Safe("Pol.AdoptRec", () =>
            {
                Hero p = P;
                string raw = RecAt(i);
                if (p == null || string.IsNullOrEmpty(raw)) return;
                string[] a = raw.Split('~');
                if (a.Length < 4) return;
                Hero cand = Hero.Find(a[2]);
                if (!IA.IsAliveAndActive(cand)) { IA.Notify("所荐之人已不在。"); return; }

                if (a[0] == "post")
                {
                    string blocker;
                    if (AppointBlocked(cand, out blocker))
                    {
                        AddAnger(FacOf(cand) ?? "di", -2);
                        AddLog(blocker + "阻挠，" + IARanks.Name(cand) + "之荐留中。");
                        IA.Notify(blocker + "阻挠：" + IARanks.Name(cand) + "之荐留中不发；可改御笔专授。");
                        return;
                    }
                    string old = IA.GetMeta(p, a[1]);
                    GrantCivilPost(p, a[1], cand);   // 写任命键，并入品级/标文官，清旧任品级
                    if (!string.IsNullOrEmpty(old))
                    {
                        Hero oh = Hero.Find(old);
                        if (IA.IsAliveAndActive(oh)) AddMom(FacOf(oh) ?? "di", -2);
                    }
                    AddMom(FacOf(cand) ?? "di", 2);
                    AddAuthority(1);
                    AddLog(RecClanName(a[3]) + "荐" + IARanks.Name(cand) + "，授" + PostNameOf(a[1]) + "。");
                    IA.Notify("纳荐：授" + IARanks.Name(cand) + "为" + PostNameOf(a[1]) + "。");
                    RemoveRec(i);
                    IAPick.Invalidate();
                    IAMenu.Reopen("ia_jianju");
                }
                else
                {
                    IA.SetMeta(p, "enfeoffhero", cand.StringId ?? "");
                    AddAuthority(1);
                    RemoveRec(i);
                    IA.Notify("纳荐：" + IARanks.Name(cand) + "堪受裂土，请择地封之。");
                    IAMenu.Open("ia_enfeoff_fief");
                }
            });
        }

        private static void RemoveRec(int i)
        {
            Hero p = P;
            if (p == null) return;
            int n = RecCount();
            var list = new List<string>();
            for (int k = 0; k < n; k++) if (k != i) list.Add(RecAt(k) ?? "");
            IA.SetInt(p, "recn", list.Count);
            for (int k = 0; k < 3; k++) IA.SetMeta(p, "rec_" + k, k < list.Count ? list[k] : "");
        }

        internal static void RejectAllRecs()
        {
            IA.Safe("Pol.RejectAllRecs", () =>
            {
                Hero p = P;
                if (p == null) return;
                int n = RecCount();
                for (int i = 0; i < n; i++)
                {
                    string raw = RecAt(i);
                    if (string.IsNullOrEmpty(raw)) continue;
                    string[] a = raw.Split('~');
                    if (a.Length < 4) continue;
                    Clan c = null;
                    try { c = Clan.FindFirst(x => x.StringId == a[3]); } catch { }
                    if (c != null && IA.IsAliveAndActive(c.Leader))
                        IA.Safe("pol.rej.rel", () => IA.Rel(c.Leader, -2));
                }
                IA.SetInt(p, "recn", 0);
                for (int k = 0; k < 3; k++) IA.SetMeta(p, "rec_" + k, "");
                AddAuthority(1);
                AddLog("一概不纳群臣荐举，除授之权独归朕躬。");
                IA.Notify("群臣荐举一概不纳。除授之权，独在朕躬。");
            });
        }

        /// <summary>荐举标记：某人由某家荐为「裂土」之选（用于封地择人页）。</summary>
        internal static string RecommendationTag(Hero h)
        {
            if (h == null) return "";
            for (int i = 0; i < RecCount(); i++)
            {
                string raw = RecAt(i);
                if (string.IsNullOrEmpty(raw)) continue;
                string[] a = raw.Split('~');
                if (a.Length >= 4 && a[2] == (h.StringId ?? "") && a[0] == "fief")
                    return "荐（裂土）";
            }
            return "";
        }

        // ==================================================================
        // 专授封地人选
        // ==================================================================

        internal static List<Hero> GrantPool()
        {
            return IAPick.Cached("pol|grantpool", () =>
            {
                var list = new List<Hero>();
                Hero p = P;
                if (p == null) return list;
                foreach (Hero h in RealmHeroes())
                    if (IA.IsAliveAndActive(h) && h.Age >= 18f && !list.Contains(h)) list.Add(h);
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || !IA.IsAliveAndActive(h) || h == p) continue;
                        if (h.Age < 18f) continue;
                        if (!h.IsWanderer) continue;      // 在野英杰（可招为藩屏）
                        if (!list.Contains(h)) list.Add(h);
                    }
                }
                catch (Exception ex) { IA.LogException("Pol.GrantPool", ex); }
                list.Sort((a, b) =>
                {
                    float sa = a.GetSkillValue(DefaultSkills.Steward) + a.GetSkillValue(DefaultSkills.Leadership) + IARanks.LevelOf(a) * 10f;
                    float sb = b.GetSkillValue(DefaultSkills.Steward) + b.GetSkillValue(DefaultSkills.Leadership) + IARanks.LevelOf(b) * 10f;
                    return sb.CompareTo(sa);
                });
                return list;
            });
        }

        internal static string GrantPoolLine(Hero h)
        {
            if (h == null) return "";
            string tag = h.IsWanderer ? "在野" : IAPick.RelationTag(h, P);
            return tag + " ｜ " + PlainName(h) + " ｜ " + FacName(FacOf(h)) +
                   " ｜ 统 " + h.GetSkillValue(DefaultSkills.Leadership);
        }

        // ==================================================================
        // 每日结算
        // ==================================================================

        internal static void DailyTick()
        {
            IA.Safe("Pol.DailyTick", () =>
            {
                if (!IATick.OncePerDay("pol.daily")) return;
                Hero p = P;
                if (p == null) return;
                int day = IATick.Today;

                // 皇权威望自然回归
                if (DominantFac() != null) { if (day % 2 == 0) AddAuthority(-1); }
                else if (Authority() < 60 && day % 2 == 0) AddAuthority(1);

                // 文武国策实效
                int ww = WenWu();
                foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                {
                    IA.Safe("pol.ww", () =>
                    {
                        if (!st.IsFortification) return;
                        if (ww == 0)
                        {
                            if (st.Town != null) st.Town.Prosperity += 0.6f;
                            st.Militia = Math.Max(0f, st.Militia - 0.8f);
                        }
                        else if (ww == 2)
                        {
                            if (st.Militia < 400f) st.Militia = Math.Min(400f, st.Militia + 2.5f);
                            if (st.Town != null) st.Town.Prosperity = Math.Max(0f, st.Town.Prosperity - 0.4f);
                        }
                        else
                        {
                            if (st.Militia < 400f) st.Militia = Math.Min(400f, st.Militia + 0.6f);
                            if (st.Town != null) st.Town.Prosperity += 0.2f;
                        }
                    });
                }
                if (ww == 2 && day % 5 == 0) AddMom("wu", 1);
                if (ww == 0 && day % 5 == 0) { AddMom("qing", 1); AddMom("jiu", 1); }

                // 党争与议案：每八日一朝议
                int last = IA.GetInt(p, "pol_last", day - 8);
                if (day - last >= 8)
                {
                    IA.SetInt(p, "pol_last", day);
                    FactionClash();
                    if (!HasProp()) EnsureProposal(true);
                }

                // 荐举：每十日一举
                int rl = IA.GetInt(p, "rec_last", day - 10);
                if (day - rl >= 10) { IA.SetInt(p, "rec_last", day); GenerateRecs(); }

                CheckAngerConsequences(day);
            });
        }

        private static void CheckAngerConsequences(int day)
        {
            Hero p = P;
            if (p == null) return;

            // 武勋怨望过深 → 藩镇跋扈（抗命不奉调，每次至少隔 60 日）
            if (Anger("wu") >= 85)
            {
                int last = IA.GetInt(p, "wu_revolt_day", -999);
                if (day - last >= 60 && TryRestive())
                {
                    IA.SetInt(p, "wu_revolt_day", day);
                    AddAnger("wu", -25);
                }
            }

            // 文官党怨望过深 → 挂冠求去
            for (int i = 0; i < 4; i++)
            {
                string fac = FacIds[i];
                if (fac == "wu" || Anger(fac) < 85) continue;
                if (day % 5 != 0) continue;
                string victim = null;
                foreach (string k in PostKeys)
                {
                    string id = IA.GetMeta(p, k);
                    if (string.IsNullOrEmpty(id)) continue;
                    Hero h = Hero.Find(id);
                    if (!IA.IsAliveAndActive(h)) continue;
                    if (FacOf(h) != fac) continue;
                    VacatePost(p, k, h);
                    victim = IARanks.Name(h);
                    break;
                }
                AddAnger(fac, -20);
                if (victim != null)
                {
                    AddLog(FacName(fac) + "怨望，" + victim + "挂冠求去。");
                    IA.Notify(FacName(fac) + "怨望已深，" + victim + "挂冠求去。");
                }
            }
        }

        /// <summary>
        /// 武勋怨深者跋扈：择一名兵权最重、兵最多的藩王，托故抗命若干日。
        /// 不叛出宗籍（他不会自立为族），但军令不奉、私吞兵源、耗损皇权；
        /// 解法则有二：厚赏安抚（犒赏即解），或削藩收兵。
        /// </summary>
        private static bool TryRestive()
        {
            return IA.Safe("Pol.Restive", () =>
            {
                Hero p = P;
                if (p == null) return false;
                Hero worst = null;
                int score = -1;
                foreach (Hero h in IAClan.FeoffLords())
                {
                    if (FacOf(h) != "wu") continue;
                    if (IAMil.IsRestive(h)) continue;
                    int men = IAMil.Men(h);
                    int s = IAMil.Jie(h) * 200 + men;
                    if (s > score) { score = s; worst = h; }
                }
                if (worst == null) return false;

                IAMil.SetRestive(worst, 30);
                AddAuthority(-5);
                Hero l = worst;
                AddLog("藩镇跋扈：" + IARanks.Name(l) + "托言边警，军令不奉。");
                IA.Notify(IARanks.Name(l) + "拥兵自重，托言边警，军令不奉！可厚赏安抚，或削其藩镇。");
                IA.Log("Restive: " + (l.StringId ?? "?") + " men=" + IAMil.Men(l) + " jie=" + IAMil.Jie(l));
                return true;
            }, false);
        }

        // ==================================================================
        // 初始化
        // ==================================================================

        internal static void SeedFactions()
        {
            IA.Safe("Pol.Seed", () =>
            {
                Hero p = P;
                if (p == null) return;
                ResetSession();
                int n = 0;
                foreach (Hero h in RealmHeroes())
                {
                    if (string.IsNullOrEmpty(IA.GetMeta(h, "fac"))) n++;
                    FacOf(h);
                }
                int sum = 0;
                EnsureSnap();
                for (int i = 0; i < 5; i++) sum += Inf[i];
                IA.Log("SELFTEST politics: seeded " + n + " heroes; " + StatusLine() +
                       "; " + CompactInfluence() + "; sum=" + sum +
                       "; posts=" + PostKeys.Length + "; prop=" + PropTitle());
            });
        }

        internal static string StatusLine()
        {
            return IA.Safe("Pol.Status", () =>
            {
                string dom = DominantFac();
                string tail = dom != null ? FacName(dom) + "专权" : "朝局粗安";
                return "皇权 " + Authority() + " ｜ " + WenWuName() + " ｜ " + tail;
            }, "");
        }

        /// <summary>只要人名，不带爵位封号——列表行越干净越好。</summary>
        internal static string PlainName(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : "无"; }
            catch { return "无"; }
        }

        internal static string FacLine(int i)
        {
            return IA.Safe("Pol.FacLine", () =>
            {
                if (i < 0 || i > 4) return "";
                Hero l = Leader(FacIds[i]);
                return FacNames[i] + " " + Influence(FacIds[i]) + "% · 首" +
                       PlainName(l) + " · 怨" + Anger(FacIds[i]);
            }, "");
        }

        internal static string FacDetailLine(string fac)
        {
            return IA.Safe("Pol.FacDetail", () =>
            {
                Hero l = Leader(fac);
                int i = Array.IndexOf(FacIds, fac);
                return FacName(fac) + " ｜ 势力 " + Influence(fac) + "% ｜ 领袖 " + PlainName(l);
            }, "");
        }

        internal static string FacStanceLine(string fac)
        {
            int i = Array.IndexOf(FacIds, fac);
            return i >= 0 ? "主张：" + FacStance[i] : "";
        }

        internal static string FacStatsLine(string fac)
        {
            return IA.Safe("Pol.FacStats", () =>
            {
                int members = MembersRaw(fac).Count;
                int posts = KeyPostsHeld(fac);
                int fiefs = 0, restive = 0;
                foreach (Hero h in IAClan.FeoffLords())
                {
                    if (FacOf(h) != fac) continue;
                    fiefs++;
                    if (IAMil.IsRestive(h)) restive++;
                }
                return "在朝 " + members + " 人 · 据要职 " + posts +
                       " · 出镇 " + fiefs + (restive > 0 ? "（跋扈 " + restive + "）" : "");
            }, "");
        }

        internal static string FacMoodLine(string fac)
        {
            int a = Anger(fac);
            string warn = a >= 80 ? " · 怨望已深，恐生变" : "";
            return "怨望 " + a + warn + " ｜ 势头 " + (Mom(fac) >= 0 ? "+" : "") + Mom(fac);
        }

        // ==================================================================
        // 返回来源
        // ==================================================================

        internal static void SetBack(string menuId)
        {
            Hero p = P;
            if (p == null) return;
            IA.SetMeta(p, "polback", string.IsNullOrEmpty(menuId) ? "ia_court" : menuId);
        }

        internal static string BackMenu()
        {
            Hero p = P;
            string v = p != null ? IA.GetMeta(p, "polback") : null;
            if (string.IsNullOrEmpty(v)) return "ia_court";
            // 只接受 Mod 自己的菜单，避免坏档把玩家弹到不存在的界面。
            if (v != "ia_court" && v != "ia_inst") return "ia_court";
            return v;
        }

        internal static void SetGrantBack(string menuId)
        {
            Hero p = P;
            if (p == null) return;
            IA.SetMeta(p, "grantback", string.IsNullOrEmpty(menuId) ? "ia_pol" : menuId);
        }

        internal static string GrantBack()
        {
            Hero p = P;
            string v = p != null ? IA.GetMeta(p, "grantback") : null;
            if (string.IsNullOrEmpty(v)) return "ia_pol";
            if (v != "ia_pol" && v != "ia_enfeoff") return "ia_pol";
            return v;
        }
    }

    /// <summary>政治系统的战役挂载点：只负责注册菜单与每日结算。</summary>
    public class IAPoliticsBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            IA.Safe("Politics.RegisterEvents", () =>
            {
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
                IA.Log("IAPoliticsBehavior events registered.");
            });
        }

        public override void SyncData(IDataStore dataStore)
        {
            // 状态存在玩家百科元数据中，随存档保存。
        }

        private void OnSessionLaunched(CampaignGameStarter s)
        {
            IA.Safe("Politics.RegisterMenus", () =>
            {
                IAPolitics.SeedFactions();
                RegisterMenus(s);
            });
        }

        private void OnDailyTick()
        {
            IAPolitics.DailyTick();
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        private void RegisterMenus(CampaignGameStarter s)
        {
            // ---------------- 主菜单 ----------------
            s.AddGameMenu("ia_pol", "朝堂党争 · 廷议 · 荐举",
                a => IAMenu.RefreshMenu("ia_pol"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_pol_status", () => IAPolitics.StatusLine());
            s.AddGameMenuOption("ia_pol", "ia_pol_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("pol.noop", () => { }), false, 0, false, null);

            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                string optId = "ia_pol_f" + i;
                IAMenu.Text(optId, () => IAPolitics.FacLine(idx));
                s.AddGameMenuOption("ia_pol", optId, " ",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("pol.fac:" + i, () =>
                    {
                        string fac = IAPolitics.FacIds[idx];
                        IA.SetMeta(IA.Player, "polfac", fac);
                        IAMenu.Open("ia_pol_fac");
                    }), false, 1 + i, false, null);
            }

            IAMenu.Text("ia_pol_ty", () => IAPolitics.HasProp()
                ? "廷议：" + IAPolitics.PropTitle() + IAPolitics.ProposalBalance()
                : "廷议：无待议之事 · 可召对");
            s.AddGameMenuOption("ia_pol", "ia_pol_ty", " ",
                IAMenu.Cond(() => true),
                IAMenu.Act("pol.ty", () =>
                {
                    if (!IAPolitics.HasProp()) IAPolitics.EnsureProposal(true);
                    IAMenu.Open("ia_tingyi");
                }), false, 6, false, null);

            IAMenu.Text("ia_pol_jj", () => "荐举 " + IAPolitics.RecCount() + " 条 ｜ 除授在朕");
            s.AddGameMenuOption("ia_pol", "ia_pol_jj", " ",
                IAMenu.Cond(() => true),
                IAMenu.Act("pol.jj", () => IAMenu.Open("ia_jianju")), false, 7, false, null);

            IAMenu.Text("ia_pol_ww", () => "国策：" + IAPolitics.WenWuName() + " · 点此更易");
            s.AddGameMenuOption("ia_pol", "ia_pol_ww", " ",
                IAMenu.Cond(() => true),
                IAMenu.ActPage("ia_pol", "pol.ww", () => IAPolitics.CycleWenWu()), false, 8, false, null);

            s.AddGameMenuOption("ia_pol", "ia_pol_log", "党争纪事 · 近六条",
                IAMenu.Cond(() => true),
                IAMenu.Act("pol.log", () => IAMenu.Open("ia_pol_log")), false, 9, false, null);
            s.AddGameMenuOption("ia_pol", "ia_pol_grant", "御笔专授封地 · 不问群臣",
                IAMenu.Cond(() => IA.Player != null),
                IAMenu.Act("pol.grant", () => { IAPolitics.SetGrantBack("ia_pol"); IAPick.SetPage("polgrant", 0); IAMenu.Open("ia_pol_grant"); }), false, 10, false, null);
            s.AddGameMenuOption("ia_pol", "ia_pol_leave", "返回",
                IAMenu.Cond(() => true), IAMenu.Act("pol.leave", () => IAMenu.Open(IAPolitics.BackMenu())), false, 99, false, null);

            // ---------------- 党派详情 ----------------
            s.AddGameMenu("ia_pol_fac", "党派详情",
                a => IAMenu.RefreshMenu("ia_pol_fac"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_pf_head", () => IAPolitics.FacDetailLine(PolFac()));
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_head", " ",
                IAMenu.Cond(() => true), IAMenu.Act("pf.noop", () => { }), false, 0, false, null);
            IAMenu.Text("ia_pf_stance", () => IAPolitics.FacStanceLine(PolFac()));
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_stance", " ",
                IAMenu.Cond(() => true), IAMenu.Act("pf.noop2", () => { }), false, 1, false, null);
            IAMenu.Text("ia_pf_stats", () => IAPolitics.FacStatsLine(PolFac()));
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_stats", " ",
                IAMenu.Cond(() => true), IAMenu.Act("pf.noop3", () => { }), false, 2, false, null);
            IAMenu.Text("ia_pf_mood", () => IAPolitics.FacMoodLine(PolFac()));
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_mood", " ",
                IAMenu.Cond(() => true), IAMenu.Act("pf.noop4", () => { }), false, 3, false, null);

            s.AddGameMenuOption("ia_pol_fac", "ia_pf_praise", "颁内帑褒奖 · 500 金",
                IAMenu.Cond(() => PolFac().Length > 0),
                IAMenu.ActPage("ia_pol_fac", "pf.praise", () => IAPolitics.Praise(PolFac())), false, 4, false, null);
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_rep", "下诏申饬 · 抑其势头",
                IAMenu.Cond(() => PolFac().Length > 0),
                IAMenu.ActPage("ia_pol_fac", "pf.rep", () => IAPolitics.Reprimand(PolFac())), false, 5, false, null);
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_pacify", "遣使安抚 · 300 金",
                IAMenu.Cond(() => PolFac().Length > 0),
                IAMenu.ActPage("ia_pol_fac", "pf.pacify", () => IAPolitics.Pacify(PolFac())), false, 6, false, null);
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_suppress", "查禁朋党 · 1000 金",
                IAMenu.Cond(() => PolFac().Length > 0),
                IAMenu.ActPage("ia_pol_fac", "pf.suppress", () => IAPolitics.Suppress(PolFac())), false, 7, false, null);
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_promote", "擢其党人，补三省六部之缺",
                IAMenu.Cond(() => PolFac().Length > 0),
                IAMenu.ActPage("ia_pol_fac", "pf.promote", () => IAPolitics.PromoteMember(PolFac())), false, 8, false, null);
            s.AddGameMenuOption("ia_pol_fac", "ia_pf_leave", "返回朝堂",
                IAMenu.Cond(() => true), IAMenu.Act("pf.leave", () => IAMenu.Open("ia_pol")), false, 99, false, null);

            // ---------------- 廷议 ----------------
            s.AddGameMenu("ia_tingyi", "廷议 · 请陛下圣裁",
                a => IAMenu.RefreshMenu("ia_tingyi"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_ty_title", () => "议案：" + IAPolitics.PropTitle());
            s.AddGameMenuOption("ia_tingyi", "ia_ty_title", " ",
                IAMenu.Cond(() => true), IAMenu.Act("ty.noop", () => { }), false, 0, false, null);
            IAMenu.Text("ia_ty_sup", () => IAPolitics.SupportLine());
            s.AddGameMenuOption("ia_tingyi", "ia_ty_sup", " ",
                IAMenu.Cond(() => true), IAMenu.Act("ty.noop2", () => { }), false, 1, false, null);
            IAMenu.Text("ia_ty_inf", () => IAPolitics.CompactInfluence());
            s.AddGameMenuOption("ia_tingyi", "ia_ty_inf", " ",
                IAMenu.Cond(() => true), IAMenu.Act("ty.noop3", () => { }), false, 2, false, null);

            s.AddGameMenuOption("ia_tingyi", "ia_ty_ok", "准奏 · 依议施行",
                IAMenu.Cond(() => IAPolitics.HasProp()),
                IAMenu.ActPage("ia_tingyi", "ty.ok", () => IAPolitics.Approve()), false, 3, false, null);
            s.AddGameMenuOption("ia_tingyi", "ia_ty_veto", "朱批不准 · 一票否决",
                IAMenu.Cond(() => IAPolitics.HasProp()),
                IAMenu.ActPage("ia_tingyi", "ty.veto", () => IAPolitics.Veto()), false, 4, false, null);
            s.AddGameMenuOption("ia_tingyi", "ia_ty_zz", "中旨独断 · 不经廷议",
                IAMenu.Cond(() => IAPolitics.HasProp()),
                IAMenu.ActPage("ia_tingyi", "ty.zz", () => IAPolitics.ZhongZhi()), false, 5, false, null);
            s.AddGameMenuOption("ia_tingyi", "ia_ty_hold", "留中不发",
                IAMenu.Cond(() => IAPolitics.HasProp()),
                IAMenu.ActPage("ia_tingyi", "ty.hold", () => IAPolitics.Hold()), false, 6, false, null);
            s.AddGameMenuOption("ia_tingyi", "ia_ty_summon", "召对群臣 · 200 金",
                IAMenu.Cond(() => IA.Player != null && IA.Player.Gold >= 200),
                IAMenu.ActPage("ia_tingyi", "ty.summon", () => IAPolitics.Summon()), false, 7, false, null);
            s.AddGameMenuOption("ia_tingyi", "ia_ty_leave", "返回朝堂",
                IAMenu.Cond(() => true), IAMenu.Act("ty.leave", () => IAMenu.Open("ia_pol")), false, 99, false, null);

            // ---------------- 荐举 ----------------
            s.AddGameMenu("ia_jianju", "荐举 · 唯供采择，除授在朕",
                a => IAMenu.RefreshMenu("ia_jianju"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_jj_status", () => "荐举 " + IAPolitics.RecCount() + " 条 · 采择与否，断自圣衷");
            s.AddGameMenuOption("ia_jianju", "ia_jj_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("jj.noop", () => { }), false, 0, false, null);

            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                string optId = "ia_jj_" + i;
                IAMenu.Text(optId, () => IAPolitics.RecLine(idx));
                s.AddGameMenuOption("ia_jianju", optId, " ",
                    IAMenu.Cond(() => !string.IsNullOrEmpty(IAPolitics.RecLine(idx))),
                    IAMenu.Act("jj.adopt:" + i, () => IAPolitics.AdoptRec(idx)), false, 1 + i, false, null);
            }
            s.AddGameMenuOption("ia_jianju", "ia_jj_reject", "一概不纳 · 除授独断",
                IAMenu.Cond(() => IAPolitics.RecCount() > 0),
                IAMenu.ActPage("ia_jianju", "jj.reject", () => IAPolitics.RejectAllRecs()), false, 5, false, null);
            s.AddGameMenuOption("ia_jianju", "ia_jj_arb", "御笔专授 · 径行除官",
                IAMenu.Cond(() => true),
                IAMenu.ActPage("ia_jianju", "jj.arb", () => IAPolitics.ArbitraryAppoint()), false, 6, false, null);
            s.AddGameMenuOption("ia_jianju", "ia_jj_leave", "返回朝堂",
                IAMenu.Cond(() => true), IAMenu.Act("jj.leave", () => IAMenu.Open("ia_pol")), false, 99, false, null);

            // ---------------- 纪事 ----------------
            s.AddGameMenu("ia_pol_log", "党争纪事",
                a => IAMenu.RefreshMenu("ia_pol_log"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                string optId = "ia_pl_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<string> list = IAPolitics.LogLines();
                    return idx < list.Count ? list[idx] : "";
                });
                s.AddGameMenuOption("ia_pol_log", optId, " ",
                    IAMenu.Cond(() => idx < IAPolitics.LogLines().Count),
                    IAMenu.Act("pl.noop" + i, () => { }), false, i, false, null);
            }
            s.AddGameMenuOption("ia_pol_log", "ia_pl_leave", "返回朝堂",
                IAMenu.Cond(() => true), IAMenu.Act("pl.leave", () => IAMenu.Open("ia_pol")), false, 99, false, null);

            // ---------------- 御笔专授封地：择人 ----------------
            s.AddGameMenu("ia_pol_grant", "御笔专授 · 择人受封",
                a => IAMenu.RefreshMenu("ia_pol_grant"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_pg_status", () =>
            {
                int total = IAPolitics.GrantPool().Count;
                int page = IAPick.ClampPage(IAPick.GetPage("polgrant"), total);
                return "共 " + total + " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(total) + " 页 · 裂土在朕";
            });
            s.AddGameMenuOption("ia_pol_grant", "ia_pg_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("pg.noop", () => { }), false, 0, false, null);

            for (int i = 0; i < IAPick.PageSize; i++)
            {
                int idx = i;
                string optId = "ia_pg_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = IAPolitics.GrantPool();
                    int page = IAPick.ClampPage(IAPick.GetPage("polgrant"), list.Count);
                    int at = page * IAPick.PageSize + idx;
                    return at < list.Count ? IAPolitics.GrantPoolLine(list[at]) : "";
                });
                s.AddGameMenuOption("ia_pol_grant", optId, " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = IAPolitics.GrantPool();
                        int page = IAPick.ClampPage(IAPick.GetPage("polgrant"), list.Count);
                        return page * IAPick.PageSize + idx < list.Count;
                    }),
                    IAMenu.Act("pg.take:" + i, () =>
                    {
                        List<Hero> list = IAPolitics.GrantPool();
                        int page = IAPick.ClampPage(IAPick.GetPage("polgrant"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return;
                        IA.SetMeta(IA.Player, "enfeoffhero", list[at].StringId ?? "");
                        IAMenu.Open("ia_enfeoff_fief");
                    }), false, 1 + i, false, null);
            }

            s.AddGameMenuOption("ia_pol_grant", "ia_pg_prev", "上一页",
                IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("polgrant"), IAPolitics.GrantPool().Count) > 0),
                IAMenu.ActPage("ia_pol_grant", "pg.prev", () =>
                {
                    int total = IAPolitics.GrantPool().Count;
                    IAPick.SetPage("polgrant", IAPick.ClampPage(IAPick.GetPage("polgrant"), total) - 1);
                }), false, 9, false, null);
            s.AddGameMenuOption("ia_pol_grant", "ia_pg_next", "下一页",
                IAMenu.Cond(() =>
                {
                    int total = IAPolitics.GrantPool().Count;
                    int page = IAPick.ClampPage(IAPick.GetPage("polgrant"), total);
                    return page + 1 < IAPick.PageCount(total);
                }),
                IAMenu.ActPage("ia_pol_grant", "pg.next", () =>
                {
                    int total = IAPolitics.GrantPool().Count;
                    IAPick.SetPage("polgrant", IAPick.ClampPage(IAPick.GetPage("polgrant"), total) + 1);
                }), false, 10, false, null);
            s.AddGameMenuOption("ia_pol_grant", "ia_pg_leave", "返回",
                IAMenu.Cond(() => true), IAMenu.Act("pg.leave", () => IAMenu.Open(IAPolitics.GrantBack())), false, 99, false, null);
        }

        private static string PolFac()
        {
            Hero p = IA.Player;
            string f = p != null ? IA.GetMeta(p, "polfac") : null;
            return IAPolitics.IsValidFac(f) ? f : "";
        }
    }
}
