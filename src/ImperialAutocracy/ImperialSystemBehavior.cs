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
        // 爵位阶梯：门槛军功 + 称号。索引即品级。
        private static readonly int[] RankThresholds = { 0, 20, 60, 150, 320, 600, 1000, 1600, 2600 };
        private static readonly string[] RankNames = {
            "士卒", "伍长", "什长", "屯长", "军侯", "关内侯", "亭侯", "县侯", "郡王", "亲王"
        };
        private const int DraftMeritPerDay = 3;      // 普通士兵每日潜伏军功
        private const int DraftMeritToPromote = 30;  // 升爵命名所需潜伏军功

        // 军功标准：先登 30 / 斩将 40 / 夺旗 50 / 破军 60 / 人头 1
        private const int MeritHead = 1;
        private const int MeritFirstWall = 30;
        private const int MeritSlayGeneral = 40;
        private const int MeritCaptureBanner = 50;
        private const int MeritRoutArmy = 60;

        public override void RegisterEvents()
        {
            IA.Safe("RegisterEvents.System", () =>
            {
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
                CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, OnHeroKilled);
                CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(this, OnSiegeCompleted);
                CampaignEvents.OnPlayerPartyKnockedOrKilledTroopEvent.AddNonSerializedListener(this, OnPlayerPartyKill);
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
            IA.Safe("System.RegisterMenus", () =>
            {
                AddEntry(starter, "town");
                AddEntry(starter, "castle");
                AddEntry(starter, "village");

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
                starter.AddGameMenuOption("ia_rank", "ia_rank_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("System.leave", () => GameMenu.ExitToLast()), true, 99, false, null);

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
                        return (idx + 1) + ". " + NameOf(h) + " — " + RankNameOf(h) + " · 军功" + IA.GetInt(h, "merit");
                    });
                    starter.AddGameMenuOption("ia_rank_board", optId, " ",
                        IAMenu.Cond(() => idx < RankedByMerit().Count),
                        IAMenu.Act("board.noop", () => { }), false, i, false, null);
                }
                IAMenu.Text("ia_board_hint", () => RankedByMerit().Count == 0
                    ? "军功榜尚空：军功只在战斗结算时累积（人头／先登／斩将／夺旗／破军）。"
                    : "");
                starter.AddGameMenuOption("ia_rank_board", "ia_board_hint", " ",
                    IAMenu.Cond(() => RankedByMerit().Count == 0),
                    IAMenu.Act("board.noop", () => { }), false, 20, false, null);
                starter.AddGameMenuOption("ia_rank_board", "ia_board_leave", "返回上一步",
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
                starter.AddGameMenuOption("ia_office", "ia_office_leave", "返回上一步",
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
                    IAMenu.Act("office.scope", () =>
                    {
                        IAPick.SetScope("officepick", IAPick.NextScope(IAPick.GetScope("officepick")));
                        IAPick.SetPage("officepick", 0);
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
                        return "［" + IAPick.RelationTag(h, IA.Player) + "］任命 " + NameOf(h) + " 为" + OfficeLabel(office) +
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
                    return "◀ 上一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
                });
                starter.AddGameMenuOption("ia_office_pick", "ia_op_prev", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = OfficePickList(PickOffice());
                        return IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count) > 0;
                    }),
                    IAMenu.Act("office.prev", () =>
                    {
                        int total = OfficePickList(PickOffice()).Count;
                        IAPick.SetPage("officepick", IAPick.ClampPage(IAPick.GetPage("officepick"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_op_next", () =>
                {
                    List<Hero> list = OfficePickList(PickOffice());
                    int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                    return "下一页 ▶（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
                });
                starter.AddGameMenuOption("ia_office_pick", "ia_op_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = OfficePickList(PickOffice());
                        int page = IAPick.ClampPage(IAPick.GetPage("officepick"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.Act("office.next", () =>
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
                starter.AddGameMenu("ia_promote", "拔擢士卒为将（赐名授爵）",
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
                        return "赐名授爵：" + nm + "（军功 " + IA.GetInt(IA.Player, "draftmerit") + " / " + DraftMeritToPromote + "）";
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
                    ? "暂无可拔擢的士卒：需部队中有足够资历的老兵（军功累计达标后自动出现在此）。"
                    : "");
                starter.AddGameMenuOption("ia_promote", "ia_promote_hint", " ",
                    IAMenu.Cond(() => PromotableTroops().Count == 0),
                    IAMenu.Act("promote.noop", () => { }), false, 20, false, null);
                starter.AddGameMenuOption("ia_promote", "ia_promote_leave", "返回上一步",
                    IAMenu.Cond(() => true), IAMenu.Act("System.backRank3", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                IA.Log("System menus registered: ia_rank / ia_rank_board / ia_office / ia_promote");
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
                s.AddGameMenuOption(menuId, "ia_rank_entry", "军功爵位",
                    IAMenu.Cond(() => IA.Player != null && IA.Player.Clan != null),
                    IAMenu.Act("System.openRank", () => IAMenu.Open("ia_rank")), false, 2, false, null);
            });
        }

        // ==================================================================
        // 军功：先登 30 / 斩将 40 / 夺旗 50 / 破军 60 / 人头 1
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

                // 人头：阵亡敌军折算军功，均摊给参战将领（一个人头一军功）
                int enemyDead = 0;
                IA.Safe("CountDead", () => { enemyDead = Math.Max(0, defeatedSide.TroopCasualties); });
                int share = enemyDead / leaders.Count;
                if (share > 0)
                    foreach (Hero h in leaders) AddMerit(h, share, false, "斩敌" + share);

                // 破军：敌军被全歼（战后无敌方成建制部队）
                bool rout = false;
                IA.Safe("CheckRout", () => { rout = defeatedSide.TroopCount <= 0; });
                if (rout)
                    foreach (Hero h in leaders) AddMerit(h, MeritRoutArmy, h == p, "破军");

                // 先登：攻城战中我方为攻方获胜，先锋主帅记先登
                if (mapEvent.IsSiegeAssault && playerSide == BattleSideEnum.Attacker)
                {
                    IA.Safe("FirstWall", () =>
                    {
                        var vanguard = winnerSide.LeaderParty != null && winnerSide.LeaderParty.MobileParty != null
                            ? winnerSide.LeaderParty.MobileParty.LeaderHero : null;
                        if (vanguard != null && vanguard.Clan != null && vanguard.Clan.Kingdom == p.Clan.Kingdom)
                            AddMerit(vanguard, MeritFirstWall, true, "先登");
                    });
                }
                IA.Log("Battle won: heads=" + enemyDead + " rout=" + rout + " siege=" + mapEvent.IsSiegeAssault +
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

                // 夺旗：敌城易帜归我，攻方主帅记夺旗大功
                if (siegeSettlement.MapFaction == p.Clan.Kingdom && attackerParty != null && attackerParty.LeaderHero != null)
                {
                    Hero leader = attackerParty.LeaderHero;
                    if (leader.Clan != null && leader.Clan.Kingdom == p.Clan.Kingdom)
                        AddMerit(leader, MeritCaptureBanner, true, "夺旗克" + siegeSettlement.Name);
                }
            });
        }

        private void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail, bool showNotification)
        {
            IA.Safe("System.OnHeroKilled", () =>
            {
                Hero p = IA.Player;
                if (p == null || victim == null || killer == null || killer == victim) return;

                // 斩将：击杀敌国武将者记大功
                bool killerFriendly = killer == p ||
                    (killer.Clan != null && p.Clan != null && killer.Clan == p.Clan) ||
                    (killer.Clan != null && killer.Clan.Kingdom != null && p.Clan.Kingdom != null && killer.Clan.Kingdom == p.Clan.Kingdom);
                bool victimHostile = victim.Clan != null && victim.Clan.Kingdom != null &&
                    p.Clan.Kingdom != null && victim.Clan.Kingdom != p.Clan.Kingdom;
                if (killerFriendly && victimHostile)
                    AddMerit(killer, MeritSlayGeneral, true, "斩将");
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

        private static void TryPromoteRank(Hero h)
        {
            IA.Safe("System.TryPromoteRank", () =>
            {
                if (h == null) return;
                int merit = IA.GetInt(h, "merit");
                int oldRank = IA.GetInt(h, "rank");
                int newRank = RankForMerit(merit);
                if (newRank <= oldRank) return;
                IA.SetInt(h, "rank", newRank);
                // 爵位带来的实际待遇
                h.AddPower(newRank * 2f);
                if (IA.Player != null && h != IA.Player)
                {
                    try { ChangeRelationAction.ApplyPlayerRelation(h, Math.Max(1, newRank - oldRank), true, true); } catch { }
                }
                IA.Notify(NameOf(h) + " 晋爵为「" + RankNames[Math.Min(newRank, RankNames.Length - 1)] + "」");
                IA.Log("Rank up: " + NameOf(h) + " -> " + newRank + " (merit " + merit + ")");
            });
        }

        private static int RankForMerit(int merit)
        {
            int rank = 0;
            for (int i = 0; i < RankThresholds.Length; i++)
                if (merit >= RankThresholds[i]) rank = i;
            return rank;
        }

        private static string RankNameOf(Hero h)
        {
            int r = IA.Safe("RankNameOf", () => IA.GetInt(h, "rank"), 0);
            return RankNames[Math.Max(0, Math.Min(r, RankNames.Length - 1))];
        }

        private void PromoteAllByMerit()
        {
            IA.Safe("System.PromoteAllByMerit", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int count = 0;
                foreach (Hero h in EligibleHeroes())
                    IA.Safe("System.PromoteOne", () => { if (TryPromoteRankQuiet(h)) count++; });
                IA.Notify("按军功普升爵位完成，共晋升 " + count + " 人。");
            });
        }

        private static bool TryPromoteRankQuiet(Hero h)
        {
            return IA.Safe("System.TryPromoteRankQuiet", () =>
            {
                if (h == null) return false;
                int merit = IA.GetInt(h, "merit");
                int oldRank = IA.GetInt(h, "rank");
                int newRank = RankForMerit(merit);
                if (newRank <= oldRank) return false;
                IA.SetInt(h, "rank", newRank);
                h.AddPower(newRank * 2f);
                return true;
            }, false);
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
                foreach (var el in roster)
                {
                    IA.Safe("System.AccrueOne", () =>
                    {
                        if (el.Character == null || el.Character.IsHero) return;
                        string key = "draft_" + SafeId(el.Character.StringId);
                        int cur = IA.GetInt(p, key);
                        if (cur < DraftMeritToPromote)
                            IA.SetInt(p, key, Math.Min(DraftMeritToPromote, cur + DraftMeritPerDay));
                    });
                }
            });
        }

        private static List<TroopRosterElement> PromotableTroops()
        {
            return IA.Safe("System.PromotableTroops", () =>
            {
                var result = new List<TroopRosterElement>();
                Hero p = IA.Player;
                if (p == null || p.PartyBelongedTo == null || p.PartyBelongedTo.MemberRoster == null) return result;
                var roster = p.PartyBelongedTo.MemberRoster.GetTroopRoster();
                if (roster == null) return result;
                foreach (var el in roster)
                {
                    if (el.Character == null || el.Character.IsHero || el.Number <= 0) continue;
                    string key = "draft_" + SafeId(el.Character.StringId);
                    if (IA.GetInt(p, key) >= DraftMeritToPromote) result.Add(el);
                }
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
                try { hero.SetName(new TextObject(full), new TextObject(full.Substring(0, 1))); } catch { }
                try { hero.Clan = p.Clan; } catch { }
                try { hero.AddPower(20f); } catch { }
                IA.SetInt(hero, "merit", DraftMeritToPromote);
                IA.SetInt(hero, "rank", RankForMerit(DraftMeritToPromote));
                IA.SetFlag(hero, "promoted", true);

                // 从队伍中减去一名该士兵，避免重复计数
                IA.Safe("System.PromoteRemoveTroop", () =>
                {
                    var mr = p.PartyBelongedTo != null ? p.PartyBelongedTo.MemberRoster : null;
                    if (mr != null) mr.AddToCounts(troop, -1, false, 0, 0, true, -1);
                });
                IA.SetInt(p, "draft_" + SafeId(troop.StringId), 0);
                IA.Notify("「" + full + "」自士卒擢升为将，赐爵「" + RankNameOf(hero) + "」。");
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
                // 谋略型职位额外看智力；统兵型看统御
                score += IA.GetInt(h, "merit") / 20;
                return score;
            }, 0);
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
            string[] offices = { "scout", "engineer", "surgeon", "quartermaster", "navigator" };
            var parts = new List<string>();
            foreach (string o in offices)
            {
                Hero h = CurrentOfficeHolder(o);
                parts.Add(OfficeLabel(o) + (h != null ? "：" + NameOf(h) : "：缺"));
            }
            return "五职现状 —— " + string.Join("　", parts.ToArray()) + "。" + OfficePoolBreakdown();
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
                IA.SetMeta(h, "courtpost", office);
                IA.SetMeta(h, "courtpostlabel", OfficeLabel(office));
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
                IA.Log("Appointed " + NameOf(h) + " as " + office + " applied=" + applied);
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
                int n = 0;
                foreach (string office in offices)
                {
                    IA.Safe("System.AutoAssignOne", () =>
                    {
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
