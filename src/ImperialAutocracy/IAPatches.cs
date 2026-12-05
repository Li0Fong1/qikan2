using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace ImperialAutocracy
{
    /// <summary>
    /// 引擎噪音屏蔽。
    /// 探针实证（125802）：引擎所有快讯统一走 TaleWorlds.Library.InformationManager.DisplayMessage(InformationMessage)；
    /// 并不存在 ShowQuickInformation / AddQuickInformation，旧补丁挂的是空方法，故一直无效。
    /// 地图名板已恢复原版显示（用户要求），名板闸门补丁整体拆除。
    /// 全部补丁 try 包裹，任一目标改名也只是少拦一类，绝不影响 mod 主体。
    /// </summary>
    internal static class IAPatches
    {
        private const string HarmonyId = "ImperialAutocracy.NoiseGate";
        private static Harmony _harmony;
        private static bool _applied;
        private static int _logged;
        private static int _muted;

        private static PropertyInfo _msgInfoProp;

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("Patches.Apply", () =>
            {
                _harmonyTemp = new Harmony(HarmonyId);
                int n = 0;
                n += PatchDisplayMessage();
                n += PatchRelation();
                n += PatchPartyVisibility();
                IATeleportGuard.Apply();   // 引擎传送队列护栏：防重复投递导致 HourlyTick 越界卡退
                _harmony = _harmonyTemp;   // 成功后再发布强引用，防 GC 反挂载
                _applied = true;
                IA.Log("noise gate patches=" + n + " (DisplayMessage/Relation/IsVisible) + teleport guard");
            });
        }

        // ---------------- 快讯：InformationManager.DisplayMessage ----------------

        private static int PatchDisplayMessage()
        {
            int n = 0;
            try
            {
                Type t = Type.GetType("TaleWorlds.Library.InformationManager, TaleWorlds.Library", false);
                if (t == null) { IA.Log("noise gate: InformationManager not found"); return 0; }
                MethodInfo m = t.GetMethod("DisplayMessage", BindingFlags.Public | BindingFlags.Static,
                    null, new Type[] { Type.GetType("TaleWorlds.Library.InformationMessage, TaleWorlds.Library", false) ?? typeof(object) }, null);
                if (m == null)
                    foreach (MethodInfo mm in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                        if (mm.Name == "DisplayMessage" && mm.GetParameters().Length == 1) { m = mm; break; }
                if (m == null) { IA.Log("noise gate: DisplayMessage not found"); return 0; }

                Type msgType = m.GetParameters()[0].ParameterType;
                _msgInfoProp = msgType.GetProperty("Information", BindingFlags.Public | BindingFlags.Instance);
                if (_msgInfoProp == null) _msgInfoProp = msgType.GetProperty("Detail", BindingFlags.Public | BindingFlags.Instance);

                MethodInfo prefix = typeof(IAPatches).GetMethod("DisplayMessagePrefix", BindingFlags.Static | BindingFlags.NonPublic);
                _harmonyTemp.Patch(m, prefix: new HarmonyMethod(prefix));
                n++;
                IA.Log("noise gate: hooked " + t.Name + ".DisplayMessage(" + msgType.Name + ")");
            }
            catch (Exception ex) { IA.Log("noise gate: DisplayMessage patch failed - " + ex.Message); }
            return n;
        }

        // Apply 内先用临时 Harmony 完成所有补丁，全部成功后再赋给 _harmony。
        private static Harmony _harmonyTemp = new Harmony(HarmonyId);

        // ---------------- 帝党家臣部队：大地图不显示旗号 ----------------
        // 直接写 MobileParty.IsVisible=false 会被引擎在入城/出城/战斗后复位。
        // 这里对「已判定为家臣」的队伍在读取可见性时恒返回 false，保证藏得住。
        // 只影响地图呈现，不影响队伍存在、编制、参战与调兵菜单。
        private static readonly HashSet<string> HiddenPartyHeroes = new HashSet<string>(StringComparer.Ordinal);

        internal static void MarkHiddenParty(Hero h)
        {
            if (h == null) return;
            string id = h.StringId ?? "";
            if (id.Length > 0) HiddenPartyHeroes.Add(id);
        }

        internal static void ClearHiddenParties() { HiddenPartyHeroes.Clear(); }

        private static int PatchPartyVisibility()
        {
            int n = 0;
            try
            {
                Type t = typeof(MobileParty);
                PropertyInfo prop = t.GetProperty("IsVisible", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo getter = prop != null ? prop.GetGetMethod(false) : null;
                if (getter == null) { IA.Log("party visibility: IsVisible getter not found"); return 0; }
                MethodInfo post = typeof(IAPatches).GetMethod("IsVisiblePostfix", BindingFlags.Static | BindingFlags.NonPublic);
                _harmonyTemp.Patch(getter, postfix: new HarmonyMethod(post));
                n++;
                IA.Log("party visibility: hooked MobileParty.IsVisible getter");
            }
            catch (Exception ex) { IA.Log("party visibility patch failed - " + ex.Message); }
            return n;
        }

        private static void IsVisiblePostfix(object __instance, ref bool __result)
        {
            if (!__result || __instance == null) return;
            try
            {
                MobileParty mp = __instance as MobileParty;
                if (mp == null) return;
                Hero h = mp.LeaderHero;
                if (h == null || string.IsNullOrEmpty(h.StringId)) return;
                if (HiddenPartyHeroes.Contains(h.StringId)) __result = false;
            }
            catch { }
        }

        /// <summary>返回 false 即吞掉这条快讯（关系增减、技能提升、进账等）。</summary>
        private static bool DisplayMessagePrefix(object message)
        {
            try
            {
                if (message == null) return true;
                string text = null;
                if (_msgInfoProp != null) text = _msgInfoProp.GetValue(message, null) as string;
                if (string.IsNullOrEmpty(text)) text = message.ToString();
                if (string.IsNullOrEmpty(text)) return true;

                if (_logged < 60)
                {
                    _logged++;
                    IA.Log("quickinfo#" + _logged + ": " + text);
                }
                // 旧版每吞一条快讯就写一行日志：一次读档可刷 300 行，几分钟滚坏一遍日志。
                // 只计数，每 200 条汇总一次。
                if (IsNoise(text)) { if (++_muted % 200 == 0) IA.Log("quickinfo muted: 累计 " + _muted + " 条已静默"); return false; }
            }
            catch { }
            return true;
        }

        /// <summary>只屏蔽与朝堂政事无关的引擎噪音；mod 自身的政务通知一律放行。</summary>
        internal static bool IsNoise(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;

            // 关系增减：「你与纳元直的关系+5，现为100。」
            if (s.IndexOf("的关系", StringComparison.Ordinal) >= 0 &&
                (s.IndexOf("现为", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系+", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系-", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系增加", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系下降", StringComparison.Ordinal) >= 0)) return true;
            if (s.IndexOf("relation", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (s.IndexOf("now", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("increased", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("decreased", StringComparison.OrdinalIgnoreCase) >= 0)) return true;

            // 技能提升：「金吾营的治理技能+1，现为26。」
            if ((s.IndexOf("技能", StringComparison.Ordinal) >= 0 || s.IndexOf("熟练度", StringComparison.Ordinal) >= 0) &&
                (s.IndexOf("现为", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("+1", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("提升", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("增加", StringComparison.Ordinal) >= 0)) return true;
            if (s.IndexOf("skill", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (s.IndexOf("now", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("increased", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("leveled up", StringComparison.OrdinalIgnoreCase) >= 0)) return true;

            // 进账：「你获得了4050第纳尔」
            if ((s.IndexOf("获得", StringComparison.Ordinal) >= 0 &&
                 (s.IndexOf("第纳尔", StringComparison.Ordinal) >= 0 || s.IndexOf("金币", StringComparison.Ordinal) >= 0)) ||
                (s.IndexOf("gained", StringComparison.OrdinalIgnoreCase) >= 0 &&
                 s.IndexOf("denar", StringComparison.OrdinalIgnoreCase) >= 0)) return true;

            // 部队遇袭：「吴利的部队被定西城附近的陈希哲的部队攻击了」
            if (s.IndexOf("的部队被", StringComparison.Ordinal) >= 0 && s.IndexOf("攻", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("部队遭到", StringComparison.Ordinal) >= 0 && s.IndexOf("攻", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("was attacked", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ---------------- 关系变更（ChangeRelationAction） ----------------

        private static int PatchRelation()
        {
            int n = 0;
            Type t = null;
            try { t = Type.GetType("TaleWorlds.CampaignSystem.Actions.ChangeRelationAction, TaleWorlds.CampaignSystem", false); }
            catch { }
            if (t == null) return 0;
            MethodInfo prefix = typeof(IAPatches).GetMethod("RelationPrefix", BindingFlags.Static | BindingFlags.NonPublic);
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                // 引擎 125802 实签：(Hero, int, bool affectRelatives, bool showQuickNotification)
                if (m.Name != "ApplyPlayerRelation" || m.GetParameters().Length != 4) continue;
                try
                {
                    _harmonyTemp.Patch(m, prefix: new HarmonyMethod(prefix));
                    n++;
                    IA.Log("noise gate: hooked ChangeRelationAction.ApplyPlayerRelation(4 args)");
                }
                catch (Exception ex) { IA.Log("noise gate: relation patch failed - " + ex.Message); }
            }
            return n;
        }

        /// <summary>只关 showQuickNotification；affectRelatives 是引擎语义，不能动。</summary>
        private static void RelationPrefix(MethodBase __originalMethod, object[] __args)
        {
            try
            {
                if (__originalMethod == null || __args == null) return;
                ParameterInfo[] ps = __originalMethod.GetParameters();
                for (int i = 0; i < ps.Length && i < __args.Length; i++)
                {
                    if (ps[i].ParameterType != typeof(bool)) continue;
                    string nm = ps[i].Name ?? "";
                    if (nm.IndexOf("show", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        nm.IndexOf("notification", StringComparison.OrdinalIgnoreCase) >= 0)
                    { __args[i] = false; return; }
                }
                if (ps.Length >= 4) __args[3] = false;   // 末位即 showQuickNotification
            }
            catch { }
        }
    }
}
