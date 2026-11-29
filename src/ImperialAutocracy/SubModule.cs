using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace ImperialAutocracy
{
    public class SubModule : MBSubModuleBase
    {
        // 记录已挂载 Behavior 的战役实例，避免同一战役重复挂载；读档会产生新的 Campaign 实例。
        private static Campaign _initializedFor;

        public override void OnSubModuleActivated()
        {
            IA.Log("ImperialAutocracy loaded. Game version assemblies: " +
                   typeof(Campaign).Assembly.GetName().Version);
        }

        // 开新战役
        public override void OnCampaignStart(Game game, object starterObject)
        {
            IA.Safe("OnCampaignStart", () => SetupBehaviors(game, starterObject, "OnCampaignStart"));
        }

        // 读档（关键修复：读档走的是 OnGameLoaded，而不是 OnCampaignStart）
        public override void OnGameLoaded(Game game, object starterObject)
        {
            IA.Safe("OnGameLoaded", () => SetupBehaviors(game, starterObject, "OnGameLoaded"));
        }

        private void SetupBehaviors(Game game, object starterObject, string source)
        {
            try
            {
                if (Campaign.Current == null || Campaign.Current == _initializedFor) return;
                CampaignGameStarter starter = starterObject as CampaignGameStarter;
                if (starter == null) return;

                starter.AddBehavior(new ImperialCourtBehavior());
                IA.Log("ImperialCourtBehavior registered. (via " + source + ")");
                starter.AddBehavior(new ImperialSystemBehavior());
                IA.Log("ImperialSystemBehavior registered. (via " + source + ")");
                starter.AddBehavior(new ImperialDynastyBehavior());
                IA.Log("ImperialDynastyBehavior registered. (via " + source + ")");
                starter.AddBehavior(new ImperialCabinetBehavior());
                IA.Log("ImperialCabinetBehavior registered. (via " + source + ")");

                // 规则覆写：玩家家族同伴上限 108（每次读档/开新档都要重新安装，因为 Campaign.Models 会重建）。
                IAGameRules.Install();
                IA.Log("SELFTEST companion: " + IAGameRules.CompanionLimitText());
                _initializedFor = Campaign.Current;
            }
            catch (Exception ex) { IA.LogException("SetupBehaviors:" + source, ex); }
        }
    }
}
