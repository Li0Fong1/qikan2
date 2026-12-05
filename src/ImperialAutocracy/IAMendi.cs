using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;

namespace ImperialAutocracy
{
    /// <summary>
    /// 科举 · 座师门生。
    ///
    /// 原先中举者只是「有 jinshi 标记、可以授官」，考完就散，没有座师，也没有门生故吏——
    /// 而这恰是帝制政治里最要紧的一条线：谁取中的人，谁就是他的座师，日后门生做官，
    /// 座师便有势力；座师势大，则尾大不掉。
    ///
    /// 这里补三件事：
    ///   1. 殿试放榜即记座师（知贡举可由皇帝钦点，不点则礼部尚书主考）；
    ///   2. 门生可召见（花金养恩谊）、可拆党（夺其座师，皇权涨、关系跌）；
    ///   3. 一门门生逾八人，则每三十日生出「结党」之患，皇权自削。
    /// </summary>
    internal static class IAMendi
    {
        internal const string MenuId = "ia_mendi";
        internal const string OneId = "ia_mendi_one";

        private static string N(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : ""; } catch { return ""; }
        }

        // ==================================================================
        // 座师
        // ==================================================================

        /// <summary>本朝知贡举：钦点者优先，其次礼部尚书、首辅，皆无则朕亲策。</summary>
        internal static Hero Host()
        {
            return IA.Safe("Mendi.Host", () =>
            {
                Hero p = IA.Player;
                if (p == null) return null;
                string id = IA.GetMeta(p, "keju_host");
                if (!string.IsNullOrEmpty(id))
                {
                    Hero h = Hero.Find(id);
                    if (h != null && h.IsAlive) return h;
                    // 死键：钦点之人已故，清掉旧键，避免每次回退都指向亡者。
                    IA.DropMeta(p, "keju_host");
                }
                Hero libu2 = ImperialCabinetBehavior.HolderOfBu("libu2");
                if (libu2 != null) return libu2;
                Hero shoufu = IAInstitutionBehavior.PostHolderOf("shoufu");
                if (shoufu != null) return shoufu;
                return p;
            }, null);
        }

        /// <summary>殿试放榜后调用：给每位新科进士记下座师。</summary>
        internal static void BindMaster(List<Hero> made)
        {
            IA.Safe("Mendi.Bind", () =>
            {
                if (made == null || made.Count == 0) return;
                Hero host = Host();
                Hero p = IA.Player;
                if (host == null || p == null) return;
                string hid = host.StringId ?? "";
                int n = 0;
                foreach (Hero h in made)
                {
                    if (h == null) continue;
                    IA.SetMeta(h, "master", hid);
                    IA.DropMeta(h, "tianzi");   // 再中举者重新归座师门下，不再是「天子门生」
                    n++;
                }
                string who = host == p ? "朕" : N(host);
                IA.Notify("殿试放榜，" + who + "知贡举，新科 " + n + " 人皆出门下。");
                ImperialDynastyBehavior.Annal("殿试，" + who + "知贡举，取士 " + n + " 人。");
                IA.Log("Mendi bind: host=" + hid + " n=" + n);
            });
        }

        internal static List<Hero> DisciplesOf(string masterId)
        {
            return IA.Safe("Mendi.Disciples", () =>
            {
                var list = new List<Hero>();
                if (string.IsNullOrEmpty(masterId)) return list;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    if (IA.GetMeta(h, "master") == masterId) list.Add(h);
                }
                return list;
            }, new List<Hero>());
        }

        /// <summary>所有座师：按门下人数降序。</summary>
        internal static List<Hero> Masters()
        {
            return IA.Safe("Mendi.Masters", () =>
            {
                var map = new Dictionary<string, int>();
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    string m = IA.GetMeta(h, "master");
                    if (string.IsNullOrEmpty(m)) continue;
                    if (!map.ContainsKey(m)) map[m] = 0;
                    map[m]++;
                }
                var list = new List<Hero>();
                foreach (var kv in map)
                {
                    Hero m = Hero.Find(kv.Key);
                    if (m == null || !m.IsAlive) continue;
                    list.Add(m);
                }
                list.Sort((a, b) =>
                {
                    int ca, cb;
                    map.TryGetValue(a.StringId ?? "", out ca);
                    map.TryGetValue(b.StringId ?? "", out cb);
                    return cb.CompareTo(ca);   // 复用已建好的门生数，免去每次比较全表扫描
                });
                return list;
            }, new List<Hero>());
        }

        // ==================================================================
        // 操作
        // ==================================================================

        /// <summary>钦点知贡举：在「朕亲策 → 礼部尚书 → 首辅 → 御史大夫」间轮换。</summary>
        private static void CycleHost()
        {
            IA.Safe("Mendi.CycleHost", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                var cand = new List<Hero>();
                cand.Add(p);
                Hero a = ImperialCabinetBehavior.HolderOfBu("libu2"); if (a != null && !cand.Contains(a)) cand.Add(a);
                Hero b = IAInstitutionBehavior.PostHolderOf("shoufu"); if (b != null && !cand.Contains(b)) cand.Add(b);
                Hero c = IAInstitutionBehavior.PostHolderOf("yushi"); if (c != null && !cand.Contains(c)) cand.Add(c);
                if (cand.Count <= 1) { IA.Notify("朝中无人可任知贡举，唯朕亲策。"); IA.DropMeta(p, "keju_host"); return; }

                Hero cur = Host();
                int idx = cand.IndexOf(cur);
                Hero next = cand[(idx + 1) % cand.Count];
                IA.SetMeta(p, "keju_host", next.StringId ?? "");
                IA.Notify("钦点" + (next == p ? "朕亲策多士" : N(next)) + "知贡举。");
            });
        }

        private static void Summon(Hero d)
        {
            IA.Safe("Mendi.Summon", () =>
            {
                Hero p = IA.Player;
                if (p == null || d == null) return;
                if (p.Gold < 200) { IA.Notify("召见赐宴需 200 金。"); return; }
                p.ChangeHeroGold(-200);
                IABudget.Add("misc", 200);   // 支出记支出侧；旧版误 Add 到收入键 other，账面凭空多一笔进项
                IA.Rel(d, 6);
                IA.SetInt(d, "gov", IA.GetInt(d, "gov") + 2);
                IA.Notify("召见门生" + N(d) + "，赐宴问政，恩谊渐笃。");
            });
        }

        /// <summary>拆党：把这个座师的门生尽数改归「天子门生」，皇权涨、座师怨恨。</summary>
        private static void BreakFaction(Hero master)
        {
            IA.Safe("Mendi.Break", () =>
            {
                Hero p = IA.Player;
                if (p == null || master == null) return;
                var list = DisciplesOf(master.StringId);
                if (list.Count == 0) { IA.Notify("其门下无人。"); return; }
                foreach (Hero d in list)
                    IA.DropMeta(d, "master");
                IA.Rel(master, -30);
                IAPolitics.BumpAuthority(2);
                IA.Notify("诏「门生皆天子门生」，散" + N(master) + "门下 " + list.Count + " 人，皇权 +2。");
                ImperialDynastyBehavior.Annal("诏散" + N(master) + "门下党羽 " + list.Count + " 人。");
            });
        }

        // ==================================================================
        // 每日：结党之患
        // ==================================================================

        internal static void OnDaily()
        {
            IA.Safe("Mendi.Daily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (!IATick.OncePerDay("mendi.daily")) return;
                int today = IATick.Today;
                if (today < 0) return;
                // 以「上次结算日」记间隔，而非 Today%30==0：旧法会跳过当日，一月只中一次。
                int last = IA.GetInt(p, "mendi_last");
                if (last > 0 && today - last < 30) return;
                IA.SetInt(p, "mendi_last", today);
                foreach (Hero m in Masters())
                {
                    if (m == p) continue;
                    int n = DisciplesOf(m.StringId).Count;
                    if (n < 8) continue;
                    IAPolitics.BumpAuthority(-1);
                    IA.Notify(N(m) + "门下 " + n + " 人，门生故吏遍布朝野，皇权 -1。");
                    ImperialDynastyBehavior.Annal(N(m) + "门生逾八，势浸朝堂。");
                    IA.Log("Mendi faction: " + m.StringId + " n=" + n);
                }
            });
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        private static string StatusLine()
        {
            return IA.Safe("Mendi.Status", () =>
            {
                var ms = Masters();
                if (ms.Count == 0) return "尚无座师门生 ｜ 待开科取士，方有师门之谊";
                int total = 0;
                int max = 0;
                foreach (Hero m in ms)
                {
                    int n = DisciplesOf(m.StringId).Count;
                    total += n;
                    if (n > max) max = n;
                }
                Hero host = Host();
                return "座师 " + ms.Count + " 人 ｜ 门生 " + total + " 人 ｜ 最大一门 " + max + " 人 ｜ 知贡举 " +
                       (host != null ? (host == IA.Player ? "朕" : N(host)) : "缺");
            }, "");
        }

        private static string MasterLine(int idx)
        {
            return IA.Safe("Mendi.MasterLine", () =>
            {
                var ms = Masters();
                if (idx >= ms.Count) return "";
                Hero m = ms[idx];
                int n = DisciplesOf(m.StringId).Count;
                string warn = n >= 8 ? " ｜ 势大" : "";
                return N(m) + " · 门下 " + n + " 人" + warn;
            }, "");
        }

        private static string HostLine()
        {
            return IA.Safe("Mendi.HostLine", () =>
            {
                Hero h = Host();
                if (h == null) return "";
                return "钦点知贡举：" + (h == IA.Player ? "朕亲策" : N(h)) + " · 点此另择（下科门生归其门下）";
            }, "");
        }

        private static Hero SelectedMaster()
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string id = IA.GetMeta(p, "mendi_sel");
            Hero m = string.IsNullOrEmpty(id) ? null : Hero.Find(id);
            return m != null && m.IsAlive ? m : null;
        }

        private static string OneStatus()
        {
            return IA.Safe("Mendi.OneStatus", () =>
            {
                Hero m = SelectedMaster();
                if (m == null) return "此座师已不在。";
                var list = DisciplesOf(m.StringId);
                int post = list.Count(d => Served(d));
                return "座师 " + N(m) + " ｜ 门下 " + list.Count + " 人，已仕 " + post + " 人";
            }, "");
        }

        /// <summary>是否已在朝为官：覆盖品级、职官志、三省六部、大学士、节度、锦衣卫、巡抚、太守与佐贰。</summary>
        private static bool Served(Hero d)
        {
            if (d == null) return false;
            if (!string.IsNullOrEmpty(IA.GetMeta(d, "office2")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "post_shoufu")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "post_daxue")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "instpost")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "bu")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "buz")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "zgrole")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "jd")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "xunfu")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "jy")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "kcf")) ||
                !string.IsNullOrEmpty(IA.GetMeta(d, "dep"))) return true;
            Hero p = IA.Player;
            string hid = d.StringId ?? "";
            if (p == null || hid.Length == 0) return false;
            foreach (var kv in IA.ReadMeta(p))
            {
                if (string.IsNullOrEmpty(kv.Value) || kv.Value != hid) continue;
                string k = kv.Key ?? "";
                if (k.StartsWith("post_", StringComparison.Ordinal) ||
                    k.StartsWith("bu_", StringComparison.Ordinal) ||
                    k.StartsWith("buz_", StringComparison.Ordinal) ||
                    k.StartsWith("jx_", StringComparison.Ordinal) ||
                    k.StartsWith("xunfu_", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static string DiscipleLine(int idx)
        {
            return IA.Safe("Mendi.DiscipleLine", () =>
            {
                Hero m = SelectedMaster();
                if (m == null) return "";
                var list = DisciplesOf(m.StringId);
                if (idx >= list.Count) return "";
                Hero d = list[idx];
                string rank = IA.GetMeta(d, "keju_rank") ?? "进士";
                string office = "";
                string o2 = IA.GetMeta(d, "office2");
                if (o2 == "1") office = " · 尚书";
                else if (o2 == "2") office = " · 郡守";
                else if (o2 == "3") office = " · 县令";
                return rank + " " + N(d) + office + " · 召见赐宴（200 金 · 关系 +6）";
            }, "");
        }

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Mendi.Register", () =>
            {
                s.AddGameMenu(MenuId, "师门 · 座师与门生",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_md_status", () => StatusLine());
                s.AddGameMenuOption(MenuId, "ia_md_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Mendi.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < 5; i++)
                {
                    int idx = i;
                    string optId = "ia_md_m" + i;
                    IAMenu.Text(optId, () => MasterLine(idx));
                    s.AddGameMenuOption(MenuId, optId, " ",
                        IAMenu.Cond(() => !string.IsNullOrEmpty(MasterLine(idx))),
                        IAMenu.Act("Mendi.enter." + idx, () =>
                        {
                            var ms = Masters();
                            if (idx < ms.Count) IA.SetMeta(IA.Player, "mendi_sel", ms[idx].StringId ?? "");
                            IAMenu.Open(OneId);
                        }), false, 10 + i, false, null);
                }

                IAMenu.Text("ia_md_host", () => HostLine());
                s.AddGameMenuOption(MenuId, "ia_md_host", " ",
                    IAMenu.Cond(() => !string.IsNullOrEmpty(HostLine())),
                    IAMenu.ActPage(MenuId, "Mendi.host", CycleHost), false, 20, false, null);

                s.AddGameMenuOption(MenuId, "ia_md_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Mendi.leave", () => IAMenu.Open(IAEmpire.MenuId)),
                    true, 99, false, null);

                // ---------- 一门 ----------
                s.AddGameMenu(OneId, "师门",
                    a => IAMenu.RefreshMenu(OneId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_md_one_status", () => OneStatus());
                s.AddGameMenuOption(OneId, "ia_md_one_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Mendi.onoop", () => { }), false, 0, false, null);

                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_md_d" + i;
                    IAMenu.Text(optId, () => DiscipleLine(idx));
                    s.AddGameMenuOption(OneId, optId, " ",
                        IAMenu.Cond(() => !string.IsNullOrEmpty(DiscipleLine(idx))),
                        IAMenu.ActPage(OneId, "Mendi.summon." + idx, () =>
                        {
                            var list = DisciplesOf(SelectedMaster() != null ? SelectedMaster().StringId : "");
                            if (idx < list.Count) Summon(list[idx]);
                        }), false, 10 + i, false, null);
                }

                IAMenu.Text("ia_md_break", () => "拆散此党：诏门生皆天子门生（皇权 +2 · 座师 -30）");
                s.AddGameMenuOption(OneId, "ia_md_break", " ",
                    IAMenu.Cond(() => SelectedMaster() != null),
                    IAMenu.ActPage(MenuId, "Mendi.break", () => BreakFaction(SelectedMaster())), false, 30, false, null);

                s.AddGameMenuOption(OneId, "ia_md_one_back", "返回师门",
                    IAMenu.Cond(() => true), IAMenu.Act("Mendi.oback", () => IAMenu.Open(MenuId)),
                    true, 99, false, null);
            });
        }
    }
}
