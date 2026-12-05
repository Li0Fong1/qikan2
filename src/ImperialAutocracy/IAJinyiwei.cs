using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 锦衣卫：缇骑四出，查清天下。
    ///
    /// 指挥使一员（玩家 meta post_jy），月费 20 金由内府支给（欠饷则密查加倍取费）。
    /// 实事：
    ///   密查城池 —— 任何城塞（含敌国）的驻军/繁荣/忠诚/安防/存粮，60 金一查；
    ///   密查诸侯 —— 天下领主（本国与他国）的兵力/所在国/官爵/与朕之好恶，40 金一查；
    ///   缇骑缉贪 —— 对贪墨（corrupt）或考成连下之官查抄家产，三成入国库；
    ///   大索天下 —— 十五日一回（200 金），全域敌情与朝政汇总密报。
    /// 每查一次，指挥使 kcact +1，列入十五日考成（缉查有功上考，缇骑怠惰下考）。
    /// </summary>
    internal static class IAJinyiwei
    {
        private const int CostSettle = 60, CostLord = 40, CostSweep = 200;

        private static Hero Jy() { return IAKaoCheng.JyHolder(); }

        private static bool Unpaid()
        {
            Hero p = IA.Player;
            return p != null && IA.GetInt(p, "jyunpaid") == 1;
        }

        private static int Fee(int baseCost)
        {
            return Unpaid() ? baseCost * 2 : baseCost;
        }

        private static bool Pay(int cost)
        {
            return IA.Safe("JY.Pay", () =>
            {
                Hero p = IA.Player;
                if (p == null) return false;
                if (p.Gold < cost) { IA.Notify("国库不足 " + cost + " 金，缇骑不肯空跑。"); return false; }
                p.ChangeHeroGold(-cost);
                return true;
            }, false);
        }

        private static void Credit()
        {
            Hero jy = Jy();
            if (jy != null) IA.SetInt(jy, "kcact", IA.GetInt(jy, "kcact") + 1);
        }

        private static int RiderCount()
        {
            Hero jy = Jy();
            if (jy == null) return 0;
            return 20 + (int)(jy.GetSkillValue(DefaultSkills.Roguery) / 2f) +
                   (int)(jy.GetSkillValue(DefaultSkills.Scouting) / 4f);
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        internal static void RegisterMenus(CampaignGameStarter s)
        {
            IA.Safe("JY.RegisterMenus", () =>
            {
                s.AddGameMenu("ia_jy", "锦衣卫 · 查清天下",
                    a => IAMenu.RefreshMenu("ia_jy"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_jy_status", () =>
                {
                    Hero jy = Jy();
                    return "指挥使：" + (jy != null ? IARanks.Name(jy) : "缺") + " ｜ 缇骑 " + RiderCount() + " 名";
                });
                s.AddGameMenuOption("ia_jy", "ia_jy_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jy.noop", () => { }), false, 0, false, null);

                s.AddGameMenuOption("ia_jy", "ia_jy_st", "密查城池",
                    IAMenu.Cond(() => Jy() != null),
                    IAMenu.Act("jy.st", () => { IAPick.SetPage("jyst", 0); IAMenu.Open("ia_jy_st"); }), false, 1, false, null);
                s.AddGameMenuOption("ia_jy", "ia_jy_hr", "密查诸侯",
                    IAMenu.Cond(() => Jy() != null),
                    IAMenu.Act("jy.hr", () => { IAPick.SetPage("jyhr", 0); IAMenu.Open("ia_jy_hr"); }), false, 2, false, null);
                s.AddGameMenuOption("ia_jy", "ia_jy_tan", "缇骑缉贪",
                    IAMenu.Cond(() => Jy() != null),
                    IAMenu.Act("jy.tan", () => { IAPick.SetPage("jytan", 0); IAMenu.Open("ia_jy_tan"); }), false, 3, false, null);
                IAMenu.Text("ia_jy_jail", () =>
                {
                    int n = IAJail.Count;
                    return n > 0 ? "诏狱勘问 " + n + " 人" : "诏狱无人";
                });
                s.AddGameMenuOption("ia_jy", "ia_jy_jail", " ",
                    IAMenu.Cond(() => IAJail.Count > 0),
                    IAMenu.Act("jy.jail", () => IAMenu.Open(IAJail.MenuId)), false, 4, false, null);
                IAMenu.Text("ia_jy_sweep", () =>
                {
                    int left = SweepLeft();
                    return left > 0 ? "大索天下 余" + left + "日"
                                    : "大索天下 " + Fee(CostSweep) + "金";
                });
                s.AddGameMenuOption("ia_jy", "ia_jy_sweep", " ",
                    IAMenu.Cond(() => Jy() != null && SweepLeft() <= 0),
                    IAMenu.Act("jy.sweep", () => Sweep()), false, 5, false, null);
                IAMenu.Text("ia_jy_app", () =>
                {
                    Hero jy = Jy();
                    return jy != null ? "改任指挥使" : "拜指挥使";
                });
                s.AddGameMenuOption("ia_jy", "ia_jy_app", " ",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("jy.app", () => IAInstitutionBehavior.BeginPickExternal("jy", "ia_jy")), false, 6, false, null);
                s.AddGameMenuOption("ia_jy", "ia_jy_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jy.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);

                // ---- 密查城池 ----
                s.AddGameMenu("ia_jy_st", "锦衣卫 · 密查城池",
                    a => IAMenu.RefreshMenu("ia_jy_st"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_jyst_status", () =>
                {
                    List<Settlement> list = FortList();
                    int page = IAPick.ClampPage(IAPick.GetPage("jyst"), list.Count);
                    return "城塞 " + list.Count + " · " + (page + 1) + "/" +
                           Math.Max(1, IAPick.PageCount(list.Count)) + " · 每查" + Fee(CostSettle) + "金";
                });
                s.AddGameMenuOption("ia_jy_st", "ia_jyst_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jyst.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_jyst_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Settlement> list = FortList();
                        int page = IAPick.ClampPage(IAPick.GetPage("jyst"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        Settlement st = list[at];
                        string owner = st.OwnerClan != null && st.OwnerClan.Kingdom != null ? st.OwnerClan.Kingdom.Name.ToString() : "无主";
                        return st.Name + " · " + owner;
                    });
                    s.AddGameMenuOption("ia_jy_st", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Settlement> list = FortList();
                            int at = IAPick.ClampPage(IAPick.GetPage("jyst"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("jyst.pick:" + i, () =>
                        {
                            List<Settlement> list = FortList();
                            int at = IAPick.ClampPage(IAPick.GetPage("jyst"), list.Count) * 8 + idx;
                            if (at >= list.Count) return;
                            ProbeSettlement(list[at]);
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_jy_st", "ia_jyst_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("jyst") > 0),
                    IAMenu.ActPage("ia_jy_st", "jyst.prev", () => IAPick.SetPage("jyst", IAPick.GetPage("jyst") - 1)), false, 10, false, null);
                s.AddGameMenuOption("ia_jy_st", "ia_jyst_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = FortList().Count;
                        return IAPick.ClampPage(IAPick.GetPage("jyst"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_jy_st", "jyst.next", () => IAPick.SetPage("jyst", IAPick.GetPage("jyst") + 1)), false, 11, false, null);
                s.AddGameMenuOption("ia_jy_st", "ia_jyst_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jyst.leave", () => IAMenu.Open("ia_jy")), false, 99, false, null);

                // ---- 密查诸侯 ----
                s.AddGameMenu("ia_jy_hr", "锦衣卫 · 密查诸侯",
                    a => IAMenu.RefreshMenu("ia_jy_hr"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_jyhr_status", () =>
                {
                    List<Hero> list = LordList();
                    int page = IAPick.ClampPage(IAPick.GetPage("jyhr"), list.Count);
                    return "领主 " + list.Count + " · " + (page + 1) + "/" +
                           Math.Max(1, IAPick.PageCount(list.Count)) + " · 每查" + Fee(CostLord) + "金";
                });
                s.AddGameMenuOption("ia_jy_hr", "ia_jyhr_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jyhr.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_jyhr_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = LordList();
                        int page = IAPick.ClampPage(IAPick.GetPage("jyhr"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        string king = h.Clan != null && h.Clan.Kingdom != null ? h.Clan.Kingdom.Name.ToString() : "无国";
                        return IARanks.Name(h) + " " + king + (h.PartyBelongedTo != null ? " 兵" + PartyMen(h) : "");
                    });
                    s.AddGameMenuOption("ia_jy_hr", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = LordList();
                            int at = IAPick.ClampPage(IAPick.GetPage("jyhr"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("jyhr.pick:" + i, () =>
                        {
                            List<Hero> list = LordList();
                            int at = IAPick.ClampPage(IAPick.GetPage("jyhr"), list.Count) * 8 + idx;
                            if (at >= list.Count) return;
                            ProbeLord(list[at]);
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_jy_hr", "ia_jyhr_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("jyhr") > 0),
                    IAMenu.ActPage("ia_jy_hr", "jyhr.prev", () => IAPick.SetPage("jyhr", IAPick.GetPage("jyhr") - 1)), false, 10, false, null);
                s.AddGameMenuOption("ia_jy_hr", "ia_jyhr_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = LordList().Count;
                        return IAPick.ClampPage(IAPick.GetPage("jyhr"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_jy_hr", "jyhr.next", () => IAPick.SetPage("jyhr", IAPick.GetPage("jyhr") + 1)), false, 11, false, null);
                s.AddGameMenuOption("ia_jy_hr", "ia_jyhr_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jyhr.leave", () => IAMenu.Open("ia_jy")), false, 99, false, null);

                // ---- 缇骑缉贪 ----
                s.AddGameMenu("ia_jy_tan", "锦衣卫 · 缇骑缉贪",
                    a => IAMenu.RefreshMenu("ia_jy_tan"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_jytan_status", () =>
                {
                    List<Hero> list = CorruptList();
                    return list.Count > 0
                        ? "缉贪 " + list.Count + " 人"
                        : "暂无可缉之贪";
                });
                s.AddGameMenuOption("ia_jy_tan", "ia_jytan_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jytan.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_jytan_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = CorruptList();
                        int page = IAPick.ClampPage(IAPick.GetPage("jytan"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        return IARanks.Name(h) + (IA.HasFlag(h, "corrupt") ? " 贪墨" : " 连下") +
                               " 金" + h.Gold;
                    });
                    s.AddGameMenuOption("ia_jy_tan", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = CorruptList();
                            int at = IAPick.ClampPage(IAPick.GetPage("jytan"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("jytan.pick:" + i, () =>
                        {
                            List<Hero> list = CorruptList();
                            int page = IAPick.ClampPage(IAPick.GetPage("jytan"), list.Count);
                            int at = page * 8 + idx;
                            if (at >= list.Count) return;
                            // 先选人，再进处置页：查抄、罢官、下狱、申饬、免究，由玩家定夺。
                            IA.SetMeta(IA.Player, "jytanpick", list[at].StringId ?? "");
                            IAMenu.Open("ia_jy_tan_act");
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_jy_tan", "ia_jytan_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jytan.leave", () => IAMenu.Open("ia_jy")), false, 99, false, null);

                // ---- 处置某位在册官员 ----
                s.AddGameMenu("ia_jy_tan_act", "锦衣卫 · 处置官员",
                    a => IAMenu.RefreshMenu("ia_jy_tan_act"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_jyact_head", () =>
                {
                    Hero h = PickHero();
                    if (h == null) return "";
                    string why = IA.HasFlag(h, "corrupt") ? "贪墨" : "考成连下";
                    return IARanks.Name(h) + " ｜ " + why + " ｜ 家资 " + h.Gold + " 金";
                });
                s.AddGameMenuOption("ia_jy_tan_act", "ia_jyact_head", " ",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("jyact.noop", () => { }), false, 0, false, null);

                s.AddGameMenuOption("ia_jy_tan_act", "ia_jyact_seize", "查抄家产 · 追赃三成入库，革职",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("jyact.seize", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        Seize(h);
                        ImperialCabinetBehavior.StripAllOfficials(h);
                        ClearPick();
                        IAMenu.Open("ia_jy_tan");
                    }), false, 1, false, null);

                s.AddGameMenuOption("ia_jy_tan_act", "ia_jyact_jail", "下狱问罪 · 交三法司审拟",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("jyact.jail", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        IAJail.OpenCase(h, IA.HasFlag(h, "corrupt") ? "贪墨" : "考成连下");
                        IA.SetFlag(h, "corrupt", false);
                        ClearPick();
                        IAMenu.Open("ia_jy_tan");
                    }), false, 2, false, null);

                s.AddGameMenuOption("ia_jy_tan_act", "ia_jyact_dismiss", "罢官为民 · 不抄家，留其体面",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("jyact.dismiss", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        ImperialCabinetBehavior.StripAllOfficials(h);
                        IA.SetFlag(h, "corrupt", false);
                        IA.SetInt(h, "kcneg", 0);
                        IA.Notify("诏罢 " + IARanks.Name(h) + " 官，归里为民。");
                        ClearPick();
                        IAMenu.Open("ia_jy_tan");
                    }), false, 3, false, null);

                s.AddGameMenuOption("ia_jy_tan_act", "ia_jyact_admonish", "申饬留用 · 记过一次，观其后效",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("jyact.admonish", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        IA.SetFlag(h, "corrupt", false);
                        IA.SetInt(h, "kcneg", 0);
                        IA.Notify("申饬 " + IARanks.Name(h) + "，令其戴罪视事。");
                        ClearPick();
                        IAMenu.Open("ia_jy_tan");
                    }), false, 4, false, null);

                s.AddGameMenuOption("ia_jy_tan_act", "ia_jyact_release", "免于追究 · 销案不问",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("jyact.release", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        IA.SetFlag(h, "corrupt", false);
                        IA.SetInt(h, "kcneg", 0);
                        IA.Notify("免究 " + IARanks.Name(h) + "，此案注销。");
                        ClearPick();
                        IAMenu.Open("ia_jy_tan");
                    }), false, 5, false, null);

                s.AddGameMenuOption("ia_jy_tan_act", "ia_jyact_back", "返回缉贪名册",
                    IAMenu.Cond(() => true), IAMenu.Act("jyact.back", () =>
                    {
                        ClearPick();
                        IAMenu.Open("ia_jy_tan");
                    }), false, 99, false, null);
            });
        }

        // ==================================================================
        // 实事
        // ==================================================================

        private static void ProbeSettlement(Settlement st)
        {
            IA.Safe("JY.ProbeSettlement", () =>
            {
                if (st == null) return;
                if (!Pay(Fee(CostSettle))) return;
                Credit();
                string owner = st.OwnerClan != null && st.OwnerClan.Kingdom != null
                    ? st.OwnerClan.Kingdom.Name.ToString() : "无主";
                string garrison = "不明", food = "不明", loyal = "不明", pros = "不明", sec = "不明";
                IA.Safe("JY.TownIntel", () =>
                {
                    if (st.Town == null) return;
                    try
                    {
                        MobileParty gar = st.Town.GarrisonParty;
                        garrison = gar != null && gar.MemberRoster != null ? gar.MemberRoster.TotalManCount.ToString() : "0";
                    }
                    catch { }
                    try { food = ((int)st.Town.FoodStocks).ToString(); } catch { }
                    try { loyal = ((int)st.Town.Loyalty).ToString(); } catch { }
                    try { pros = ((int)st.Town.Prosperity).ToString(); } catch { }
                    try { sec = ((int)st.Town.Security).ToString(); } catch { }
                });
                IA.Notify("缇骑密报 · " + st.Name + "（" + owner + "）：驻军 " + garrison +
                          " ｜ 存粮 " + food + " ｜ 忠诚 " + loyal + " ｜ 安防 " + sec + " ｜ 繁荣 " + pros + "。");
                IA.Log("JY probe settlement " + st.StringId);
            });
        }

        private static void ProbeLord(Hero h)
        {
            IA.Safe("JY.ProbeLord", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) return;
                if (!Pay(Fee(CostLord))) return;
                Credit();
                string king = h.Clan != null && h.Clan.Kingdom != null ? h.Clan.Kingdom.Name.ToString() : "无国";
                string men = h.PartyBelongedTo != null ? PartyMen(h).ToString() : "无兵";
                string rel = IAPick.RelationTag(h, IA.Player);
                string office = OfficeTagOf(h);
                IA.Notify("缇骑密报 · " + IARanks.Name(h) + "（" + king + "）：拥兵 " + men +
                          " ｜ " + rel + " ｜ " + office + "。");
                IA.Log("JY probe lord " + h.StringId);
            });
        }

        private static Hero PickHero()
        {
            return IA.Safe("JY.PickHero", () =>
            {
                Hero p = IA.Player;
                if (p == null) return (Hero)null;
                string id = IA.GetMeta(p, "jytanpick");
                return string.IsNullOrEmpty(id) ? null : Hero.Find(id);
            }, null);
        }

        private static void ClearPick()
        {
            IA.Safe("JY.ClearPick", () =>
            {
                if (IA.Player != null) IA.SetMeta(IA.Player, "jytanpick", "");
            });
        }

        private static void Seize(Hero h)
        {
            IA.Safe("JY.Seize", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) return;
                Hero p = IA.Player;
                // 玩家为空时旧版先扣 h.Gold 再向空玩家转账，异常被吞 → 赃银凭空蒸发。
                if (p == null) return;
                if (Jy() == null) { IA.Notify("锦衣卫指挥使缺位，无人奉诏缉贪。"); return; }
                int took = 0;
                try
                {
                    took = h.Gold * 3 / 10;
                    if (took > 0) { h.ChangeHeroGold(-took); p.ChangeHeroGold(took); }
                }
                catch (Exception ex) { IA.LogException("JY.Seize", ex); }
                IA.SetFlag(h, "corrupt", false);
                IA.SetInt(h, "kcneg", 0);
                Credit();
                IA.Notify("缇骑查抄 " + IARanks.Name(h) + "：" +
                          (took > 0 ? "追赃 " + took + " 金入库。" : "其家无余财，薄惩示警。"));
                IA.Log("JY seize " + h.StringId + " took=" + took);
            });
        }

        private static void Sweep()
        {
            IA.Safe("JY.Sweep", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (!Pay(Fee(CostSweep))) return;
                Credit();
                IA.SetInt(p, "jysao_day", IATick.Today);
                int enemies = 0, corrupt = 0, absent = 0;
                MobileParty biggest = null; int bigMen = 0;
                Kingdom k = IA.PlayerKingdom;
                IA.Safe("JY.SweepScan", () =>
                {
                    foreach (MobileParty mp in MobileParty.All)
                    {
                        if (mp == null || !mp.IsActive || mp.MapFaction == null) continue;
                        if (mp.MemberRoster == null || mp.MemberRoster.TotalManCount <= 0) continue;
                        bool hostile = k != null && mp.MapFaction is Kingdom fk && k.IsAtWarWith(fk);
                        if (!hostile) continue;
                        enemies++;
                        int men = mp.MemberRoster.TotalManCount;
                        if (men > bigMen) { bigMen = men; biggest = mp; }
                    }
                });
                IA.Safe("JY.SweepCourt", () =>
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || !IA.IsAliveAndActive(h) || h == p) continue;
                        if (IA.HasFlag(h, "corrupt")) corrupt++;
                        else if (IA.GetInt(h, "kcneg") >= 1) corrupt++;
                        bool holds = !string.IsNullOrEmpty(IA.GetMeta(h, "office2")) ||
                                     !string.IsNullOrEmpty(IA.GetMeta(h, "jd")) ||
                                     IAKaoCheng.HoldsJxSeat(h);
                        if (holds && !IAKaoCheng.IsAtPost(h) && h.PartyBelongedTo != null &&
                            h.PartyBelongedTo.LeaderHero == h) absent++;
                    }
                });
                string report = "缇骑大索天下：敌境之军 " + enemies + " 支" +
                                (biggest != null ? "，最巨者 " + biggest.Name + "（" + bigMen + " 众）" : "") +
                                " ｜ 缉贪在册 " + corrupt + " 人 ｜ 官员未赴任 " + absent + " 员。";
                IA.Notify(report);
                IA.Log("JY sweep: " + report);
            });
        }

        private static int SweepLeft()
        {
            return IA.Safe("JY.SweepLeft", () =>
            {
                Hero p = IA.Player;
                if (p == null) return 0;
                int last = IA.GetInt(p, "jysao_day", -99);
                int left = IAKaoCheng.CheckInterval - (IATick.Today - last);
                return left > 0 ? left : 0;
            }, 0);
        }

        // ==================================================================
        // 名册
        // ==================================================================

        private static List<Settlement> FortList()
        {
            return IA.Safe("JY.FortList", () =>
            {
                Hero p = IA.Player;
                var list = new List<Settlement>();
                if (p == null) return list;
                foreach (Settlement st in Settlement.All)
                {
                    if (st == null || !st.IsFortification) continue;
                    list.Add(st);
                }
                MobileParty main = MobileParty.MainParty;
                if (main != null)
                    list.Sort((a, b) => a.Position.Distance(main.Position).CompareTo(b.Position.Distance(main.Position)));
                return list;
            }, new List<Settlement>());
        }

        private static List<Hero> LordList()
        {
            return IA.Safe("JY.LordList", () =>
            {
                Hero p = IA.Player;
                var list = new List<Hero>();
                if (p == null) return list;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                    if (h.Clan == null) continue;
                    if (h.Clan.Kingdom == null) continue;
                    if (h.Clan.Leader != h && h.PartyBelongedTo == null) continue;   // 只列领主与带兵者
                    list.Add(h);
                }
                list.Sort((a, b) => string.CompareOrdinal(
                    a.Clan != null && a.Clan.Kingdom != null ? a.Clan.Kingdom.Name.ToString() : "",
                    b.Clan != null && b.Clan.Kingdom != null ? b.Clan.Kingdom.Name.ToString() : ""));
                return list;
            }, new List<Hero>());
        }

        private static List<Hero> CorruptList()
        {
            return IA.Safe("JY.CorruptList", () =>
            {
                Hero p = IA.Player;
                var list = new List<Hero>();
                if (p == null) return list;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                    if (IA.HasFlag(h, "corrupt") || IA.GetInt(h, "kcneg") >= 1)
                        list.Add(h);
                }
                return list;
            }, new List<Hero>());
        }

        private static int PartyMen(Hero h)
        {
            return IA.Safe("JY.PartyMen", () =>
            {
                MobileParty mp = h != null ? h.PartyBelongedTo : null;
                return mp != null && mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
            }, 0);
        }

        private static string OfficeTagOf(Hero h)
        {
            return IA.Safe("JY.OfficeTag", () =>
            {
                if (h == null) return "白身";
                string o2 = IA.GetMeta(h, "office2");
                if (!string.IsNullOrEmpty(o2))
                {
                    int r; int.TryParse(o2, out r);
                    bool civil = IA.GetMeta(h, "offcivil") == "1";
                    string[] c = { "丞相", "尚书", "郡守", "县令", "加官" };
                    string[] m = { "大将军", "都督", "校尉" };
                    return civil ? (r >= 0 && r < c.Length ? c[r] : "文官") : (r >= 0 && r < m.Length ? m[r] : "武官");
                }
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "jd"))) return "节度使";
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "jy"))) return "锦衣卫指挥使";
                return IARanks.RankNameOf(h);
            }, "白身");
        }

        // ==================================================================
        // 每日：欠饷标记清理（缴足即复）
        // ==================================================================

        internal static void OnDaily()
        {
            IA.Safe("JY.OnDaily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (Jy() == null) { IA.SetInt(p, "jyunpaid", 0); return; }
                if (p.Gold >= 20) IA.SetInt(p, "jyunpaid", 0);
            });
        }
    }
}
