using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Buildings;

namespace ImperialAutocracy
{
    /// <summary>
    /// 据点日结护栏。
    ///
    /// 125802 实机卡退（13:55，CLR20r3 NRE）：
    ///   DefaultSettlementProsperityModel.CalculateProsperityChangeInternal → Town.DailyTick
    /// 直接原因是新据点两种「空壳状态」：
    ///   1) 运行时注入的 IA 城镇只补了 owner 字符串，从未设置默认建筑
    ///      （Building 构造器把 IsCurrentlyDefault 置 false，引擎只在开新档/换建筑队列时才选默认），
    ///      于是 Town.CurrentBuilding == null，繁荣度里的 !CurrentBuilding.IsCurrentlyDefault 先炸；
    ///      就算绕过这里，BuildingsCampaignBehavior 的 CurrentBuilding.BuildingType 同样会炸。
    ///   2) 家族族长战死后 Clan.Leader 为 null，Settlement.Owner == OwnerClan.Leader，
    ///      Town.DailyTick 里 Owner.OnConsumedFood / Owner.Settlement.Militia 必炸。
    /// 原版永远不会出现这两种状态（据点都由 XML 完整初始化、家族有继承），所以引擎没防。
    ///
    /// 做法：在 Town.DailyTick / Village.DailyTick 前置补全两条不变量；
    /// 另在读档与每小时巡检全量修复，保证引擎自己的 BuildingsCampaignBehavior 先跑也不会撞上。
    /// 修不好就跳过当日结算（返回 false），宁少一天数值，不炸一局。
    /// </summary>
    internal static class IASettlementGuard
    {
        private static Harmony _h;
        private static bool _applied;
        private static readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>换档清空日志去重集，避免新档的同一问题被旧档的键挡住不再报告。</summary>
        internal static void Invalidate() { _logged.Clear(); }

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("SettlementGuard.Apply", () =>
            {
                _h = new Harmony("ImperialAutocracy.SettlementGuard");
                MethodInfo town = typeof(Town).GetMethod("DailyTick", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo village = typeof(Village).GetMethod("DailyTick", BindingFlags.Instance | BindingFlags.Public);
                if (town != null)
                    _h.Patch(town, prefix: new HarmonyMethod(
                        typeof(IASettlementGuard).GetMethod("TownPrefix", BindingFlags.Static | BindingFlags.NonPublic)));
                if (village != null)
                    _h.Patch(village, prefix: new HarmonyMethod(
                        typeof(IASettlementGuard).GetMethod("VillagePrefix", BindingFlags.Static | BindingFlags.NonPublic)));
                // 直接兜住 Queue empty 卡退的崩溃点本身：BuildingsCampaignBehavior
                // 日结时无条件 Peek() 建造队列，mod 据点队列为空就终止性崩溃（12-10 实测）。
                // Town.DailyTick 护栏走的是另一条调用链，挡不住这里，必须单独 patch。
                try
                {
                    MethodInfo tickBld = typeof(TaleWorlds.CampaignSystem.CampaignBehaviors.BuildingsCampaignBehavior)
                        .GetMethod("TickCurrentBuildingForTown", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (tickBld != null)
                        _h.Patch(tickBld, prefix: new HarmonyMethod(
                            typeof(IASettlementGuard).GetMethod("TickBuildingPrefix", BindingFlags.Static | BindingFlags.NonPublic)));
                    IA.Log("settlement guard: building tick prefix " + (tickBld != null ? "ok" : "NOT FOUND"));
                }
                catch (Exception ex) { IA.Log("settlement guard building tick patch: " + ex.Message); }
                _applied = true;
                IA.Log("settlement guard: town=" + (town != null) + " village=" + (village != null));
            });
        }

        private static bool TownPrefix(Town __instance)
        {
            try { return RepairTown(__instance, "daily", out _, out _); }
            catch (Exception ex) { LogOnce("guard.town." + (__instance != null ? __instance.StringId : "?"), "settlement guard town: " + ex.Message); return false; }
        }

        private static bool VillagePrefix(Village __instance)
        {
            try { return RepairVillage(__instance); }
            catch (Exception ex) { LogOnce("guard.village." + (__instance != null ? __instance.StringId : "?"), "settlement guard village: " + ex.Message); return false; }
        }

        /// <summary>BuildingsCampaignBehavior.TickCurrentBuildingForTown 的前置守卫：
        /// 引擎第 103 行无条件 town.BuildingsInProgress.Peek()，空队列即抛 Queue empty
        /// → FATAL 终止崩溃。原版城镇队列恒非空，mod 注入的据点会空。这里补齐队列；
        /// 若补不齐（无任何建筑）则跳过本次 tick（return false），宁少一天进度不炸局。</summary>
        private static bool TickBuildingPrefix(TaleWorlds.CampaignSystem.CampaignBehaviors.BuildingsCampaignBehavior __instance, Town town)
        {
            try
            {
                if (town == null) return false;
                if (town.BuildingsInProgress == null)
                    town.BuildingsInProgress = new Queue<Building>();
                if (town.BuildingsInProgress.Count > 0) return true;
                // 队列空：选一个默认建筑入队，让引擎的 Peek/后续逻辑安全。
                Building bld = null;
                if (town.Buildings != null)
                {
                    foreach (Building b in town.Buildings)
                        if (b != null && b.IsCurrentlyDefault) { bld = b; break; }
                    if (bld == null)
                        foreach (Building b in town.Buildings)
                            if (b != null && (b.BuildingType == null || !b.BuildingType.IsDailyProject)) { bld = b; break; }
                }
                if (bld == null) return false;  // 完全没有可用建筑，跳过本次 tick
                town.BuildingsInProgress.Enqueue(bld);
                LogOnce("guard.tickqueue." + town.StringId, "settlement guard: " + town.StringId
                    + " building queue refilled at tick -> " + (bld.BuildingType != null ? bld.BuildingType.StringId : "?"));
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("guard.tickqueue.ex." + (town != null ? town.StringId : "?"), "settlement guard tick: " + ex.Message);
                return false;  // 出任何意外都跳过本次 tick，绝不让它冒泡成 FATAL
            }
        }

        /// <summary>全量巡检：读档后、每小时各跑一次。返回修复计数。</summary>
        internal static void RepairAll(string why)
        {
            var _sw = System.Diagnostics.Stopwatch.StartNew();   // 工单D：巡检耗时
            int ownerFixed = 0, bldFixed = 0, failed = 0, towns = 0;
            try
            {
                foreach (Town t in Town.AllTowns)
                {
                    if (t == null) continue;
                    towns++;
                    try
                    {
                        if (!RepairTown(t, why, out bool o, out bool b)) { failed++; continue; }
                        if (o) ownerFixed++;
                        if (b) bldFixed++;
                    }
                    catch { failed++; }
                }
                if (why != "hourly" || ownerFixed + bldFixed + failed > 0)
                    IA.Log("settlement guard(" + why + "): towns=" + towns + " ownerFixed=" + ownerFixed
                        + " buildingFixed=" + bldFixed + " unrepairable=" + failed
                        + " cost=" + _sw.ElapsedMilliseconds + "ms");
            }
            catch (Exception ex) { IA.Log("settlement guard all: " + ex.Message); }
        }

        private static bool RepairTown(Town t, string why, out bool fixedOwner, out bool fixedBuilding)
        {
            fixedOwner = false;
            fixedBuilding = false;
            if (t == null || t.Settlement == null) return false;

            // 1) 领主不变量：OwnerClan 必须存在且 Leader 在世。
            Clan clan = null;
            try { clan = t.Settlement.OwnerClan; } catch { }
            Hero leader = null;
            try { leader = clan != null ? clan.Leader : null; } catch { }
            if (clan == null || leader == null || leader.IsDead || !leader.IsAlive)
            {
                if (!FixOwner(t.Settlement, clan)) return false;
                fixedOwner = true;
            }

            // 2) 默认建筑不变量：CurrentBuilding 必须非空，否则日结与建筑 tick 双双空引用。
            if (t.Buildings == null || t.Buildings.Count == 0)
            {
                LogOnce("guard.bld." + t.StringId, "settlement guard: " + t.StringId + " has no buildings at all, skip daily tick");
                return false;
            }
            bool hasDefault = false;
            foreach (Building b in t.Buildings)
                if (b != null && b.IsCurrentlyDefault) { hasDefault = true; break; }
            if (!hasDefault)
            {
                Building pick = null;
                foreach (Building b in t.Buildings)
                {
                    if (b == null || b.BuildingType == null || b.BuildingType.IsDailyProject) continue;
                    if (pick == null || b.CurrentLevel > pick.CurrentLevel) pick = b;
                }
                if (pick == null)
                    foreach (Building b in t.Buildings)
                        if (b != null) { pick = b; break; }
                if (pick == null) return false;
                foreach (Building b in t.Buildings)
                    if (b != null) b.IsCurrentlyDefault = (b == pick);
                fixedBuilding = true;
                LogOnce("guard.def." + t.StringId, "settlement guard: " + t.StringId + " default building -> "
                    + (pick.BuildingType != null ? pick.BuildingType.StringId : "?") + " (" + why + ")");
            }

            // 3) 建造队列不变量：125802 引擎 BuildingsCampaignBehavior.TickCurrentBuildingForTown
            //    第 103 行无条件 town.BuildingsInProgress.Peek()，队列为空即抛 Queue empty
            //    → FATAL UnhandledException (terminating)，整局卡退（实测 12-10 09:57）。
            //    原版城镇队列恒有默认工程；mod 造的据点只设了 IsCurrentlyDefault 标志、
            //    没往队列塞东西，日结必炸。这里把默认建筑补入队，缺血即可。
            try
            {
                if (t.BuildingsInProgress == null)
                    t.BuildingsInProgress = new Queue<Building>();
                if (t.BuildingsInProgress.Count == 0)
                {
                    Building bld = null;
                    foreach (Building b in t.Buildings)
                        if (b != null && b.IsCurrentlyDefault) { bld = b; break; }
                    if (bld == null)
                        foreach (Building b in t.Buildings)
                            if (b != null && (b.BuildingType == null || !b.BuildingType.IsDailyProject)) { bld = b; break; }
                    if (bld != null)
                    {
                        t.BuildingsInProgress.Enqueue(bld);
                        LogOnce("guard.queue." + t.StringId, "settlement guard: " + t.StringId
                            + " empty building queue refilled -> " + (bld.BuildingType != null ? bld.BuildingType.StringId : "?"));
                    }
                }
            }
            catch (Exception ex) { LogOnce("guard.queue.ex." + t.StringId, "settlement guard queue " + t.StringId + ": " + ex.Message); }
            return true;
        }

        private static bool RepairVillage(Village v)
        {
            if (v == null) return false;
            Settlement bound = null;
            try { bound = v.Bound; } catch { }
            if (bound == null || bound.Town == null)
            {
                LogOnce("guard.nobound." + v.StringId, "settlement guard: village " + v.StringId + " has no bound town, skip daily tick");
                return false;
            }
            return RepairTown(bound.Town, "village", out _, out _);
        }

        /// <summary>找活着的继承人；没有就换一个同文化且有活族长的家族，最后兜底玩家家族。</summary>
        private static bool FixOwner(Settlement s, Clan old)
        {
            if (s == null) return false;

            if (old != null)
            {
                Hero heir = null;
                try
                {
                    foreach (Hero h in old.Heroes)
                    {
                        if (h == null || h.IsDead || !h.IsAlive || h.IsChild) continue;
                        if (heir == null || h.Age > heir.Age) heir = h;
                    }
                }
                catch { }
                if (heir != null)
                {
                    try
                    {
                        old.SetLeader(heir);
                        LogOnce("guard.heir." + s.StringId, "settlement guard: " + s.StringId
                            + " clan " + old.StringId + " heir -> " + heir.StringId);
                        return true;
                    }
                    catch (Exception ex) { IA.Log("settlement guard heir " + s.StringId + ": " + ex.Message); }
                }
            }

            Clan repl = FindReplacementClan(old, s);
            if (repl == null)
            {
                LogOnce("guard.noowner." + s.StringId, "settlement guard: " + s.StringId + " no replacement clan available");
                return false;
            }
            try
            {
                if (s.IsVillage)
                {
                    Settlement bound = s.Village != null ? s.Village.Bound : null;
                    if (bound == null || bound.Town == null) return false;
                    bound.Town.OwnerClan = repl;
                }
                else if (s.Town != null)
                {
                    s.Town.OwnerClan = repl;
                }
                else return false;
                LogOnce("guard.owner." + s.StringId, "settlement guard: " + s.StringId + " owner "
                    + (old != null ? old.StringId : "null") + " -> " + repl.StringId);
                return true;
            }
            catch (Exception ex)
            {
                IA.Log("settlement guard owner " + s.StringId + ": " + ex.Message);
                return false;
            }
        }

        private static Clan FindReplacementClan(Clan old, Settlement s)
        {
            Kingdom k = null;
            try { k = old != null ? old.Kingdom : null; } catch { }
            if (k != null)
            {
                try { if (Alive(k.RulingClan)) return k.RulingClan; } catch { }
                try
                {
                    foreach (Clan c in k.Clans)
                        if (Alive(c)) return c;
                }
                catch { }
            }
            // 同文化兜底（老族已灭、王国也散了的情况）
            CultureObject cul = null;
            try { cul = old != null ? old.Culture : s.Culture; } catch { }
            try
            {
                if (cul != null)
                    foreach (Clan c in Clan.All)
                        if (Alive(c) && c.Culture == cul) return c;
            }
            catch { }
            // 最后兜底：玩家家族（永远有活族长），总比日结炸档强。
            try { if (Clan.PlayerClan != null && Alive(Clan.PlayerClan)) return Clan.PlayerClan; } catch { }
            return null;
        }

        private static void LogOnce(string key, string msg)
        {
            if (key == null) key = msg;
            if (!_logged.Add(key)) return;
            IA.Log(msg);
        }

        private static bool Alive(Clan c)
        {
            try { return c != null && c.Leader != null && !c.Leader.IsDead && c.Leader.IsAlive; }
            catch { return false; }
        }
    }
}
