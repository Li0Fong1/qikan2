using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace ImperialAutocracy
{
    /// <summary>
    /// 锻造订单日结护栏（2026-12-13 实测卡退修复）。
    /// 引擎 CraftingCampaignBehavior.DailyTickSettlement 第 543 行直接
    /// CraftingOrders[settlement.Town] 查字典；InitializeLists() 只在字典为空时
    /// 才给全部城镇注册。老档读进来字典已有原版城镇（非空），mod 注入的 70 个
    /// 新城镇（town_IA_*）被跳过 → 日结 KeyNotFoundException → FATAL 终止崩溃。
    /// 原版永远不会出现「城镇在册但 CraftingOrders 无条目」，故引擎没防。
    /// 修法：patch 崩溃方法本身，日结前把缺失城镇补一个空 CraftingOrderSlots 注册。
    /// </summary>
    internal static class IACraftingGuard
    {
        private static bool _applied;
        private static FieldInfo _ordersField;
        private static Type _slotsType;
        private static readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);

        internal static void Invalidate() { _logged.Clear(); }

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("CraftingGuard.Apply", () =>
            {
                Type behavior = typeof(TaleWorlds.CampaignSystem.CampaignBehaviors.CraftingCampaignBehavior);
                _ordersField = behavior.GetField("_craftingOrders", BindingFlags.Instance | BindingFlags.NonPublic);
                _slotsType = behavior.GetNestedType("CraftingOrderSlots", BindingFlags.Public | BindingFlags.NonPublic);
                MethodInfo daily = behavior.GetMethod("DailyTickSettlement", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_ordersField == null || _slotsType == null || daily == null)
                {
                    IA.Log("CraftingGuard: targets missing orders=" + (_ordersField != null)
                        + " slots=" + (_slotsType != null) + " daily=" + (daily != null));
                    return;
                }
                var h = new Harmony("ImperialAutocracy.CraftingGuard");
                h.Patch(daily, prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(IACraftingGuard), "DailyPrefix")));
                _applied = true;
                IA.Log("CraftingGuard: hooked CraftingCampaignBehavior.DailyTickSettlement");
            });
        }

        /// <summary>日结前补齐锻造订单字典：缺失的城镇补一个空 slots，避免 KeyNotFoundException。</summary>
        private static void DailyPrefix(object __instance, Settlement settlement)
        {
            try
            {
                if (settlement == null || !settlement.IsTown || settlement.Town == null) return;
                var orders = _ordersField.GetValue(__instance) as System.Collections.IDictionary;
                if (orders == null) return;
                Town town = settlement.Town;
                if (orders.Contains(town)) return;
                object slots = Activator.CreateInstance(_slotsType, true);
                if (slots == null) return;
                orders.Add(town, slots);
                if (_logged.Count < 80 && _logged.Add("reg." + town.StringId))
                    IA.Log("CraftingGuard: registered " + town.StringId + " in CraftingOrders");
            }
            catch (Exception ex)
            {
                if (_logged.Count < 80 && _logged.Add("ex." + (settlement != null ? settlement.StringId : "?")))
                    IA.Log("CraftingGuard: " + ex.Message);
            }
        }
    }
}
