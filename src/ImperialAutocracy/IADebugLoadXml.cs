using System;
using System.IO;
using System.Xml;
using HarmonyLib;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 开发期诊断：引擎 MBObjectManager.LoadXML 内部 try/catch 会静默吞掉反序列化异常，
    /// 导致新据点只被注册成 presumed 对象、随后被 UnregisterNonReadyObjects 摘掉。
    /// 这里用 finalizer 把真实异常写进 mod.log。仅在模块根目录存在 probe.on 时启用。
    /// </summary>
    internal static class IADebugLoadXml
    {
        private static bool _applied;

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("DebugLoadXml.Apply", () =>
            {
                var h = new Harmony("ImperialAutocracy.DebugLoadXml");
                var target = AccessTools.Method(typeof(MBObjectManager), "LoadXml",
                    new[] { typeof(XmlDocument), typeof(bool) });
                if (target == null) { IA.Log("DebugLoadXml: target not found"); return; }
                h.Patch(target, finalizer: new HarmonyMethod(
                    AccessTools.Method(typeof(IADebugLoadXml), nameof(Fin))));
                _applied = true;
                IA.Log("DebugLoadXml: finalizer attached on MBObjectManager.LoadXml");
            });
        }

        private static Exception Fin(Exception __exception)
        {
            if (__exception != null)
            {
                try { IA.Log("LoadXml EXCEPTION: " + __exception.GetType().Name + ": " + __exception.Message + "\n" + __exception.StackTrace); }
                catch { }
            }
            return __exception;
        }
    }
}
