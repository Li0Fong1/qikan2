using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 六部部务：把六部从「每日自动给点数」变成「要下旨、要拨钱、要等工期、会出岔子」的实事。
    ///
    /// 原先六部只有被动加成（户部日进 150 金、工部涨 2 点繁荣……），玩家除了换人没有别的事可做。
    /// 这里给每部配上真正的政务：
    ///   · 户部——盐铁官营（设监、日课盐利）、清丈田亩（重定税基，豪强怨）
    ///   · 工部——修渠灌田（涨村庄户数）、筑城郭（涨治安）
    ///   · 兵部——设牧监（定期贡马，马是真的进队伍）、整饬军械（补兵、提士气）
    ///   · 吏部——巡察州县（真黜贪惰之官、真擢贤能）
    ///   · 礼部——发卖度牒（来钱快，但占田减户、民心受损，卖多了出乱子）
    ///   · 刑部——清理积案（把诏狱里积压的旧案按律拟结，抄没赃银入库）
    ///
    /// 工程有工期，每日推进；完工当日才生效，并记入大事记。所有状态存玩家 meta。
    /// </summary>
    internal static class IABuWu
    {
        internal const string MenuId = "ia_bu";
        internal const string DetailId = "ia_bu_d";

        private static readonly string[] DeptKeys = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };
        private static readonly string[] DeptNames = { "吏部", "户部", "礼部", "兵部", "刑部", "工部" };
        private static readonly string[] DeptDuty =
        {
            "掌百官考课、巡察黜陟", "掌天下钱粮、盐铁税基", "掌礼乐祭祀、度牒外交",
            "掌征募调遣、马政军械", "掌刑名按劾、积案审结", "掌工造营缮、水利城郭",
        };

        private class Proj
        {
            internal string Key;      // 存档标识
            internal string Dept;
            internal string Name;
            internal string Desc;
            internal int Cost;
            internal int Days;
            internal bool NeedTarget;
        }

        private static readonly Proj[] Projs =
        {
            new Proj{ Key="salt",  Dept="hubu",  Name="盐铁官营", Desc="择一城设盐铁监，日课盐利，永不罢", Cost=3000, Days=20, NeedTarget=true },
            new Proj{ Key="land",  Dept="hubu",  Name="清丈田亩", Desc="丈量隐田、重定税基，日增田赋（民心 -3）", Cost=1200, Days=12 },
            new Proj{ Key="canal", Dept="gongbu",Name="修渠灌田", Desc="择一村庄开渠，增户数、涨繁荣", Cost=2000, Days=25, NeedTarget=true },
            new Proj{ Key="wall",  Dept="gongbu",Name="筑城郭",   Desc="择一城镇修城，治安大增、繁荣上涨", Cost=3500, Days=35, NeedTarget=true },
            new Proj{ Key="horse", Dept="bingbu",Name="设牧监",   Desc="择一村庄设牧监，每 20 日贡马入军", Cost=2500, Days=30, NeedTarget=true },
            new Proj{ Key="arm",   Dept="bingbu",Name="整饬军械", Desc="修械备甲，补兵十五、士气提振", Cost=1500, Days=10 },
            new Proj{ Key="xuncha",Dept="libu",  Name="巡察州县", Desc="遣御史巡行，黜贪惰、擢贤能、收民心", Cost=600,  Days=7 },
        };

        // ==================================================================
        // 状态存取
        // ==================================================================

        private static string SelDept()
        {
            Hero p = IA.Player;
            if (p == null) return "hubu";
            string v = IA.GetMeta(p, "bw_sel");
            return Array.IndexOf(DeptKeys, v) >= 0 ? v : "hubu";
        }

        private static void SetSelDept(string k)
        {
            Hero p = IA.Player;
            if (p != null) IA.SetMeta(p, "bw_sel", k);
        }

        /// <summary>在建工程：key|settleId|finishDay|cost；无则空。</summary>
        private static string ActiveRaw(string dept)
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string raw = IA.GetMeta(p, "bwp_" + dept);
            return string.IsNullOrEmpty(raw) ? null : raw;
        }

        private static Proj ActiveProj(string dept)
        {
            string raw = ActiveRaw(dept);
            if (string.IsNullOrEmpty(raw)) return null;
            string[] f = raw.Split('|');
            if (f.Length < 4) return null;
            return Projs.FirstOrDefault(x => x.Key == f[0]);
        }

        private static int ActiveFinish(string dept)
        {
            string raw = ActiveRaw(dept);
            if (string.IsNullOrEmpty(raw)) return 0;
            string[] f = raw.Split('|');
            int d;
            return (f.Length >= 4 && int.TryParse(f[2], out d)) ? d : 0;
        }

        private static string ActiveTarget(string dept)
        {
            string raw = ActiveRaw(dept);
            if (string.IsNullOrEmpty(raw)) return null;
            string[] f = raw.Split('|');
            return f.Length >= 2 ? f[1] : null;
        }

        private static void ClearActive(string dept)
        {
            Hero p = IA.Player;
            if (p != null) IA.DropMeta(p, "bwp_" + dept);
        }

        // ==================================================================
        // 目标城邑
        // ==================================================================

        private static List<Settlement> Candidates(bool village, bool townOnly = false)
        {
            var list = new List<Settlement>();
            Hero p = IA.Player;
            if (p == null) return list;
            try
            {
                if (p.Clan != null)
                    foreach (Settlement s in p.Clan.Settlements)
                    {
                        if (s == null) continue;
                        if (village) { if (s.Village != null) list.Add(s); }
                        else if (s.Town != null && (!townOnly || s.IsTown)) list.Add(s);
                    }
                if (list.Count == 0)
                {
                    Kingdom k = IA.PlayerKingdom;
                    foreach (Settlement s in Settlement.All)
                    {
                        if (s == null || s.MapFaction != k) continue;
                        if (village) { if (s.Village != null) list.Add(s); }
                        else if (s.Town != null && (!townOnly || s.IsTown)) list.Add(s);
                    }
                }
            }
            catch (Exception ex) { IA.LogException("BuWu.Candidates", ex); }
            return list;
        }

        /// <summary>按工程类型取候选地：盐铁须在城镇（城堡无市），水利牧监在村庄，筑城不限。</summary>
        private static List<Settlement> CandOf(Proj pj)
        {
            if (pj == null) return new List<Settlement>();
            return Candidates(pj.Key == "canal" || pj.Key == "horse", pj.Key == "salt");
        }

        private static Settlement TargetOf(string dept, Proj pj)
        {
            if (pj == null || !pj.NeedTarget) return null;
            var list = CandOf(pj);
            if (list.Count == 0) return null;
            Hero p = IA.Player;
            int idx = p != null ? IA.GetInt(p, "bw_ti_" + dept) : 0;
            if (idx < 0 || idx >= list.Count) idx = 0;
            return list[idx];
        }

        private static void CycleTarget(string dept, Proj pj)
        {
            var list = CandOf(pj);
            if (list.Count <= 1) { IA.Notify("本家别无他处可择。"); return; }
            Hero p = IA.Player;
            if (p == null) return;
            int idx = (IA.GetInt(p, "bw_ti_" + dept) + 1) % list.Count;
            IA.SetInt(p, "bw_ti_" + dept, idx);
        }

        // ==================================================================
        // 兴办 / 督工
        // ==================================================================

        private static bool CanStart(string dept, Proj pj)
        {
            Hero p = IA.Player;
            if (p == null || pj == null) return false;
            if (ActiveRaw(dept) != null) return false;
            if (p.Gold < pj.Cost) return false;
            if (pj.NeedTarget && TargetOf(dept, pj) == null) return false;
            return true;
        }

        private static void Start(string dept, Proj pj)
        {
            IA.Safe("BuWu.Start", () =>
            {
                Hero p = IA.Player;
                if (p == null || pj == null) return;
                if (ActiveRaw(dept) != null) { IA.Notify(DeptName(dept) + "已有工程在办，须待其完工。"); return; }
                if (p.Gold < pj.Cost) { IA.Notify("内库不足 " + pj.Cost + " 金。"); return; }
                Settlement tgt = TargetOf(dept, pj);
                if (pj.NeedTarget && tgt == null) { IA.Notify("本家无城邑可择。"); return; }

                // 尚书缺位则部务效能减半：以工期加倍落实（最简且可存档复原）。
                bool hasBu = ImperialCabinetBehavior.HasBu(dept);
                int days = hasBu ? pj.Days : pj.Days * 2;

                p.ChangeHeroGold(-pj.Cost);
                IABudget.Add("works", pj.Cost);
                string rec = pj.Key + "|" + (tgt != null ? tgt.StringId : "") + "|" + (IATick.Today + days) + "|" + pj.Cost;
                IA.SetMeta(p, "bwp_" + dept, rec);
                IA.Notify(DeptName(dept) + "兴办" + pj.Name + "：" + pj.Cost + " 金，" + days + " 日工竣" +
                          (tgt != null ? "（" + tgt.Name.ToString() + "）" : "") +
                          (hasBu ? "" : "（尚书缺位，工期加倍）") + "。");
                IA.Log("BuWu start: " + dept + "/" + pj.Key + " tgt=" + (tgt != null ? tgt.StringId : "-") +
                       " finish=" + (IATick.Today + days) + " hasBu=" + hasBu);
                ImperialDynastyBehavior.Annal(DeptName(dept) + "兴" + pj.Name + "之役。");
            });
        }

        private static void Urge(string dept)
        {
            IA.Safe("BuWu.Urge", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                string raw = ActiveRaw(dept);
                if (string.IsNullOrEmpty(raw)) return;
                if (p.Gold < 400) { IA.Notify("督工需 400 金犒赏匠役。"); return; }
                string[] f = raw.Split('|');
                int fin;
                if (f.Length < 4 || !int.TryParse(f[2], out fin)) return;
                p.ChangeHeroGold(-400);
                IABudget.Add("works", 400);
                fin = Math.Max(IATick.Today + 1, fin - 3);
                f[2] = fin.ToString();
                IA.SetMeta(p, "bwp_" + dept, string.Join("|", f));
                IA.Notify("加派匠役，工期提前三日。");
            });
        }

        // ==================================================================
        // 每日推进
        // ==================================================================

        internal static void OnDaily()
        {
            IA.Safe("BuWu.Daily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;

                // 1) 已设官监的持续收益
                int salt = IA.GetInt(p, "bw_salt");
                if (salt > 0)
                {
                    int g = 60 * salt;
                    p.ChangeHeroGold(g);
                    IABudget.Add("salt", g);
                }
                int land = IA.GetInt(p, "bw_land");
                if (land > 0)
                {
                    int g = 25 * land;
                    p.ChangeHeroGold(g);
                    IABudget.Add("land", g);
                }

                // 2) 牧监贡马：每 20 日一次
                int horse = IA.GetInt(p, "bw_horse");
                if (horse > 0 && IATick.Today % 20 == 0) GiveHorses(horse * 3);

                // 3) 工程推进
                foreach (string dept in DeptKeys)
                {
                    string raw = ActiveRaw(dept);
                    if (string.IsNullOrEmpty(raw)) continue;
                    string[] f = raw.Split('|');
                    if (f.Length < 4) { ClearActive(dept); continue; }
                    int fin;
                    if (!int.TryParse(f[2], out fin)) { ClearActive(dept); continue; }
                    if (IATick.Today < fin) continue;
                    Complete(dept, f[0], f.Length > 1 ? f[1] : "");
                    ClearActive(dept);
                }
            });
        }

        private static void Complete(string dept, string projKey, string settleId)
        {
            IA.Safe("BuWu.Complete", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                Proj pj = Projs.FirstOrDefault(x => x.Key == projKey);
                if (pj == null) return;
                Settlement s = null;
                try { if (!string.IsNullOrEmpty(settleId)) s = Settlement.Find(settleId); } catch { }
                string where = s != null ? s.Name.ToString() : "";

                // 校验目标城归属：工程期间城可能被敌方攻占，完工收益不能白给敌城。
                bool belongsToUs = s != null && p.Clan != null && s.OwnerClan != null && s.OwnerClan == p.Clan;
                if (s != null && !belongsToUs)
                {
                    IA.Notify("然所择之地已易主，工无所得。");
                    IA.Log("BuWu.Complete skipped (foreign owner): " + projKey + " @ " + where);
                    return;
                }
                string msg = "";

                switch (projKey)
                {
                    case "salt":
                    {
                        int n = IA.GetInt(p, "bw_salt") + 1;
                        IA.SetInt(p, "bw_salt", n);
                        msg = "盐铁监成，" + where + "岁课盐利，日进 " + (60 * n) + " 金。";
                        break;
                    }
                    case "land":
                    {
                        int n = IA.GetInt(p, "bw_land") + 1;
                        IA.SetInt(p, "bw_land", n);
                        int bonus = 1500 + 300 * n;
                        p.ChangeHeroGold(bonus);
                        IABudget.Add("land", bonus);
                        ImperialCabinetBehavior.AdjustMinxin(-3);
                        msg = "清丈事竣，隐田尽出，得银 " + bonus + " 两；豪强怨望，民心 -3。";
                        break;
                    }
                    case "canal":
                    {
                        if (s != null && s.Village != null)
                        {
                            float before = s.Village.Hearth;
                            s.Village.Hearth = before + 60f;
                            if (s.Village.Bound != null && s.Village.Bound.Town != null)
                                s.Village.Bound.Town.Prosperity += 30f;
                            ImperialCabinetBehavior.AdjustMinxin(3);
                            msg = where + "渠成，增户 60（现 " + (int)s.Village.Hearth + " 户），民心 +3。";
                        }
                        else msg = "渠成，然所择之地已易主，工无所得。";
                        break;
                    }
                    case "wall":
                    {
                        if (s != null && s.Town != null)
                        {
                            s.Town.Security = Math.Min(100f, s.Town.Security + 20f);
                            s.Town.Prosperity += 100f;
                            msg = where + "城郭告成，治安 +20，繁荣 +100。";
                        }
                        else msg = "城工毕，然地已易主。";
                        break;
                    }
                    case "horse":
                    {
                        int n = IA.GetInt(p, "bw_horse") + 1;
                        IA.SetInt(p, "bw_horse", n);
                        msg = where + "牧监立，每 20 日贡马 " + (n * 3) + " 匹。";
                        break;
                    }
                    case "arm":
                    {
                        // 军械整饬不再往玩家队伍投兵，改充实京师守军（受上限约束）
                        int add = IADuty.AddGarrison(IAOfficials.Capital(), 15);
                        try { if (p.PartyBelongedTo != null) p.PartyBelongedTo.RecentEventsMorale += 5f; } catch { }
                        msg = "军械整饬，京师拨守军 " + add + " 人，士气 +5。";
                        break;
                    }
                    case "xuncha":
                    {
                        int demoted = DemoteLazy();
                        ImperialCabinetBehavior.AdjustMinxin(2);
                        IAPolitics.BumpAuthority(1);
                        msg = "御史巡行州县，黜贪惰 " + demoted + " 员，民心 +2，皇权 +1。";
                        break;
                    }
                }

                IA.Notify(DeptName(dept) + "：" + msg);
                ImperialDynastyBehavior.Annal(msg);
                IA.Log("BuWu complete: " + dept + "/" + projKey + " " + msg);
            });
        }

        /// <summary>巡察：真把政绩垫底又占着官位的官罢掉。</summary>
        private static int DemoteLazy()
        {
            return IA.Safe("BuWu.Demote", () =>
            {
                int n = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    if (h == IA.Player) continue;
                    string o2 = IA.GetMeta(h, "office2");
                    if (string.IsNullOrEmpty(o2) || o2 == "0") continue;   // 只处理有实职者
                    if (IA.GetInt(h, "gov", 50) >= 15) continue;
                    ImperialCabinetBehavior.StripAllPosts(h);
                    IA.Rel(h, -20);
                    n++;
                    if (n >= 4) break;
                }
                return n;
            }, 0);
        }

        private static void GiveHorses(int count)
        {
            IA.Safe("BuWu.Horses", () =>
            {
                Hero p = IA.Player;
                if (p == null || count <= 0) return;
                ItemObject horse = FindHorse();
                if (horse == null)
                {
                    p.ChangeHeroGold(count * 200);
                    IA.Notify("牧监贡马无处安置，折银 " + (count * 200) + " 两。");
                    return;
                }
                if (p.PartyBelongedTo == null)
                {
                    p.ChangeHeroGold(count * 200);
                    IA.Notify("牧监贡马折银 " + (count * 200) + " 两入内库。");
                    return;
                }
                p.PartyBelongedTo.ItemRoster.AddToCounts(horse, count);
                IA.Notify("牧监贡马 " + count + " 匹入军。");
                IA.Log("BuWu horses: " + count + " item=" + horse.StringId);
            });
        }

        private static ItemObject FindHorse()
        {
            return IA.Safe("BuWu.FindHorse", () =>
            {
                var mgr = MBObjectManager.Instance;
                if (mgr == null) return null;
                ItemObject h = mgr.GetObject<ItemObject>("empire_horse");
                if (h != null) return h;
                foreach (ItemObject it in mgr.GetObjectTypeList<ItemObject>())
                {
                    if (it == null) continue;
                    if (it.ItemType == ItemObject.ItemTypeEnum.Horse && !it.NotMerchandise) return it;
                }
                return null;
            }, null);
        }

        // ==================================================================
        // 实例政务（礼部度牒 / 刑部清案）
        // ==================================================================

        private static void SellMonkCertificate()
        {
            IA.Safe("BuWu.Dujie", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int n = IA.GetInt(p, "bw_monk");
                int gain = Math.Max(600, 2200 - 400 * Math.Max(0, n - 2));
                p.ChangeHeroGold(gain);
                IABudget.Add("other", gain);
                IA.SetInt(p, "bw_monk", n + 1);
                ImperialCabinetBehavior.AdjustMinxin(-4);
                string extra = "";
                if (n + 1 >= 3)
                {
                    // 寺院占田：真扣一处村庄的户数
                    Settlement v = Candidates(true).FirstOrDefault();
                    if (v != null && v.Village != null)
                    {
                        v.Village.Hearth = Math.Max(50f, v.Village.Hearth - 40f);
                        extra = "；" + v.Name.ToString() + "寺院占田，减户 40";
                    }
                }
                IA.Notify("发卖度牒 " + gain + " 两入库，民心 -4" + extra + "。");
                ImperialDynastyBehavior.Annal("礼部发卖度牒，" + gain + " 两入库。");
            });
        }

        private static void ClearColdCases()
        {
            IA.Safe("BuWu.Qingsu", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                var list = IAJail.Cases();
                if (list.Count == 0) { IA.Notify("诏狱无案可结。"); return; }
                int done = 0;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (IATick.Today - list[i].Day < 15) continue;
                    IAJail.Verdict(i, 1);      // 罚金：抄没赃银入库，留用察看
                    done++;
                    if (done >= 3) break;
                }
                if (done == 0) { IA.Notify("案皆新立，尚须勘问，未及拟结。"); return; }
                IA.Notify("刑部清理积案 " + done + " 件，赃银入库。");
            });
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        private static string DeptName(string key)
        {
            int i = Array.IndexOf(DeptKeys, key);
            return i >= 0 ? DeptNames[i] : "六部";
        }

        private static string StatusLine()
        {
            return IA.Safe("BuWu.Status", () =>
            {
                Hero p = IA.Player;
                if (p == null) return "";
                var parts = new List<string>();
                int salt = IA.GetInt(p, "bw_salt"); if (salt > 0) parts.Add("盐铁监 " + salt);
                int land = IA.GetInt(p, "bw_land"); if (land > 0) parts.Add("新丈田 " + land);
                int horse = IA.GetInt(p, "bw_horse"); if (horse > 0) parts.Add("牧监 " + horse);
                int monk = IA.GetInt(p, "bw_monk"); if (monk > 0) parts.Add("度牒 " + monk + " 道");
                int works = 0;
                foreach (string d in DeptKeys) if (ActiveRaw(d) != null) works++;
                string head = works > 0 ? "在建 " + works + " 役" : "无在建之役";
                if (parts.Count == 0) return head + " ｜ 六部皆守成法，未有新政务。";
                return head + " ｜ " + string.Join(" · ", parts.ToArray());
            }, "");
        }

        private static string DeptLine(int idx)
        {
            return IA.Safe("BuWu.DeptLine", () =>
            {
                string dept = DeptKeys[idx];
                string act = "";
                Proj pj = ActiveProj(dept);
                if (pj != null)
                {
                    int fin = ActiveFinish(dept);
                    int total = pj.Days;
                    int left = Math.Max(0, fin - IATick.Today);
                    act = " ｜ 在办 " + pj.Name + "（余 " + left + " 日 / 共 " + total + "）";
                }
                string filled = ImperialCabinetBehavior.HasBu(dept) ? "" : " ｜ 缺尚书";
                return DeptNames[idx] + " · " + DeptDuty[idx] + filled + act;
            }, "");
        }

        private static string DetailStatus()
        {
            return IA.Safe("BuWu.DetailStatus", () =>
            {
                string dept = SelDept();
                Proj pj = ActiveProj(dept);
                string head = DeptName(dept) + (ImperialCabinetBehavior.HasBu(dept) ? " · 尚书在任" : " · 尚书缺位（效能减半）");
                if (pj == null) return head + " ｜ 现无在办之役";
                int fin = ActiveFinish(dept);
                Settlement t = null;
                try { string sid = ActiveTarget(dept); if (!string.IsNullOrEmpty(sid)) t = Settlement.Find(sid); } catch { }
                return head + " ｜ 在办 " + pj.Name + (t != null ? "（" + t.Name.ToString() + "）" : "") +
                       "，尚需 " + Math.Max(0, fin - IATick.Today) + " 日";
            }, "");
        }

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("BuWu.Register", () =>
            {
                s.AddGameMenu(MenuId, "六部部务 · 兴革庶政",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_bw_status", () => StatusLine());
                s.AddGameMenuOption(MenuId, "ia_bw_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("BuWu.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < DeptKeys.Length; i++)
                {
                    int idx = i;
                    string optId = "ia_bw_d" + i;
                    IAMenu.Text(optId, () => DeptLine(idx));
                    s.AddGameMenuOption(MenuId, optId, " ",
                        // 无王国时六部日结整体停摆（cabinet 提前 return）：开工会扣费却永不推进，
                        // 故无王国期间不开放部门工程入口，避免「在办却死锁、工费不退」。
                        IAMenu.Cond(() => IA.Player != null && IA.PlayerKingdom != null),
                        IAMenu.Act("BuWu.enter." + DeptKeys[idx], () =>
                        {
                            SetSelDept(DeptKeys[idx]);
                            IAMenu.Open(DetailId);
                        }), false, 10 + i, false, null);
                }

                s.AddGameMenuOption(MenuId, "ia_bw_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("BuWu.leave", () => IAMenu.Open(IAEmpire.MenuId)),
                    true, 99, false, null);

                // ---------- 部务详情 ----------
                s.AddGameMenu(DetailId, "部务",
                    a => IAMenu.RefreshMenu(DetailId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_bwd_status", () => DetailStatus());
                s.AddGameMenuOption(DetailId, "ia_bwd_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("BuWu.dnoop", () => { }), false, 0, false, null);

                // 目标城邑（可点换一处）
                for (int i = 0; i < Projs.Length; i++)
                {
                    Proj pj = Projs[i];
                    if (!pj.NeedTarget) continue;
                    string pid = pj.Key;
                    string optId = "ia_bwd_tgt_" + pid;
                    IAMenu.Text(optId, () => TargetLine(pid));
                    s.AddGameMenuOption(DetailId, optId, " ",
                        IAMenu.Cond(() => SelDept() == DeptOf(pid) && !string.IsNullOrEmpty(TargetLine(pid))),
                        IAMenu.ActPage(DetailId, "BuWu.cycle." + pid, () => CycleTarget(DeptOf(pid), ProjOf(pid))),
                        false, 20 + i, false, null);
                }

                // 工程
                for (int i = 0; i < Projs.Length; i++)
                {
                    Proj pj = Projs[i];
                    string pid = pj.Key;
                    string optId = "ia_bwd_p_" + pid;
                    IAMenu.Text(optId, () => ProjLine(pid));
                    s.AddGameMenuOption(DetailId, optId, " ",
                        IAMenu.Cond(() => SelDept() == DeptOf(pid) && !string.IsNullOrEmpty(ProjLine(pid))),
                        IAMenu.ActPage(DetailId, "BuWu.start." + pid, () => Start(DeptOf(pid), ProjOf(pid))),
                        false, 30 + i, false, null);
                }

                // 督工
                IAMenu.Text("ia_bwd_urge", () => "督工（400 金，提前三日）");
                s.AddGameMenuOption(DetailId, "ia_bwd_urge", " ",
                    IAMenu.Cond(() => ActiveRaw(SelDept()) != null),
                    IAMenu.ActPage(DetailId, "BuWu.urge", () => Urge(SelDept())), false, 45, false, null);

                // 礼部度牒
                IAMenu.Text("ia_bwd_dujie", () => "发卖度牒（得银 · 民心 -4 · 占田减户）");
                s.AddGameMenuOption(DetailId, "ia_bwd_dujie", " ",
                    IAMenu.Cond(() => SelDept() == "libu2"),
                    IAMenu.ActPage(DetailId, "BuWu.dujie", SellMonkCertificate), false, 50, false, null);

                // 刑部清案
                IAMenu.Text("ia_bwd_qingsu", () =>
                {
                    int n = IAJail.Count;
                    return n > 0 ? "清理积案（在狱 " + n + " 人，逾 15 日者拟结）" : "清理积案（诏狱无案）";
                });
                s.AddGameMenuOption(DetailId, "ia_bwd_qingsu", " ",
                    IAMenu.Cond(() => SelDept() == "xingbu"),
                    IAMenu.ActPage(DetailId, "BuWu.qingsu", ClearColdCases), false, 51, false, null);

                s.AddGameMenuOption(DetailId, "ia_bwd_back", "返回六部",
                    IAMenu.Cond(() => true), IAMenu.Act("BuWu.dback", () => IAMenu.Open(MenuId)),
                    true, 99, false, null);
            });
        }

        private static string DeptOf(string projKey)
        {
            Proj pj = Projs.FirstOrDefault(x => x.Key == projKey);
            return pj != null ? pj.Dept : "";
        }

        private static Proj ProjOf(string projKey)
        {
            return Projs.FirstOrDefault(x => x.Key == projKey);
        }

        private static string TargetLine(string projKey)
        {
            return IA.Safe("BuWu.TargetLine", () =>
            {
                Proj pj = ProjOf(projKey);
                if (pj == null || !pj.NeedTarget) return "";
                if (SelDept() != pj.Dept) return "";
                Settlement t = TargetOf(pj.Dept, pj);
                if (t == null) return "";
                var list = CandOf(pj);
                string extra = "";
                if (t.Village != null) extra = "（现 " + (int)t.Village.Hearth + " 户）";
                else if (t.Town != null) extra = "（繁荣 " + (int)t.Town.Prosperity + "）";
                return "择地：" + t.Name.ToString() + extra + " · 点此另择（" + list.Count + " 处）";
            }, "");
        }

        private static string ProjLine(string projKey)
        {
            return IA.Safe("BuWu.ProjLine", () =>
            {
                Proj pj = ProjOf(projKey);
                if (pj == null || SelDept() != pj.Dept) return "";
                if (ActiveRaw(pj.Dept) != null) return "";
                Hero p = IA.Player;
                if (p == null) return "";
                bool afford = p.Gold >= pj.Cost;
                return pj.Name + " · " + pj.Desc + "（" + pj.Cost + " 金 / " + pj.Days + " 日" +
                       (afford ? "" : " · 金不足") + "）";
            }, "");
        }
    }
}
