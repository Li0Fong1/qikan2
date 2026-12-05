using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.MountAndBlade;

namespace ImperialAutocracy
{
    /// <summary>
    /// 残留 encounter 自愈。
    ///
    /// 背景：旧版据点子菜单「返回」误用 GameMenu.ExitToLast（= MapState.ExitMenuMode，
    /// 销毁菜单上下文但不结束 PlayerEncounter）。这种坏状态会随存档保存——读档后部队
    /// 冻在村口/敌队旁边，点哪儿都没有菜单弹出，永远卡死。
    ///
    /// 判据（全部满足才动手，宁可放过不可误伤）：
    ///   1. PlayerEncounter 还活着（IsActive）；
    ///   2. 当前没有菜单上下文（正常流程 encounter 必有菜单，没有 = 上下文被异常销毁）；
    ///   3. 没有正在进行的地图战 / 围城 / 战斗实例；
    ///   4. 不在任何 3D 场景里（城镇自由行走等，Mission.Current == null）。
    ///   5. 状态连续保持 3 秒（真实时间）——点击敌队/进村瞬间菜单尚未弹出的过渡帧
    ///      会被排除，绝不误杀正常 encounter。
    ///
    /// 处理 = 走引擎正规出口 PlayerEncounter.Finish()（与原版「离开/算了」同一语义），
    /// 部队解冻回到大地图；之后玩家可自由行动或重新点击目标。
    /// </summary>
    internal static class IAEncounterHeal
    {
        private const float HoldSeconds = 3f;
        private static float _staleTimer;

        /// <summary>每帧（战役 TickEvent）调用：时间流动时才累积，暂停时不动。</summary>
        internal static void Tick(float dt)
        {
            try
            {
                if (IsStale()) { _staleTimer += dt; if (_staleTimer >= HoldSeconds) Heal("tick"); }
                else _staleTimer = 0f;
            }
            catch (Exception ex) { IA.LogException("IAEncounterHeal.Tick", ex); }
        }

        /// <summary>立即检查并解除残留 encounter（读档后、每小时 tick 兜底调用）。</summary>
        internal static bool Heal(string where)
        {
            _staleTimer = 0f;
            return IA.Safe("EncounterHeal." + where, () =>
            {
                if (!IsStale()) return false;
                PlayerEncounter pe = PlayerEncounter.Current;
                Settlement cur = Settlement.CurrentSettlement;
                IA.Log("EncounterHeal(" + where + "): stale encounter (state=" + pe.EncounterState +
                       ", settlement=" + (cur != null ? cur.Name.ToString() : "-") +
                       ") -> Finish() to unfreeze the party.");
                PlayerEncounter.Finish();
                IA.Log("EncounterHeal(" + where + "): done, party released.");
                return true;
            }, false);
        }

        private static bool IsStale()
        {
            Campaign c = Campaign.Current;
            if (c == null) return false;
            PlayerEncounter pe = PlayerEncounter.Current;
            if (pe == null || !PlayerEncounter.IsActive) return false;
            if (c.CurrentMenuContext != null) return false;      // 菜单还活着 = 不是残骸
            MobileParty main = MobileParty.MainParty;
            if (main == null) return false;
            if (main.MapEvent != null || main.BesiegedSettlement != null) return false;
            if (PlayerEncounter.Battle != null) return false;    // 正在打仗不干预
            if (Mission.Current != null) return false;           // 在 3D 场景里不干预
            return true;
        }
    }
}
