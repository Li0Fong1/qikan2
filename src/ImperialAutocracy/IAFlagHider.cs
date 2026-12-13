using System;
using System.Collections;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Engine;

namespace ImperialAutocracy
{
    /// <summary>
    /// 大地图米黄领主旗（3D 军旗实体）根治闸门。
    ///
    /// 2026-12-13 实测破案：
    ///   满屏旗既不在 PartyNameplatesVM（plates=0），也不在字段层可见集合（frame1 vis=3），
    ///   而是 SandBox.View.Map.Visuals.MobilePartyVisual 的 StrategicEntity（旗帜是其组件）。
    ///   引擎靠 alpha 状态机 + IsVisible 变化事件隐藏它，但读档时大量 party 的
    ///   IsVisible 在视觉实体注册前就被改成 false，事件丢失 → alpha 卡住 → 旗残留。
    ///
    /// 对策：每帧（暂停也跑）遍历 MobilePartyVisualManager 的 party→visual 字典，
    ///   凡 ShouldHide 判为应隐的队伍，直接强制 StrategicEntity 不可见。
    ///   这是绕过引擎 alpha 状态机的兜底，只处理 mod 应隐队伍，敌国/近亲/玩家主队不动。
    /// 全部反射访问，不硬引用 SandBox.View 程序集。
    /// </summary>
    internal static class IAFlagHider
    {
        private static bool _tried;
        private static Type _mgrType;
        private static FieldInfo _dictField;
        private static PropertyInfo _strategicProp;
        private static MethodInfo _setVis;
        private static object _manager;
        private static int _tick;
        private static int _hidden;
        private static int _logCount;

        internal static void Apply()
        {
            if (_tried) return;
            _tried = true;
            try
            {
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    _mgrType = a.GetType("SandBox.View.Map.Managers.MobilePartyVisualManager", false);
                    if (_mgrType != null) break;
                }
                if (_mgrType == null) { IA.Log("FlagHider: manager type not found"); return; }
                _dictField = _mgrType.GetField("_partiesAndVisuals", BindingFlags.Instance | BindingFlags.NonPublic);
                Type vType = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    vType = a.GetType("SandBox.View.Map.Visuals.MobilePartyVisual", false);
                    if (vType != null) break;
                }
                if (vType != null)
                {
                    _strategicProp = vType.GetProperty("StrategicEntity", BindingFlags.Instance | BindingFlags.Public);
                }
                _setVis = typeof(GameEntity).GetMethod("SetVisibilityExcludeParents",
                    BindingFlags.Instance | BindingFlags.Public, null,
                    new[] { typeof(bool) }, null);
                // 静态 Current 属性
                PropertyInfo cur = _mgrType.GetProperty("Current", BindingFlags.Static | BindingFlags.Public);
                if (cur != null) _manager = cur.GetValue(null, null);
                IA.Log("FlagHider: applied dict=" + (_dictField != null) + " strategic="
                    + (_strategicProp != null) + " setVis=" + (_setVis != null) + " mgr=" + (_manager != null));
            }
            catch (Exception ex) { IA.Log("FlagHider.Apply: " + ex.Message); }
        }

        /// <summary>由 IADevFrame.Postfix 每帧调用。</summary>
        internal static void Tick()
        {
            if (_manager == null || _dictField == null || _strategicProp == null || _setVis == null) return;
            // 每 10 帧一次足够（旗不会一帧内冒出来），降低开销。
            if ((++_tick % 10) != 0) return;
            try
            {
                object dict = _dictField.GetValue(_manager);
                if (dict == null) return;
                IDictionary d = dict as IDictionary;
                if (d == null) return;
                int hidden = 0, total = 0;
                foreach (DictionaryEntry e in d)
                {
                    PartyBase pb = e.Key as PartyBase;
                    MobileParty mp = pb != null ? pb.MobileParty : null;
                    if (mp == null) continue;
                    total++;
                    bool shouldHide = false;
                    try { shouldHide = IAPatches.ShouldHide(mp); } catch { }
                    if (!shouldHide) continue;
                    object visual = e.Value;
                    GameEntity se = _strategicProp.GetValue(visual, null) as GameEntity;
                    if (se == null) continue;
                    try
                    {
                        _setVis.Invoke(se, new object[] { false });
                        hidden++;
                    }
                    catch { }
                }
                _hidden = hidden;
                if (_logCount < 8)
                {
                    _logCount++;
                    IA.Log("FlagHider tick#" + _logCount + " visuals=" + total + " hidden=" + hidden);
                }
            }
            catch (Exception ex)
            {
                if (_logCount < 8) { _logCount++; IA.Log("FlagHider.Tick: " + ex.Message); }
            }
        }
    }
}
