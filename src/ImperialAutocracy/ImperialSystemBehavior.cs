using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 军功 / 爵位 / 士兵升爵命名 / 文官武将谋士 四大系统。
    /// 所有事件回调、菜单回调均通过 IA.Safe 包裹，任何异常都被吞掉并记录，
    /// 绝不让异常冒泡到游戏引擎导致强制退出。
    /// </summary>
    public class ImperialSystemBehavior : CampaignBehaviorBase
    {
        // 爵位阶梯已改为宋制八等：开国男 → 开国子 → 开国伯 → 开国侯 → 县公 → 郡公 → 国公 → 亲王（见 IARanks）。
        // 这里保留常量名以便旧调用点不改动语义。
        private const int DraftMeritPerDay = 3;      // 普通士兵每日潜伏军功
        private const int DraftMeritToPromote = 20;  // 授名所需军功（每授一名耗 20）
        private const int DraftMeritPoolCap = 60;    // 功勋池上限（最多积攒 3 名授名额度）

        // ==================================================================
        // 军功体系（按 Bannerlord 引擎实际可触发的事件设计，人人可赚）
        //
        //  Bannerlord 引擎能利用的事件：
        //    OnMapEventEnded          —— 战斗/攻城结束，有胜负、歼敌数、参战 party
        //    OnHeroKilled             —— 英雄真正死亡（战场上极少触发，被俘不是 killed）
        //    OnSiegeCompleted         —— 攻城完成（但夺旗已并入 OnMapEventEnded）
        //
        //  引擎里拿不到：
        //    "谁第一个登上城墙" —— Bannerlord 没有这个事件
        //    "扛旗兵" —— Bannerlord 根本没有扛旗兵的游戏机制
        //    "谁杀了哪个士兵" —— BattleSystem 内部数据不对外暴露
        //
        //  新体系（四类战功，人人可赚）：
        //    1. 斩将：敌方贵族/领主被击杀（HeroKilled）或其部队战败被俘（OnMapEventEnded 遍历 defeatedSide.Parties 的 leader）
        //       → 25 军功 + 勋 30（每个敌方领主计一次）
        //       原数值 40 太高但触发率不足 10%，现在降低但能稳定触发
        //
        //    2. 夺旗（攻城战功）：攻城战获胜，所有我方参战将领各拿一笔夺旗之功
        //       → Min(20, 歼敌数 / 4) 军功 + 勋 25
        //       攻城是攻坚战，人人都在杀敌夺地，旧逻辑只给主帅一人，极不合理
        //
        //    3. 先登（攻坚首波）：攻城战中，我方为攻方且玩家亲临/坐镇
        //       → 亲临 25 军功 / 坐镇 10 军功，+勋 30/15
        //       Bannerlord 没有"第一个登墙"事件，但攻城战攻方全员都是"先登将士"
        //       原来的逻辑只给前锋主帅，而且拿的是 winnerSide.LeaderParty——很多时候就是玩家本人，已经通过亲临指挥拿到了功，重复了
        //
        //    4. 破军：敌军被全歼（defeatedSide.TroopCount <= 0）
        //       → 40 军功 + 勋 50
        //       判定条件明确，所有参战将领都拿
        //
        //    人头（基本盘）：阵亡敌军均摊给参战将领，1/敌兵
        // ==================================================================

        private const int MeritHead = 1;
        private const int MeritSlayGeneral = 25;        // 斩将（击杀/俘虏敌方领主）
        private const int MeritCaptureBannerCap = 20;   // 夺旗（攻城战功，按歼敌折算，全员）
        private const int MeritFirstWallOnFoot = 25;     // 先登（玩家亲临攻坚）
        private const int MeritFirstWallRemote = 10;     // 先登（玩家坐镇攻坚）
        private const int MeritRoutArmy = 40;            // 破军
        private const int MeritLeadVictory = 20;         // 亲临指挥胜仗
        private const int MeritFieldCommandCap = 30;     // 坐镇指挥功上限（按歼敌折算）

        // 军勋（荣誉，独立于军功、只增不减）：亲临胜 +10 / 坐镇胜 +5 / 先登 +40 / 斩将 +50 / 夺旗 +60 / 破军 +80
        private static readonly int[] XunThresholds = { 0, 20, 50, 100, 180, 280, 400, 550, 750, 1000 };
        private static readonly string[] XunNames =
            { "白身", "忠毅校尉", "忠武副尉", "壮武校尉", "昭武副尉", "怀化校尉", "云麾副尉", "忠武将军", "辅国将军", "上柱国" };

        public override void RegisterEvents()
        {
            IA.Safe("RegisterEvents.System", () =>
            {
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
                CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, OnHeroKilled);
                CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(this, OnSiegeCompleted);
                // 注意：不再订阅 OnPlayerPartyKnockedOrKilledTroopEvent。
                // 该事件的语义是「我方队伍中的士兵被击倒或杀死」，给它加军功等于
                // 己方阵亡越多功越高（旧版确实如此）。歼敌数在 OnMapEventEnded 里
                // 用 defeatedSide.TroopCasualties 统计，方向正确且已计入坐镇军功。
                CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
                IA.Log("ImperialSystemBehavior events registered.");
            });
        }

        public override void SyncData(IDataStore dataStore)
        {
            // 状态存于角色百科元数据，随存档自动序列化。
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            // 存档已载入，此刻读玩家元数据才安全；早于此处的缓存会是空表。
            // 容器就绪（SyncData 已反序列化）后再做旧档迁移与清键，写入才算数。
            IAMetaBehavior.DataReady = true;
            IA.Safe("System.MigrateMeta", () => IA.MigrateLegacyMeta());
            IA.Safe("System.DropDraft", () => IA.DropLegacyDraftKeys(IA.Player));
            IA.Safe("System.MetaDiag", () =>
            {
                Dictionary<string, string> pm = IA.ReadMeta(IA.Player);
                IA.Log("SELFTEST meta: store=" + (IA.MetaStore != null ? IA.MetaStore.EntryCount.ToString() : "0") +
                       " player=" + (IA.MetaStore != null ? IA.MetaStore.CountFor("main_hero").ToString() : "0") +
                       " keys=" + pm.Count + " nrank=" + (IA.GetMeta(IA.Player, "nrank") ?? "-") +
                       " merit=" + (IA.GetMeta(IA.Player, "merit") ?? "-") +
                       " xun=" + (IA.GetMeta(IA.Player, "xun") ?? "-") +
                       " office=" + (IA.GetMeta(IA.Player, "office2") ?? "-"));
            });
            // 读档即裁超编军职：旧档可能已有数十人同任太尉，不能等日结才收敛。
            IA.Safe("System.TrimJunZhi", () =>
            {
                int n = IAJunZhi.TrimExcess();
                if (n > 0) IA.Log("session trim junzhi demoted=" + n);
            });
            IA.Safe("System.RegisterMenus", () =>
            {
                AddEntry(starter, "town");
                AddEntry(starter, "castle");
                AddEntry(starter, "village");
                // 御用天资已收进「内廷庶务」，不再占据点第一屏。

                // 帝国总览：一屏看清国情与待办，并直达各司（只读，不写任何状态）
                IAEmpire.Register(starter);

                // 鸿胪寺：议和 / 宣战 / 索贡 / 和亲 / 通商
                IAForeign.Register(starter);

                // 御前指引：最短上手路径
                IAGuide.Register(starter);

                // 六部部务：盐铁 / 清丈 / 修渠 / 筑城 / 牧监 / 军械 / 巡察 / 度牒 / 清案
                IABuWu.Register(starter);

                // 后宫：选秀 / 临幸 / 晋位 / 分娩 / 外戚 / 争宠 / 夺嫡
                IAHarem.Register(starter);

                // 师门：座师门生、钦点知贡举、拆党
                IAMendi.Register(starter);

                // 度支总账：收入支出并账
                IABudget.Register(starter);
                IADuty.Register(starter);

                // 御用天资：玩家一键满级 / 一键分配属性与专精
                starter.AddGameMenu("ia_power", "御用天资 · 一键满级与专精",
                    a => IAMenu.RefreshMenu("ia_power"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_power_status", () => IAPlayerPower.StatusText());
                starter.AddGameMenuOption("ia_power", "ia_power_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("power.noop", () => { }), false, 0, false, null);
                starter.AddGameMenuOption("ia_power", "ia_power_max", "一键满级",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("power.maxLevel", () => IAPlayerPower.MaxLevel()), false, 1, false, null);
                starter.AddGameMenuOption("ia_power", "ia_power_alloc", "一键分配天赋",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("power.allocate", () => IAPlayerPower.AllocateAll()), false, 2, false, null);
                starter.AddGameMenuOption("ia_power", "ia_power_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("power.leave", () => IAMenu.SettlementBack()), true, 99, false, null);

                starter.AddGameMenu("ia_rank", "军功爵位 · 文武百官",
                    a => IAMenu.Track("ia_rank"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                starter.AddGameMenuOption("ia_rank", "ia_rank_board", "军功榜与爵位",
                    IAMenu.Cond(() => true), IAMenu.Act("System.toBoard", () => IAMenu.Open("ia_rank_board")), false, 0, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_office", "文武百官任免",
                    IAMenu.Cond(() => true), IAMenu.Act("System.toOffice", () => IAMenu.Open("ia_office")), false, 1, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_promote", "拔擢士卒为将（赐名授爵）",
                    IAMenu.Cond(() => true), IAMenu.Act("System.toPromote", () => IAMenu.Open("ia_promote")), false, 2, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_grant", "按军功普升爵位",
                    IAMenu.Cond(() => true), IAMenu.Act("System.promoteAll", () => PromoteAllByMerit()), false, 3, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_junzhi", "军职除授（队将 → 太尉）",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("System.toJunZhi", () =>
                    {
                        // 进页先整顿超编：旧档若已有数十人同任太尉，进来就应看到真实员额。
                        int t = IAJunZhi.TrimExcess();
                        if (t > 0) IA.Notify("军职超编：裁撤降叙 " + t + " 员，以符员额。");
                        IAMenu.Open("ia_jz");
                    }), false, 4, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_roster", "百官总览",
                    IAMenu.Cond(() => true), IAMenu.Act("System.toRoster", () => IAMenu.Open("ia_roster")), false, 6, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_qjue", "爵位奏请",
                    IAMenu.Cond(() => IARanks.PetitionList().Count > 0),
                    IAMenu.Act("System.toQjue", () => { IAPick.SetPage("qjue", 0); IAMenu.Open("ia_qjue"); }), false, 7, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_equip", "颁赐装备",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("System.toEquip", () => IAMenu.Open("ia_equip")), false, 5, false, null);
                starter.AddGameMenuOption("ia_rank", "ia_rank_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("System.leave", () => IAMenu.SettlementBack()), true, 99, false, null);

                // 军功榜（只读展示前 8 名）
                starter.AddGameMenu("ia_rank_board", "军功榜",
                    a => IAMenu.RefreshMenu("ia_rank_board"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_board_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = RankedByMerit();
                        if (idx >= list.Count) return "";
                        Hero h = list[idx];
                        return (idx + 1) + ". " + NameOf(h) + " — " + RankNameOf(h) + " · " +
                               IAJunZhi.NameOf(h) + " · 勋 " + XunNameOf(h) +
                               " · 功 " + IA.GetInt(h, "merit") + " / 军勋 " + IA.GetInt(h, "xun");
                    });
                    starter.AddGameMenuOption("ia_rank_board", optId, " ",
                        IAMenu.Cond(() => idx < RankedByMerit().Count),
                        IAMenu.Act("board.noop", () => { }), false, i, false, null);
                }
                IAMenu.Text("ia_board_hint", () => RankedByMerit().Count == 0
                    ? "军功榜尚空：军功与军勋在战斗结算时累积——亲临指挥功高（胜+20/勋+10，斩将40/勋50），坐镇指挥按歼敌折算（上限40/勋+5）；先登30/勋40、夺旗50/勋60、破军60/勋80。"
                    : "");
                starter.AddGameMenuOption("ia_rank_board", "ia_board_hint", " ",
                    IAMenu.Cond(() => RankedByMerit().Count == 0),
                    IAMenu.Act("board.noop", () => { }), false, 20, false, null);
                starter.AddGameMenuOption("ia_rank_board", "ia_board_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("System.backRank1", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                // 文武百官任免：先看五职现任，再进入群臣名单择人
                starter.AddGameMenu("ia_office", "文武百官任免 · 随驾五职",
                    a => IAMenu.RefreshMenu("ia_office"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_office_status", () => OfficeStatusLine());
                starter.AddGameMenuOption("ia_office", "ia_office_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("office.noop", () => { }), false, 0, false, null);

                string[] offices = { "scout", "engineer", "surgeon", "quartermaster", "navigator" };
                string[] officeLabels = { "斥候（侦察）", "工兵（攻城）", "军医（疗伤）", "军需（后勤）", "向导（行军）" };
                for (int i = 0; i < offices.Length; i++)
                {
                    string office = offices[i];
                    string label = officeLabels[i];
                    string optId = "ia_office_" + office;
                    IAMenu.Text(optId, () =>
                    {
                        Hero cur = CurrentOfficeHolder(office);
                        return label + "：现任 " + (cur != null ? NameOf(cur) : "空缺") +
                               " ｜ 可择 " + OfficeCandidates(office).Count + " 人";
                    });
                    starter.AddGameMenuOption("ia_office", optId, " ",
                        IAMenu.Cond(() => IA.Player != null),
                        IAMenu.Act("office.open:" + office, () =>
                        {
                            Hero p = IA.Player;
                            if (p == null) return;
                            IA.SetMeta(p, "officepick", office);
                            IAPick.SetPage("officepick", 0);
                            IAMenu.Open("ia_office_pick");
                        }), false, 1 + i, false, null);
                }
                starter.AddGameMenuOption("ia_office", "ia_office_auto", "按能力自动分配文武百官",
                    IAMenu.Cond(() => true), IAMenu.Act("office.auto", () => AutoAssignOffices()), false, 10, false, null);
                starter.AddGameMenuOption("ia_office", "ia_office_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("System.backRank2", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                // 群臣名单（可切范围 / 翻页，列出归属标签与是否随驾）
                starter.AddGameMenu("ia_office_pick", "择群臣任命",
                    a => IAMenu.RefreshMenu("ia_office_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_op_scope", () =>
                {
                    string office = PickOffice();
                    string scope = IAPick.GetScope("officepick");
                    int total = OfficePickList(office).Count;
                    int page = IAPick.ClampPage(IAPick.GetPage("officepick"), total);
                    return "人选范围：" + IAPick.ScopeLabel(scope) +
                           "（点此切换为「" + IAPick.ScopeLabel(IAPick.NextScope(scope)) + "」）" +
                           " ｜ 共 " + total + " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(total) + " 页";
                });
                starter.AddGameMenuOption("ia_office_pick", "ia_op_scope", " ",
                    IAMenu.Cond(() => true),
                    IAMenu.ActPage("ia_office_pick", "office.scope", () =>
                    {
                        IAPick.SetScope("officepick", IAPick.NextScope(IAPick.GetScope("officepick")));
                        IAPick.SetPage("officepick", 0);
                        IAPick.Invalidate();
                    }), false, 8, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_op_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        string office = PickOffice();
                        List<Hero> list = OfficePickList(office);
                        int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        return IAPick.RelationTag(h, IA.Player) + "·" + NameOf(h) + " 任" + OfficeLabel(office) +
                               "（能力 " + OfficeScore(h, office) + " · " + ClanLabel(h) + "）" +
                               (ServeReady(h) ? " · 在麾下" : "");
                    });
                    starter.AddGameMenuOption("ia_office_pick", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            string office = PickOffice();
                            List<Hero> list = OfficePickList(office);
                            int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.Act("office.appoint:" + i, () =>
                        {
                            string office = PickOffice();
                            List<Hero> list = OfficePickList(office);
                            int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) AppointOfficeTo(office, list[at]);
                        }), false, i, false, null);
                }

                IAMenu.Text("ia_op_prev", () =>
                {
                    List<Hero> list = OfficePickList(PickOffice());
                    int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                starter.AddGameMenuOption("ia_office_pick", "ia_op_prev", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = OfficePickList(PickOffice());
                        return IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count) > 0;
                    }),
                    IAMenu.ActPage("ia_office_pick", "office.prev", () =>
                    {
                        int total = OfficePickList(PickOffice()).Count;
                        IAPick.SetPage("officepick", IAPick.ClampPage(IAPick.GetPage("officepick"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_op_next", () =>
                {
                    List<Hero> list = OfficePickList(PickOffice());
                    int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                starter.AddGameMenuOption("ia_office_pick", "ia_op_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = OfficePickList(PickOffice());
                        int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_office_pick", "office.next", () =>
                    {
                        int total = OfficePickList(PickOffice()).Count;
                        IAPick.SetPage("officepick", IAPick.ClampPage(IAPick.GetPage("officepick"), total) + 1);
                    }), false, 10, false, null);

                IAMenu.Text("ia_op_hint", () => OfficePickHint());
                starter.AddGameMenuOption("ia_office_pick", "ia_op_hint", " ",
                    IAMenu.Cond(() => OfficePickList(PickOffice()).Count == 0),
                    IAMenu.Act("office.pick.noop", () => { }), false, 20, false, null);
                starter.AddGameMenuOption("ia_office_pick", "ia_op_leave", "返回上一步（重选职位）",
                    IAMenu.Cond(() => true), IAMenu.Act("System.backOffice", () => IAMenu.Open("ia_office")), false, 99, false, null);

                // 拔擢士卒
                starter.AddGameMenu("ia_promote", "拔擢士卒为将 · 赐名授爵",
                    a => IAMenu.RefreshMenu("ia_promote"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_promote_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<TroopRosterElement> list = PromotableTroops();
                        if (idx >= list.Count) return "";
                        TroopRosterElement el = list[idx];
                        string nm = el.Character != null ? el.Character.Name.ToString() : "士卒";
                        return "赐名授爵：" + nm + "（军功 " + IA.GetInt(IA.Player, "draftmerit") + " / " + DraftMeritToPromote + "，每授一名耗 20）";
                    });
                    starter.AddGameMenuOption("ia_promote", optId, " ",
                        IAMenu.Cond(() => idx < PromotableTroops().Count),
                        IAMenu.Act("promote.consequence:" + i, () =>
                        {
                            List<TroopRosterElement> list = PromotableTroops();
                            if (idx < list.Count && list[idx].Character != null) PromoteTroopToHero(list[idx].Character);
                        }), false, i, false, null);
                }
                IAMenu.Text("ia_promote_hint", () => PromotableTroops().Count == 0
                    ? "暂无可拔擢的士卒：军功满 20 即可授名（每日 +3，亲临作战另有军功入账）；部队中所有普通士卒均可受赐。"
                    : "");
                starter.AddGameMenuOption("ia_promote", "ia_promote_hint", " ",
                    IAMenu.Cond(() => PromotableTroops().Count == 0),
                    IAMenu.Act("promote.noop", () => { }), false, 20, false, null);
                starter.AddGameMenuOption("ia_promote", "ia_promote_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("System.backRank3", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                // 百官总览：全员名册（官职 · 爵位 · 勋级），可翻页、可按文/武过滤。
                starter.AddGameMenu("ia_roster", "百官总览",
                    a => IAMenu.RefreshMenu("ia_roster"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_roster_stat", () =>
                {
                    List<Hero> list = RosterList();
                    int page = IAPick.ClampPage(IAPick.GetPage("roster"), list.Count);
                    return RosterFilterLabel() + " 共 " + list.Count + " 人 ｜ 第 " + (page + 1) + "/" + Math.Max(1, IAPick.PageCount(list.Count)) + " 页";
                });
                starter.AddGameMenuOption("ia_roster", "ia_roster_stat", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("roster.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_roster_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = RosterList();
                        int page = IAPick.ClampPage(IAPick.GetPage("roster"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        return RosterLine(at, list, RosterCollectPosts(IA.Player));
                    });
                    starter.AddGameMenuOption("ia_roster", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = RosterList();
                            int at = IAPick.ClampPage(IAPick.GetPage("roster"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("roster.noop:" + i, () => { }), false, 1 + i, false, null);
                }
                starter.AddGameMenuOption("ia_roster", "ia_roster_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("roster") > 0),
                    IAMenu.ActPage("ia_roster", "roster.prev", () =>
                    {
                        int total = RosterList().Count;
                        IAPick.SetPage("roster", IAPick.ClampPage(IAPick.GetPage("roster"), total) - 1);
                    }), false, 10, false, null);
                starter.AddGameMenuOption("ia_roster", "ia_roster_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = RosterList().Count;
                        return IAPick.ClampPage(IAPick.GetPage("roster"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_roster", "roster.next", () =>
                    {
                        int total = RosterList().Count;
                        IAPick.SetPage("roster", IAPick.ClampPage(IAPick.GetPage("roster"), total) + 1);
                    }), false, 11, false, null);
                IAMenu.Text("ia_roster_filter", () => "切换名单：" + RosterFilterLabel() + "（点击在 全部 / 文臣 / 武将 间轮换）");
                starter.AddGameMenuOption("ia_roster", "ia_roster_filter", " ",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("roster.filter", () =>
                    {
                        _rosterFilter = (_rosterFilter + 1) % 3;
                        IAPick.SetPage("roster", 0);
                        IAMenu.Reopen("ia_roster");
                    }), false, 12, false, null);
                starter.AddGameMenuOption("ia_roster", "ia_roster_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("System.backRank4", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                // 爵位奏请：文官政绩达标后由吏部奏请，皇帝在此亲裁准驳（文官不自动晋爵）。
                starter.AddGameMenu("ia_qjue", "爵位奏请 · 恭候亲裁",
                    a => IAMenu.RefreshMenu("ia_qjue"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_qjue_stat", () =>
                {
                    List<Hero> list = IARanks.PetitionList();
                    return "吏部奏请 " + list.Count + " 席：政绩及格之文官，准则落爵，驳则销奏（政绩再涨会重新奏请）。";
                });
                starter.AddGameMenuOption("ia_qjue", "ia_qjue_stat", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("qjue.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_qjue_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = IARanks.PetitionList();
                        int page = IAPick.ClampPage(IAPick.GetPage("qjue"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        int target = IARanks.LevelForMerit(IA.GetInt(h, "gov"));
                        return "准奏：晋 " + IARanks.Name(h) + "（现" + IARanks.RankNameOf(h) +
                               "，政绩 " + IA.GetInt(h, "gov") + "）为「" + IARanks.Names[target] + "」";
                    });
                    starter.AddGameMenuOption("ia_qjue", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = IARanks.PetitionList();
                            int at = IAPick.ClampPage(IAPick.GetPage("qjue"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("qjue.pick:" + i, () =>
                        {
                            List<Hero> list = IARanks.PetitionList();
                            int at = IAPick.ClampPage(IAPick.GetPage("qjue"), list.Count) * 8 + idx;
                            if (at < list.Count) IARanks.ApprovePetition(list[at]);
                            IAMenu.Reopen("ia_qjue");
                        }), false, 1 + i, false, null);
                }
                starter.AddGameMenuOption("ia_qjue", "ia_qjue_all", "全部准奏",
                    IAMenu.Cond(() => IARanks.PetitionList().Count > 0),
                    IAMenu.ActPage("ia_qjue", "qjue.all", () =>
                    {
                        int n = 0;
                        foreach (Hero h in IARanks.PetitionList())
                            IA.Safe("Qjue.ApproveAll", () => { if (IARanks.ApprovePetition(h)) n++; });
                        IA.Notify("亲裁毕：准奏晋爵 " + n + " 员。");
                    }), false, 10, false, null);
                starter.AddGameMenuOption("ia_qjue", "ia_qjue_reject", "全部驳回",
                    IAMenu.Cond(() => IARanks.PetitionList().Count > 0),
                    IAMenu.ActPage("ia_qjue", "qjue.reject", () =>
                    {
                        var list = IARanks.PetitionList();
                        foreach (Hero h in list) IARanks.RejectPetition(h);
                        IA.Notify("已驳回奏请 " + list.Count + " 席。");
                    }), false, 11, false, null);
                starter.AddGameMenuOption("ia_qjue", "ia_qjue_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("qjue") > 0),
                    IAMenu.ActPage("ia_qjue", "qjue.prev", () => IAPick.SetPage("qjue", IAPick.GetPage("qjue") - 1)), false, 12, false, null);
                starter.AddGameMenuOption("ia_qjue", "ia_qjue_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = IARanks.PetitionList().Count;
                        return IAPick.ClampPage(IAPick.GetPage("qjue"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_qjue", "qjue.next", () => IAPick.SetPage("qjue", IAPick.GetPage("qjue") + 1)), false, 13, false, null);
                starter.AddGameMenuOption("ia_qjue", "ia_qjue_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("System.backRank5", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                IA.Log("System menus registered: ia_rank / ia_rank_board / ia_roster / ia_office / ia_promote");

                // 军职除授 + 颁赐装备（各自带子菜单）
                IAJunZhi.Register(starter);
                IAEquip.Register(starter);

                IA.Safe("System.SelfTest", () =>
                {
                    IA.Log("SELFTEST system: pool=" + OfficePool().Count +
                           " scout=" + OfficeCandidates("scout").Count +
                           " engineer=" + OfficeCandidates("engineer").Count +
                           " topScout=" + (OfficeCandidates("scout").Count > 0 ? NameOf(OfficeCandidates("scout")[0]) : "-"));
                    IA.Log("SELFTEST office-status: " + OfficeStatusLine());
                    IA.Safe("System.SelfTest.Scopes", () =>
                    {
                        string old = IAPick.GetScope("officepick");
                        string line = "";
                        foreach (string sc in IAPick.Scopes)
                        {
                            IAPick.SetScope("officepick", sc);
                            IAPick.Invalidate();
                            line += " " + sc + "=" + OfficePickList("scout").Count;
                        }
                        IAPick.SetScope("officepick", old);
                        IAPick.Invalidate();
                        IA.Log("SELFTEST system-scopes:" + line);
                    });
                });
            });
        }

        private void AddEntry(CampaignGameStarter s, string menuId)
        {
            IA.Safe("System.AddEntry:" + menuId, () =>
            {
                if (s.GetPresumedGameMenu(menuId) == null) return;
                // 总览放在据点第一屏最前面：缺官、欠俸、有灾、有奏折压着，一眼就能看见。
                s.AddGameMenuOption(menuId, "ia_empire_entry", "帝国总览（国情 · 待办）",
                    IAMenu.Cond(() => IA.Player != null && IA.Player.Clan != null),
                    IAMenu.Act("System.openEmpire", () => IAMenu.Open(IAEmpire.MenuId)), false, 1, false, null);
                s.AddGameMenuOption(menuId, "ia_rank_entry", "军功爵位",
                    IAMenu.Cond(() => IA.Player != null && IA.Player.Clan != null),
                    IAMenu.Act("System.openRank", () => IAMenu.Open("ia_rank")), false, 2, false, null);
            });
        }

        private void AddPowerEntry(CampaignGameStarter s, string menuId)
        {
            IA.Safe("System.AddPowerEntry:" + menuId, () =>
            {
                if (s.GetPresumedGameMenu(menuId) == null) return;
                s.AddGameMenuOption(menuId, "ia_power_entry", "御用天资",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("System.openPower", () => IAMenu.Open("ia_power")), false, 17, false, null);
            });
        }

        // ==================================================================
        // 军功体系重写（按 Bannerlord 实际可触发的事件设计）
        // ==================================================================

        private void OnMapEventEnded(MapEvent mapEvent)
        {
            IA.Safe("System.OnMapEventEnded", () =>
            {
                if (mapEvent == null || !mapEvent.HasWinner) return;
                Hero p = IA.Player;
                if (p == null || p.Clan == null || p.Clan.Kingdom == null) return;

                BattleSideEnum playerSide = mapEvent.PlayerSide;
                if (playerSide != mapEvent.WinningSide) return;   // 只有胜仗计军功
                if (mapEvent.AttackerSide == null || mapEvent.DefenderSide == null) return;

                MapEventSide winnerSide = mapEvent.WinningSide == BattleSideEnum.Attacker ? mapEvent.AttackerSide : mapEvent.DefenderSide;
                MapEventSide defeatedSide = mapEvent.DefeatedSide == BattleSideEnum.Attacker ? mapEvent.AttackerSide : mapEvent.DefenderSide;
                if (winnerSide == null || defeatedSide == null) return;

                // 我方参战将领（含玩家本人）
                var leaders = new List<Hero>();
                IA.Safe("CollectLeaders", () =>
                {
                    foreach (var pb in winnerSide.Parties)
                    {
                        var mp = pb != null && pb.Party != null ? pb.Party.MobileParty : null;
                        Hero leader = mp != null ? mp.LeaderHero : null;
                        if (leader == null) continue;
                        if (leader.Clan == null || leader.Clan.Kingdom != p.Clan.Kingdom) continue;
                        if (!leaders.Contains(leader)) leaders.Add(leader);
                    }
                });
                if (leaders.Count == 0) return;

                int enemyDead = 0;
                int enemyInitialCount = 0;
                IA.Safe("CountDead", () =>
                {
                    enemyDead = Math.Max(0, defeatedSide.TroopCasualties);
                    enemyInitialCount = Math.Max(0, defeatedSide.TroopCount + defeatedSide.TroopCasualties);
                });
                // IsPlayerSimulation == true 为坐镇模拟，false 为亲临战斗。全函数共用。
                bool simulated = mapEvent.IsPlayerSimulation;

                // ==============================================================
                // 人头（基本盘）：阵亡敌军均摊给参战将领，每人 1/敌兵
                // ==============================================================
                int share = enemyDead / leaders.Count;
                if (share > 0)
                    foreach (Hero h in leaders) AddMerit(h, share, false, "斩敌" + share);

                // ==============================================================
                // 斩将：敌方贵族/领主战败被俘
                //   遍历 defeatedSide.Parties，收集每个 party 的 leader hero。
                //   引擎没有"谁杀了谁"的粒度事件，但战败方领主的部队已被击溃，
                //   领主本人无论战死/被俘/溃逃都算我方战功。
                //   为避免重复，先收集战败方所有 party leader 的 StringId 集合。
                // ==============================================================
                int slayCount = 0;
                var slainHeroIds = new HashSet<string>();
                IA.Safe("CollectSlainLeaders", () =>
                {
                    foreach (var pb in defeatedSide.Parties)
                    {
                        var mp = pb != null && pb.Party != null ? pb.Party.MobileParty : null;
                        Hero leader = mp != null ? mp.LeaderHero : null;
                        if (leader == null) continue;
                        // 排除玩家本人（内战时可能出现）
                        if (leader == p) continue;
                        // 必须是敌方（有 Clan 且 Clan.Kingdom 不同）
                        if (leader.Clan == null || leader.Clan.Kingdom == null) continue;
                        if (leader.Clan.Kingdom == p.Clan.Kingdom) continue;
                        string id = leader.StringId;
                        if (string.IsNullOrEmpty(id) || slainHeroIds.Contains(id)) continue;
                        slainHeroIds.Add(id);
                        slayCount++;
                    }
                });
                if (slayCount > 0)
                {
                    // 每个我方参战将领按斩将数计功：一人斩多将就多拿功
                    // 但避免一次拿太多造成通胀，设置上限（每个将领最多拿 5 个敌方领主的功）
                    int perGeneral = Math.Min(5, slayCount);
                    foreach (Hero h in leaders)
                    {
                        // 通知只弹一次，每个将领拿到 ≥2 个敌方领主功时弹
                        bool notify = h == p || perGeneral >= 2;
                        AddMerit(h, MeritSlayGeneral * perGeneral, notify, "斩将（破 " + slayCount + " 位敌方领主）");
                        if (h == p || h.Clan == p.Clan) AddXun(h, 30 * perGeneral, false, "斩将");
                    }
                }

                // ==============================================================
                // 夺旗（攻城战功）：攻城战获胜，所有参战将领都拿一笔夺旗之功
                //   攻城是攻坚战，人人都在杀敌夺地，旧逻辑只给主帅一人（OnSiegeCompleted）
                //   极不合理，且已删除那边的逻辑。
                // ==============================================================
                if (mapEvent.IsSiegeAssault && playerSide == BattleSideEnum.Attacker)
                {
                    int bannerMerit = Math.Min(MeritCaptureBannerCap, enemyDead / 4);
                    if (bannerMerit > 0)
                    {
                        foreach (Hero h in leaders)
                        {
                            AddMerit(h, bannerMerit, h == p, "夺旗（攻城战功）");
                            if (h == p || h.Clan == p.Clan) AddXun(h, 25, false, "夺旗");
                        }
                    }
                }

                // ==============================================================
                // 先登（攻坚首波）：攻城战我方为攻方
                //   Bannerlord 没有"第一个登墙"事件，但攻城战攻方全员都是先登将士。
                //   玩家亲临 → 全员拿满额；玩家坐镇 → 全员拿减半。
                //   敌军初始兵力越多（城防越厚），越算"攻坚"。
                // ==============================================================
                if (mapEvent.IsSiegeAssault && playerSide == BattleSideEnum.Attacker)
                {
                    int firstWallMerit = simulated ? MeritFirstWallRemote : MeritFirstWallOnFoot;
                    int firstWallXun = simulated ? 15 : 30;
                    // 敌军守备规模系数：守军 > 100 算坚固城池，先登之功加成
                    int siegeScale = Math.Max(1, Math.Min(3, enemyInitialCount / 100));
                    firstWallMerit *= siegeScale;
                    firstWallXun *= siegeScale;

                    foreach (Hero h in leaders)
                    {
                        AddMerit(h, firstWallMerit, h == p,
                            simulated ? "先登（坐镇攻坚）" : "先登（首波入城）");
                        if (h == p || h.Clan == p.Clan) AddXun(h, firstWallXun, false, "先登");
                    }
                }

                // ==============================================================
                // 破军：敌军被全歼（战后无敌方成建制部队）
                // ==============================================================
                bool rout = false;
                IA.Safe("CheckRout", () => { rout = defeatedSide.TroopCount <= 0; });
                if (rout)
                {
                    foreach (Hero h in leaders)
                    {
                        AddMerit(h, MeritRoutArmy, h == p, "破军");
                        if (h == p || h.Clan == p.Clan) AddXun(h, 50, false, "破军");
                    }
                }

                // ==============================================================
                // 亲临 / 坐镇指挥
                // ==============================================================
                bool playerLed = leaders.Contains(p);
                if (playerLed && simulated)
                {
                    int cmd = Math.Min(MeritFieldCommandCap, enemyDead / 4);
                    if (cmd > 0) AddMerit(p, cmd, true, "坐镇指挥");
                    AddXun(p, 5, false, "坐镇胜");
                }
                else if (playerLed && !simulated)
                {
                    AddMerit(p, MeritLeadVictory, true, "亲临指挥");
                    AddXun(p, 10, false, "亲临大捷");
                }

                IA.Log("Battle won: heads=" + enemyDead + " enemyInitial=" + enemyInitialCount +
                       " rout=" + rout + " siege=" + mapEvent.IsSiegeAssault +
                       " slayLeaders=" + slayCount + " sim=" + simulated +
                       " -> " + leaders.Count + " friendly leaders.");
            });
        }

        private void OnSiegeCompleted(Settlement siegeSettlement, MobileParty attackerParty, bool isWin, MapEvent.BattleTypes battleType)
        {
            IA.Safe("System.OnSiegeCompleted", () =>
            {
                if (siegeSettlement == null || !isWin) return;
                Hero p = IA.Player;
                if (p == null || p.Clan == null || p.Clan.Kingdom == null) return;

                // 夺旗 + 先登军功已统一归入 OnMapEventEnded（攻城战获胜时所有参战将领各拿），
                // 这里只记日志不再发军功，避免重复结算。
                if (siegeSettlement.MapFaction == p.Clan.Kingdom)
                {
                    IA.Log("Siege completed: captured " + siegeSettlement.Name + " by " +
                           (attackerParty != null && attackerParty.LeaderHero != null
                                ? attackerParty.LeaderHero.Name.ToString()
                                : "?"));
                }
            });
        }

        private void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail, bool showNotification)
        {
            IA.Safe("System.OnHeroKilled", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null || victim == null || killer == null || killer == victim) return;

                // 真斩将（战场击杀敌方英雄）：Bannerlord 里英雄在战场上多数是被俘而非被杀，
                // 所以这个事件触发率极低。一旦触发，说明有人真在战场上亲手杀死敌方英雄，
                // 比 OnMapEventEnded 里"击溃敌方领主部队"更加硬核，额外给一份军功与勋。
                // 注：OnMapEventEnded 里已经统计了"击溃敌方领主"的斩将之功，这里是叠加奖励。
                bool killerFriendly = killer == p ||
                    (killer.Clan != null && killer.Clan == p.Clan) ||
                    (killer.Clan != null && killer.Clan.Kingdom != null && p.Clan.Kingdom != null && killer.Clan.Kingdom == p.Clan.Kingdom);
                bool victimHostile = victim.Clan != null && victim.Clan.Kingdom != null &&
                    p.Clan.Kingdom != null && victim.Clan.Kingdom != p.Clan.Kingdom;
                if (killerFriendly && victimHostile)
                {
                    AddMerit(killer, MeritSlayGeneral, true, "斩将（战场击杀）");
                    AddXun(killer, 40, false, "斩将");
                    IA.Log("HeroKilled: " + (killer.Name?.ToString() ?? "?") + " slew " + (victim.Name?.ToString() ?? "?"));
                }
            });
        }

        private void OnPlayerPartyKill(CharacterObject strikedTroop)
        {
            IA.Safe("System.OnPlayerPartyKill", () =>
            {
                Hero p = IA.Player;
                if (p == null || strikedTroop == null) return;
                // 人头：玩家部队每击杀一名敌兵记 1 军功
                AddMerit(p, MeritHead, false);
            });
        }

        private static void AddMerit(Hero h, int amount, bool notify, string label = null)
        {
            IA.Safe("System.AddMerit", () =>
            {
                if (h == null || amount <= 0) return;
                int cur = IA.GetInt(h, "merit");
                int next = cur + amount;
                IA.SetInt(h, "merit", next);
                if (notify) IA.Notify(label != null ? NameOf(h) + " " + label + "，军功 +" + amount : NameOf(h) + " 军功 +" + amount);
                // 军功达标即可升爵
                TryPromoteRank(h);
            });
        }

        // ==================================================================
        // 军勋：战功荣誉，独立于军功，只增不减；勋级晋升自动叙勋。
        // ==================================================================

        private static int XunTierOf(int xun)
        {
            int tier = 0;
            for (int i = XunThresholds.Length - 1; i >= 0; i--)
                if (xun >= XunThresholds[i]) { tier = i; break; }
            return tier;
        }

        internal static string XunNameOf(Hero h)
        {
            return IA.Safe("System.XunNameOf", () =>
            {
                if (h == null) return "白身";
                return XunNames[XunTierOf(IA.GetInt(h, "xun"))];
            }, "白身");
        }

        /// <summary>勋级（0=白身 … 9=上柱国）。爵不逾勋：武官爵位升迁以此封顶。</summary>
        internal static int XunLevelOf(Hero h)
        {
            return IA.Safe("System.XunLevelOf", () => h != null ? XunTierOf(IA.GetInt(h, "xun")) : 0, 0);
        }

        private static void AddXun(Hero h, int amount, bool notify, string label = null)
        {
            IA.Safe("System.AddXun", () =>
            {
                if (h == null || amount <= 0) return;
                int oldTier = XunTierOf(IA.GetInt(h, "xun"));
                IA.SetInt(h, "xun", IA.GetInt(h, "xun") + amount);
                int newTier = XunTierOf(IA.GetInt(h, "xun"));
                if (newTier > oldTier)
                {
                    IA.Notify(IARanks.Name(h) + " 叙勋晋为「" + XunNames[newTier] + "」（军勋 " + IA.GetInt(h, "xun") + "）");
                    IA.Log("Xun tier up: " + IARanks.Name(h) + " -> " + XunNames[newTier] + " (xun " + IA.GetInt(h, "xun") + ")");
                    // 勋级是全军的面子：本人部队士气小涨（有 try 保护，失败不影响）。
                    try { if (h.PartyBelongedTo != null) h.PartyBelongedTo.RecentEventsMorale += 2f; } catch { }
                }
                else if (notify)
                    IA.Notify(label != null ? IARanks.Name(h) + " " + label + "，军勋 +" + amount : IARanks.Name(h) + " 军勋 +" + amount);
            });
        }

        private static void TryPromoteRank(Hero h)
        {
            IA.Safe("System.TryPromoteRank", () =>
            {
                if (h == null) return;
                int oldRank = IARanks.LevelOf(h);
                if (IARanks.TryPromote(h, true) && IA.Player != null && h != IA.Player)
                {
                    IA.Rel(h, Math.Max(1, IARanks.LevelOf(h) - oldRank));
                }
            });
        }

        private static string RankNameOf(Hero h)
        {
            return IARanks.RankNameOf(h);
        }

        private void PromoteAllByMerit()
        {
            IA.Safe("System.PromoteAllByMerit", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int count = 0;
                foreach (Hero h in EligibleHeroes())
                    IA.Safe("System.PromoteOne", () => { if (IARanks.TryPromote(h, false)) count++; });
                IA.Notify("按军功普升爵位完成，共晋升 " + count + " 人。");
            });
        }

        // ==================================================================
        // 每日：士卒潜伏军功 / 文官武将谋士自动任命 / 爵位维持
        // ==================================================================

        private void OnDailyTick()
        {
            IA.Safe("System.OnDailyTick", () =>
            {
                if (!IATick.OncePerDay("system.daily")) return;
                Hero p = IA.Player;
                if (p == null) return;
                AccrueDraftMerit(p);
                // 军功按军职逐日累积：在军者点卯计功，功到自动叙职、够格自动晋爵。
                IAJunZhi.AccrueDaily();
                AutoAssignOffices(true);   // 每日静默补缺，不刷屏
            });
        }

        private static void AccrueDraftMerit(Hero p)
        {
            IA.Safe("System.AccrueDraftMerit", () =>
            {
                MobileParty party = p.PartyBelongedTo;
                if (party == null || party.MemberRoster == null) return;
                var roster = party.MemberRoster.GetTroopRoster();
                if (roster == null) return;
                // 只记一条总功勋：过去按兵种各记一条，玩家元数据里会积上百个键，
                // 百科人物页会被这些键值撑满（v2.1 起改为单一 draftmerit）。
                int cur = IA.GetInt(p, "draftmerit");
                if (cur < DraftMeritPoolCap)
                    IA.SetInt(p, "draftmerit", Math.Min(DraftMeritPoolCap, cur + DraftMeritPerDay));
            });
        }

        private static List<TroopRosterElement> PromotableTroops()
        {
            return IA.Safe("System.PromotableTroops", () =>
            {
                var result = new List<TroopRosterElement>();
                Hero p = IA.Player;
                if (p == null || p.PartyBelongedTo == null || p.PartyBelongedTo.MemberRoster == null) return result;
                if (IA.GetInt(p, "draftmerit") < DraftMeritToPromote) return result;
                var roster = p.PartyBelongedTo.MemberRoster.GetTroopRoster();
                if (roster == null) return result;

                // 所有普通士卒均可受赐名授爵（按资历深浅排序，君主自选擢谁）。
                foreach (var el in roster)
                {
                    if (el.Character == null || el.Character.IsHero || el.Number <= 0) continue;
                    result.Add(el);
                }
                result.Sort((a, b) => (b.Character != null ? b.Character.Level : 0).CompareTo(a.Character != null ? a.Character.Level : 0));
                return result;
            }, new List<TroopRosterElement>());
        }

        private static void PromoteTroopToHero(CharacterObject troop)
        {
            IA.Safe("System.PromoteTroopToHero", () =>
            {
                Hero p = IA.Player;
                if (p == null || troop == null || p.Clan == null) return;

                string id = "ia_draft_" + SafeId(troop.StringId) + "_" + MBRandom.RandomInt(100000);
                Hero hero = null;
                bool created = false;
                try
                {
                    CharacterObject template = CharacterObject.CreateFrom(troop, null);
                    created = HeroCreator.CreateBasicHero(id, template, out hero, true);
                }
                catch { created = false; }
                if (!created || hero == null)
                {
                    IA.Log("PromoteTroopToHero: CreateBasicHero failed for " + troop.StringId);
                    return;
                }

                string full = IA.RandomChineseName();
                IAHeroNames.Stamp(hero, full);   // 命名 + 名册同步 + cn 标志
                // 行伍擢升者为帝党门客：只入伙伴名册，不编入家族；其部队照常领，但不在大地图张扬。
                try { AddCompanionAction.Apply(p.Clan, hero); } catch { }
                IAClan.MarkChenzi(hero);   // 2026-12-13：行伍擢升者是臣子，不是酒馆伙伴
                try { hero.AddPower(20f); } catch { }
                IA.SetInt(hero, "merit", DraftMeritToPromote);
                IA.SetInt(hero, "nrank", 1);   // 授名即特旨超授开国男：白身之将无以统众
                IA.SetMeta(hero, "nrv", "2");   // 直接写爵位时补版本标记，避免下次 LevelOf 再触发折算
                IA.SetFlag(hero, "promoted", true);

                // 从队伍中减去一名该士兵，避免重复计数
                IA.Safe("System.PromoteRemoveTroop", () =>
                {
                    var mr = p.PartyBelongedTo != null ? p.PartyBelongedTo.MemberRoster : null;
                    if (mr != null) mr.AddToCounts(troop, -1, false, 0, 0, true, -1);
                });

                // 每授一名消耗 20 军功；余功保留，可继续授下一名。
                IA.SetInt(p, "draftmerit", Math.Max(0, IA.GetInt(p, "draftmerit") - DraftMeritToPromote));
                IA.Notify("「" + full + "」自士卒擢升为将，赐爵「" + RankNameOf(hero) + "」（耗军功 " + DraftMeritToPromote + "，余 " + IA.GetInt(p, "draftmerit") + "）。");
                IA.Log("Promoted troop to hero: " + full + " from " + troop.StringId);
            });
        }

        // ==================================================================
        // 文官武将谋士
        // ==================================================================

        private static List<Hero> EligibleHeroes()
        {
            return IA.Safe("System.EligibleHeroes", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return list;
                foreach (Hero h in p.Clan.Heroes)
                    if (IA.IsAliveAndActive(h)) list.Add(h);
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h.Clan == null || h.Clan.Kingdom == null) continue;
                    if (p.Clan.Kingdom != null && h.Clan.Kingdom == p.Clan.Kingdom && IA.IsAliveAndActive(h))
                        if (!list.Contains(h)) list.Add(h);
                }
                return list;
            }, new List<Hero>());
        }

        private static List<Hero> RankedByMerit()
        {
            var list = EligibleHeroes();
            list.Sort((a, b) => IA.GetInt(b, "merit").CompareTo(IA.GetInt(a, "merit")));
            return list;
        }

        // 职位对应的能力评分
        private static int OfficeScore(Hero h, string office)
        {
            return IA.Safe("System.OfficeScore", () =>
            {
                if (h == null) return 0;
                SkillObject skill = null;
                switch (office)
                {
                    case "scout": skill = DefaultSkills.Scouting; break;
                    case "engineer": skill = DefaultSkills.Engineering; break;
                    case "surgeon": skill = DefaultSkills.Medicine; break;
                    case "quartermaster": skill = DefaultSkills.Steward; break;
                    case "navigator": skill = DefaultSkills.Riding; break;
                }
                int score = skill != null ? h.GetSkillValue(skill) : 0;
                // 五种五职各有侧重：
                //   斥候/向导 → 更重机动性（统御）
                //   工兵/军需/医官 → 更重谋略（智力）
                // 军功保底：无专门经验时看在军中的实际表现
                bool strategic = office == "scout" || office == "navigator";
                SkillObject bonusSkill = strategic ? DefaultSkills.Leadership : DefaultSkills.Trade;
                score += bonusSkill != null ? (h.GetSkillValue(bonusSkill) / 3) : 0;
                score += IA.GetInt(h, "merit") / 20;
                return score;
            }, 0);
        }

        // ==================================================================
        // 百官总览：全部文臣武将的官职与爵位一览（可翻页、可按文/武过滤）
        // ==================================================================

        private static int _rosterFilter = 0;   // 0=全部 1=文臣 2=武将

        /// <summary>读档/开档重置静态会话状态：过滤器属会话性质，不得跨存档污染。</summary>
        internal static void ResetSessionState()
        {
            _rosterFilter = 0;
        }

        private static readonly string[] RosterSsKeys = { "zhongshu", "menxia", "shangshu", "shoufu", "yushi" };
        private static readonly string[] RosterSsNames = { "中书令", "门下侍中", "尚书令", "内阁首辅", "御史大夫" };
        private static readonly string[] RosterBuKeys = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };
        private static readonly string[] RosterBuNames = { "吏部尚书", "户部尚书", "礼部尚书", "兵部尚书", "刑部尚书", "工部尚书" };

        private static Hero RosterHolderOf(string key)
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string id = IA.GetMeta(p, key);
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        /// <summary>收集所有人的在任官职（一次遍历全部职位键，避免逐人反查）。</summary>
        private static Dictionary<Hero, List<string>> RosterCollectPosts(Hero p)
        {
            var map = new Dictionary<Hero, List<string>>();
            IA.Safe("Roster.CollectPosts", () =>
            {
                Action<Hero, string> add = (h, t) =>
                {
                    if (h == null || t == null) return;
                    List<string> l;
                    if (!map.TryGetValue(h, out l)) { l = new List<string>(); map[h] = l; }
                    l.Add(t);
                };
                for (int i = 0; i < RosterSsKeys.Length; i++)
                    add(IAInstitutionBehavior.PostHolderOf(RosterSsKeys[i]), RosterSsNames[i]);
                for (int i = 0; i < RosterBuKeys.Length; i++)
                    add(RosterHolderOf("bu_" + RosterBuKeys[i]), RosterBuNames[i]);
                for (int i = 0; i < RosterBuKeys.Length; i++)
                    add(RosterHolderOf("buz_" + RosterBuKeys[i]), RosterBuNames[i].Substring(0, 2) + "侍郎");
                for (int i = 0; i < 4; i++)
                    add(RosterHolderOf("post_daxue" + i), "大学士");

                // 三师九卿（太师太傅太保 · 九寺监）
                IASanGong.AddRosterEntries(add);

                // 节度使（含属官）与锦衣卫指挥使
                IAKaoCheng.AddRosterEntries(add);

                string[] off = { "scout", "engineer", "surgeon", "quartermaster", "navigator" };
                string[] offN = { "随军斥候", "随军工匠", "随军医士", "随军辎重", "随军向导" };
                for (int i = 0; i < off.Length; i++)
                    add(CurrentOfficeHolder(off[i]), offN[i]);
            });
            return map;
        }

        /// <summary>文武判定：有文职或进士出身 → 文臣；否则一律归武（领兵者皆武）。</summary>
        private static bool RosterIsCivil(Hero h, Dictionary<Hero, List<string>> map)
        {
            if (IA.HasFlag(h, "jinshi")) return true;
            List<string> posts;
            if (map.TryGetValue(h, out posts) && posts != null)
                foreach (string t in posts)
                    if (t != "随军斥候" && t != "随军工匠" && t != "随军医士" && t != "随军辎重" && t != "随军向导")
                        return true;
            return false;
        }

        private static List<Hero> RosterList()
        {
            return IA.Safe("Roster.List", () =>
            {
                Hero p = IA.Player;
                if (p == null) return new List<Hero>();
                Dictionary<Hero, List<string>> map = RosterCollectPosts(p);

                var list = new List<Hero>();
                foreach (var kv in map)
                    if (kv.Key != null && kv.Key != p && IA.IsAliveAndActive(kv.Key) && !list.Contains(kv.Key))
                        list.Add(kv.Key);
                foreach (Hero h in OfficePool())
                    if (h != null && h != p && !list.Contains(h)) list.Add(h);
                foreach (Hero h in IARanks.NobleHolders(p))
                    if (h != null && h != p && IA.IsAliveAndActive(h) && !list.Contains(h)) list.Add(h);

                if (_rosterFilter == 1) list.RemoveAll(h => !RosterIsCivil(h, map));
                else if (_rosterFilter == 2) list.RemoveAll(h => RosterIsCivil(h, map));

                // 爵位高者在前，同爵看官职多寡，再看军功。
                list.Sort((a, b) =>
                {
                    int d = IARanks.LevelOf(b) - IARanks.LevelOf(a);
                    if (d != 0) return d;
                    List<string> pa, pb;
                    int ca = map.TryGetValue(a, out pa) && pa != null ? pa.Count : 0;
                    int cb = map.TryGetValue(b, out pb) && pb != null ? pb.Count : 0;
                    d = cb - ca;
                    if (d != 0) return d;
                    return IA.GetInt(b, "merit") - IA.GetInt(a, "merit");
                });
                return list;
            }, new List<Hero>());
        }

        private static string RosterLine(int idx, List<Hero> list, Dictionary<Hero, List<string>> map)
        {
            Hero h = list[idx];
            var sb = new System.Text.StringBuilder();
            sb.Append(idx + 1).Append(". ").Append(NameOf(h)).Append(" — ").Append(RankNameOf(h))
              .Append(" · 勋").Append(XunNameOf(h));
            List<string> posts;
            if (map.TryGetValue(h, out posts) && posts != null && posts.Count > 0)
                sb.Append(" · ").Append(string.Join("、", posts.ToArray()));
            int jz = 0;
            IA.Safe("Roster.JunZhi", () => { jz = IAJunZhi.LevelOf(h); });
            if (jz > 0) sb.Append(" · ").Append(IAJunZhi.NameOf(h));
            string fief = IARanks.FiefOfName(h);
            if (!string.IsNullOrEmpty(fief)) sb.Append(" · 实封 ").Append(fief);
            return sb.ToString();
        }

        private static string RosterFilterLabel()
        {
            return _rosterFilter == 0 ? "全部百官" : _rosterFilter == 1 ? "文臣" : "武将";
        }

        // ------------------------------------------------------------------
        // 群臣名单与任官
        // ------------------------------------------------------------------

        /// <summary>群臣：本族、伙伴、以及本国所有成年贵族（不只家族族长）。</summary>
        private static List<Hero> OfficePool()
        {
            return IAPick.Cached("pool|office", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return list;
                if (p.Clan != null)
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                }
                Kingdom k = IA.PlayerKingdom;
                if (k != null)
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                        if (h.Clan == null || h.Clan.Kingdom != k) continue;
                        if (h.Age < 16f) continue;
                        if (!list.Contains(h)) list.Add(h);
                    }
                }
                return list;
            });
        }

        private static List<Hero> OfficeCandidates(string office)
        {
            return IAPick.Cached("office|all|" + office, () =>
            {
                var list = OfficePool();
                list.Sort((a, b) => OfficeScore(b, office).CompareTo(OfficeScore(a, office)));
                return list;
            });
        }

        /// <summary>按「人选范围」筛选后的名单（五职界面真正展示的）。</summary>
        private static List<Hero> OfficePickList(string office)
        {
            string scope = IAPick.GetScope("officepick");
            return IAPick.Cached("office|pick|" + office + "|" + scope, () =>
                IAPick.Filter(OfficeCandidates(office), scope, IA.Player));
        }

        private static string PickOffice()
        {
            Hero p = IA.Player;
            if (p == null) return "";
            string v = IA.GetMeta(p, "officepick");
            return string.IsNullOrEmpty(v) ? "scout" : v;
        }

        private static Hero CurrentOfficeHolder(string office)
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string id = IA.GetMeta(p, "office_" + office);
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        private static bool ServeReady(Hero h)
        {
            Hero p = IA.Player;
            return h != null && p != null && p.PartyBelongedTo != null &&
                   h.PartyBelongedTo == p.PartyBelongedTo;
        }

        private static string ClanLabel(Hero h)
        {
            if (h == null) return "";
            try
            {
                if (h.Clan != null && h.Clan.Name != null) return h.Clan.Name.ToString();
            }
            catch { }
            return "在野";
        }

        private static string OfficeStatusLine()
        {
            // 注意：游戏菜单的选项文字**不换行**，过长会被截断并压住下一行（截图里
            // 「五职现状 —— 斥候（侦察）：现任 安德洛斯 工…」就是这么来的）。
            // 所以这里只留一句极短的总览，具体每职的现任与可选人数放到下面各自的行里。
            int have = 0;
            string[] offices = { "scout", "engineer", "surgeon", "quartermaster", "navigator" };
            foreach (string o in offices) if (CurrentOfficeHolder(o) != null) have++;
            return "五职已授 " + have + "/5 ｜ 点下列各职更换";
        }

        /// <summary>可选人数按归属拆分：本族 / 伙伴 / 军中，便于确认自家人在名单内。</summary>
        private static string OfficePoolBreakdown()
        {
            return IA.Safe("System.OfficePoolBreakdown", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                int clan = 0, comp = 0, army = 0, total = 0;
                foreach (Hero h in OfficePool())
                {
                    string tag = IAPick.RelationTag(h, p);
                    total++;
                    if (tag == "族") clan++;
                    else if (tag == "伴") comp++;
                    else if (tag == "军") army++;
                }
                return " ｜ 可选：本族 " + clan + " · 伙伴 " + comp + " · 军中 " + army + " · 合计 " + total;
            }, "");
        }

        private static string OfficePickHint()
        {
            if (OfficePickList(PickOffice()).Count > 0) return "";
            string scope = IAPick.GetScope("officepick");
            if (scope != "all")
                return "「" + IAPick.ScopeLabel(scope) + "」中暂无可任之人。点上方「人选范围」切回「全体」，或先招揽伙伴。";
            return IA.PlayerKingdom == null
                ? "尚无王国，只能从本族与伙伴中择人。"
                : "暂无可任之人：需本族成年成员、伙伴或本国贵族。";
        }

        private static void AppointOfficeTo(string office, Hero h)
        {
            IA.Safe("System.AppointOfficeTo", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                if (!IA.IsAliveAndActive(h)) { IA.Notify("此人已不在人世。"); return; }

                IA.SetMeta(p, "office_" + office, h.StringId ?? "");
                IA.SetMeta(h, "courtpostlabel", OfficeLabel(office));
                // 手动任命 → 打标记，防止每日 AutoAssignOffices 静默覆盖。
                IA.SetMeta(p, "office_manual_" + office, "1");
                IAPick.Invalidate();

                bool applied = false;
                MobileParty party = p.PartyBelongedTo;
                if (party != null && ServeReady(h))
                {
                    IA.Safe("System.SetOffice", () =>
                    {
                        switch (office)
                        {
                            case "scout": party.SetPartyScout(h); break;
                            case "engineer": party.SetPartyEngineer(h); break;
                            case "surgeon": party.SetPartySurgeon(h); break;
                            case "quartermaster": party.SetPartyQuartermaster(h); break;
                            case "navigator": party.SetPartyNavigator(h); break;
                        }
                    });
                    applied = true;
                }

                IA.Notify(applied
                    ? "已任" + NameOf(h) + "为" + OfficeLabel(office) + "，即刻随驾供职。"
                    : "已授" + NameOf(h) + "为" + OfficeLabel(office) + "；其人不在麾下，随驾时生效。");
                IA.Log("Appointed " + NameOf(h) + " as " + office + " applied=" + applied + " (manual)");
            });
        }

        private void AutoAssignOffices(bool silent = false)
        {
            IA.Safe("System.AutoAssignOffices", () =>
            {
                Hero p = IA.Player;
                if (p == null) { IA.Notify("尚未进入战役。"); return; }
                string[] offices = { "scout", "engineer", "surgeon", "quartermaster", "navigator" };
                var used = new HashSet<Hero>();

                // 显式调用（菜单点"按能力自动分配"）→ 清掉所有手动标记，让算法接管一切。
                // 静默调用（每日自动补缺）→ 跳过已手动任命的职务，尊重玩家选择。
                if (!silent)
                {
                    foreach (string office in offices) IA.SetMeta(p, "office_manual_" + office, "");
                }

                int n = 0, skippedManual = 0;
                foreach (string office in offices)
                {
                    IA.Safe("System.AutoAssignOne", () =>
                    {
                        // 跳过手动任命的职务（每日静默补缺路径）
                        if (silent && IA.GetMeta(p, "office_manual_" + office) == "1") { skippedManual++; return; }

                        Hero best = null; int bestScore = -1;
                        foreach (Hero h in OfficePool())
                        {
                            if (used.Contains(h)) continue;
                            int sc = OfficeScore(h, office);
                            if (sc > bestScore) { bestScore = sc; best = h; }
                        }
                        if (best == null || bestScore <= 0) return;
                        used.Add(best);
                        MobileParty party = p.PartyBelongedTo;
                        if (party != null && ServeReady(best))
                        {
                            switch (office)
                            {
                                case "scout": party.SetPartyScout(best); break;
                                case "engineer": party.SetPartyEngineer(best); break;
                                case "surgeon": party.SetPartySurgeon(best); break;
                                case "quartermaster": party.SetPartyQuartermaster(best); break;
                                case "navigator": party.SetPartyNavigator(best); break;
                            }
                        }
                        IA.SetMeta(p, "office_" + office, best.StringId ?? "");
                        n++;
                    });
                }
                if (!silent)
                    IA.Notify(n > 0 ? "已按能力任命 " + n + " 职（不在麾下者随驾时生效）。" : "暂无合格人选可任。");
                else if (skippedManual > 0)
                    IA.Log("System.AutoAssignOffices(daily): skipped " + skippedManual + " manually-assigned offices");
                IA.Log("AutoAssignOffices silent=" + silent + " n=" + n);
            });
        }

        private static string OfficeLabel(string office)
        {
            switch (office)
            {
                case "scout": return "斥候";
                case "engineer": return "工兵";
                case "surgeon": return "军医";
                case "quartermaster": return "军需官";
                case "navigator": return "向导";
                default: return "官员";
            }
        }

        // ==================================================================
        // 工具
        // ==================================================================

        private static string NameOf(Hero h)
        {
            return IA.Safe("NameOf", () => (h != null && h.Name != null) ? h.Name.ToString() : "（无名）", "（无名）");
        }

        private static string SafeId(string s)
        {
            if (string.IsNullOrEmpty(s)) return "x";
            return new string(s.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        }
    }
}
