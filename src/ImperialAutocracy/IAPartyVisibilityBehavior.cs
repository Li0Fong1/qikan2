using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace ImperialAutocracy
{
    /// <summary>
    /// 帝党家臣部队隐藏的时点守门人。
    ///
    /// 引擎的可见性模型补丁解决了"每帧被置回可见"，但读档瞬间的初始值、以及
    /// 游戏中途新建的 ia_cmd_ 队伍仍需主动落一次 IsVisible=false：
    ///   · OnSessionLaunched：读档灌完、地图视觉建立之前，把所有在册队伍按一遍；
    ///   · MobilePartyCreated：授兵/扩军新建的队伍当场隐藏；
    ///   · HourlyTick：兜底，防引擎在某些事件里越过模型直接改字段。
    /// 只是幂等赋值，开销可忽略（实测本档约 360 支在册队伍）。
    /// </summary>
    public class IAPartyVisibilityBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            try
            {
                CampaignEvents.MobilePartyCreated.AddNonSerializedListener(this, OnPartyCreated);
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, OnHourly);
                CampaignEvents.TickEvent.AddNonSerializedListener(this, OnTick);
                IA.Log("IAPartyVisibilityBehavior events registered.");
            }
            catch (System.Exception ex) { IA.Log("visibility behavior events failed - " + ex.Message); }
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            // 2026-12-13 工单D：读档后处理分段计时（函数内部各自计时）。
            var sw = System.Diagnostics.Stopwatch.StartNew();
            IAPatches.EnforceHiddenParties("session");
            IA.Log("load timing: enforce(session)=" + sw.ElapsedMilliseconds + "ms");
            // 2026-12-10 根治满屏米白旗：字段层（IsVisible）实测全隐但名板层仍上百面旗，
            // 必须在名板 VM 层拦截创建。SessionLaunched 时 UI 类已载入，可安全 patch。
            IANameplateGate.Apply();
            // 读档后巡检已移除（2026-12-13 用户裁决「加载过慢」）：实测 RepairAll(session)
            // 每次读档固定吃 20.5 秒（70 城其中 17 城 owner 修复各 ~1s，ChangeClanInternal
            // → OnFortificationAdded/Removed 事件链是重活）。防护不受影响：
            // Town.DailyTick/Village.DailyTick/BuildingsCampaignBehavior.Tick 三处 prefix
            // 仍然逐城兜底，首次整点 RepairAll(hourly) 兜底全量。
            // IASettlementGuard.RepairAll("session");
        }

        private void OnHourly()
        {
            IAPatches.EnforceHiddenParties("hourly");
            // 族长可能在战争中阵亡；每小时巡检一次，绝不把空族长留到日结。
            IASettlementGuard.RepairAll("hourly");
        }

        private int _tickCount;
        private static bool _frame1Done;

        private void OnTick(float dt)
        {
            // 每 30 tick 兜底一次：可见性模型补丁与 setter 覆盖引擎重算/写回，
            // 但读档尾段、战斗结束等少数路径仍可能绕过。节流扫描把漏网的
            // 「应隐却可见」队伍按回 false；这是幂等赋值，开销可忽略。
            if ((++_tickCount % 30) != 0) return;
            try
            {
                // 进图后第一次扫描用 frame1：记录「可见且未命中隐藏」的队伍样本，
                // 这是确认满屏旗真身的唯一进图后诊断（session 时点全是 false 不可用）。
                if (!_frame1Done) { _frame1Done = true; IAPatches.EnforceHiddenParties("frame1"); }
                else IAPatches.EnforceHiddenParties("frame");
            }
            catch { }
        }

        private void OnPartyCreated(MobileParty party)
        {
            try
            {
                if (party != null && IAPatches.ShouldHide(party)) party.IsVisible = false;
            }
            catch { }
        }
    }
}
