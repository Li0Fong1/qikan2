using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;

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
                IA.SetInt(h, MetaLevel, level);
                try { h.AddPower((level - cur) * 3f); } catch { }
                IA.Notify("除授 " + IARanks.Name(h) + " 为" + Names[level] + "。");
                IA.Log("JunZhi " + IARanks.Name(h) + " -> " + Names[level]);
                IAPick.Invalidate();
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

        /// <summary>每日点卯：在军者按军职计功，功到则自动叙职。</summary>
        internal static void AccrueDaily()
        {
            IA.Safe("IAJunZhi.AccrueDaily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int promoted = 0, gained = 0;
                var pool = new List<Hero>();
                pool.AddRange(PickList());
                if (!pool.Contains(p)) pool.Add(p);

                foreach (Hero h in pool)
                {
                    IA.Safe("IAJunZhi.AccrueOne", () =>
                    {
                        if (!IA.IsAliveAndActive(h)) return;
                        // 在军（自带部队，或随驾于玩家队伍中）才计功；闲居者无功可叙。
                        bool inArmy = h.PartyBelongedTo != null;
                        if (!inArmy) return;

                        int lv = LevelOf(h);
                        int add = lv > 0 ? MeritPerDay[lv] : 1;   // 无职者亦随军得薄功
                        if (add <= 0) return;
                        IA.SetInt(h, "merit", IA.GetInt(h, "merit") + add);
                        gained += add;

                        // 功到则叙职：一次最多升一级，逐日递进。
                        int next = lv + 1;
                        if (next <= MaxLevel && IA.GetInt(h, "merit") >= MinMerit[next])
                        {
                            IA.SetInt(h, MetaLevel, next);
                            promoted++;
                            IA.Log("JunZhi auto " + IARanks.Name(h) + " -> " + Names[next]);
                        }
                        IARanks.TryPromote(h, false);
                    });
                }
                if (gained > 0) IA.Log("JunZhi daily: merit +" + gained + ", promoted " + promoted);
                if (promoted > 0 && IATick.Throttle("jz.notify", 6f))
                    IA.Notify("军中叙功：今日 " + promoted + " 人升授军职，军功共增 " + gained + "。");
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
                s.AddGameMenuOption("ia_jz", "ia_jz_leave", "返回上一步",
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
                        return "［" + IAPick.RelationTag(h, IA.Player) + "］" + IARanks.Name(h) +
                               " · 今" + NameOf(h) + " · 军功 " + IA.GetInt(h, "merit") + (ok ? "" : "（功不足）");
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
                    return "上一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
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
                    return "下一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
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
            int n = 0;
            foreach (Hero h in PickList()) if (LevelOf(h) == level) n++;
            return n;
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
                foreach (Hero h in PickList())
                {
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
                        while (target < MaxLevel && IA.GetInt(h, "merit") >= MinMerit[target + 1]) target++;
                        if (target > lv) { IA.SetInt(h, MetaLevel, target); n++; }
                        IARanks.TryPromote(h, false);
                    });
                }
                IAPick.Invalidate();
                IA.Notify(n > 0 ? "按军功叙职：共 " + n + " 人升授军职。" : "无人军功足叙。");
            });
        }
    }
}
