using System;
using System.Xml;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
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
                h.Patch(target,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(IAExpandLoad), nameof(Pre))),
                    finalizer: new HarmonyMethod(AccessTools.Method(typeof(IAExpandLoad), nameof(Fin))));
                _applied = true;
                IA.Log("ExpandLoad: hooked Settlement.Deserialize (new-settlement load semantics)");
            });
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
                IA.Log("ExpandLoad EX: " + __exception.GetType().Name + ": " + __exception.Message +
                       "\n" + __exception.StackTrace);
            return __exception;
        }
    }
}
