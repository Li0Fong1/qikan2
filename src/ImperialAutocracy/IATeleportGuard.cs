using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace ImperialAutocracy
{
    /// <summary>
    /// 引擎传送队列护栏（125802 崩溃根因，2026-12-05 dump 实证）。
    ///
    /// 引擎 TeleportationCampaignBehavior.HourlyTick 倒序遍历私有 _teleportationList：
    ///   for (int num = _teleportationList.Count - 1; num >= 0; num--) {
    ///       var data = _teleportationList[num];                       // ← 越界抛 ArgumentOutOfRangeException
    ///       if (到期 &amp;&amp; CanPerformImmediateTeleport(...)) {
    ///           RemoveTeleportationData(data, false);                // 删掉本条
    ///           ApplyImmediateTeleport(data);                        // 回调里再删「同英雄同目标」条目
    ///       }
    ///   }
    /// 只要队列里有重复条目（同 hero + 同 settlement），ApplyImmediateTeleport 触发的
    /// OnHeroTeleportationRequested(ImmediateTeleportToSettlement) 会连带删除多条，
    /// 外层 num 随即指向已删空的下标 → 整个游戏卡退。
    ///
    /// 重复条目的来源：ChangeGovernorAction.Apply 在英雄不在任所时把 town.Governor 置 null
    /// 并投递一条 DelayedTeleportToSettlementAsGovernor；本 mod 的 SyncGovernor 每天复核，
    /// 「Governor != h」永远成立，于是天天投递，队列无限膨胀。读档自愈只清存量，清不掉增量。
    ///
    /// 三层防护：
    ///   1) 投递口去重：同样 hero+target+detail 若已在队列，直接吞掉重复投递；
    ///   2) 每 tick 前清洗：死亡/已到任/目标失效/重复条目一并移除，杜绝越界；
    ///   3) 容量硬上限：队列超过 256 条时只保留最新 256 条。
    /// 所有反射与补丁全部 try 包裹，任何引擎改名都只是「少一道护栏」，不影响主流程。
    /// </summary>
    internal static class IATeleportGuard
    {
        private const string HarmonyId = "ImperialAutocracy.TeleportGuard";
        private static bool _applied;
        private static int _suppressed;
        private static int _cleaned;

        private static readonly Type BehaviorType = typeof(Campaign).Assembly.GetType(
            "TaleWorlds.CampaignSystem.CampaignBehaviors.TeleportationCampaignBehavior", false);
        private static readonly FieldInfo ListField = BehaviorType != null
            ? BehaviorType.GetField("_teleportationList", BindingFlags.Instance | BindingFlags.NonPublic)
            : null;
        private static readonly Type DataType = ListField != null && ListField.FieldType.IsGenericType
            ? ListField.FieldType.GetGenericArguments()[0] : null;
        private static readonly FieldInfo HeroField = Field(DataType, "TeleportingHero");
        private static readonly FieldInfo SettlementField = Field(DataType, "TargetSettlement");
        private static readonly FieldInfo PartyField = Field(DataType, "TargetParty");
        private static readonly FieldInfo TimeField = Field(DataType, "TeleportationTime");
        private static readonly FieldInfo GovField = Field(DataType, "IsGovernor");

        private const int MaxQueue = 256;

        private static FieldInfo Field(Type t, string name)
        {
            if (t == null) return null;
            try { return t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic); }
            catch { return null; }
        }

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("TeleportGuard.Apply", () =>
            {
                if (BehaviorType == null || ListField == null || DataType == null)
                {
                    IA.Log("teleport guard: engine behavior/fields not found, skipped");
                    _applied = true;
                    return;
                }
                Harmony h = new Harmony(HarmonyId);
                MethodInfo methodRequest = BehaviorType.GetMethod("OnHeroTeleportationRequested",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo methodHourly = BehaviorType.GetMethod("HourlyTick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (methodRequest != null)
                {
                    h.Patch(methodRequest, prefix: new HarmonyMethod(
                        typeof(IATeleportGuard).GetMethod("RequestPrefix", BindingFlags.Static | BindingFlags.NonPublic)));
                    IA.Log("teleport guard: hooked OnHeroTeleportationRequested");
                }
                if (methodHourly != null)
                {
                    h.Patch(methodHourly, prefix: new HarmonyMethod(
                        typeof(IATeleportGuard).GetMethod("HourlyPrefix", BindingFlags.Static | BindingFlags.NonPublic)));
                    IA.Log("teleport guard: hooked HourlyTick");
                }
                _applied = true;
            });
        }

        private static object GetBehavior()
        {
            try
            {
                if (Campaign.Current == null || BehaviorType == null) return null;
                MethodInfo get = typeof(Campaign).GetMethod("GetCampaignBehavior", BindingFlags.Public | BindingFlags.Instance);
                if (get == null) return null;
                return get.MakeGenericMethod(BehaviorType).Invoke(Campaign.Current, null);
            }
            catch { return null; }
        }

        private static IList GetList(object behavior)
        {
            try { return behavior != null && ListField != null ? ListField.GetValue(behavior) as IList : null; }
            catch { return null; }
        }

        private static Hero HeroOf(object data)
        {
            try { return HeroField != null ? HeroField.GetValue(data) as Hero : null; }
            catch { return null; }
        }

        private static Settlement SettlementOf(object data)
        {
            try { return SettlementField != null ? SettlementField.GetValue(data) as Settlement : null; }
            catch { return null; }
        }

        private static MobileParty PartyOf(object data)
        {
            try { return PartyField != null ? PartyField.GetValue(data) as MobileParty : null; }
            catch { return null; }
        }

        /// <summary>引擎队列里是否已有该英雄到该城塞的待办（供源头查重）。</summary>
        internal static bool HasPending(Hero hero, Settlement target)
        {
            if (hero == null || target == null) return false;
            try
            {
                IList list = GetList(GetBehavior());
                if (list == null) return false;
                string hid = hero.StringId ?? "";
                string sid = target.StringId ?? "";
                for (int i = 0; i < list.Count; i++)
                {
                    object d = list[i];
                    if (d == null) continue;
                    Hero h = HeroOf(d);
                    if (h == null || h.StringId != hid) continue;
                    Settlement s = SettlementOf(d);
                    if (s != null && s.StringId == sid) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>投递前查重：同英雄 + 同目标 + 同类只留一条。</summary>
        private static bool RequestPrefix(Hero hero, Settlement targetSettlement, MobileParty targetParty,
            TeleportHeroAction.TeleportationDetail detail)
        {
            try
            {
                if (hero == null) return true;
                // 立即传送不会入队，不拦。
                if (detail == TeleportHeroAction.TeleportationDetail.ImmediateTeleportToSettlement ||
                    detail == TeleportHeroAction.TeleportationDetail.ImmediateTeleportToParty ||
                    detail == TeleportHeroAction.TeleportationDetail.ImmediateTeleportToPartyAsPartyLeader) return true;
                IList list = GetList(GetBehavior());
                if (list == null) return true;
                string hid = hero.StringId ?? "";
                string sid = targetSettlement != null ? (targetSettlement.StringId ?? "") : "";
                string pid = targetParty != null ? (targetParty.StringId ?? "") : "";
                bool gov = detail == TeleportHeroAction.TeleportationDetail.DelayedTeleportToSettlementAsGovernor;
                for (int i = 0; i < list.Count; i++)
                {
                    object d = list[i];
                    if (d == null) continue;
                    Hero h = HeroOf(d);
                    if (h == null || h.StringId != hid) continue;
                    Settlement s = SettlementOf(d);
                    MobileParty p = PartyOf(d);
                    if ((s != null ? (s.StringId ?? "") : "") != sid) continue;
                    if ((p != null ? (p.StringId ?? "") : "") != pid) continue;
                    bool oldGov = false;
                    if (GovField != null) { try { oldGov = (bool)GovField.GetValue(d); } catch { } }
                    if (oldGov != gov) continue;
                    _suppressed++;
                    if (_suppressed <= 3 || _suppressed % 100 == 0)
                        IA.Log("teleport guard: suppressed duplicate #" + _suppressed + " hero=" + CleanName(h));
                    return false;
                }
            }
            catch (Exception ex) { IA.Log("teleport guard: RequestPrefix " + ex.Message); }
            return true;
        }

        /// <summary>引擎每小时 tick 前清洗队列；越界根源在队列本身。</summary>
        private static void HourlyPrefix(object __instance)
        {
            try { Clean(__instance); }
            catch (Exception ex) { IA.Log("teleport guard: HourlyPrefix " + ex.Message); }
        }

        /// <summary>清掉死亡/已到位/重复/超量的队列项。可在读档自愈处主动调用。</summary>
        internal static int Clean(object behavior)
        {
            if (behavior == null) behavior = GetBehavior();
            IList list = GetList(behavior);
            if (list == null) return 0;
            int removed = 0;
            try
            {
                // 收集要删的下标（倒序删，避免位移）。
                List<int> dead = new List<int>();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    object d = list[i];
                    if (d == null) { dead.Add(i); continue; }
                    Hero h = HeroOf(d);
                    if (h == null || !h.IsAlive) { dead.Add(i); continue; }
                    Settlement s = SettlementOf(d);
                    MobileParty p = PartyOf(d);
                    if (s == null && p == null) { dead.Add(i); continue; }
                    // 已到位的目标无需再传送；留着只会在到期回调里制造连锁删除。
                    if (s != null && h.CurrentSettlement == s) { dead.Add(i); continue; }
                    if (p != null && h.PartyBelongedTo == p) { dead.Add(i); continue; }
                    bool gov = false;
                    if (GovField != null) { try { gov = (bool)GovField.GetValue(d); } catch { } }
                    string key = (h.StringId ?? "") + "|" + (s != null ? (s.StringId ?? "") : "") + "|" +
                                 (p != null ? (p.StringId ?? "") : "") + "|" + (gov ? "g" : "-");
                    if (!seen.Add(key)) { dead.Add(i); continue; }
                }
                foreach (int i in dead)
                {
                    try { list.RemoveAt(i); removed++; } catch { }
                }
                // 硬上限：只留最新 MaxQueue 条。
                while (list.Count > MaxQueue)
                {
                    try { list.RemoveAt(0); removed++; } catch { break; }
                }
            }
            catch (Exception ex) { IA.Log("teleport guard: Clean " + ex.Message); }
            if (removed > 0)
            {
                _cleaned += removed;
                if (_cleaned <= 5 || _cleaned % 100 == 0)
                    IA.Log("teleport guard: cleaned " + removed + " stale/duplicate entries (total " + _cleaned + ")");
            }
            return removed;
        }

        private static string CleanName(Hero h)
        {
            try { return h != null ? (h.Name != null ? h.Name.ToString() : h.StringId) : "?"; }
            catch { return "?"; }
        }
    }
}
