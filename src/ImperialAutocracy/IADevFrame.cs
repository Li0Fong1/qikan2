using System;
using System.Reflection;
using HarmonyLib;

namespace ImperialAutocracy
{
    /// <summary>
    /// 开发期每帧钩子：把 IADevJump.PollFrame 挂在 SandBox.View.Map.MapCameraView.OnBeforeTick 上。
    ///
    /// 之所以不用 CampaignEvents.TickEvent：那条事件在 Engine 的 Campaign.Tick 里被
    /// <c>if (_dt &gt; 0f)</c> 包着，游戏一暂停就完全不触发，而看地图、截图、核对据点恰恰是暂停时最方便。
    /// 相机视图的 OnBeforeTick 每帧都跑（它就是处理地图相机输入的），暂停时也照跑。
    /// </summary>
    internal static class IADevFrame
    {
        private static bool _done;
        private static int _tries;

        internal static void Apply()
        {
            if (_done) return;
            if (_tries++ > 6) return;
            try
            {
                Type type = null;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    type = a.GetType("SandBox.View.Map.MapCameraView", false);
                    if (type != null) break;
                }
                if (type == null) { IA.Log("DevFrame: MapCameraView not found"); return; }

                MethodInfo target = null;
                foreach (MethodInfo mi in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (mi.Name == "OnBeforeTick") { target = mi; break; }
                }
                if (target == null) { IA.Log("DevFrame: OnBeforeTick not found"); return; }

                MethodInfo post = typeof(IADevFrame).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic);
                var harmony = new Harmony("IA.DevFrame");
                harmony.Patch(target, postfix: new HarmonyMethod(post));
                _done = true;
                IA.Log("DevFrame: hooked " + type.FullName + "." + target.Name);
            }
            catch (Exception ex)
            {
                IA.Log("DevFrame: " + ex.Message);
            }
        }

        private static void Postfix()
        {
            try { IADevJump.PollFrame(); } catch { }
        }
    }
}
