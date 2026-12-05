using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;

namespace ImperialAutocracy
{
    /// <summary>
    /// 军职：宋代武阶的实操版。
    ///
    /// 宋军编制自下而上为「队 → 部 → 军 → 厢」：
    ///   队将（五十人）→ 部将（百人）→ 准备将 → 正将（一军）→
    ///   统领 → 统制 → 都统制 → 太尉（武臣极品）
    /// 军功不再凭空累加，而是**按军职逐日计功**：官越大，肩上担子越重，日积军功越多；
    /// 军功到了，爵位（宋制八等）才有得升。这样「职—功—爵」三者连环，不能空口封爵。
    /// </summary>
    internal static class IAJunZhi
    {
        internal const string MetaLevel = "junzhi";
        internal const string MetaTarget = "jz_rank";
        internal const string PageKey = "jzpick";
        internal const int MaxLevel = 8;

        internal static readonly string[] Names =
        {
            "白身", "队将", "部将", "准备将", "正将", "统领", "统制", "都统制", "太尉",
        };

        /// <summary>每日按军职累积的军功。</summary>
        internal static readonly int[] MeritPerDay = { 0, 2, 3, 5, 8, 12, 18, 26, 36 };

        /// <summary>除授该军职所需军功（逐级抬升）。</summary>
        internal static readonly int[] MinMerit = { 0, 20, 80, 200, 420, 700, 1100, 1700, 2600 };

        internal static readonly string[] Duty =
        {
            "无职",
            "领五十人，日积军功 2",
            "领百人，日积军功 3",
            "佐正将掌军务，日积 5",
            "掌一军，日积 8",
            "统数军，日积 12",
            "总一路兵马，日积 18",
            "总方面之师，日积 26",
            "武臣极品，日积 36",
        };

        /// <summary>
        /// 军职员额：越往上越少，与文官员额制对称。0 表示不限额。
        /// 队将按「一队五十人」随实有兵力浮动；部将 40、准备将 24、正将 16、
        /// 统领 8、统制 4、都统制 2、太尉 1。
        /// </summary>
        internal static readonly int[] Capacity = { 0, 0, 40, 24, 16, 8, 4, 2, 1 };

        /// <summary>某阶实额：队将随总兵力浮动，其余为固定员额。</summary>
        internal static int CapacityOf(int level)
        {
            if (level < 0 || level > MaxLevel) return 0;
            if (level != 1) return Capacity[level];
            int men = 0;
            try { men = IAMil.TotalMen(); } catch { }
            return Math.Max(24, men / 50);   // 一队五十人，最低留 24 员便于开局
        }

        // ------------------------------------------------------------------
        // 读取
        // ------------------------------------------------------------------

        internal static int LevelOf(Hero h)
        {
            return IA.Safe("IAJunZhi.LevelOf", () =>
            {
                if (h == null) return 0;
                int v = IA.GetInt(h, MetaLevel);
                if (v < 0) return 0;
                if (v > MaxLevel) return MaxLevel;
                return v;
            }, 0);
        }

        internal static string NameOf(Hero h)
        {
            return Names[LevelOf(h)];
        }

        internal static string Line(Hero h)
        {
            return NameOf(h) + "（军功 " + IA.GetInt(h, "merit") + "）";
        }

        /// <summary>还能不能再授这一级：军功须够门槛。</summary>
        internal static bool CanAppoint(Hero h, int level)
        {
            if (h == null || level <= 0 || level > MaxLevel) return false;
            if (!IA.IsAliveAndActive(h)) return false;
            if (level <= LevelOf(h)) return false;
            return IA.GetInt(h, "merit") >= MinMerit[level];
        }

        // ------------------------------------------------------------------
        // 除授 / 计功
        // ------------------------------------------------------------------

        internal static void Appoint(Hero h, int level)
        {
            IA.Safe("IAJunZhi.Appoint", () =>
            {
                if (h == null || level <= 0 || level > MaxLevel) return;
                int cur = LevelOf(h);
                if (level <= cur)
                {
                    IA.Notify(IARanks.Name(h) + " 现为" + Names[cur] + "，无须再授。");
                    return;
                }
                if (IA.GetInt(h, "merit") < MinMerit[level])
                {
                    IA.Notify("军功不足：授" + Names[level] + "需军功 " + MinMerit[level] +
                              "，" + IARanks.Name(h) + " 现为 " + IA.GetInt(h, "merit") + "。");
                    return;
                }
                // 手动除授也必须守员额，否则这里就是「一职数十人」的漏口。
                if (AtCapacityStrict(level))
                {
                    IA.Notify(Names[level] + "员额已满（" + CapacityOf(level) + " 员），暂不除授。");
                    return;
                }
                IA.SetInt(h, MetaLevel, level);
                int powDelta = (level - cur) * 3;
                try { h.AddPower(powDelta); } catch { }
                // 记录本次授职所加权望，罢免时据此扣回；否则「授→罢→再授」可无限刷权望。
                IA.SetInt(h, "jzpow", IA.GetInt(h, "jzpow") + powDelta);
                IA.Notify("除授 " + IARanks.Name(h) + " 为" + Names[level] + "。");
                IA.Log("JunZhi " + IARanks.Name(h) + " -> " + Names[level]);
                IAPick.Invalidate();
            });
        }

        /// <summary>罢免军职：归白身，并按 jzpow 记录扣回授职所加权望，清零该键。</summary>
        internal static void Strip(Hero h)
        {
            IA.Safe("IAJunZhi.Strip", () =>
            {
                if (h == null) return;
                int granted = IA.GetInt(h, "jzpow");
                if (granted != 0)
                {
                    try { h.AddPower(-granted); } catch { }
                    IA.SetInt(h, "jzpow", 0);
                }
                IA.SetInt(h, MetaLevel, 0);
            });
        }

        /// <summary>候选：本族成年子弟 + 伙伴，按军功降序。</summary>
        internal static List<Hero> PickList()
        {
            return IAPick.Cached("jz|pool", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return list;
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                }
                catch { }
                list.Sort((a, b) => IA.GetInt(b, "merit").CompareTo(IA.GetInt(a, "merit")));
                return list;
            });
        }

        /// <summary>
        /// 皇恩除授：免军功门槛，但仍受员额约束，防止再出现一职数十人。
        /// </summary>
        internal static void AppointByGrace(Hero h, int level)
        {
            IA.Safe("IAJunZhi.AppointByGrace", () =>
            {
                if (h == null || level <= 0 || level > MaxLevel) return;
                int cur = LevelOf(h);
                if (level <= cur) { IA.Notify(IARanks.Name(h) + " 现为" + Names[cur] + "，无须再擢。"); return; }
                if (AtCapacityStrict(level)) { IA.Notify(Names[level] + "员额已满（" + CapacityOf(level) + " 员），暂不除授。"); return; }
                IA.SetInt(h, MetaLevel, level);
                int powDelta = (level - cur) * 3;
                try { h.AddPower(powDelta); } catch { }
                IA.SetInt(h, "jzpow", IA.GetInt(h, "jzpow") + powDelta);
                IA.Notify("皇恩：擢 " + IARanks.Name(h) + " 为" + Names[level] + "。");
                IA.Log("JunZhi grace " + IARanks.Name(h) + " -> " + Names[level]);
                IAPick.Invalidate();
            });
        }

        /// <summary>每日点卯：在军者按军职计功，功到则自动叙职。</summary>
        internal static void AccrueDaily()
        {
            IA.Safe("IAJunZhi.AccrueDaily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                // 先裁超编，再叙功：否则人人凭军功一路升到太尉，员额形同虚设。
                int trimmed = TrimExcess();
                if (trimmed > 0) IA.Notify("军职超编：裁撤降叙 " + trimmed + " 员，以符员额。");
                // 全存档各阶人数只数一遍：逐人查 AtCapacity 会反复遍历全部英雄，
                // 且与裁撤口径不一致，容易出现「显示已满、实际上还能升」的错位。
                var counts = new int[MaxLevel + 1];
                foreach (Hero hh in Hero.AllAliveHeroes)
                    if (hh != null && IA.IsAliveAndActive(hh) && InRealm(hh)) counts[LevelOf(hh)]++;
                int promoted = 0, gained = 0;
                var pool = new List<Hero>();
                pool.AddRange(PickList());
                if (!pool.Contains(p)) pool.Add(p);

                foreach (Hero h in pool)
                {
                    IA.Safe("IAJunZhi.AccrueOne", () =>
                    {
                        if (!IA.IsAliveAndActive(h)) return;
                        // 在军（自带野战部队，或随驾于玩家队伍中）才计功；闲居者无功可叙。
                        // 俘虏也不计功：PartyBelongedTo 指向俘获者队伍，但本人不在本军序列中。
                        // 守军/商队/村民队同理不计：旧版只判 PartyBelongedTo != null，导致
                        // 守将、商队头目每天白领军功（实测 790 人混到「队将」）。
                        bool isPrisoner = false;
                        try { isPrisoner = h.IsPrisoner; } catch { }
                        MobileParty mp = h.PartyBelongedTo;
                        bool inArmy = mp != null && !isPrisoner;
                        if (inArmy)
                        {
                            try
                            {
                                if (mp.IsGarrison || mp.IsCaravan || mp.IsVillager || mp.IsMilitia) inArmy = false;
                                else if (mp != MobileParty.MainParty && mp.LeaderHero != h) inArmy = false;   // 只是别人的部属，不叙军功
                            }
                            catch { }
                        }
                        if (!inArmy) return;

                        int lv = LevelOf(h);
                        int add = lv > 0 ? MeritPerDay[lv] : 1;   // 无职者亦随军得薄功
                        if (add <= 0) return;
                        IA.SetInt(h, "merit", IA.GetInt(h, "merit") + add);
                        gained += add;

                        // 功到则叙职：一次最多升一级，逐日递进。
                        int next = lv + 1;
                        int capNext = CapacityOf(next);
                        // 队将是军阶入口，不占员额：若也按员额逐日裁撤，会出现
                        // 「今日裁掉、明日功够又升回」的永久循环（实测每日 85 人反复升授）。
                        bool room = next == 1 || capNext <= 0 || counts[next] < capNext;
                        if (next <= MaxLevel && IA.GetInt(h, "merit") >= MinMerit[next] && room)
                        {
                            IA.SetInt(h, MetaLevel, next);
                            counts[lv]--;
                            counts[next]++;
                            promoted++;
                        }
                        IARanks.TryPromote(h, false);
                    });
                }
                // 叙功之后再裁一次：防止同日连升把某一级撑破员额。
                int over = TrimExcess();
                if (over > 0) IA.Log("JunZhi post-trim demoted=" + over);
                if (gained > 0) IA.Log("JunZhi daily: merit +" + gained + ", promoted " + promoted);
                // 每日叙功是背景流程：升授本身已在军职页可见，弹一次就够烦的了，只记日志。
                IAPick.Invalidate();
            });
        }

        // ------------------------------------------------------------------
        // 菜单
        // ------------------------------------------------------------------

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("IAJunZhi.Register", () =>
            {
                s.AddGameMenu("ia_jz", "军职除授 · 队将至太尉",
                    a => IAMenu.RefreshMenu("ia_jz"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_jz_status", () => StatusLine());
                s.AddGameMenuOption("ia_jz", "ia_jz_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jz.noop", () => { }), false, 0, false, null);

                for (int lv = 1; lv <= MaxLevel; lv++)
                {
                    int level = lv;
                    string optId = "ia_jz_lv" + lv;
                    IAMenu.Text(optId, () =>
                    {
                        int have = CountAt(level);
                        return "授「" + Names[level] + "」· 需军功 " + MinMerit[level] + " · " + Duty[level] +
                               " · 现任 " + have + " 人";
                    });
                    s.AddGameMenuOption("ia_jz", optId, " ",
                        IAMenu.Cond(() => IA.Player != null),
                        IAMenu.Act("jz.pick:" + lv, () =>
                        {
                            IA.SetMeta(IA.Player, MetaTarget, level.ToString());
                            IAPick.SetPage(PageKey, 0);
                            IAPick.Invalidate();
                            IAMenu.Open("ia_jz_pick");
                        }), false, lv, false, null);
                }

                s.AddGameMenuOption("ia_jz", "ia_jz_promote", "按军功自动叙职（全体）",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("jz.promote", () => PromoteAll()), false, 20, false, null);
                IAMenu.Text("ia_jz_trim", () => "整饬员额：立即裁撤超编军职，各阶回到员额之内");
                s.AddGameMenuOption("ia_jz", "ia_jz_trim", " ",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("jz.trim", () =>
                    {
                        int n = TrimExcess();
                        IA.Notify(n > 0 ? "整饬员额：裁撤降叙 " + n + " 员，各阶已回员额之内。" : "各阶员额已合，无须裁撤。");
                        IAMenu.Reopen("ia_jz");
                    }), false, 22, false, null);
                IAMenu.Text("ia_jz_strip", () => "罢免军职：削一人军职，归白衣之身");
                s.AddGameMenuOption("ia_jz", "ia_jz_strip", " ",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("jz.strip", () =>
                    {
                        IA.SetMeta(IA.Player, "instpick_back", "ia_jz");
                        IAInstitutionBehavior.BeginPick("jzrm");
                    }), false, 21, false, null);
                s.AddGameMenuOption("ia_jz", "ia_jz_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jz.leave", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                // ---- 择人授军职 ----
                s.AddGameMenu("ia_jz_pick", "择人授军职",
                    a => IAMenu.RefreshMenu("ia_jz_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_jzp_status", () =>
                {
                    int level = TargetLevel();
                    List<Hero> list = PickList();
                    int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                    return "授「" + Names[level] + "」（需军功 " + MinMerit[level] + "）· 共 " + list.Count +
                           " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_jz_pick", "ia_jzp_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jzp.noop", () => { }), false, 8, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_jzp_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = PickList();
                        int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        bool ok = CanAppoint(h, TargetLevel());
                        int need = Math.Max(0, MinMerit[TargetLevel()] - IA.GetInt(h, "merit"));
                        return IAPick.RelationTag(h, IA.Player) + "·" + IARanks.Name(h) +
                               " · 今" + NameOf(h) + " · 军功 " + IA.GetInt(h, "merit") +
                               (ok ? " · 可授" : " · 还差 " + need);
                    });
                    s.AddGameMenuOption("ia_jz_pick", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = PickList();
                            int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.ActPage("ia_jz_pick", "jzp.take:" + i, () =>
                        {
                            List<Hero> list = PickList();
                            int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) Appoint(list[at], TargetLevel());
                        }), false, i, false, null);
                }

                IAMenu.Text("ia_jzp_prev", () =>
                {
                    List<Hero> list = PickList();
                    int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_jz_pick", "ia_jzp_prev", " ",
                    IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage(PageKey), PickList().Count) > 0),
                    IAMenu.ActPage("ia_jz_pick", "jzp.prev", () =>
                    {
                        int total = PickList().Count;
                        IAPick.SetPage(PageKey, IAPick.ClampPage(IAPick.GetPage(PageKey), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_jzp_next", () =>
                {
                    List<Hero> list = PickList();
                    int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_jz_pick", "ia_jzp_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = PickList();
                        int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_jz_pick", "jzp.next", () =>
                    {
                        int total = PickList().Count;
                        IAPick.SetPage(PageKey, IAPick.ClampPage(IAPick.GetPage(PageKey), total) + 1);
                    }), false, 10, false, null);

                s.AddGameMenuOption("ia_jz_pick", "ia_jzp_leave", "返回上一步（重选军职）",
                    IAMenu.Cond(() => true), IAMenu.Act("jzp.leave", () => IAMenu.Open("ia_jz")), false, 99, false, null);

                IA.Log("IAJunZhi menus registered: ia_jz / ia_jz_pick");
                IA.Log("SELFTEST junzhi: " + StatusLine() + " · 可授队将 " + CountAppointable(1) + " 人");
            });
        }

        private static int TargetLevel()
        {
            return IA.Safe("IAJunZhi.TargetLevel", () =>
            {
                int v = IA.GetInt(IA.Player, MetaTarget, 1);
                if (v < 1) v = 1;
                if (v > MaxLevel) v = MaxLevel;
                return v;
            }, 1);
        }

        private static int CountAt(int level)
        {
            // 员额是全存档口径：显示也必须按全存档数，否则「现任 N 人」与实际超编不一致。
            return CountAtAll(level);
        }

        /// <summary>该军职是否已满员（0 为不限额）。</summary>
        private static bool AtCapacity(int level)
        {
            if (level < 1 || level > MaxLevel) return false;
            int cap = CapacityOf(level);
            return cap > 0 && CountAt(level) >= cap;
        }

        /// <summary>本国（宗族、伙伴、本国领主）成员：外国领主不占朕的军职员额。</summary>
        private static bool InRealm(Hero h)
        {
            if (h == null) return false;
            Hero p = IA.Player;
            if (p != null && h == p) return true;
            try { if (p != null && p.Clan != null && h.Clan == p.Clan) return true; } catch { }
            try
            {
                Kingdom k = IA.PlayerKingdom;
                if (k != null && h.Clan != null && h.Clan.Kingdom == k) return true;
            }
            catch { }
            return false;
        }

        /// <summary>本国按军阶计数：含无队伍的官员，用于皇恩授职与裁撤，避免绕过员额。</summary>
        private static int CountAtAll(int level)
        {
            int n = 0;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (h == null || !IA.IsAliveAndActive(h)) continue;
                if (!InRealm(h)) continue;
                if (LevelOf(h) == level) n++;
            }
            return n;
        }

        private static bool AtCapacityStrict(int level)
        {
            if (level < 1 || level > MaxLevel) return false;
            int cap = CapacityOf(level);
            return cap > 0 && CountAtAll(level) >= cap;
        }

        /// <summary>
        /// 裁撤超编军职：从最高阶往下，按军功低者先降，逐级回落到员额内。
        /// 只降不罢，降一级仍保留军籍；玩家本人不裁。
        /// </summary>
        internal static int TrimExcess()
        {
            return IA.Safe("IAJunZhi.TrimExcess", () =>
            {
                int demoted = 0;
                for (int lv = MaxLevel; lv >= 1; lv--)
                {
                    // 队将（lv=1）是白身入军的第一阶，不设硬性裁撤；
                    // 否则每天按军功末位裁掉一批、次日又被军功推回来，形成无意义的人事空转。
                    if (lv == 1) continue;
                    int cap = CapacityOf(lv);
                    if (cap <= 0) continue;
                    var all = new List<Hero>();
                    foreach (Hero h in Hero.AllAliveHeroes)
                        if (h != null && IA.IsAliveAndActive(h) && InRealm(h) && LevelOf(h) == lv) all.Add(h);
                    if (all.Count <= cap) continue;
                    // 玩家本人不降，但计入总数；只降其余军功最低者，直到总数回到员额内。
                    var demotable = new List<Hero>();
                    foreach (Hero h in all) if (h != IA.Player) demotable.Add(h);
                    demotable.Sort((a, b) => IA.GetInt(a, "merit").CompareTo(IA.GetInt(b, "merit")));
                    int excess = all.Count - cap;
                    for (int i = 0; i < excess && i < demotable.Count; i++)
                    {
                        IA.SetInt(demotable[i], MetaLevel, lv - 1);
                        demoted++;
                    }
                }
                if (demoted > 0) IAPick.Invalidate();
                return demoted;
            }, 0);
        }

        private static int CountAppointable(int level)
        {
            int n = 0;
            foreach (Hero h in PickList()) if (CanAppoint(h, level)) n++;
            return n;
        }

        private static string StatusLine()
        {
            return IA.Safe("IAJunZhi.StatusLine", () =>
            {
                var counts = new int[MaxLevel + 1];
                int inArmy = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h) || !InRealm(h)) continue;
                    counts[LevelOf(h)]++;
                    if (h.PartyBelongedTo != null) inArmy++;
                }
                string s = "在军 " + inArmy + " 人 · ";
                for (int i = MaxLevel; i >= 1; i--)
                    if (counts[i] > 0) s += Names[i] + " " + counts[i] + " · ";
                return s.TrimEnd(' ', '·');
            }, "");
        }

        private static void PromoteAll()
        {
            IA.Safe("IAJunZhi.PromoteAll", () =>
            {
                int n = 0;
                foreach (Hero h in PickList())
                {
                    IA.Safe("IAJunZhi.PromoteOne", () =>
                    {
                        int lv = LevelOf(h);
                        int target = lv;
                        while (target < MaxLevel && IA.GetInt(h, "merit") >= MinMerit[target + 1] &&
                               !AtCapacity(target + 1)) target++;
                        if (target > lv) { IA.SetInt(h, MetaLevel, target); n++; }
                        IARanks.TryPromote(h, false);
                    });
                }
                IAPick.Invalidate();
                int extra = TrimExcess();
                if (extra > 0) IA.Notify("军职超编：裁撤降叙 " + extra + " 员，以符员额。");
                IA.Notify(n > 0 ? "按军功叙职：共 " + n + " 人升授军职。" : "无人军功足叙。");
            });
        }
    }
}
