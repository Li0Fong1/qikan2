using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 调兵遣将 · 结军成团 —— 天下兵马的正规动员体系。
    ///
    /// 旧军令（王庭「奉诏」）是全军一道令，将领各自为战、不知结团；
    /// 这里改为皇帝点兵：任意选将（不限家族，有官职爵位者皆可为帅）、分批结成
    /// 引擎正规军团（Kingdom.CreateArmy），军团统属、目标、补给、损耗全部绑定皇帝：
    ///
    ///   1) 选兵：ia_mobil 列全国领主之军，点选结批，可分多次结多支军团；
    ///   2) 排序/帅选：官职 40% + 距离 60%（近官先点、近官挂帅）；
    ///   3) 号令：进攻指定敌城 / 防守指定城塞 / 随朕护驾，全军一体行动；
    ///   4) 消耗：每日按军团规模扣皇帝影响力（养凝聚力、提士气），不付则军团涣散；
    ///   5) 补给：按人粮扣皇帝金库购粮拨付军团诸军，无钱则欠粮、士气崩、凝聚散；
    ///   6) 罢散：凝聚力清零由引擎正规溃散，或主帅亡故自动收束。
    ///
    /// 在册标记：成员 meta iaarmy=1，主帅另记 iaarmyl=1；军团令存玩家 meta
    /// iaarmyord_&lt;主帅Id&gt; = attack/defend/follow:&lt;据点Id&gt;，随存档保存。
    /// </summary>
    internal static class IAArmy
    {
        private const int InfluencePerParty = 2;     // 每军每日影响力（养凝聚）
        private const int GrainPerMen = 25;          // 每多少人一袋粮/日
        private const int GrainPrice = 12;           // 每袋粮金价（金）
        private const float CohesionUpkeep = 8f;     // 每日凝聚力补足

        // 军团门槛：攻镇 700 / 攻堡 450 / 防守 200 / 随驾 200；达标即止，不无限升兵。
        private const int MinCastleAttack = 450;
        private const int MinTownAttack = 700;
        private const int MinDefend = 200;
        private const int MinFollow = 200;
        private const int MaxGatherParties = 8;       // 单军团最多就近吸纳 8 支
        private const float GatherRadius = 140f;     // 就近范围（地图距离）
        private const int MaxRetinuePerDay = 12;     // 家族/伙伴部队每日补员上限

        // 兵额上限（用户定）：攻堡不过千人，攻镇不过两千（大军压境）；
        // 阻拦以敌军 1.5 倍为准，容许超出至多 200 人（凑整难免，硬卡反而调不动兵）。
        private const int CapCastleAssault = 1000;
        private const int CapTownAssault = 2000;
        private const float InterceptRatio = 1.5f;
        private const int InterceptSlack = 200;

        // ==================================================================
        // 调兵排序：节度使优先，其次兵力 40% + 爵位 30% + 官职 30%
        // ==================================================================

        private const float WeightMen = 0.4f;
        private const float WeightNoble = 0.3f;
        private const float WeightOffice = 0.3f;

        /// <summary>节度使：节制一镇兵马，调兵遣将时奉诏优先。</summary>
        private static bool IsJiedushi(Hero h)
        {
            return h != null && !string.IsNullOrEmpty(IA.GetMeta(h, "jd"));
        }

        /// <summary>测距原点：御驾位置；御驾不在则取玩家所在。</summary>
        private static CampaignVec2 MobilizeOrigin(CampaignVec2? origin = null)
        {
            if (origin.HasValue) return origin.Value;
            try { if (MobileParty.MainParty != null && MobileParty.MainParty.IsActive) return MobileParty.MainParty.Position; } catch { }
            try { if (IA.Player != null && IA.Player.PartyBelongedTo != null) return IA.Player.PartyBelongedTo.Position; } catch { }
            return CampaignVec2.Zero;
        }

        private static float PartyDistance(MobileParty mp, CampaignVec2 origin)
        {
            if (mp == null) return 1000000f;
            try { return mp.Position.Distance(origin); } catch { return 1000000f; }
        }

        /// <summary>官职分：节度使顶格；其余按品级 office2（1 品→1.0，九品→0.1，无职→0）。</summary>
        private static float OfficeWeightScore(Hero h)
        {
            if (h == null) return 0f;
            if (IsJiedushi(h)) return 1f;
            string o2 = IA.GetMeta(h, "office2");
            int n;
            if (!string.IsNullOrEmpty(o2) && int.TryParse(o2, out n) && n >= 0)
                return Math.Max(0f, Math.Min(1f, (10f - Math.Min(n, 9)) / 10f));
            return 0f;
        }

        /// <summary>爵位分：勋级 0..10 归一到 0..1。</summary>
        private static float NobilityScore(Hero h)
        {
            try { return Math.Max(0f, Math.Min(1f, IARanks.LevelOf(h) / 10f)); }
            catch { return 0f; }
        }

        /// <summary>调兵候选排序：节度使一律优先，其后兵力 40% + 爵位 30% + 官职 30%；同分以兵多者优先，再按人名稳定次序。</summary>
        private static void SortByMobilizeWeight(List<MobileParty> list, CampaignVec2? origin = null)
        {
            if (list == null || list.Count < 2) return;
            var men = new Dictionary<MobileParty, float>();
            var office = new Dictionary<MobileParty, float>();
            var noble = new Dictionary<MobileParty, float>();
            var jd = new Dictionary<MobileParty, bool>();
            float minM = float.MaxValue, maxM = -1f;
            foreach (MobileParty mp in list)
            {
                if (mp == null) continue;
                float m = MenOf(mp);
                men[mp] = m;
                if (m < minM) minM = m;
                if (m > maxM) maxM = m;
                office[mp] = OfficeWeightScore(mp.LeaderHero);
                noble[mp] = NobilityScore(mp.LeaderHero);
                jd[mp] = IsJiedushi(mp.LeaderHero);
            }
            float span = maxM - minM;
            list.Sort((a, b) =>
            {
                bool ja, jb;
                if (!jd.TryGetValue(a, out ja)) ja = false;
                if (!jd.TryGetValue(b, out jb)) jb = false;
                if (ja != jb) return ja ? -1 : 1;                    // 节度使一律排在最前
                float ma, mb, oa, ob, na, nb;
                if (!men.TryGetValue(a, out ma)) ma = 0f;
                if (!men.TryGetValue(b, out mb)) mb = 0f;
                if (!office.TryGetValue(a, out oa)) oa = 0f;
                if (!office.TryGetValue(b, out ob)) ob = 0f;
                if (!noble.TryGetValue(a, out na)) na = 0f;
                if (!noble.TryGetValue(b, out nb)) nb = 0f;
                float mna = span > 0f ? (ma - minM) / span : 1f;
                float mnb = span > 0f ? (mb - minM) / span : 1f;
                float sa = WeightMen * mna + WeightNoble * na + WeightOffice * oa;
                float sb = WeightMen * mnb + WeightNoble * nb + WeightOffice * ob;
                int c = sb.CompareTo(sa);
                if (c != 0) return c;
                c = mb.CompareTo(ma);
                if (c != 0) return c;
                string ia = a != null && a.LeaderHero != null ? a.LeaderHero.StringId ?? "" : "";
                string ib = b != null && b.LeaderHero != null ? b.LeaderHero.StringId ?? "" : "";
                return string.Compare(ia, ib, StringComparison.Ordinal);
            });
        }

        // ==================================================================
        // 数据访问
        // ==================================================================

        /// <summary>可点选之军：本国领主带兵者，未隶任何军团，非跋扈。</summary>
        private static List<MobileParty> CallableParties()
        {
            return IA.Safe("IAArmy.Callable", () =>
            {
                var list = new List<MobileParty>();
                Kingdom k = IA.PlayerKingdom;
                Hero p = IA.Player;
                if (k == null || p == null) return list;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp.LeaderHero == null) continue;
                    if (mp.LeaderHero == p) continue;
                    if (mp.LeaderHero.Clan == null || mp.LeaderHero.Clan.Kingdom != k) continue;
                    if (mp.Army != null) continue;                       // 已在军团中（含我军团）
                    if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) continue;
                    if (!mp.IsLordParty) continue;
                    list.Add(mp);
                }
                SortByMobilizeWeight(list);
                return list;
            }, new List<MobileParty>());
        }

        private static HashSet<string> Selected()
        {
            var set = new HashSet<string>();
            string csv = IA.GetMeta(IA.Player, "mobsel") ?? "";
            foreach (string s in csv.Split(',')) if (!string.IsNullOrEmpty(s)) set.Add(s);
            return set;
        }

        private static void SaveSelected(HashSet<string> set)
        {
            IA.SetMeta(IA.Player, "mobsel", string.Join(",", set));
        }

        private static MobileParty PartyOf(Hero h)
        {
            return IA.Safe("IAArmy.PartyOf", () =>
            {
                if (h == null) return null;
                MobileParty mp = h.PartyBelongedTo;
                return (mp != null && mp.LeaderHero == h && mp.IsActive) ? mp : null;
            }, null);
        }

        /// <summary>我军团的主帅集合（iaarmyl 标记，且确有军团在身）。</summary>
        private static List<Hero> ArmyLeaders()
        {
            return IA.Safe("IAArmy.Leaders", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null || p.Clan == null || p.Clan.Kingdom == null) return list;
                foreach (Hero h in p.Clan.Kingdom.Heroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h) || !IA.HasFlag(h, "iaarmyl")) continue;
                    if (h.PartyBelongedTo == null || h.PartyBelongedTo.Army == null) continue;
                    list.Add(h);
                }
                return list;
            }, new List<Hero>());
        }

        private static Army ArmyOf(Hero leader)
        {
            MobileParty lp = leader != null ? leader.PartyBelongedTo : null;
            if (lp == null) return null;
            if (lp.Army != null) return lp.Army;
            // Party 指针尚未回填时，到王国军团表里按帅兜底查（结军后引擎偶有半拍延迟）。
            Kingdom k = IA.PlayerKingdom;
            if (k != null)
            {
                try
                {
                    foreach (Army a in k.Armies)
                        if (a != null && a.LeaderParty == lp) return a;
                }
                catch { }
            }
            return null;
        }

        private static string OrderKey(Hero leader)
        {
            return "iaarmyord_" + (leader.StringId ?? "");
        }

        /// <summary>军团现令文字。</summary>
        private static string OrderText(Hero leader)
        {
            string ord = IA.GetMeta(IA.Player, OrderKey(leader)) ?? "";
            if (ord.StartsWith("attack:", StringComparison.Ordinal))
            {
                Settlement st = Settlement.Find(ord.Substring(7));
                return "进讨 " + (st != null ? st.Name.ToString() : "?");
            }
            if (ord.StartsWith("defend:", StringComparison.Ordinal))
            {
                Settlement st = Settlement.Find(ord.Substring(7));
                return "镇守 " + (st != null ? st.Name.ToString() : "?");
            }
            if (ord.StartsWith("intercept:", StringComparison.Ordinal))
            {
                MobileParty tgt = FindParty(ord.Substring(10));
                return "阻拦 " + (tgt != null && tgt.IsActive ? tgt.Name.ToString() : "（敌军已散，转为迎击来犯）");
            }
            if (ord == "follow") return "随朕护驾";
            return "待命（集合中）";
        }

        private static MobileParty FindParty(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (MobileParty mp in MobileParty.All)
                if (mp != null && mp.StringId == id) return mp;
            return null;
        }

        /// <summary>
        /// 可阻拦之敌：与我国交战、有兵在身的部队（含流寇）。
        /// 次序两段——先列敌国军团（人数多者在前，军团是硬骨头，须先截），
        /// 再列散军（以朕所在为参照，近者在前）。
        /// </summary>
        private static List<MobileParty> InterceptTargets(CampaignVec2 point)
        {
            return IA.Safe("IAArmy.InterceptTargets", () =>
            {
                var armies = new List<MobileParty>();
                var loose = new List<MobileParty>();
                Kingdom k = IA.PlayerKingdom;
                if (k == null) return armies;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp.MapFaction == null) continue;
                    if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) continue;
                    bool hostile = false;
                    try { hostile = k.IsAtWarWith(mp.MapFaction); } catch { }
                    if (!hostile) continue;
                    bool isArmyLeader = false;
                    try { isArmyLeader = mp.Army != null && mp.Army.LeaderParty == mp; } catch { }
                    if (isArmyLeader) armies.Add(mp);                     // 只列军团主
                    else if (mp.Army == null) loose.Add(mp);              // 散军；随团部队不单列
                }

                // 军团：人数多者优先（大股为患最烈）
                armies.Sort((a, b) =>
                {
                    int ma = 0, mb = 0;
                    try { ma = a.Army != null ? a.Army.TotalManCount : MenOf(a); } catch { ma = MenOf(a); }
                    try { mb = b.Army != null ? b.Army.TotalManCount : MenOf(b); } catch { mb = MenOf(b); }
                    int c = mb.CompareTo(ma);
                    if (c != 0) return c;
                    return PartyDistance(a, point).CompareTo(PartyDistance(b, point));
                });

                // 散军：以朕所在为参照，近者优先
                loose.Sort((a, b) => PartyDistance(a, point).CompareTo(PartyDistance(b, point)));

                armies.AddRange(loose);
                return armies;
            }, new List<MobileParty>());
        }

        // ==================================================================
        // 门槛与就近集结
        // ==================================================================

        /// <summary>此令所需最低兵力：攻镇 700 / 攻堡 450 / 防守 200 / 随驾 200。</summary>
        internal static int RequiredMen(string order, Settlement target)
        {
            if (order == null) return 0;
            if (order.StartsWith("attack", StringComparison.Ordinal))
            {
                if (target != null && target.IsTown) return MinTownAttack;
                return MinCastleAttack;
            }
            if (order.StartsWith("defend", StringComparison.Ordinal)) return MinDefend;
            if (order == "follow") return MinFollow;
            if (order.StartsWith("intercept", StringComparison.Ordinal)) return MinDefend;
            return 0;
        }

        private static int MenOf(MobileParty mp)
        {
            try { return mp != null && mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0; }
            catch { return 0; }
        }

        /// <summary>
        /// 一令之兵额：goal=集结目标（满编）、cap=上限、slack=容许浮额。
        /// 攻镇 2000 / 攻堡 1000 / 阻拦=敌军×1.5（另许超 200）；上限低于门槛时以上限为准。
        /// </summary>
        internal static void OrderLimits(string ord, Settlement st, out int goal, out int cap, out int slack)
        {
            goal = 0; cap = 0; slack = 0;
            int baseGoal = RequiredMen(ord, st);
            if (!string.IsNullOrEmpty(ord))
            {
                if (ord.StartsWith("attack", StringComparison.Ordinal))
                {
                    bool town = st != null && st.IsTown;
                    cap = town ? CapTownAssault : CapCastleAssault;
                    // 攻堡按上限集结（千人攻城）：门槛仍是最低出兵线，由 RequiredMenOf 另算。
                    if (!town) baseGoal = Math.Max(baseGoal, CapCastleAssault);
                }
                else if (ord.StartsWith("intercept", StringComparison.Ordinal))
                {
                    MobileParty t = ord.Length > 10 ? FindParty(ord.Substring(10)) : null;
                    int men = MenOf(t);
                    if (men > 0) { cap = (int)(men * InterceptRatio); slack = InterceptSlack; }
                }
            }
            goal = cap > 0 ? Math.Min(baseGoal, cap) : baseGoal;
        }

        /// <summary>点兵裁剪：按既定次序取军，总兵不越上限；一军皆超限时至少留最精干的一支。</summary>
        private static List<MobileParty> TrimParties(List<MobileParty> ordered, int cap, int slack)
        {
            if (cap <= 0 || ordered == null || ordered.Count == 0) return ordered;
            int limit = cap + Math.Max(0, slack);
            var keep = new List<MobileParty>();
            int sum = 0;
            foreach (MobileParty mp in ordered)
            {
                int men = MenOf(mp);
                if (sum + men <= limit) { keep.Add(mp); sum += men; }
            }
            if (keep.Count == 0)
            {
                MobileParty best = null; int bestMen = int.MaxValue;
                foreach (MobileParty mp in ordered) { int m = MenOf(mp); if (m < bestMen) { bestMen = m; best = mp; } }
                if (best != null) keep.Add(best);
            }
            return keep;
        }

        /// <summary>已成之军按新令裁剪：由小而大摘除部曲，直至不越上限（团长除外）。</summary>
        private static int TrimArmy(Army army, int cap, int slack)
        {
            if (army == null || cap <= 0) return 0;
            int limit = cap + Math.Max(0, slack);
            if (army.TotalManCount <= limit) return 0;
            var list = new List<MobileParty>();
            try
            {
                foreach (MobileParty mp in army.Parties)
                    if (mp != null && mp != army.LeaderParty) list.Add(mp);
            }
            catch { }
            list.Sort((a, b) => MenOf(a).CompareTo(MenOf(b)));
            int drop = 0;
            foreach (MobileParty mp in list)
            {
                int total = 0;
                try { total = army.TotalManCount; } catch { total = 0; }
                if (total <= limit) break;
                try
                {
                    if (mp.LeaderHero != null)
                    {
                        IA.SetFlag(mp.LeaderHero, "iaarmy", false);
                        IA.SetFlag(mp.LeaderHero, "iaarmyl", false);
                    }
                    mp.Army = null;          // 引擎正规退团路径（Army.OnRemovePartyInternal）
                    drop++;
                }
                catch (Exception ex) { IA.LogException("IAArmy.TrimArmy", ex); }
            }
            if (drop > 0) IA.Log("IAArmy trim: drop=" + drop + " limit=" + limit);
            return drop;
        }

        /// <summary>当前令的最低出兵线（从 meta 还原门槛）：攻镇 700 / 攻堡 450 / 防守·阻拦 200。</summary>
        private static int RequiredMenOf(Hero leader)
        {
            string ord = IA.GetMeta(IA.Player, OrderKey(leader)) ?? "";
            Settlement st = null;
            if (ord.Contains(":"))
            {
                string id = ord.Substring(ord.IndexOf(':') + 1);
                if (!string.IsNullOrEmpty(id)) st = Settlement.Find(id);
            }
            int goal, cap, slack;
            OrderLimits(ord, st, out goal, out cap, out slack);
            int floor = RequiredMen(ord, st);            // 门槛不随满编目标抬高，够数即可开拔
            if (cap > 0) floor = Math.Min(floor, cap);
            return floor > 0 ? floor : goal;
        }

        /// <summary>当前令的满编目标（攻堡 1000 / 攻镇 700 / 其余同门槛）：开出后仍就近补至此数。</summary>
        private static int DesiredMenOf(Hero leader)
        {
            string ord = IA.GetMeta(IA.Player, OrderKey(leader)) ?? "";
            Settlement st = null;
            if (ord.Contains(":"))
            {
                string id = ord.Substring(ord.IndexOf(':') + 1);
                if (!string.IsNullOrEmpty(id)) st = Settlement.Find(id);
            }
            int goal, cap, slack;
            OrderLimits(ord, st, out goal, out cap, out slack);
            if (goal <= 0) return RequiredMenOf(leader);
            return goal;
        }

        /// <summary>闲置可征：无战事/无围城/无军团/无军府专项任务/非任务用途/非玩家。</summary>
        private static bool IsIdleForGather(MobileParty mp)
        {
            if (mp == null || !mp.IsActive || mp.LeaderHero == null) return false;
            Hero h = mp.LeaderHero;
            if (h == IA.Player) return false;
            if (IA.HasFlag(h, "iaarmy")) return false;
            if (mp.Army != null) return false;
            if (mp.MapEvent != null || mp.BesiegedSettlement != null) return false;
            if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) return false;
            try { if (mp.IsCurrentlyUsedByAQuest) return false; } catch { }
            // 节度使奉诏即行：即便正在镇守节镇，也可就近抽调整编（跋扈者仍不奉调，
            // 有军府单独任务者仍归原令节制，不打乱）。
            try { if (IAMil.TaskOf(h) != 0) return false; } catch { }
            if (IsJiedushi(h)) return !IAMil.IsRestive(h);
            try
            {
                AiBehavior b = mp.DefaultBehavior;
                if (b == AiBehavior.AssaultSettlement || b == AiBehavior.BesiegeSettlement ||
                    b == AiBehavior.RaidSettlement || b == AiBehavior.EngageParty ||
                    b == AiBehavior.EscortParty || b == AiBehavior.DefendSettlement ||
                    b == AiBehavior.JoinParty || b == AiBehavior.DoOperation) return false;
            }
            catch { }
            return true;
        }

        /// <summary>军团成形后就近吸纳闲置友军：只补到门槛即止，绝不无限升兵；hardLimit&gt;0 时不越兵额上限。
        /// onAfter 回报「吸纳后的预期兵力」（引擎 TotalManCount 有一帧延迟，判定用这个数）。</summary>
        private static int GatherNearby(Army army, Hero leader, int need, int hardLimit = 0, Action<int> onAfter = null)
        {
            return IA.Safe("IAArmy.Gather", () =>
            {
                if (army == null || leader == null || leader.PartyBelongedTo == null) return 0;
                // 同一秒内会被「结军 / 下令 / 每小时补员」三条路径重复调用；
                // 引擎的 Army 成员表变更极敏感，0.5 秒内不重复改动，兼防虚报兵额。
                if (!IATick.Throttle("army.gather." + (leader.StringId ?? ""), 0.5f)) return 0;
                MobileParty self = leader.PartyBelongedTo;
                CampaignVec2 origin = self.Position;
                int have = army.TotalManCount;
                if (have >= need) return 0;
                var cands = new List<MobileParty>();
                foreach (MobileParty mp in MobileParty.All)
                {
                    // 本部已在军中；已在军团里的部队再设一次 Army 会被引擎拒绝，
                    // 旧版却照样把它的人数加进 have，于是日志出现 624 → 172 的倒退。
                    if (mp == null || mp == self || mp.Army == army) continue;
                    if (!IsIdleForGather(mp)) continue;
                    Hero h = mp.LeaderHero;
                    // 密集 tick 里部队可能刚被裁掉/换将；此时碰它的 Army 是访问违例的高发点。
                    if (h == null || !IA.IsAliveAndActive(h) || h.PartyBelongedTo != mp) continue;
                    if (h.Clan == null || h.Clan.Kingdom != IA.PlayerKingdom) continue;
                    float d;
                    try { d = mp.Position.Distance(origin); } catch { continue; }
                    if (d > GatherRadius) continue;
                    cands.Add(mp);
                }
                SortByMobilizeWeight(cands, origin);
                int added = 0;
                foreach (MobileParty mp in cands)
                {
                    if (have >= need || added >= MaxGatherParties) break;
                    int men = MenOf(mp);
                    if (hardLimit > 0 && have + men > hardLimit) continue;   // 逾额者不入军
                    Hero h2 = mp.LeaderHero;
                    try
                    {
                        // 再验一次：枚举到赋值之间，部队可能已入团、遇敌或被裁撤。
                        if (h2 == null || !mp.IsActive || mp.Army != null || mp.MapEvent != null ||
                            mp.BesiegedSettlement != null || mp.LeaderHero != h2) continue;
                        mp.Army = army;                       // 引擎正规入团路径（触发 OnAddPartyInternal）
                        if (mp.Army != army) continue;        // 引擎没接受：不计数，免得兵额虚高
                        IA.SetFlag(h2, "iaarmy", true);
                        have += men;
                        added++;
                    }
                    catch (Exception ex) { IA.LogException("IAArmy.Gather.add", ex); }
                }
                if (added > 0) IA.Log("IAArmy gather(" + IARanks.Name(leader) + "): +" + added +
                                      " parties, men=" + have + "/" + need);
                if (onAfter != null) { try { onAfter(have); } catch { } }
                return added;
            }, 0);
        }

        /// <summary>令已下但兵不足时挂起：不滥发移动令，等集结达标再执行（只提示一次）。</summary>
        private static bool ReadyForOrder(Hero leader, bool notifyOnce)
        {
            Army army = ArmyOf(leader);
            if (army == null) return false;
            int need = RequiredMenOf(leader);
            string ord = IA.GetMeta(IA.Player, OrderKey(leader)) ?? "";
            Settlement st = null;
            if (ord.Contains(":"))
            {
                string id = ord.Substring(ord.IndexOf(':') + 1);
                if (!string.IsNullOrEmpty(id)) st = Settlement.Find(id);
            }
            int g2, cap2, slack2;
            OrderLimits(ord, st, out g2, out cap2, out slack2);
            int hard = cap2 > 0 ? cap2 + Math.Max(0, slack2) : 0;
            int fill = Math.Max(need, g2);                 // 满编目标：攻堡推到千人，余令同门槛
            int have = army.TotalManCount;
            int expect = have;
            if (have < fill) GatherNearby(army, leader, fill, hard, m => expect = m);
            // 引擎把新并入的部队记进 TotalManCount 会晚一帧，故取「实际」与「吸纳后预期」的较大值。
            have = Math.Max(army.TotalManCount, expect);
            if (have >= need) return true;
            string key = "iawait_" + (leader.StringId ?? "");
            if (notifyOnce && IA.GetMeta(IA.Player, key) != "1")
            {
                IA.SetMeta(IA.Player, key, "1");
                IA.Notify(IARanks.Name(leader) + "军团 " + have + "/" + need + " 人，正就近集结闲置诸军。");
            }
            return false;
        }

        /// <summary>每日：家族与伙伴独立领兵部队补至自身上限 2/3（补满即止，不持续升兵）。</summary>
        private static void RefillRetinues()
        {
            IA.Safe("IAArmy.Refill", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                var heroes = new List<Hero>();
                try { heroes.AddRange(p.Clan.Heroes); } catch { }
                try { heroes.AddRange(p.Clan.Companions); } catch { }
                int done = 0;
                foreach (Hero h in heroes)
                {
                    if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                    MobileParty mp = PartyOf(h);
                    if (mp == null) continue;
                    int limit = 0;
                    try { limit = mp.Party != null ? mp.Party.PartySizeLimit : 0; } catch { }
                    int target = limit * 2 / 3;
                    int men = mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
                    if (men >= target) continue;
                    int give = Math.Min(target - men, MaxRetinuePerDay);
                    if (give <= 0 || p.Clan.BasicTroop == null) continue;
                    mp.AddElementToMemberRoster(p.Clan.BasicTroop, give, false);
                    done += give;
                }
                if (done > 0) IA.Log("IAArmy refill retinues: +" + done + " men");
                HideCompanionParties();
            });
        }

        /// <summary>
        /// 帝党门客/家臣照常领兵、照常参战，但其部队不在大地图上另立旗号显露。
        /// 旧版只扫 Clan.Companions，漏掉了已被编进 Clan.Heroes 的进士与擢升将
        /// （他们 CompanionOf 已清，截图上百面米色小旗就是这批人）。
        /// 现扫家族+伙伴全体；藩王、御令军团主帅保留可见。
        /// </summary>
        private static int HideCompanionParties()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return 0;
            var heroes = new List<Hero>();
            try { heroes.AddRange(p.Clan.Heroes); } catch { }
            try { heroes.AddRange(p.Clan.Companions); } catch { }
            int n = 0;
            foreach (Hero h in heroes)
            {
                if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                // 2026-12-13：只隐藏臣子旗号；近亲（引擎原生血亲/姻亲）与伙伴（酒馆亲招）旗号保留。
                // 2026-12-13 用户决策「只留近亲」：批量生成的宗室（Family 但非近亲）一并隐藏，
                // 藩王留旗例外也只限近亲（原 629 行对所有有封地者留旗，与用户规则冲突）。
                IAClan.MemberClass hc = IAClan.ClassifyCached(h);
                bool keepFlag =
                    (hc == IAClan.MemberClass.Family && IAClan.IsNearKinOfPlayer(h)) ||
                    hc == IAClan.MemberClass.Partner;
                if (keepFlag) continue;
                if (hc != IAClan.MemberClass.Minister &&
                    !(hc == IAClan.MemberClass.Family && !IAClan.IsNearKinOfPlayer(h))) continue;   // Outsider 不在此管
                MobileParty mp = null;
                try { mp = h.PartyBelongedTo; } catch { }
                if (mp == null || mp == MobileParty.MainParty) continue;
                if (mp.MapEvent != null || mp.BesiegedSettlement != null) continue;
                IAPatches.MarkHiddenParty(h);   // 补丁兜底：引擎复位 IsVisible 时也恒隐藏
                try { if (mp.IsVisible) { mp.IsVisible = false; n++; } } catch { }
            }
            return n;
        }

        // ==================================================================
        // 结军 / 罢散
        // ==================================================================

        /// <summary>帅选：与点兵同一权重——官职 40% + 距朕 60%，同分取兵多者。</summary>
        private static Hero PickLeader(List<Hero> picked, CampaignVec2? origin = null)
        {
            var parts = new List<MobileParty>();
            foreach (Hero h in picked)
            {
                if (h == null) continue;
                MobileParty mp = PartyOf(h);
                if (mp != null) parts.Add(mp);
            }
            SortByMobilizeWeight(parts, origin);
            return parts.Count > 0 ? parts[0].LeaderHero : null;
        }

        /// <summary>结军一次尝试：先以空目标开局，不成再以最近城塞为目标重试。</summary>
        private static Army TryCreateArmy(Kingdom k, Hero leader, List<MobileParty> parties)
        {
            return IA.Safe("IAArmy.TryCreate", () =>
            {
                MobileParty lp = PartyOf(leader);
                if (k == null || lp == null || lp.Army != null) return null;
                try { k.CreateArmy(leader, null, (Army.ArmyTypes)0, new MBReadOnlyList<MobileParty>(parties)); }
                catch (Exception ex) { IA.LogException("IAArmy.CreateArmy(null)", ex); }
                Army army = ArmyOf(leader);
                if (army != null) return army;

                Settlement fort = null;
                try { fort = NearestFort(lp.Position, true); } catch { }
                if (fort == null) return null;
                try { k.CreateArmy(leader, fort, (Army.ArmyTypes)0, new MBReadOnlyList<MobileParty>(parties)); }
                catch (Exception ex2) { IA.LogException("IAArmy.CreateArmy(fort)", ex2); }
                IA.Log("IAArmy retry with fort " + (fort.StringId ?? "?") + " leader=" + IARanks.Name(leader));
                return ArmyOf(leader);
            }, null);
        }

        /// <summary>结军：所选各军合为引擎正规军团，帅以官爵定，军权、损耗尽归皇帝。</summary>
        internal static void FormArmy()
        {
            IA.Safe("IAArmy.Form", () =>
            {
                Hero p = IA.Player;
                Kingdom k = IA.PlayerKingdom;
                if (p == null || k == null) { IA.Notify("尚未开国，无从调兵。"); return; }
                var sel = Selected();
                if (sel.Count == 0) { IA.Notify("未曾点兵：请先点选诸将，再行结军。"); return; }

                var parties = new List<MobileParty>();
                var heroes = new List<Hero>();
                foreach (MobileParty mp in CallableParties())
                {
                    if (mp.LeaderHero == null || !sel.Contains(mp.LeaderHero.StringId ?? "")) continue;
                    parties.Add(mp);
                }
                if (parties.Count == 0) { IA.Notify("所选诸将已各有归属，无从点调。"); return; }

                // 去向已定者按兵额上限裁军：攻堡千人、攻镇两千、阻拦敌军一倍半（另许超两百）。
                string mobord = IA.GetMeta(p, "mobord") ?? "";
                Settlement tgt0 = null;
                if (mobord.Contains(":")) tgt0 = Settlement.Find(mobord.Substring(mobord.IndexOf(':') + 1));
                int goal0, cap0, slack0;
                OrderLimits(mobord, tgt0, out goal0, out cap0, out slack0);
                int trimmed = 0;
                if (cap0 > 0)
                {
                    var keep = TrimParties(parties, cap0, slack0);
                    trimmed = parties.Count - keep.Count;
                    parties = keep;
                    if (trimmed > 0)
                        IA.Log("IAArmy form trim: cap=" + cap0 + " slack=" + slack0 +
                               " drop=" + trimmed + " keep=" + parties.Count);
                }
                foreach (MobileParty mp in parties) heroes.Add(mp.LeaderHero);

                Hero leader = null;
                Army army = null;
                // 换帅重试：引擎拒绝编团多半是「这位将领当下不便挂帅」（人在城中、正解编、
                // 引擎内部状态未收敛），换一位资望次之者往往当场就成——比空等一分钟强。
                var order = new List<MobileParty>(parties);
                SortByMobilizeWeight(order, null);
                foreach (MobileParty lead in order)
                {
                    Hero cand = lead != null ? lead.LeaderHero : null;
                    if (cand == null || !lead.IsActive || lead.Army != null) continue;
                    if (lead.MapEvent != null || lead.BesiegedSettlement != null) continue;
                    var batch = new List<MobileParty>();
                    foreach (MobileParty mp in parties)
                        if (mp != null && mp.IsActive && mp.Army == null) batch.Add(mp);
                    if (!batch.Contains(lead)) batch.Insert(0, lead);
                    if (batch.Count == 0) continue;
                    army = TryCreateArmy(k, cand, batch);
                    if (army != null) { leader = cand; break; }
                }
                if (army == null || leader == null)
                {
                    IA.Log("IAArmy form failed: sel=" + parties.Count + " armies=" + k.Armies.Count);
                    if (IATick.Throttle("army.form.fail", 120f)) IA.Notify("结军未成，稍后再试。");
                    return;
                }

                // 军权绑定：凝聚力满员，诸军在册。损耗每日出内府，无需改写 ArmyOwner
                // （引擎以 LeaderHero 为属主，改写会让溃散/事件路径踩到非预期分支）。
                try { army.Cohesion = 100f; } catch { }
                foreach (Hero h in heroes)
                {
                    IA.SetFlag(h, "iaarmy", true);
                    IA.SetFlag(h, "iaarmyl", h == leader);
                }
                SaveSelected(new HashSet<string>());
                IAPick.Invalidate();
                IA.Log("IAArmy formed: leader=" + IARanks.Name(leader) + " parties=" + parties.Count +
                       " men=" + army.TotalManCount);

                // 点兵时已定去向：结军即奉旨开拔。
                int goal = goal0 > 0 ? goal0 : 450;
                int hard = cap0 > 0 ? cap0 + Math.Max(0, slack0) : 0;
                GatherNearby(army, leader, goal, hard);
                IA.Notify("结军成：" + IARanks.Name(leader) + "为帅，" + army.TotalManCount + " 人。" +
                          (army.TotalManCount < goal ? " 正就近集结至 " + goal + " 人。"
                           : cap0 > 0 ? " 已合兵额（上限 " + cap0 + " 人）。" : " 已成军，可下旨。") +
                          (trimmed > 0 ? "（超编 " + trimmed + " 军已留驻原地）" : ""));

                if (!string.IsNullOrEmpty(mobord))
                {
                    IA.SetMeta(p, "mobord", "");
                    IA.Safe("IAArmy.MobOrder", () => SetOrderValue(leader, mobord, null));
                }
            });
        }

        /// <summary>解散一军：走引擎正规溃散（与凝聚耗尽同路径），随即解除诸军 AI 冻结。</summary>
        internal static void Disband(Hero leader, bool quiet = false)
        {
            IA.Safe("IAArmy.Disband", () =>
            {
                Army army = ArmyOf(leader);
                if (army != null)
                {
                    try
                    {
                        foreach (MobileParty mp in army.Parties)
                            if (mp != null && mp.LeaderHero != null) { IA.SetFlag(mp.LeaderHero, "iaarmy", false); IA.SetFlag(mp.LeaderHero, "iaarmyl", false); }
                    }
                    catch { }
                    // 引擎正规溃散（等价凝聚耗尽，事件/清理全走原路径），避免留零凝聚僵尸军团。
                    bool done = false;
                    try { DisbandArmyAction.ApplyByCohesionDepleted(army); done = true; }
                    catch (Exception ex) { IA.LogException("IAArmy.Disband.ApplyByCohesionDepleted", ex); }
                    if (!done) try { army.Cohesion = 0f; } catch { }
                }
                // 解冻：引擎溃散未必逐队复位 AI 决策锁，这里兜底放开。
                if (army != null)
                    try
                    {
                        foreach (MobileParty mp in army.Parties)
                            if (mp != null && mp.Ai != null) mp.Ai.SetDoNotMakeNewDecisions(false);
                    }
                    catch { }
                if (leader != null && leader.PartyBelongedTo != null)
                    try { leader.PartyBelongedTo.Ai.SetDoNotMakeNewDecisions(false); } catch { }
                IA.SetFlag(leader, "iaarmy", false);
                IA.SetFlag(leader, "iaarmyl", false);
                IA.SetFlag(leader, "iaarmygo", false);
                IA.SetMeta(IA.Player, OrderKey(leader), "");
                // 军令之外，集结提示 iawait_<主帅id> 与军团号令指针 ordarmy 也要清，
                // 否则解散后这些键永远无人再读，只会在存档里无限堆积。
                if (leader != null)
                {
                    IA.SetMeta(IA.Player, "iawait_" + (leader.StringId ?? ""), "");
                    if ((IA.GetMeta(IA.Player, "ordarmy") ?? "") == (leader.StringId ?? ""))
                        IA.SetMeta(IA.Player, "ordarmy", "");
                }
                if (!quiet) IA.Notify("罢 " + IARanks.Name(leader) + " 兵：军团散归诸镇。");
                IA.Log("IAArmy disband: leader=" + IARanks.Name(leader));
            });
        }

        /// <summary>下军团令：attack/defend/follow/intercept，立即下发并每小时维持。</summary>
        internal static void SetOrder(Hero leader, string order, Settlement target)
        {
            IA.Safe("IAArmy.SetOrder", () =>
            {
                if (leader == null) return;
                string v = order;
                if (target != null) v += ":" + (target.StringId ?? "");
                SetOrderValue(leader, v, null);
            });
        }

        /// <summary>直存令值（intercept:<partyId> 等非据点目标由此下发）。</summary>
        internal static void SetOrderValue(Hero leader, string value, string desc)
        {
            IA.Safe("IAArmy.SetOrderValue", () =>
            {
                if (leader == null || string.IsNullOrEmpty(value)) return;
                IA.SetMeta(IA.Player, OrderKey(leader), value);
                IA.SetMeta(IA.Player, "iawait_" + (leader.StringId ?? ""), "");   // 新令重置集结提示
                IA.SetFlag(leader, "iaarmygo", false);                            // 新令重置「已出发」，须重新过出发线

                // 兵额上限：已成之军逾编者先行裁减（军团号令路径；主帅自带一军不可分，故以其为底）。
                Settlement stc = value.Contains(":")
                    ? Settlement.Find(value.Substring(value.IndexOf(':') + 1)) : null;
                int gc, capc, slackc;
                OrderLimits(value, stc, out gc, out capc, out slackc);
                int cut = TrimArmy(ArmyOf(leader), capc, slackc);
                if (cut > 0)
                {
                    Army a0 = ArmyOf(leader);
                    IA.Notify(IARanks.Name(leader) + "之军逾额，已裁减为 " +
                              (a0 != null ? a0.TotalManCount : 0) + " 人（上限 " + capc + "）。");
                }

                bool ready = ReadyForOrder(leader, true);
                if (ready) ApplyOrder(leader, true);
                else { IA.Log("IAArmy order pending (gathering): " + IARanks.Name(leader) + " -> " + value); return; }
                string msg;
                if (desc != null) msg = "军团令：" + desc + "。";
                else if (value.StartsWith("intercept:", StringComparison.Ordinal))
                {
                    MobileParty tgt = FindParty(value.Substring(10));
                    msg = "军团令：诸军阻拦" + (tgt != null ? tgt.Name.ToString() : "来犯之敌") + "。";
                }
                else
                {
                    Settlement t = value.Contains(":") ? Settlement.Find(value.Substring(value.IndexOf(':') + 1)) : null;
                    string ts = t != null ? t.Name.ToString() : "";
                    msg = value.StartsWith("attack", StringComparison.Ordinal) ? "军团令：诸军进讨" + ts + "。"
                        : value.StartsWith("defend", StringComparison.Ordinal) ? "军团令：诸军镇守" + ts + "。"
                        : "军团令：诸军随朕护驾。";
                }
                IA.Notify(msg);
                IA.Log("IAArmy order " + IARanks.Name(leader) + " -> " + value);
            });
        }

        private static void ApplyOrder(Hero leader, bool force)
        {
            IA.Safe("IAArmy.ApplyOrder", () =>
            {
                Army army = ArmyOf(leader);
                MobileParty lp = leader.PartyBelongedTo;
                if (army == null || lp == null) return;
                // 已出发（iaarmygo）的军团战损回补期间照常执行号令，不再卡出发线——
                // 否则每场仗打完人跌破出发线，军团就被打回「待命（集合中）」，命令形同自动刷新。
                bool departed = IA.HasFlag(leader, "iaarmygo");
                if (!departed && !ReadyForOrder(leader, false)) return;   // 未达门槛：不锁 AI、不下移动令
                IA.SetMeta(IA.Player, "iawait_" + (leader.StringId ?? ""), "");
                if (army.IsWaitingForArmyMembers()) return;      // 集结期由引擎调度
                if (lp.MapEvent != null || lp.BesiegedSettlement != null) return;   // 交战/围城不打断

                string ord = IA.GetMeta(IA.Player, OrderKey(leader)) ?? "";
                // 先解冻再按需冻结：目标失效的早退路径绝不留 AI 死锁（这正是部队僵立「莫名待命」的根因）。
                try { lp.Ai.SetDoNotMakeNewDecisions(false); } catch { }

                if (ord.StartsWith("attack:", StringComparison.Ordinal))
                {
                    Settlement st = Settlement.Find(ord.Substring(7));
                    if (st == null) { IA.SetMeta(IA.Player, OrderKey(leader), ""); IA.SetFlag(leader, "iaarmygo", false); return; }
                    if (!force && lp.BesiegedSettlement == st) { try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { } return; }
                    try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { }
                    lp.SetMoveBesiegeSettlement(st, MobileParty.NavigationType.Default);
                    army.AiBehaviorObject = st;
                    IA.SetFlag(leader, "iaarmygo", true);
                }
                else if (ord.StartsWith("defend:", StringComparison.Ordinal))
                {
                    Settlement st = Settlement.Find(ord.Substring(7));
                    if (st == null) { IA.SetMeta(IA.Player, OrderKey(leader), ""); IA.SetFlag(leader, "iaarmygo", false); return; }
                    if (!force && lp.DefaultBehavior == AiBehavior.DefendSettlement && lp.TargetSettlement == st) { try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { } return; }
                    try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { }
                    lp.SetMoveDefendSettlement(st, false, MobileParty.NavigationType.Default);
                    army.AiBehaviorObject = st;
                    IA.SetFlag(leader, "iaarmygo", true);
                }
                else if (ord.StartsWith("intercept:", StringComparison.Ordinal))
                {
                    // 阻拦：扑向指定敌军；目标溃散/覆灭则就地迎击最近之敌。
                    MobileParty tgt = FindParty(ord.Substring(10));
                    if (tgt == null || !tgt.IsActive || tgt.MemberRoster == null || tgt.MemberRoster.TotalManCount <= 0)
                        tgt = NearestEnemy(lp.Position);
                    if (tgt == null) { IA.SetMeta(IA.Player, OrderKey(leader), ""); IA.SetFlag(leader, "iaarmygo", false); return; }
                    if (!force && lp.DefaultBehavior == AiBehavior.EngageParty && lp.TargetParty == tgt) { try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { } return; }
                    try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { }
                    lp.SetMoveEngageParty(tgt, MobileParty.NavigationType.Default);
                    army.AiBehaviorObject = null;
                    IA.SetFlag(leader, "iaarmygo", true);
                }
                else if (ord == "follow")
                {
                    MobileParty main = MobileParty.MainParty;
                    if (main == null || !main.IsActive) return;
                    MobileParty foe = ImperialWarAi.EnemyNearPlayer(main, 30f);
                    try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { }
                    if (foe != null) lp.SetMoveEngageParty(foe, MobileParty.NavigationType.Default);
                    else if (!force && lp.DefaultBehavior == AiBehavior.EscortParty && lp.TargetParty == main) return;
                    else lp.SetMoveEscortParty(main, MobileParty.NavigationType.Default, false);
                    IA.SetFlag(leader, "iaarmygo", true);
                }
                else
                {
                    // 空令＝结军待命：锁定在原地，属玩家明令，非异常。
                    try { lp.Ai.SetDoNotMakeNewDecisions(true); } catch { }
                }
            });
        }

        // ==================================================================
        // 维持（每小时）与损耗（每日）
        // ==================================================================

        /// <summary>每小时：维持军团令；清理亡帅残册。</summary>
        internal static void OnHourly()
        {
            IA.Safe("IAArmy.Hourly", () =>
            {
                // 引擎在入城/出城、战斗结束时可能把 IsVisible 复位，每小时压回去。
                HideCompanionParties();
                // 自愈清扫：军团已散但 iaarmy/iaarmyl 标记残留者，一并摘除。
                // WarAI 对带 iaarmy 标记者直接跳过，残留会让其决策既不被维持也无人解冻。
                Hero p0 = IA.Player;
                Kingdom k0 = IA.PlayerKingdom;
                if (p0 != null && k0 != null)
                {
                    foreach (Hero h in k0.Heroes)
                    {
                        if (h == null || !IA.HasFlag(h, "iaarmy")) continue;
                        MobileParty mp = h.PartyBelongedTo;
                        if (mp != null && mp.Army != null) continue;      // 仍在军团中，有效
                        if (mp != null && mp.Ai != null) { try { mp.Ai.SetDoNotMakeNewDecisions(false); } catch { } }
                        IA.SetFlag(h, "iaarmy", false);
                        IA.SetFlag(h, "iaarmyl", false);
                        IA.SetFlag(h, "iaarmygo", false);
                        IA.SetMeta(p0, OrderKey(h), "");
                        IA.Log("IAArmy hourly sweep: stale flags cleared (" + IARanks.Name(h) + ")");
                    }
                }
                foreach (Hero leader in ArmyLeaders())
                {
                    Army army = ArmyOf(leader);
                    if (army == null) continue;
                    // 每小时按满编目标补员（攻堡推到千人）；未达出兵线者也一并集结。
                    // 已出发军团只在重损（低于出发线一半）时才中断号令回补——轻损继续执行，
                    // 杜绝「执行中被打回集结待命」的假刷新。
                    int fill = DesiredMenOf(leader);
                    if (fill <= 0) fill = RequiredMenOf(leader);
                    if (fill > 0 && army.TotalManCount < fill)
                    {
                        bool departed = IA.HasFlag(leader, "iaarmygo");
                        int need = RequiredMenOf(leader);
                        if (!departed || (need > 0 && army.TotalManCount < need / 2))
                        {
                            string ord0 = IA.GetMeta(IA.Player, OrderKey(leader)) ?? "";
                            Settlement st0 = null;
                            if (ord0.Contains(":"))
                            {
                                string id0 = ord0.Substring(ord0.IndexOf(':') + 1);
                                if (!string.IsNullOrEmpty(id0)) st0 = Settlement.Find(id0);
                            }
                            int gg, cc, ss;
                            OrderLimits(ord0, st0, out gg, out cc, out ss);
                            int hard0 = cc > 0 ? cc + Math.Max(0, ss) : 0;
                            GatherNearby(army, leader, fill, hard0);
                        }
                    }
                    ApplyOrder(leader, false);
                }
            });
        }

        /// <summary>
        /// 军令键清理：军令与集结提示按「主帅 Id」逐人存在玩家身上
        /// （iaarmyord_xxx / iawait_xxx），玩家一旦点过几轮点兵，这里能积上百个键。
        /// 主帅身死、离队、或在册标记已清之后，这些键永远不会再被读到，只会白白撑大存档。
        /// 每日扫一遍，清掉指向「已不在世 / 已不带兵 / 已不在册」者的键。
        /// </summary>
        private static void GcOrderKeys(Hero p)
        {
            IA.Safe("IAArmy.GcOrders", () =>
            {
                if (p == null) return;
                var dead = new List<string>();
                foreach (string k in IA.MetaKeys(p))
                {
                    if (string.IsNullOrEmpty(k)) continue;
                    string id = null;
                    // "iaarmyord_" 为 10 字符：旧版 Substring(11) 截掉 id 首字符，Hero.Find 必为 null，
                    // 所有在营军团的军令被当成死键每日清除，军团次日集体失令僵立。
                    if (k.StartsWith("iaarmyord_", StringComparison.Ordinal)) id = k.Substring(10);
                    else if (k.StartsWith("iawait_", StringComparison.Ordinal)) id = k.Substring(7);
                    if (string.IsNullOrEmpty(id)) continue;
                    Hero h = null;
                    try { h = Hero.Find(id); } catch { }
                    // 只看「在世且仍亲率一军」；不查 IsActive——城内驻留的队伍可能 inactive
                    // （WarAI 同款实证），误查会把活军团的军令当死键清掉，命令凭空消失。
                    bool keep = false;
                    if (h != null && h.IsAlive)
                    {
                        try { MobileParty mp = h.PartyBelongedTo; keep = mp != null && mp.LeaderHero == h; } catch { }
                    }
                    if (!keep) dead.Add(k);
                }
                foreach (string k in dead) IA.DropMeta(p, k);
                if (dead.Count > 0) IA.Log("IAArmy gc: dropped " + dead.Count + " stale order keys");
            });
        }

        /// <summary>
        /// 读档自愈：引擎不允许英雄同时有 MobileParty 与 StayingInSettlement。
        /// 旧版本把近畿到任写成「有队伍也驻留」，导致 TeleportationCampaignBehavior.HourlyTick
        /// 越界崩溃（2026-12-05 00:47 dump 实证）。此处一次性清掉存量坏状态。
        /// </summary>
        internal static void HealTeleportState()
        {
            IA.Safe("IAArmy.HealTeleport", () =>
            {
                int healed = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null) continue;
                    MobileParty mp = null;
                    Settlement st = null;
                    try { mp = h.PartyBelongedTo; st = h.StayingInSettlement; } catch { }
                    if (mp == null || st == null) continue;
                    if (mp == MobileParty.MainParty) continue;   // 随驾者由引擎自己管
                    try { h.StayingInSettlement = null; healed++; } catch { }
                }
                if (healed > 0) IA.Log("IAArmy heal teleport state: cleared " + healed);
            });
            // 引擎传送队列里的重复/失效条目同样会让 hourly tick 越界卡退，读档一并清。
            IA.Safe("IAArmy.HealTeleportQueue", () => IATeleportGuard.Clean(null));
        }

        /// <summary>每日：影响力（凝聚+士气）与粮秣（金库拨付）尽出皇帝。</summary>
        internal static void OnDaily()
        {
            IA.Safe("IAArmy.Daily", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                RefillRetinues();
                GcOrderKeys(p);
                int totalInfluence = 0, totalGrain = 0, armies = 0, unpaid = 0;
                foreach (Hero leader in ArmyLeaders())
                {
                    Army army = ArmyOf(leader);
                    if (army == null)
                    {
                        // 军团已自然溃散：主帅与在册标记一并清除（不清 iaarmy 会让
                        // WarAI 永远跳过此人，决策既不被御令维持也无法解冻）；
                        // 解冻 AI 决策锁，防溃散后主帅僵立原地「莫名待命」。
                        MobileParty mpd = leader.PartyBelongedTo;
                        if (mpd != null && mpd.Ai != null) { try { mpd.Ai.SetDoNotMakeNewDecisions(false); } catch { } }
                        IA.SetFlag(leader, "iaarmyl", false);
                        IA.SetFlag(leader, "iaarmy", false);
                        IA.SetFlag(leader, "iaarmygo", false);
                        IA.SetMeta(p, OrderKey(leader), "");
                        // 自然溃散同样清集结提示与号令指针，避免死键撑大存档。
                        IA.SetMeta(p, "iawait_" + (leader.StringId ?? ""), "");
                        if ((IA.GetMeta(p, "ordarmy") ?? "") == (leader.StringId ?? ""))
                            IA.SetMeta(p, "ordarmy", "");
                        IA.Log("IAArmy daily: stale leader cleared (" + IARanks.Name(leader) + ")");
                        continue;
                    }
                    armies++;

                    int men = 0, parties = 0;
                    try
                    {
                        foreach (MobileParty mp in army.Parties)
                        {
                            if (mp == null) continue;
                            parties++;
                            try { men += mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0; } catch { }
                        }
                    }
                    catch { }
                    if (parties == 0) continue;

                    // 影响力：每附军 2 点/日；交足则凝聚满、士气提，交不足则涣散。
                    int inf = parties * InfluencePerParty;
                    totalInfluence += inf;
                    if (p.Clan.Influence >= inf)
                    {
                        p.Clan.Influence -= inf;
                        try { army.Cohesion = Math.Min(100f, army.Cohesion + CohesionUpkeep); } catch { }
                        try
                        {
                            foreach (MobileParty mp in army.Parties)
                                if (mp != null) mp.RecentEventsMorale = Math.Min(mp.RecentEventsMorale + 1f, 60f);
                        }
                        catch { }
                    }
                    else { unpaid++; try { army.Cohesion = Math.Max(0f, army.Cohesion - 15f); } catch { } }

                    // 粮秣：按人头折袋，出金库购粮直拨诸军。
                    int grain = (men + GrainPerMen - 1) / GrainPerMen;
                    totalGrain += grain;
                    int cost = grain * GrainPrice;
                    ItemObject food = FindAnyFood();
                    if (cost > 0 && p.Gold >= cost && food != null)
                    {
                        p.ChangeHeroGold(-cost);
                        try
                        {
                            // 均分 + 余量补给前几队：总发放恰为所购粮袋，不凭空多出。
                            int share = parties > 0 ? grain / parties : 0;
                            int rem = parties > 0 ? grain % parties : 0;
                            int i = 0;
                            foreach (MobileParty mp in army.Parties)
                            {
                                if (mp == null || mp.ItemRoster == null) continue;
                                int give = share + (i < rem ? 1 : 0);
                                i++;
                                if (give <= 0) break;
                                mp.ItemRoster.Add(new ItemRosterElement(food, give, null));
                            }
                        }
                        catch (Exception ex) { IA.LogException("IAArmy.Feed", ex); }
                    }
                    else if (cost > 0)
                    {
                        unpaid++;
                        try
                        {
                            foreach (MobileParty mp in army.Parties)
                                if (mp != null) mp.RecentEventsMorale = Math.Max(mp.RecentEventsMorale - 3f, -60f);
                        }
                        catch { }
                    }
                }
                if (armies > 0)
                    IA.Log("IAArmy daily: armies=" + armies + " influence=" + totalInfluence +
                           " grain=" + totalGrain + " shortfall=" + unpaid);
            });
        }

        private static ItemObject FindAnyFood()
        {
            return IA.Safe("IAArmy.Food", () =>
            {
                try
                {
                    var mgr = MBObjectManager.Instance;
                    if (mgr == null) return null;
                    ItemObject grain = mgr.GetObject<ItemObject>("grain");
                    if (grain != null) return grain;
                    foreach (ItemObject it in mgr.GetObjectTypeList<ItemObject>())
                        if (it != null && it.IsFood && !it.NotMerchandise) return it;
                }
                catch (Exception ex) { IA.LogException("IAArmy.FindFood", ex); }
                return null;
            }, null);
        }

        /// <summary>我军团的规模概况（状态行）。</summary>
        internal static string StatusLine()
        {
            return IA.Safe("IAArmy.Status", () =>
            {
                var leaders = ArmyLeaders();
                var sel = Selected();
                if (leaders.Count == 0 && sel.Count == 0) return "";
                int men = 0;
                foreach (Hero l in leaders)
                {
                    Army a = ArmyOf(l);
                    if (a != null) men += a.TotalManCount;
                }
                return "军团 " + leaders.Count + " 支 · " + men + " 人 · 待结 " + sel.Count;
            }, "");
        }

        /// <summary>距 point 最近的有兵之敌（阻拦目标散掉后的迎击兜底）。</summary>
        private static MobileParty NearestEnemy(CampaignVec2 point)
        {
            return IA.Safe("IAArmy.NearestEnemy", () =>
            {
                MobileParty best = null;
                float bestD = float.MaxValue;
                Kingdom k = IA.PlayerKingdom;
                if (k == null) return null;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp.MapFaction == null) continue;
                    if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) continue;
                    bool hostile = false;
                    try { hostile = k.IsAtWarWith(mp.MapFaction); } catch { }
                    if (!hostile) continue;
                    float d = mp.Position.Distance(point);
                    if (d < bestD) { bestD = d; best = mp; }
                }
                return best;
            }, null);
        }

        private static Settlement NearestFort(CampaignVec2 origin, bool friendly)
        {            Settlement best = null;
            float bestD = float.MaxValue;
            Kingdom k = IA.PlayerKingdom;
            if (k == null) return null;
            foreach (Settlement s in Settlement.All)
            {
                if (s == null || !s.IsFortification || s.MapFaction == null) continue;
                if (friendly)
                {
                    if (s.MapFaction != k) continue;
                }
                else
                {
                    // 「敌方城塞」必须是真交战国，盟国与中立城不算（否则会去围盟友的城）。
                    if (s.MapFaction == k) continue;
                    bool atWar = false;
                    try { atWar = k.IsAtWarWith(s.MapFaction); } catch { }
                    if (!atWar) continue;
                }
                float d = s.Position.Distance(origin);
                if (d < bestD) { bestD = d; best = s; }
            }
            return best;
        }

        // ==================================================================
        // 全局军令：先结军团再奉诏（散兵不再各自为战）
        // ==================================================================

        /// <summary>王庭「奉诏」改为：把闲置诸军按门槛编成军团，再逐军下令。</summary>
        internal static void GlobalMobilize(int mode, Settlement target)
        {
            IA.Safe("IAArmy.GlobalMobilize", () =>
            {
                Hero p = IA.Player;
                Kingdom k = IA.PlayerKingdom;
                if (p == null || k == null) return;

                if (mode == 0)   // 罢令：解所有御令军团，散兵自主
                {
                    foreach (Hero l in ArmyLeaders().ToArray()) Disband(l, true);
                    IA.Notify("罢令：诸军军团解散，各将自主。");
                    IA.Log("IAArmy global: all armies disbanded, lords released.");
                    return;
                }

                string ord;
                int need;
                Settlement tgt = null;
                if (mode == 2)
                {
                    tgt = target;
                    if (tgt == null) return;
                    ord = "attack:" + (tgt.StringId ?? "");
                    need = RequiredMen("attack", tgt);
                }
                else if (mode == 3)
                {
                    ord = "defend:";
                    need = MinDefend;
                }
                else if (mode == 4)
                {
                    tgt = NearestFort(MobileParty.MainParty != null ? MobileParty.MainParty.Position : CampaignVec2.Zero, false);
                    if (tgt == null) return;
                    ord = "attack:" + (tgt.StringId ?? "");
                    need = RequiredMen("attack", tgt);
                }
                else { ord = "follow"; need = MinFollow; }

                // 兵额：攻堡千人、攻镇两千、随驾/防守不设上限；据此压门槛，超编者不入军。
                int gmGoal, gmCap, gmSlack;
                OrderLimits(ord, tgt, out gmGoal, out gmCap, out gmSlack);
                if (gmGoal > 0) need = gmGoal;
                int hardMen = gmCap > 0 ? gmCap + Math.Max(0, gmSlack) : 0;

                // 已在御令军团者不重复编团；闲置部队按距朕由近及远编批。
                var pool = new List<MobileParty>();
                CampaignVec2 origin = MobileParty.MainParty != null ? MobileParty.MainParty.Position : CampaignVec2.Zero;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (!IsIdleForGather(mp)) continue;
                    Hero h = mp.LeaderHero;
                    if (h.Clan == null || h.Clan.Kingdom != k) continue;
                    float d;
                    try { d = mp.Position.Distance(origin); } catch { continue; }
                    if (d > GatherRadius * 3f) continue;      // 奉诏范围略宽，仍非举国瞬移
                    pool.Add(mp);
                }
                SortByMobilizeWeight(pool, origin);

                int formed = 0, menTotal = 0;
                while (pool.Count > 0 && formed < 6)
                {
                    var batch = new List<MobileParty>();
                    var heroes = new List<Hero>();
                    int men = 0;
                    while (pool.Count > 0 && men < need && batch.Count < MaxGatherParties)
                    {
                        MobileParty mp = pool[0]; pool.RemoveAt(0);
                        int mm = MenOf(mp);
                        // 首支队伍（将任主帅）不再豁免兵额：逾额同样跳过收编，防首队把全军撑破上限。
                        if (hardMen > 0 && men + mm > hardMen) continue;
                        batch.Add(mp); heroes.Add(mp.LeaderHero);
                        men += mm;
                    }
                    if (batch.Count == 0) break;
                    Hero leader = null;
                    Army army = null;
                    var cands = new List<MobileParty>(batch);
                    SortByMobilizeWeight(cands, origin);
                    foreach (MobileParty lead in cands)
                    {
                        Hero cand = lead != null ? lead.LeaderHero : null;
                        if (cand == null || !lead.IsActive || lead.Army != null) continue;
                        if (lead.MapEvent != null || lead.BesiegedSettlement != null) continue;
                        army = TryCreateArmy(k, cand, batch);
                        if (army != null) { leader = cand; break; }
                    }
                    if (army == null || leader == null) { IA.Log("IAArmy global: CreateArmy failed, batch=" + batch.Count); continue; }
                    try { army.Cohesion = 100f; } catch { }
                    foreach (Hero h in heroes)
                    {
                        IA.SetFlag(h, "iaarmy", true);
                        IA.SetFlag(h, "iaarmyl", h == leader);
                    }
                    // 防守令需一城塞：就近我方要塞
                    string finalOrd = ord;
                    if (mode == 3)
                    {
                        Settlement fort = NearestFort(PartyOf(leader).Position, true);
                        finalOrd = fort != null ? "defend:" + (fort.StringId ?? "") : "defend:";
                    }
                    IA.SetMeta(p, OrderKey(leader), finalOrd);
                    IA.SetMeta(p, "iawait_" + (leader.StringId ?? ""), "");
                    ApplyOrder(leader, true);
                    formed++; menTotal += army.TotalManCount;
                }
                // 已有军团同领此令
                foreach (Hero leader2 in ArmyLeaders())
                {
                    string finalOrd2 = ord;
                    if (mode == 3)
                    {
                        Settlement fort = NearestFort(PartyOf(leader2).Position, true);
                        finalOrd2 = fort != null ? "defend:" + (fort.StringId ?? "") : "defend:";
                    }
                    IA.SetMeta(p, OrderKey(leader2), finalOrd2);
                    IA.SetMeta(p, "iawait_" + (leader2.StringId ?? ""), "");
                    ApplyOrder(leader2, false);
                }
                IA.Notify(mode == 1 ? "奉诏：诸军结团随驾。" : mode == 2 ? "奉诏：诸军结团进讨" + (tgt != null ? tgt.Name.ToString() : "") + "。"
                    : mode == 3 ? "奉诏：诸军结团回防疆土。" : "奉诏：诸军结团战略进攻。");
                IA.Log("IAArmy global: mode=" + mode + " formed=" + formed + " men=" + menTotal);
            });
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        internal static void RegisterMenus(CampaignGameStarter s)
        {
            IA.Safe("IAArmy.RegisterMenus", () =>
            {
                // ---- 选兵 ----
                s.AddGameMenu("ia_mobil", "调兵遣将 · 点兵结军",
                    a => IAMenu.RefreshMenu("ia_mobil"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_mob_status", () =>
                {
                    return StatusLine() + " ｜ 序：官4距6";
                });
                s.AddGameMenuOption("ia_mobil", "ia_mob_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mob.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_mob_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<MobileParty> list = CallableParties();
                        int page = IAPick.ClampPage(IAPick.GetPage("mobpage"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        MobileParty mp = list[at];
                        var sel = Selected();
                        bool on = sel.Contains(mp.LeaderHero.StringId ?? "");
                        string post = OfficeLabel(mp.LeaderHero);
                        int dist = (int)(PartyDistance(mp, MobilizeOrigin()) * 1.1f);
                        return (on ? "[点] " : "") + IARanks.Name(mp.LeaderHero) +
                               (post.Length > 0 ? " " + post : "") +
                               " " + mp.MemberRoster.TotalManCount + "人 " + dist + "里";
                    });
                    s.AddGameMenuOption("ia_mobil", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<MobileParty> list = CallableParties();
                            int at = IAPick.ClampPage(IAPick.GetPage("mobpage"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("mob.toggle:" + i, () =>
                        {
                            List<MobileParty> list = CallableParties();
                            int at = IAPick.ClampPage(IAPick.GetPage("mobpage"), list.Count) * 8 + idx;
                            if (at >= list.Count) return;
                            var sel = Selected();
                            string id = list[at].LeaderHero.StringId ?? "";
                            if (!sel.Remove(id)) sel.Add(id);
                            SaveSelected(sel);
                            IAMenu.Reopen("ia_mobil");
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_mobil", "ia_mob_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("mobpage") > 0),
                    IAMenu.ActPage("ia_mobil", "mob.prev", () => IAPick.SetPage("mobpage", IAPick.GetPage("mobpage") - 1)), false, 10, false, null);
                s.AddGameMenuOption("ia_mobil", "ia_mob_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = CallableParties().Count;
                        return IAPick.ClampPage(IAPick.GetPage("mobpage"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_mobil", "mob.next", () => IAPick.SetPage("mobpage", IAPick.GetPage("mobpage") + 1)), false, 11, false, null);
                s.AddGameMenuOption("ia_mobil", "ia_mob_clear", "清空所点",
                    IAMenu.Cond(() => Selected().Count > 0),
                    IAMenu.ActPage("ia_mobil", "mob.clear", () => SaveSelected(new HashSet<string>())), false, 12, false, null);
                s.AddGameMenuOption("ia_mobil", "ia_mob_form", "结军",
                    IAMenu.Cond(() => Selected().Count > 0 && IA.PlayerKingdom != null),
                    IAMenu.Act("mob.toMode", () => IAMenu.Open("ia_mobmode")), false, 13, false, null);
                s.AddGameMenuOption("ia_mobil", "ia_mob_mgr", "军团号令",
                    IAMenu.Cond(() => ArmyLeaders().Count > 0),
                    IAMenu.Act("mob.mgr", () => { IAPick.SetPage("mgrpage", 0); IAMenu.Open("ia_armymgr"); }), false, 14, false, null);
                s.AddGameMenuOption("ia_mobil", "ia_mob_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("mob.leave", () => IAMenu.Open("ia_court")), false, 99, false, null);

                // ---- 结军去向：先定令别与目标，再落军（结军即奉旨开拔） ----
                s.AddGameMenu("ia_mobmode", "结军 · 去向",
                    a => IAMenu.RefreshMenu("ia_mobmode"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_mobm_status", () =>
                {
                    var sel = Selected();
                    return "已点 " + sel.Count + " 将。先定去向，结军即开拔。";
                });
                s.AddGameMenuOption("ia_mobmode", "ia_mobm_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mobm.noop", () => { }), false, 0, false, null);
                s.AddGameMenuOption("ia_mobmode", "ia_mobm_attack", "进攻",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mobm.attack", () => { IA.SetMeta(IA.Player, "ordtgmode", "attack"); IA.SetMeta(IA.Player, "ordctx", "mob"); IAPick.SetPage("tgt", 0); IAMenu.Open("ia_armytgt"); }), false, 1, false, null);
                s.AddGameMenuOption("ia_mobmode", "ia_mobm_intercept", "阻拦",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mobm.intercept", () => { IA.SetMeta(IA.Player, "ordtgmode", "intercept"); IA.SetMeta(IA.Player, "ordctx", "mob"); IAPick.SetPage("tgt", 0); IAMenu.Open("ia_armytgt"); }), false, 2, false, null);
                s.AddGameMenuOption("ia_mobmode", "ia_mobm_defend", "防守",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mobm.defend", () => { IA.SetMeta(IA.Player, "ordtgmode", "defend"); IA.SetMeta(IA.Player, "ordctx", "mob"); IAPick.SetPage("tgt", 0); IAMenu.Open("ia_armytgt"); }), false, 3, false, null);
                s.AddGameMenuOption("ia_mobmode", "ia_mobm_follow", "随朕护驾",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mobm.follow", () => { IA.SetMeta(IA.Player, "mobord", "follow"); FormArmy(); IAMenu.Open("ia_mobil"); }), false, 4, false, null);
                s.AddGameMenuOption("ia_mobmode", "ia_mobm_wait", "结军待命",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mobm.wait", () => { IA.SetMeta(IA.Player, "mobord", ""); FormArmy(); IAMenu.Open("ia_mobil"); }), false, 5, false, null);
                s.AddGameMenuOption("ia_mobmode", "ia_mobm_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("mobm.leave", () => IAMenu.Open("ia_mobil")), false, 99, false, null);

                // ---- 军团号令：军团列表 ----
                s.AddGameMenu("ia_armymgr", "军团号令",
                    a => IAMenu.RefreshMenu("ia_armymgr"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_mgr_status", () =>
                {
                    var leaders = ArmyLeaders();
                    int men = 0;
                    foreach (Hero l in leaders) { Army a = ArmyOf(l); if (a != null) men += a.TotalManCount; }
                    return "御令军团 " + leaders.Count + " 支 · 共 " + men + " 人";
                });
                s.AddGameMenuOption("ia_armymgr", "ia_mgr_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mgr.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_mgr_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> leaders = ArmyLeaders();
                        int page = IAPick.ClampPage(IAPick.GetPage("mgrpage"), leaders.Count);
                        int at = page * 8 + idx;
                        if (at >= leaders.Count) return "";
                        Hero l = leaders[at];
                        Army a = ArmyOf(l);
                        int men = a != null ? a.TotalManCount : 0;
                        int cnt = a != null ? a.LeaderPartyAndAttachedPartiesCount : 0;
                        return "【" + IARanks.Name(l) + "之军】" + men + " 人 ｜ " + OrderText(l);
                    });
                    s.AddGameMenuOption("ia_armymgr", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> leaders = ArmyLeaders();
                            int at = IAPick.ClampPage(IAPick.GetPage("mgrpage"), leaders.Count) * 8 + idx;
                            return at < leaders.Count;
                        }),
                        IAMenu.Act("mgr.pick:" + i, () =>
                        {
                            List<Hero> leaders = ArmyLeaders();
                            int at = IAPick.ClampPage(IAPick.GetPage("mgrpage"), leaders.Count) * 8 + idx;
                            if (at < leaders.Count)
                            {
                                IA.SetMeta(IA.Player, "ordarmy", leaders[at].StringId ?? "");
                                IAMenu.Open("ia_armyord");
                            }
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_armymgr", "ia_mgr_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("mgrpage") > 0),
                    IAMenu.ActPage("ia_armymgr", "mgr.prev", () => IAPick.SetPage("mgrpage", IAPick.GetPage("mgrpage") - 1)), false, 10, false, null);
                s.AddGameMenuOption("ia_armymgr", "ia_mgr_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = ArmyLeaders().Count;
                        return IAPick.ClampPage(IAPick.GetPage("mgrpage"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_armymgr", "mgr.next", () => IAPick.SetPage("mgrpage", IAPick.GetPage("mgrpage") + 1)), false, 11, false, null);
                s.AddGameMenuOption("ia_armymgr", "ia_mgr_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("mgr.leave", () => IAMenu.Open("ia_mobil")), false, 99, false, null);

                // ---- 军团号令：单军指令 ----
                s.AddGameMenu("ia_armyord", "军团令",
                    a => IAMenu.RefreshMenu("ia_armyord"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_ord_status", () =>
                {
                    Hero l = OrdArmy();
                    if (l == null) return "";
                    Army a = ArmyOf(l);
                    return "【" + IARanks.Name(l) + "之军】" + (a != null ? a.TotalManCount + " 人" : "已散") +
                           " ｜ 现令：" + OrderText(l);
                });
                s.AddGameMenuOption("ia_armyord", "ia_ord_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("ord.noop", () => { }), false, 0, false, null);
                s.AddGameMenuOption("ia_armyord", "ia_ord_attack", "进讨",
                    IAMenu.Cond(() => OrdArmy() != null),
                    IAMenu.Act("ord.tgtA", () => { IA.SetMeta(IA.Player, "ordtgmode", "attack"); IA.SetMeta(IA.Player, "ordctx", "mgr"); IAPick.SetPage("tgt", 0); IAMenu.Open("ia_armytgt"); }), false, 1, false, null);
                s.AddGameMenuOption("ia_armyord", "ia_ord_intercept", "阻拦",
                    IAMenu.Cond(() => OrdArmy() != null),
                    IAMenu.Act("ord.tgtI", () => { IA.SetMeta(IA.Player, "ordtgmode", "intercept"); IA.SetMeta(IA.Player, "ordctx", "mgr"); IAPick.SetPage("tgt", 0); IAMenu.Open("ia_armytgt"); }), false, 2, false, null);
                s.AddGameMenuOption("ia_armyord", "ia_ord_defend", "镇守",
                    IAMenu.Cond(() => OrdArmy() != null),
                    IAMenu.Act("ord.tgtD", () => { IA.SetMeta(IA.Player, "ordtgmode", "defend"); IA.SetMeta(IA.Player, "ordctx", "mgr"); IAPick.SetPage("tgt", 0); IAMenu.Open("ia_armytgt"); }), false, 3, false, null);
                s.AddGameMenuOption("ia_armyord", "ia_ord_follow", "随朕",
                    IAMenu.Cond(() => OrdArmy() != null),
                    IAMenu.Act("ord.follow", () => { Hero l = OrdArmy(); if (l != null) SetOrder(l, "follow", null); IAMenu.Reopen("ia_armyord"); }), false, 4, false, null);
                s.AddGameMenuOption("ia_armyord", "ia_ord_disband", "罢军",
                    IAMenu.Cond(() => OrdArmy() != null),
                    IAMenu.ActPage("ia_armymgr", "ord.disband", () => { Hero l = OrdArmy(); if (l != null) Disband(l); }), false, 5, false, null);
                s.AddGameMenuOption("ia_armyord", "ia_ord_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("ord.leave", () => IAMenu.Open("ia_armymgr")), false, 99, false, null);

                // ---- 目标择定：attack（敌城）/ defend（我城）/ intercept（敌军）共用一页，按 ordtgmode 分流 ----
                s.AddGameMenu("ia_armytgt", "择定目标",
                    a => IAMenu.RefreshMenu("ia_armytgt"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_tgt_status", () =>
                {
                    string mode = IA.GetMeta(IA.Player, "ordtgmode") ?? "attack";
                    int page = IAPick.ClampPage(IAPick.GetPage("tgt"), TargetCount(mode));
                    string label = mode == "attack" ? "进讨目标"
                        : mode == "defend" ? "镇守目标"
                        : "阻拦目标";
                    return label + " · " + (page + 1) + "/" + Math.Max(1, IAPick.PageCount(TargetCount(mode))) + " 页";
                });
                s.AddGameMenuOption("ia_armytgt", "ia_tgt_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("tgt.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_tgt_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        string mode = IA.GetMeta(IA.Player, "ordtgmode") ?? "attack";
                        int page = IAPick.ClampPage(IAPick.GetPage("tgt"), TargetCount(mode));
                        int at = page * 8 + idx;
                        if (mode == "intercept")
                        {
                            List<MobileParty> list = InterceptTargets(InterceptOrigin());
                            if (at >= list.Count) return "";
                            MobileParty mp = list[at];
                            int men = mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
                            bool isArmy = false;
                            try { isArmy = mp.Army != null && mp.Army.LeaderParty == mp; } catch { }
                            int dist = (int)(PartyDistance(mp, InterceptOrigin()) * 1.1f);
                            return "阻拦" + (isArmy ? "【敌军团】" : "") + mp.Name +
                                   "（" + men + " 人 · " + dist + "里）";
                        }
                        List<Settlement> sts = TargetSettlements(mode == "attack");
                        if (at >= sts.Count) return "";
                        Settlement st = sts[at];
                        float realD = 0f;
                        try { realD = st.Position.Distance(TargetOrigin()) * 1.1f; } catch { }
                        return (mode == "attack" ? "进讨 " : "镇守 ") + st.Name + "（" + (int)realD + "里）";
                    });
                    s.AddGameMenuOption("ia_armytgt", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            string mode = IA.GetMeta(IA.Player, "ordtgmode") ?? "attack";
                            int at = IAPick.ClampPage(IAPick.GetPage("tgt"), TargetCount(mode)) * 8 + idx;
                            return at < TargetCount(mode);
                        }),
                        IAMenu.Act("tgt.pick:" + i, () =>
                        {
                            string mode = IA.GetMeta(IA.Player, "ordtgmode") ?? "attack";
                            string ctx = IA.GetMeta(IA.Player, "ordctx") ?? "mgr";
                            int at = IAPick.ClampPage(IAPick.GetPage("tgt"), TargetCount(mode)) * 8 + idx;
                            if (at >= TargetCount(mode)) return;

                            if (mode == "intercept")
                            {
                                List<MobileParty> list = InterceptTargets(InterceptOrigin());
                                if (at >= list.Count) return;
                                MobileParty mp = list[at];
                                if (ctx == "mob")
                                {
                                    IA.SetMeta(IA.Player, "mobord", "intercept:" + (mp.StringId ?? ""));
                                    FormArmy();
                                    IAMenu.Open("ia_mobil");
                                }
                                else
                                {
                                    Hero l = OrdArmy();
                                    if (l != null) SetOrderValue(l, "intercept:" + (mp.StringId ?? ""), "诸军阻拦 " + mp.Name);
                                    IAMenu.Open("ia_armyord");
                                }
                                return;
                            }

                            List<Settlement> sts = TargetSettlements(mode == "attack");
                            if (at >= sts.Count) return;
                            Settlement st2 = sts[at];
                            if (ctx == "mob")
                            {
                                IA.SetMeta(IA.Player, "mobord", mode + ":" + (st2.StringId ?? ""));
                                FormArmy();
                                IAMenu.Open("ia_mobil");
                            }
                            else
                            {
                                Hero l2 = OrdArmy();
                                if (l2 != null) SetOrder(l2, mode, st2);
                                IAMenu.Open("ia_armyord");
                            }
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_armytgt", "ia_tgt_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("tgt") > 0),
                    IAMenu.ActPage("ia_armytgt", "tgt.prev", () => IAPick.SetPage("tgt", IAPick.GetPage("tgt") - 1)), false, 10, false, null);
                s.AddGameMenuOption("ia_armytgt", "ia_tgt_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        string mode = IA.GetMeta(IA.Player, "ordtgmode") ?? "attack";
                        int total = TargetCount(mode);
                        return IAPick.ClampPage(IAPick.GetPage("tgt"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_armytgt", "tgt.next", () => IAPick.SetPage("tgt", IAPick.GetPage("tgt") + 1)), false, 11, false, null);
                s.AddGameMenuOption("ia_armytgt", "ia_tgt_leave", "返回",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("tgt.leave", () => IAMenu.Open((IA.GetMeta(IA.Player, "ordctx") ?? "mgr") == "mob" ? "ia_mobmode" : "ia_armyord")), false, 99, false, null);

                IA.Log("IAArmy menus registered: ia_mobil / ia_mobmode / ia_armymgr / ia_armyord / ia_armytgt");
            });
        }

        private static Hero OrdArmy()
        {
            string id = IA.GetMeta(IA.Player, "ordarmy");
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return (h != null && IA.HasFlag(h, "iaarmyl") && IA.IsAliveAndActive(h)) ? h : null;
        }

        /// <summary>目标源参照点：结军以朕所在为准；军团号令以该军帅所在为准。</summary>
        private static CampaignVec2 TargetOrigin()
        {
            string ctx = IA.GetMeta(IA.Player, "ordctx") ?? "mgr";
            if (ctx != "mob")
            {
                try
                {
                    Hero l = OrdArmy();
                    if (l != null && l.PartyBelongedTo != null) return l.PartyBelongedTo.Position;
                }
                catch { }
            }
            MobileParty main = MobileParty.MainParty;
            return main != null ? main.Position : CampaignVec2.Zero;
        }

        /// <summary>阻拦目标的参照点：一律以朕（玩家所操控人物）所在为准。</summary>
        private static CampaignVec2 InterceptOrigin()
        {
            try { if (MobileParty.MainParty != null && MobileParty.MainParty.IsActive) return MobileParty.MainParty.Position; } catch { }
            return TargetOrigin();
        }

        private static int TargetCount(string mode)
        {
            return IA.Safe("IAArmy.TargetCount", () =>
            {
                if (mode == "intercept") return InterceptTargets(InterceptOrigin()).Count;
                return TargetSettlements(mode == "attack").Count;
            }, 0);
        }

        private static List<Settlement> TargetSettlements(bool enemy)
        {
            return IA.Safe("IAArmy.Targets", () =>
            {
                var list = new List<Settlement>();
                Kingdom k = IA.PlayerKingdom;
                if (k == null) return list;
                foreach (Settlement st in Settlement.All)
                {
                    if (st == null || !st.IsFortification || st.MapFaction == null) continue;
                    if (enemy)
                    {
                        // 只列真正交战之国：旧版「非我国即敌」会把盟国、中立城一并列出，
                        // 军团奉诏就去围盟友的城，白白背弃盟约、招致两面受敌。
                        bool atWar = false;
                        try { atWar = k.IsAtWarWith(st.MapFaction); } catch { }
                        if (!atWar) continue;
                    }
                    else if (st.MapFaction != k) continue;
                    list.Add(st);
                }
                // 就近优先：以本次出令之参照点（朕或该军帅）为准，近者列前。
                CampaignVec2 org = TargetOrigin();
                list.Sort((a, b) =>
                {
                    float da = 1e9f, db = 1e9f;
                    try { da = a.Position.Distance(org); } catch { }
                    try { db = b.Position.Distance(org); } catch { }
                    int c = da.CompareTo(db);
                    if (c != 0) return c;
                    string ia = a.StringId ?? "", ib = b.StringId ?? "";
                    return string.Compare(ia, ib, StringComparison.Ordinal);
                });
                return list;
            }, new List<Settlement>());
        }

        private static string OfficeLabel(Hero h)
        {
            // office2 是 0..4 的职档（非 1..9 品）：0 丞相 / 1 尚书 / 2 郡守 / 3 县令 / 4 加官。
            // 旧版按「N 品」输出，与实际档位完全对不上；空档即白身，不显示标签。
            string o2 = IA.GetMeta(h, "office2");
            switch (o2)
            {
                case "0": return "丞相";
                case "1": return "尚书";
                case "2": return "郡守";
                case "3": return "县令";
                case "4": return "加官";
                default: return "";
            }
        }
    }
}
