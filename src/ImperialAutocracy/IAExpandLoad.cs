using System;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 读档时引擎按 SavedCampaign 语义反序列化定居点：CommonAreas 走
    /// `Alleys[num].Initialize(...)`，而新据点在本档里没有 Alley 存档数据，
    /// Alleys 为空 → ArgumentOutOfRangeException → MBObjectManager.LoadXML 静默吞掉，
    /// 导致其后所有据点（含新据点）全部变成 not-ready 被摘除。
    /// 对策：新据点（town_IA / castle_IA / village_IA）在反序列化期间临时切到
    /// NewCampaign 语义——它本来就没有存档数据，这正是该据点应有的初始化路径。
    /// </summary>
    internal static class IAExpandLoad
    {
        private static bool _applied;
        private static AccessTools.FieldRef<Campaign, Campaign.GameLoadingType> _loadingType;
        // PreAfterLoad 阶段 Clan 的反序列化对象尚未跑 OnLoad → InitMembers()，
        // 两个缓存字段是 null。用反射就地补建，让原方法照常维护封地缓存。
        private static AccessTools.FieldRef<Clan, MBList<Town>> _fiefsRef;
        private static AccessTools.FieldRef<Clan, MBList<Settlement>> _settlementsRef;
        private static AccessTools.FieldRef<Clan, MBList<Village>> _clanVillagesRef;
        // OnFortificationAdded 内部还会调 _kingdom.OnFortificationAdded，
        // 读档期 Kingdom 的四套缓存同样未跑 InitializeCachedLists，必须一并补建。
        private static AccessTools.FieldRef<Kingdom, MBList<Town>> _kFiefsRef;
        private static AccessTools.FieldRef<Kingdom, MBList<Town>> _kTownsRef;
        private static AccessTools.FieldRef<Kingdom, MBList<Settlement>> _kSettlementsRef;
        private static AccessTools.FieldRef<Kingdom, MBList<Village>> _kVillagesRef;

        /// <summary>当前是否处于「新据点按新建战役语义反序列化」的调用栈内。</summary>
        internal static bool InNewPath { get; private set; }

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("ExpandLoad.Apply", () =>
            {
                var h = new Harmony("ImperialAutocracy.ExpandLoad");
                var target = AccessTools.Method(typeof(Settlement), "Deserialize",
                    new[] { typeof(MBObjectManager), typeof(XmlNode) });
                if (target == null) { IA.Log("ExpandLoad: Settlement.Deserialize not found"); return; }
                try { _loadingType = AccessTools.FieldRefAccess<Campaign, Campaign.GameLoadingType>("_gameLoadingType"); }
                catch (Exception ex) { IA.Log("ExpandLoad: fieldref failed " + ex.Message); }
                try
                {
                    _fiefsRef = AccessTools.FieldRefAccess<Clan, MBList<Town>>("_fiefsCache");
                    _settlementsRef = AccessTools.FieldRefAccess<Clan, MBList<Settlement>>("_settlementsCache");
                    _clanVillagesRef = AccessTools.FieldRefAccess<Clan, MBList<Village>>("_villagesCache");
                    IA.Log("ExpandLoad: clan cache refs " + (_fiefsRef != null) + "/" + (_settlementsRef != null) + "/" + (_clanVillagesRef != null));
                }
                catch (Exception ex) { IA.Log("ExpandLoad: clan cache fieldref failed " + ex.Message); }
                try
                {
                    _kFiefsRef = AccessTools.FieldRefAccess<Kingdom, MBList<Town>>("_fiefsCache");
                    _kTownsRef = AccessTools.FieldRefAccess<Kingdom, MBList<Town>>("_townsCache");
                    _kSettlementsRef = AccessTools.FieldRefAccess<Kingdom, MBList<Settlement>>("_settlementsCache");
                    _kVillagesRef = AccessTools.FieldRefAccess<Kingdom, MBList<Village>>("_villagesCache");
                    IA.Log("ExpandLoad: kingdom cache refs " + (_kFiefsRef != null) + "/" + (_kTownsRef != null) + "/" + (_kSettlementsRef != null) + "/" + (_kVillagesRef != null));
                }
                catch (Exception ex) { IA.Log("ExpandLoad: kingdom cache fieldref failed " + ex.Message); }
                h.Patch(target,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(IAExpandLoad), nameof(Pre))),
                    finalizer: new HarmonyMethod(AccessTools.Method(typeof(IAExpandLoad), nameof(Fin))));
                // 2026-12-06 修复：读档时 Town.OwnerClan 在反序列化期间变更会回调
                // Clan.OnFortificationAdded/Removed，而新据点此刻尚未挂好
                // Settlement 链接与 BoundVillages（郊村在城镇之后才反序列化），
                // 引擎在这两个缓存维护方法里直接解引用 → NRE 沿 Deserialize
                // 一路抛穿 MBObjectManager.LoadXml，其后所有据点被标记
                // not-ready 摘除，世界残缺 → 3D 地图构建挂死（saveauto2 实锤，
                // 8/8 次读档复现，堆栈 OnFortificationRemoved ← ChangeClanInternal
                // ← Settlement.Deserialize）。守卫：半反序列化状态一律跳过缓存
                // 维护；状态异常的调用本来就不可能维护出正确缓存。
                var fortAdded = AccessTools.Method(typeof(Clan), "OnFortificationAdded");
                var fortRemoved = AccessTools.Method(typeof(Clan), "OnFortificationRemoved");
                if (fortAdded != null)
                    h.Patch(fortAdded,
                        prefix: new HarmonyMethod(AccessTools.Method(typeof(IAExpandLoad), nameof(GuardFiefCache))));
                if (fortRemoved != null)
                    h.Patch(fortRemoved,
                        prefix: new HarmonyMethod(AccessTools.Method(typeof(IAExpandLoad), nameof(GuardFiefCache))));
                // 2026-12-13 闪退修复：读档时 Town.SetNewOwnerClan 里遍历
                // Settlement.BoundVillages（郊村在城镇之后才反序列化，此刻为 null）
                // 并访问 boundVillage.Settlement.Party → NRE，每次读档抛 30 次。
                // 新据点反序列化期（InNewPath）直接跳过这段缓存/视觉维护，
                // 读档完成后引擎会统一重建，跳过无副作用。
                var setOwner = typeof(Town).GetMethod("SetNewOwnerClan",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (setOwner != null)
                {
                    h.Patch(setOwner,
                        prefix: new HarmonyMethod(AccessTools.Method(typeof(IAExpandLoad), nameof(GuardSetNewOwner))));
                    IA.Log("ExpandLoad: SetNewOwnerClan guard hooked");
                }
                else IA.Log("ExpandLoad: SetNewOwnerClan not found (NRE guard skipped)");
                IA.Log("ExpandLoad: fortification cache guards " +
                       (fortAdded != null ? "A" : "!") + (fortRemoved != null ? "R" : "!"));
                _applied = true;
                IA.Log("ExpandLoad: hooked Settlement.Deserialize (new-settlement load semantics)");
            });
        }

        /// <summary>据点处于半反序列化状态（链接/郊村未挂好）时跳过宗族封地缓存维护。
        /// 2026-12-06 实测加强：即便 Settlement/BoundVillages 都已挂好，
        /// 引擎 OnFortificationRemoved 里 `_fiefsCache.Remove(settlement)` /
        /// `_settlementsCache.Remove(settlement.Settlement)` 仍会踩 null
        /// （12:04 实机 34 次 NRE 堆栈全部落在 _Patch1 内部）。
        /// 新据点反序列化期间（InNewPath）这些缓存读档后会整体重建，
        /// 此刻维护毫无意义且必炸——直接跳过原方法，让 owner 恢复块跑完，
        /// 据点才能完整初始化（吞半截异常会让据点半载，留下延迟崩溃隐患）。</summary>
        internal static bool GuardFiefCache(Clan __instance, Town settlement)
        {
            if (InNewPath) return false;
            try
            {
                if (__instance == null || settlement == null) return false;
                // 2026-12-06 14:57 实机 CLR20r3 新路径：
                // MBObjectManager.PreAfterLoad 会遍历所有对象调 Town.PreAfterLoad，
                // 后者 _ownerClan.OnFortificationAdded(this)。此时 Clan 的反序列化
                // 对象尚未跑 [LoadInitializationCallback] OnLoad → InitMembers()
                // （该回调排在 PreAfterLoad 之后），_fiefsCache/_settlementsCache
                // 仍为 null，引擎的 .Add/.Remove 直接 NRE 抛穿 Campaign.OnGameLoaded。
                // 直接 return false 会让 Clan.Fiefs 永久为空（税赋/封地判断全错），
                // 所以就地补建两个缓存再放行，原方法照常维护。
                if (_fiefsRef != null && _fiefsRef(__instance) == null)
                    _fiefsRef(__instance) = new MBList<Town>();
                if (_settlementsRef != null && _settlementsRef(__instance) == null)
                    _settlementsRef(__instance) = new MBList<Settlement>();
                if (_clanVillagesRef != null && _clanVillagesRef(__instance) == null)
                    _clanVillagesRef(__instance) = new MBList<Village>();
                // OnFortificationAdded 内会 _kingdom.OnFortificationAdded → 碰 Kingdom
                // 的 fiefs/settlements/towns/villages 四套缓存；读档期同样未初始化。
                Kingdom kg = __instance.Kingdom;
                if (kg != null)
                {
                    if (_kFiefsRef != null && _kFiefsRef(kg) == null) _kFiefsRef(kg) = new MBList<Town>();
                    if (_kTownsRef != null && _kTownsRef(kg) == null) _kTownsRef(kg) = new MBList<Town>();
                    if (_kSettlementsRef != null && _kSettlementsRef(kg) == null) _kSettlementsRef(kg) = new MBList<Settlement>();
                    if (_kVillagesRef != null && _kVillagesRef(kg) == null) _kVillagesRef(kg) = new MBList<Village>();
                }
                var st = settlement.Settlement;
                if (st == null || st.BoundVillages == null)
                {
                    IA.Log("ExpandLoad: skip fortification cache on unsettled " +
                           (settlement.Settlement?.StringId ?? settlement.StringId ?? "?"));
                    return false;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>读档反序列化期跳过 Town.SetNewOwnerClan 的脆弱段：
        /// 它遍历 Settlement.BoundVillages 并解引用 boundVillage.Settlement.Party，
        /// 而郊村/Party 在城镇之后才反序列化，此刻为 null → NRE（实测每次读档 30 次）。
        /// 判据用「半反序列化状态」而非仅 IsNewId：新老据点都可能踩到。
        /// 跳过只省掉这段视觉 dirty 标记与族缓存维护，读档完成后引擎统一重建，无副作用。</summary>
        internal static bool GuardSetNewOwner(Town __instance)
        {
            try
            {
                if (__instance == null) return false;
                Settlement st = __instance.Settlement;
                if (st == null) return false;                    // 半反序列化：Settlement 未挂
                if (st.BoundVillages == null) return false;      // 郊村列表未初始化
                foreach (Village v in st.BoundVillages)
                {
                    if (v == null) continue;
                    if (v.Settlement == null || v.Settlement.Party == null) return false;  // 郊村 Party 未挂
                }
            }
            catch { return false; }
            return true;
        }

        internal static bool IsNewId(string id)
        {
            return id != null && (id.StartsWith("town_IA") || id.StartsWith("castle_IA") || id.StartsWith("village_IA"));
        }

        private static void Pre(XmlNode node, out bool __state)
        {
            __state = false;
            try
            {
                if (node?.Attributes == null) { IA.Log("ExpandLoad: node missing"); return; }
                string id = node.Attributes["id"]?.Value;
                if (!IsNewId(id)) return;
                if (_loadingType == null) { IA.Log("ExpandLoad: fieldref null at " + id); return; }
                Campaign c = Campaign.Current;
                if (c == null) { IA.Log("ExpandLoad: campaign null at " + id); return; }
                if (c.CampaignGameLoadingType != Campaign.GameLoadingType.SavedCampaign)
                {
                    IA.Log("ExpandLoad: " + id + " type=" + c.CampaignGameLoadingType);
                    return;
                }
                _loadingType(c) = Campaign.GameLoadingType.NewCampaign;
                InNewPath = true;
                __state = true;
            }
            catch (Exception ex) { IA.Log("ExpandLoad.Pre: " + ex.Message); }
        }

        private static Exception Fin(Exception __exception, bool __state)
        {
            if (__state)
            {
                InNewPath = false;
                try
                {
                    Campaign c = Campaign.Current;
                    if (c != null && _loadingType != null) _loadingType(c) = Campaign.GameLoadingType.SavedCampaign;
                }
                catch { }
            }
            if (__exception != null)
            {
                IA.Log("ExpandLoad EX: " + __exception.GetType().Name + ": " + __exception.Message +
                       "\n" + __exception.StackTrace);
                // 2026-12-06：新据点反序列化的任何异常不再向上传播。
                // 引擎 LoadXml 收到异常会把「其后所有据点」标记 not-ready 摘除，
                // 世界残缺后 3D 地图构建挂死。少一个据点远好于废掉整个读档。
                if (__state) return null;
            }
            return __exception;
        }
    }
}
