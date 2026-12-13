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

        // 引擎实例化 SubModule 的时刻早于所有 ModuleData XML 的载入（实测 20.5s vs 54.7s），
        // 是唯一能挂上「XML 反序列化异常诊断」的时机。仅开发期（模块根有 probe.on）启用。
        public SubModule()
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(typeof(SubModule).Assembly.Location);
                dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(dir));
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, "probe.on")))
                    IADebugLoadXml.Apply();
            }
            catch { }
            // 定居点 XML 在 SubModule 实例化之后、OnGameLoaded 之前就载入（实测 20.5s vs 54.7s），
            // 因此反序列化补丁必须在此刻挂上，晚了就只能靠 postfix 事后补救，新据点会读档即崩。
            try { IAPatches.Apply(); } catch (Exception ex) { IA.Log("ctor patches: " + ex.Message); }
            try { IAWorldPatches.Apply(); } catch (Exception ex) { IA.Log("ctor world patches: " + ex.Message); }
            try { IAExpandLoad.Apply(); } catch (Exception ex) { IA.Log("ctor expand load: " + ex.Message); }
            // 地图据点模型注入：新据点没有同名场景实体，需用同文化模板实体顶替，否则读档必崩在 SettlementVisual.OnStartup。
            try { IAMapVisual.Apply(); } catch (Exception ex) { IA.Log("ctor map visual: " + ex.Message); }
            // 崩溃临终记录器：任何未处理异常在进程退出前把完整堆栈写进 mod.log，
            // 否则只有 LOCALAPPDATA dmp（无 cdb 无法解栈），排障全靠猜。
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    IA.Log("FATAL UnhandledException (" + (e.IsTerminating ? "terminating" : "caught") + "): " +
                           (e.ExceptionObject?.ToString() ?? "null"));
                };
            }
            catch { }
        }

        public override void OnSubModuleActivated()
        {
            IA.Log("ImperialAutocracy loaded. Game version assemblies: " +
                   typeof(Campaign).Assembly.GetName().Version);
            // 引擎噪音闸门（关系/遇袭横幅）尽早在任何战役逻辑之前挂上。
            // 万一 Harmony 库没随模块加载，也只是少这道闸门，绝不影响 mod 本身。
            try { IAPatches.Apply(); }
            catch (Exception ex) { IA.Log("noise gate unavailable: " + ex.Message); }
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

        // 战役结束/返回主菜单：释放对旧 Campaign 的静态引用，免得下一次 SetupBehaviors 误判为「已挂载」。
        public override void OnGameEnd(Game game)
        {
            _initializedFor = null;
        }

        // 主菜单自动载入存档（flag 文件驱动，见 IAAutoload）。
        // 基类成员是跨程序集的 protected internal，重写时只能写 protected。
        protected override void OnApplicationTick(float dt)
        {
            try { IAAutoload.Tick(dt); } catch { }
            // 2026-12-13 满屏米黄旗根治：每帧强制隐藏应隐队伍的 3D 军旗实体。
            // Apply 延迟到 tick（SandBox.View 此刻必已载入）；Tick 内部再节流到每10帧。
            try { IAFlagHider.Apply(); IAFlagHider.Tick(); } catch { }
        }

        private void SetupBehaviors(Game game, object starterObject, string source)
        {
            try
            {
                if (Campaign.Current == null || Campaign.Current == _initializedFor) return;
                CampaignGameStarter starter = starterObject as CampaignGameStarter;
                if (starter == null) return;

                // 实测：125802 下 OnSubModuleActivated 从未走到（mod.log 里连
                // 「ImperialAutocracy loaded」都没有），导致 Harmony 噪音闸门与
                // 名板过滤从未挂上——名板满屏、快讯关不掉都源于此。
                // 改在每次战役初始化时补挂，Apply 自身幂等，重复调用无副作用。
                IAPatches.Apply();
                // 据点日结护栏：补默认建筑与活族长，防 Town.CurrentBuilding / Owner 空引用卡退。
                IASettlementGuard.Apply();
                // 锻造订单日结护栏：mod 注入城镇未注册进 CraftingOrders 字典，
                // 日结查 key 抛 KeyNotFoundException → FATAL 卡退（12-13 实测）。
                IACraftingGuard.Apply();
                IAWorldPatches.Apply();
                // SandBox.dll 此刻必已载入；地图据点的场景实体模板要赶在 MapScreen 建视觉之前挂好。
                IAMapVisual.Apply();
                // 2026-12-13：家族界面三分（臣子从同伴栏剥离）；VM 晚载入时内部会遍历程序集，
                // 首次打不开界面未载入也无妨——UI 层 postfix 只影响展示，不影响数据分流。
                try { IAClanUIGate.Apply(); } catch (Exception ex) { IA.Log("ctor clan UI gate: " + ex.Message); }

                // 读档/开档都要清空幂等闸门，否则旧档的「今天已结算」会挡住新档。
                IATick.ResetAll();
                ImperialCourtBehavior.ResetSessionLocks();
                // 上一个战役的人选缓存里存着旧 Campaign 的 Hero/Settlement，必须清掉。
                IAPick.Invalidate();
                // 存档自愈每个战役只跑一遍；换档重置，防止对同一僵尸族重复 DestroyClanAction。
                IAClan.InvalidateRepair();
                // 元数据缓存按 Hero.StringId 索引，换档后必须清空，否则读到上个存档的状态。
                IA.ClearMetaCache();
                IAPatches.ClearHiddenParties();   // 隐藏队伍白名单按档重建，防串档
                // 引擎传送队列自愈：清掉「有 MobileParty 却还挂着 StayingInSettlement」的坏状态。
                // 这类英雄会在 TeleportationCampaignBehavior.HourlyTick 越界抛异常把游戏打断。
                IAArmy.HealTeleportState();
                IAInstitutionBehavior.InvalidateJx();
                // 案卷在案集合缓存按旧档 heroId 建好，换档后必须重建，否则新档人物被误判「在案」不得铨选。
                IAJail.InvalidateCaseCache();
                // 外交候选国缓存按「游戏日」判定，两个档若同日读档会命中旧 Campaign 的 Kingdom 对象。
                IAForeign.Invalidate();
                // 四裔王国：FiefOwners 持有旧 Campaign 的 Clan 实例、_done 挡住新档建国，必须重置。
                IAForeignKingdoms.Invalidate();
                // 据点护栏日志去重集按档清空。
                IASettlementGuard.Invalidate();
                // 考成属员缓存持有旧 Campaign 的 Hero 引用，进档即清。
                IAKaoCheng.InvalidateSubjects();
                // 职官志名册是永久缓存（无时限），授官/罷官的显示数字不变，换档更会串档。
                IAOfficials.Invalidate();
                IADuty.Invalidate();
                // 百官总览过滤器等静态会话状态随档重置。
                ImperialSystemBehavior.ResetSessionState();

                var metaStore = new IAMetaBehavior();
                // 读档路径：SyncData 尚未执行，容器还是空表——此刻任何写入都会被覆盖，
                // 所以先关闸，等 SyncData（或 OnSessionLaunched）再开。
                IAMetaBehavior.DataReady = source != "OnGameLoaded";
                starter.AddBehavior(metaStore);
                IA.MetaStore = metaStore;
                IA.Log("IAMetaBehavior registered. (via " + source + ")");
                // 旧档元数据迁移已挪到 OnSessionLaunched（读档灌入之后），
                // 在此处迁移会读到空容器、写不进任何东西。
                // DropLegacyDraft 同样在 OnSessionLaunched。
                starter.AddBehavior(new ImperialCourtBehavior());
                IA.Log("ImperialCourtBehavior registered. (via " + source + ")");
                starter.AddBehavior(new ImperialSystemBehavior());
                IA.Log("ImperialSystemBehavior registered. (via " + source + ")");
                starter.AddBehavior(new ImperialDynastyBehavior());
                IA.Log("ImperialDynastyBehavior registered. (via " + source + ")");
                starter.AddBehavior(new ImperialCabinetBehavior());
                IA.Log("ImperialCabinetBehavior registered. (via " + source + ")");
                starter.AddBehavior(new IAInstitutionBehavior());
                IA.Log("IAInstitutionBehavior registered. (via " + source + ")");
                starter.AddBehavior(new IAPoliticsBehavior());
                IA.Log("IAPoliticsBehavior registered. (via " + source + ")");
                starter.AddBehavior(new IAMilBehavior());
                IA.Log("IAMilBehavior registered. (via " + source + ")");
                starter.AddBehavior(new IAOfficialsBehavior());
                IA.Log("IAOfficialsBehavior registered. (via " + source + ")");
                starter.AddBehavior(new IAWorldExpansionBehavior());
                IA.Log("IAWorldExpansionBehavior registered. (via " + source + ")");
                // 帝党家臣部队恒隐：读档/建队/每小时三处落 IsVisible=false，
                // 并由 IAPatches 的可见性模型补丁阻止引擎每帧重算置回。
                starter.AddBehavior(new IAPartyVisibilityBehavior());
                IA.Log("IAPartyVisibilityBehavior registered. (via " + source + ")");
                IA.Safe("SubModule.EnforceHidden", () => IAPatches.EnforceHiddenParties("load"));
                // 开发期地形采样：仅当模块根目录放有 probe.on 时导出，正式包不带该文件。
                starter.AddBehavior(new IAWorldProbeBehavior());
                IA.Log("IAWorldProbeBehavior registered. (via " + source + ")");

                // 关键：读档后第一次「每小时 tick」会立刻跑 MobilePartyTrainingBehavior。
                // 若旧档亡者的 HeroDeveloper/CharacterAttributes 仍为 null，
                // GetFocusFactor→CalculateLearningRate 直接 NRE 卡退（见 00:15 dump）。
                // 必须在任何 tick 之前、加载完成当下就补全，不能只等 DailyTick。
                IA.Safe("SubModule.HealDevOnLoad", () =>
                {
                    int fixedNow = IAClan.HealHeroDevelopers();
                    IA.Log("HealHeroDevelopers on load: fixed " + fixedNow + " heroes");
                });

                // 规则覆写：玩家家族同伴上限 108（每次读档/开新档都要重新安装，因为 Campaign.Models 会重建）。
                IAGameRules.Install();
                IA.Log("SELFTEST companion: " + IAGameRules.CompanionLimitText());
                // 开新战役当下 IA.Player 可能尚未创建（getter 自身抛 NRE），
                // 单独包一层 Safe，绝不能让它中断 _initializedFor 的赋值——
                // 否则每个新档都会把 SetupBehaviors 走成半初始化状态。
                IA.Safe("SubModule.SelftestPower", () => IA.Log("SELFTEST power: " + IAPlayerPower.StatusText()));
                _initializedFor = Campaign.Current;
            }
            catch (Exception ex) { IA.LogException("SetupBehaviors:" + source, ex); }
        }
    }
}
