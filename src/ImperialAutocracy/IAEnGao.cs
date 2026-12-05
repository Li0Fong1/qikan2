using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;

namespace ImperialAutocracy
{
    /// <summary>
    /// 皇恩浩荡：皇帝可越过军功门槛，单独给某位将领升军职、晋节加兵权、
    /// 赐军功、赐精兵。军职仍受员额约束，赐兵严格按队伍上限，
    /// 所有操作都做空值与边界兜底，不会因某个人物异常而卡退。
    /// </summary>
    internal static class IAEnGao
    {
        private const string MenuId = "ia_grace";
        private const string ActId = "ia_grace_act";
        private const string PageKey = "gracepage";
        private const int PerPage = 10;

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Grace.Register", () =>
            {
                s.AddGameMenu(MenuId, "皇恩浩荡 · 恩赏诸将",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_grace_status", () =>
                {
                    int n = GraceList().Count;
                    return n > 0 ? "可恩赏将领 " + n + " 人" : "本国暂无可恩赏之将。";
                });
                s.AddGameMenuOption(MenuId, "ia_grace_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("grace.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < PerPage; i++)
                {
                    int idx = i;
                    string oid = "ia_grace_" + i;
                    IAMenu.Text(oid, () => GraceLine(idx));
                    s.AddGameMenuOption(MenuId, oid, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = GraceList();
                            return IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count) * PerPage + idx < list.Count;
                        }),
                        IAMenu.Act("grace.pick." + i, () =>
                        {
                            List<Hero> list = GraceList();
                            int at = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count) * PerPage + idx;
                            if (at < 0 || at >= list.Count) return;
                            Hero h = list[at];
                            if (h == null) return;
                            IA.SetMeta(IA.Player, "gracepick", h.StringId ?? "");
                            IAMenu.Open(ActId);
                        }), false, 1 + i, false, null);
                }

                s.AddGameMenuOption(MenuId, "ia_grace_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage(PageKey) > 0),
                    IAMenu.Act("grace.prev", () =>
                    {
                        IAPick.SetPage(PageKey, Math.Max(0, IAPick.GetPage(PageKey) - 1));
                        IAMenu.Reopen(MenuId);
                    }), false, 20, false, null);
                s.AddGameMenuOption(MenuId, "ia_grace_next", "下一页",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("grace.next", () =>
                    {
                        List<Hero> list = GraceList();
                        int max = Math.Max(0, IAPick.PageCount(list.Count) - 1);
                        IAPick.SetPage(PageKey, Math.Min(max, IAPick.GetPage(PageKey) + 1));
                        IAMenu.Reopen(MenuId);
                    }), false, 21, false, null);
                s.AddGameMenuOption(MenuId, "ia_grace_leave", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("grace.leave", () => IAMenu.Open("ia_mil_more")), true, 99, false, null);

                // ---------------- 单人恩赏 ----------------
                s.AddGameMenu(ActId, "皇恩浩荡 · 恩赏",
                    a => IAMenu.RefreshMenu(ActId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_grace_head", () =>
                {
                    Hero h = PickHero();
                    if (h == null) return "";
                    return IARanks.Name(h) + " ｜ " + IAJunZhi.NameOf(h) + " ｜ " + IAMil.JieNames[IAMil.Jie(h)] +
                           " ｜ 兵 " + MenOf(h) + "/" + CapOf(h);
                });
                s.AddGameMenuOption(ActId, "ia_grace_head", " ",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("grace.head.noop", () => { }), false, 0, false, null);

                s.AddGameMenuOption(ActId, "ia_grace_rank", "升军职一级 · 皇恩免军功",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("grace.rank", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        IAJunZhi.AppointByGrace(h, IAJunZhi.LevelOf(h) + 1);
                        IAMenu.Reopen(ActId);
                    }), false, 1, false, null);

                s.AddGameMenuOption(ActId, "ia_grace_jie", "晋节一级 · 加兵权",
                    IAMenu.Cond(() => PickHero() != null && IAMil.Jie(PickHero()) < 5),
                    IAMenu.Act("grace.jie", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        IAMil.GrantJieByGrace(h, IAMil.Jie(h) + 1);
                        IAMenu.Reopen(ActId);
                    }), false, 2, false, null);

                s.AddGameMenuOption(ActId, "ia_grace_merit", "赐军功 500",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("grace.merit", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        IA.SetInt(h, "merit", IA.GetInt(h, "merit") + 500);
                        IA.Notify("皇恩：赐 " + IARanks.Name(h) + " 军功 500。");
                        IAMenu.Reopen(ActId);
                    }), false, 3, false, null);

                s.AddGameMenuOption(ActId, "ia_grace_troop", "赐精兵 100 · 受队伍上限",
                    IAMenu.Cond(() => PickHero() != null), IAMenu.Act("grace.troop", () =>
                    {
                        Hero h = PickHero();
                        if (h == null) return;
                        IAMil.GrantTroops(h, 100);
                        IAMenu.Reopen(ActId);
                    }), false, 4, false, null);

                s.AddGameMenuOption(ActId, "ia_grace_back", "返回名册",
                    IAMenu.Cond(() => true), IAMenu.Act("grace.back", () =>
                    {
                        ClearPick();
                        IAMenu.Open(MenuId);
                    }), true, 99, false, null);
            });
        }

        private static Hero PickHero()
        {
            return IA.Safe("Grace.Pick", () =>
            {
                Hero p = IA.Player;
                if (p == null) return (Hero)null;
                string id = IA.GetMeta(p, "gracepick");
                return string.IsNullOrEmpty(id) ? null : Hero.Find(id);
            }, null);
        }

        private static void ClearPick()
        {
            IA.Safe("Grace.Clear", () =>
            {
                if (IA.Player != null) IA.SetMeta(IA.Player, "gracepick", "");
            });
        }

        /// <summary>可恩赏对象：本国成年、在世、非俘虏的领主与伙伴。</summary>
        private static List<Hero> GraceList()
        {
            return IAPick.Cached("mil|grace", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                Kingdom k = IA.PlayerKingdom;
                if (p == null) return list;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                    if (h.IsChild || h.Age < 18f) continue;
                    if (h.Clan == null) continue;
                    // 有国则取本国将领；未立国时退化为本家伙伴与亲族。
                    if (k != null) { if (h.Clan.Kingdom != k) continue; }
                    else if (h.Clan != p.Clan) continue;
                    bool prisoner = false;
                    try { prisoner = h.IsPrisoner; } catch { }
                    if (prisoner) continue;
                    if (!list.Contains(h)) list.Add(h);
                }
                list.Sort((a, b) =>
                {
                    int ja = IAMil.Jie(a), jb = IAMil.Jie(b);
                    if (ja != jb) return jb.CompareTo(ja);
                    int ma = IA.GetInt(a, "merit"), mb = IA.GetInt(b, "merit");
                    if (ma != mb) return mb.CompareTo(ma);
                    return string.Compare(IARanks.Name(a), IARanks.Name(b), StringComparison.Ordinal);
                });
                return list;
            });
        }

        private static string GraceLine(int idx)
        {
            return IA.Safe("Grace.Line", () =>
            {
                List<Hero> list = GraceList();
                int at = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count) * PerPage + idx;
                if (at < 0 || at >= list.Count) return "";
                Hero h = list[at];
                if (h == null) return "";
                return IARanks.Name(h) + " · " + IAJunZhi.NameOf(h) + " · " + IAMil.JieNames[IAMil.Jie(h)] +
                       " · 兵 " + MenOf(h) + "/" + CapOf(h);
            }, "");
        }

        private static int MenOf(Hero h)
        {
            if (h == null) return 0;
            try
            {
                MobileParty mp = h.PartyBelongedTo;
                return mp != null && mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
            }
            catch { return 0; }
        }

        private static int CapOf(Hero h)
        {
            if (h == null) return 0;
            try
            {
                MobileParty mp = h.PartyBelongedTo;
                return mp != null && mp.Party != null ? mp.Party.PartySizeLimit : 0;
            }
            catch { return 0; }
        }
    }
}
