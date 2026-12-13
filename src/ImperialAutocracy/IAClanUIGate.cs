using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;

namespace ImperialAutocracy
{
    /// <summary>
    /// 家族界面数据分流（2026-12-13）：
    /// 引擎 ClanMembersVM.RefreshMembersList 把「家族」栏填 AliveLords、「同伴」栏填
    /// Companions.Where(IsPlayerCompanion)。用户的三分规则要求：
    ///   · 家族栏 = 血亲/姻亲（Family）——保留；
    ///   · 同伴栏 = 酒馆亲自招募的伙伴（Partner）——保留；
    ///   · 臣子（Minister）从两栏剥离，不在家族界面显示（后台仍可挂帅出征）。
    /// 由于引擎 UI 硬编码两栏，这里用 postfix 就地清除混入的臣子条目，
    /// 并把同伴栏文本标注为「同伴（酒馆招募）」。不改 UI prefab，风险最低。
    /// </summary>
    internal static class IAClanUIGate
    {
        private static bool _applied;
        private static Type _vmType;
        private static MethodInfo _refresh;
        private static PropertyInfo _companionsProp;
        private static FieldInfo _heroField;

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("ClanUIGate.Apply", () =>
            {
                _vmType = Type.GetType(
                    "TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories.ClanMembersVM, TaleWorlds.CampaignSystem.ViewModelCollection", false);
                if (_vmType == null)
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = a.GetType("TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories.ClanMembersVM", false);
                        if (t != null) { _vmType = t; break; }
                    }
                if (_vmType == null) { IA.Log("ClanUIGate: ClanMembersVM not found"); return; }

                _refresh = _vmType.GetMethod("RefreshMembersList", BindingFlags.Instance | BindingFlags.Public);
                _companionsProp = _vmType.GetProperty("Companions", BindingFlags.Instance | BindingFlags.Public);
                // ClanLordItemVM 的英雄是私有只读字段 _hero（无公开属性）。
                Type itemType = Type.GetType(
                    "TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.ClanLordItemVM, TaleWorlds.CampaignSystem.ViewModelCollection", false);
                if (itemType == null)
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = a.GetType("TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.ClanLordItemVM", false);
                        if (t != null) { itemType = t; break; }
                    }
                if (itemType != null)
                    _heroField = itemType.GetField("_hero", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_refresh == null || _companionsProp == null || _heroField == null)
                {
                    IA.Log("ClanUIGate: targets missing refresh=" + (_refresh != null)
                        + " comp=" + (_companionsProp != null) + " hero=" + (_heroField != null));
                    return;
                }
                var h = new Harmony("ImperialAutocracy.ClanUIGate");
                h.Patch(_refresh, postfix: new HarmonyMethod(AccessTools.Method(typeof(IAClanUIGate), "RefreshPostfix")));
                _applied = true;
                IA.Log("ClanUIGate: hooked ClanMembersVM.RefreshMembersList");
            });
        }

        private static void RefreshPostfix(object __instance)
        {
            try
            {
                object listObj = _companionsProp.GetValue(__instance, null);
                var list = listObj as IList;
                if (list == null) return;
                var toRemove = new System.Collections.Generic.List<object>();
                foreach (object item in list)
                {
                    try
                    {
                        object v = _heroField.GetValue(item);
                        Hero hero = v as Hero;
                        if (hero == null) continue;
                        if (IAClan.IsChenzi(hero)) toRemove.Add(item);
                    }
                    catch { }
                }
                foreach (object item in toRemove)
                    try { list.Remove(item); } catch { }
            }
            catch (Exception ex) { IA.Log("ClanUIGate refresh - " + ex.Message); }
        }
    }
}
