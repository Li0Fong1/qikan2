using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace ImperialAutocracy
{
    /// <summary>
    /// 诸将征战 AI。
    ///
    /// 背景（已核实）：伙伴领兵用的是原生 LordPartyComponent，队伍归属玩家家族，
    /// 原版引擎对「玩家家族的家族部队」会自行安排护卫/随驾类行为，
    /// 因此 AI 每小时重新决策时会把队伍拉回玩家身边当保镖 —— 这就是
    /// 「将领一直跟着我、不自己打仗」的真正原因（不是我们的代码在跟随）。
    ///
    /// 解决办法：不改引擎，只做每小时纠偏。
    ///   1. 检测到「跟随玩家 / 闲逛待命」就重新指派作战目标（最近敌军或敌城）；
    ///   2. 已经在交战、围城、机动途中的队伍不打断，避免来回摇摆；
    ///   3. 玩家可选择姿态：自主征战（默认）/ 随驾护驾 / 镇守本土。
    /// </summary>
    internal static class ImperialWarAi
    {
        internal const int PostureAutonomous = 0;
        internal const int PostureEscort = 1;
        internal const int PostureGarrison = 2;

        internal static int Posture
        {
            get
            {
                Hero p = IA.Player;
                if (p == null) return PostureAutonomous;
                int v = IA.GetInt(p, "warposture", PostureAutonomous);
                return (v < 0 || v > 2) ? PostureAutonomous : v;
            }
        }

        internal static string PostureLabel(int v)
        {
            switch (v)
            {
                case PostureEscort: return "随驾护驾";
                case PostureGarrison: return "镇守本土";
                default: return "自主征战";
            }
        }

        /// <summary>切换姿态并立即对全军生效。</summary>
        internal static void SetPosture(int v)
        {
            Hero p = IA.Player;
            if (p == null) return;
            IA.SetInt(p, "warposture", v);
            int n = Apply(true);
            IA.Notify("诸将姿态已改为「" + PostureLabel(v) + "」，" + n + " 军受令。");
            IA.Log("WarAI posture=" + v + " affected=" + n);
        }

        internal static List<MobileParty> CommanderParties()
        {
            var list = new List<MobileParty>();
            IA.Safe("WarAI.List", () =>
            {
                foreach (MobileParty mp in MobileParty.All)
                {
                    // 不要求 IsActive：刚创建/在城内驻留的队伍可能是 inactive，
                    // 但仍是我们的军，状态行与纠偏都应把它算进来。
                    if (mp == null || mp.LeaderHero == null) continue;
                    // 御营命将（ia_cmd_）与出镇藩王（旧档队伍 id 可能不带前缀）都受军令节制。
                    bool byPrefix = mp.StringId != null && mp.StringId.StartsWith("ia_cmd_");
                    Hero lh = mp.LeaderHero;
                    bool byFeoff = !string.IsNullOrEmpty(IA.GetMeta(lh, IAClan.MetaFief)) ||
                                   IA.HasFlag(lh, IAClan.FlagVassal);
                    if (!byPrefix && !byFeoff) continue;
                    list.Add(mp);
                }
            });
            return list;
        }

        /// <summary>每小时由战役事件调用：只纠正「在跟随/在待命」的队伍。</summary>
        internal static void OnHourlyTick()
        {
            Apply(false);
            ReapplyFollowIfNeeded();
        }

        /// <summary>
        /// 「随朕征伐」是持续军令：引擎每小时重新决策会把它改回纯护卫，
        /// 这里每小时补一次 —— 身边有敌就扑上去，没有才回到队形。
        /// </summary>
        private static void ReapplyFollowIfNeeded()
        {
            IA.Safe("WarAI.Follow", () =>
            {
                Hero p = IA.Player;
                if (p == null || IA.GetInt(p, "cmd", 0) != 1) return;
                MobileParty main = MobileParty.MainParty;
                if (main == null || !main.IsActive) return;
                MobileParty foe = EnemyNearPlayer(main, 30f);
                if (foe == null) return;
                Kingdom k = IA.PlayerKingdom;
                int n = 0;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp.LeaderHero == null) continue;
                    if (mp.LeaderHero == p) continue;
                    if (mp.LeaderHero.Clan == null || k == null || mp.LeaderHero.Clan.Kingdom != k) continue;
                    if (mp.MapEvent != null) continue;
                    if (mp.DefaultBehavior != AiBehavior.EscortParty && mp.TargetParty != main) continue;
                    mp.SetMoveEngageParty(foe, MobileParty.NavigationType.Default);
                    n++;
                }
                if (n > 0) IA.Log("WarAI follow->engage: " + n + " parties -> " + foe.Name);
            });
        }

        /// <summary>对单支新授兵的队伍立即指派（授兵时调用）。</summary>
        internal static void ApplyToParty(MobileParty mp)
        {
            IA.Safe("WarAI.ApplyOne", () =>
            {
                if (mp == null || !mp.IsActive) return;
                Assign(mp, Posture, true);
            });
        }

        /// <summary>返回受令队伍数。</summary>
        internal static int Apply(bool force)
        {
            return IA.Safe("WarAI.Apply", () =>
            {
                Hero p = IA.Player;
                if (p == null) return 0;
                int posture = Posture;
                int affected = 0;
                foreach (MobileParty mp in CommanderParties())
                {
                    bool hit = IA.Safe("WarAI.One", () => Assign(mp, posture, force), false);
                    if (hit) affected++;
                }
                if (affected > 0) IA.Log("WarAI hourly: posture=" + posture + " affected=" + affected);
                return affected;
            }, 0);
        }

        /// <summary>
        /// 为单支队伍决定行为；返回是否下发/维持了指令。
        ///
        /// 军令来源有两层：御营直领诸军（ia_cmd_）走**每军单独一道军令**
        /// （IAMil.TaskOf：自主/随驾/镇守/进讨/追歼）；其余本国领主仍用旧的全局姿态。
        /// </summary>
        private static bool Assign(MobileParty mp, int posture, bool force)
        {
            if (mp == null || !mp.IsActive || mp.LeaderHero == null) return false;
            if (mp.MapEvent != null) return false;                                   // 正在交战，不打断
            if (mp.BesiegedSettlement != null) return false;                         // 正在围城，不打断
            if (mp.Army != null && mp.Army.LeaderParty != mp) return false;          // 军团成员由军团统一行动

            int task = posture;                                                      // 0 自主 / 1 随驾 / 2 镇守
            try
            {
                // 只要这支队伍确属军府在册（前缀、藩王、cmdparty 三种认法之一），
                // 就一律按「每军单独一道军令」执行，而不是套用全局姿态。
                if (IAMil.PartyOf(mp.LeaderHero) == mp)
                    task = IAMil.TaskOf(mp.LeaderHero);                              // 0..4
            }
            catch { }

            MobileParty main = MobileParty.MainParty;
            try { mp.Ai.SetDoNotMakeNewDecisions(false); } catch { }

            // 跋扈之将：军令一概不奉，只在自家藩镇附近自守（绝不跟到御驾身边）。
            if (IAMil.IsRestive(mp.LeaderHero))
            {
                if (!force && mp.DefaultBehavior == AiBehavior.DefendSettlement) return true;
                Settlement own = NearestFort(mp.Position, true);
                if (own == null) return false;
                mp.SetMoveDefendSettlement(own, false, MobileParty.NavigationType.Default);
                return true;
            }
            if (task == 1)
            {
                if (main == null || !main.IsActive) return false;
                // 随驾也要打仗：身边有敌军就直接扑上去，否则再回到护卫队形。
                MobileParty nearbyFoe = EnemyNearPlayer(main, 30f);
                if (nearbyFoe != null)
                {
                    mp.SetMoveEngageParty(nearbyFoe, MobileParty.NavigationType.Default);
                    return true;
                }
                bool already = IsEscorting(mp, main);
                if (!force && already) return true;
                mp.SetMoveEscortParty(main, MobileParty.NavigationType.Default, false);
                return true;
            }

            if (task == 2)
            {
                if (!force && mp.DefaultBehavior == AiBehavior.DefendSettlement) return true;
                Settlement fort = NearestFort(mp.Position, true);
                if (fort == null) return false;
                mp.SetMoveDefendSettlement(fort, false, MobileParty.NavigationType.Default);
                return true;
            }

            // 进讨敌城：专攻最近敌国城塞，不追野队。
            if (task == 3)
            {
                if (!force && mp.BesiegedSettlement != null) return true;
                Settlement foeFort = NearestFort(mp.Position, false);
                if (foeFort == null) return false;
                if (!force && mp.DefaultBehavior == AiBehavior.BesiegeSettlement) return true;
                mp.SetMoveBesiegeSettlement(foeFort, MobileParty.NavigationType.Default);
                return true;
            }

            // 追歼近敌：只咬最近的敌军，不攻城。
            if (task == 4)
            {
                MobileParty foe = NearestEnemyParty(mp.Position, main);
                if (foe == null) return false;
                if (!force && mp.TargetParty == foe) return true;
                mp.SetMoveEngageParty(foe, MobileParty.NavigationType.Default);
                return true;
            }

            // 自主征战：若它已经有正经作战目标（进军/围攻/追击），不要每小时打断。
            if (!force && !IsFollowingOrIdle(mp, main)) return false;

            // 优先：玩家正在打的敌人 / 离自己最近的敌军
            MobileParty target = NearestEnemyParty(mp.Position, main);
            if (target != null)
            {
                mp.SetMoveEngageParty(target, MobileParty.NavigationType.Default);
                return true;
            }

            // 其次：最近的敌国城塞，围而攻之
            Settlement fort2 = NearestFort(mp.Position, false);
            if (fort2 != null)
            {
                mp.SetMoveBesiegeSettlement(fort2, MobileParty.NavigationType.Default);
                return true;
            }

            // 无战事：回最近的己方城塞休整
            Settlement home = NearestFort(mp.Position, true);
            if (home != null)
            {
                mp.SetMoveGoToSettlement(home, MobileParty.NavigationType.Default, false);
                return true;
            }
            return false;
        }

        /// <summary>是否正贴着玩家当保镖（引擎自动安排的护卫行为）。</summary>
        private static bool IsEscorting(MobileParty mp, MobileParty main)
        {
            if (main == null) return false;
            try
            {
                if (mp.DefaultBehavior == AiBehavior.EscortParty) return true;
                if (mp.TargetParty != null && mp.TargetParty == main) return true;
                if (mp.ShortTermTargetParty != null && mp.ShortTermTargetParty == main) return true;
            }
            catch { }
            return false;
        }

        /// <summary>无作战意图：跟随玩家、原地待命、在玩家附近巡逻。</summary>
        private static bool IsFollowingOrIdle(MobileParty mp, MobileParty main)
        {
            if (IsEscorting(mp, main)) return true;
            try
            {
                switch (mp.DefaultBehavior)
                {
                    case AiBehavior.Hold:
                    case AiBehavior.None:
                    case AiBehavior.PatrolAroundPoint:
                    case AiBehavior.GoToPoint:
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsEnemyFaction(IFaction f)
        {
            Kingdom k = IA.PlayerKingdom;
            if (k == null || f == null) return false;
            try { return k.IsAtWarWith(f); } catch { return false; }
        }

        /// <summary>玩家身边 radius 距离内最近的敌军；没有则返回 null。</summary>
        internal static MobileParty EnemyNearPlayer(MobileParty main, float radius)
        {
            if (main == null || !main.IsActive) return null;
            MobileParty best = null;
            float bestD = radius;
            IA.Safe("WarAI.EnemyNearPlayer", () =>
            {
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp == main) continue;
                    if (mp.MapFaction == null || !IsEnemyFaction(mp.MapFaction)) continue;
                    if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) continue;
                    if (mp.IsDisorganized) continue;
                    float d = mp.Position.Distance(main.Position);
                    if (d < bestD) { bestD = d; best = mp; }
                }
            });
            return best;
        }

        private static MobileParty NearestEnemyParty(CampaignVec2 origin, MobileParty main)
        {
            MobileParty best = null;
            float bestD = float.MaxValue;
            IA.Safe("WarAI.NearestEnemy", () =>
            {
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp == main) continue;
                    if (mp.MapFaction == null || !IsEnemyFaction(mp.MapFaction)) continue;
                    if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) continue;
                    if (mp.IsDisorganized) continue;
                    float d = mp.Position.Distance(origin);
                    // 正在与玩家交战的敌军优先，权重减半，确保诸将来援
                    if (main != null && main.MapEvent != null && mp.MapEvent == main.MapEvent) d *= 0.5f;
                    if (d < bestD) { bestD = d; best = mp; }
                }
            });
            return best;
        }

        private static Settlement NearestFort(CampaignVec2 origin, bool friendly)
        {
            Settlement best = null;
            float bestD = float.MaxValue;
            IA.Safe("WarAI.NearestFort", () =>
            {
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification || s.MapFaction == null) continue;
                    bool ok = friendly ? IsFriendlyFaction(s.MapFaction) : IsEnemyFaction(s.MapFaction);
                    if (!ok) continue;
                    float d = s.Position.Distance(origin);
                    if (d < bestD) { bestD = d; best = s; }
                }
            });
            return best;
        }

        private static bool IsFriendlyFaction(IFaction f)
        {
            Kingdom k = IA.PlayerKingdom;
            if (k == null || f == null) return false;
            try { return f == k; } catch { return false; }
        }

        internal static string StatusLine()
        {
            return IA.Safe("WarAI.Status", () =>
            {
                var list = CommanderParties();
                if (list.Count == 0) return "";
                int men = 0;
                foreach (MobileParty mp in list) men += mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
                return "诸将：" + PostureLabel(Posture) + " · " + list.Count + " 军 · 共 " + men + " 人";
            }, "");
        }
    }
}
