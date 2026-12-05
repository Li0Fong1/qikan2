using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.CampaignSystem.GameMenus;

namespace ImperialAutocracy
{
    /// <summary>
    /// 百官履职：把「谁在什么任上、今天到底办了哪件事」落到实数与实账。
    /// 每日为在任者结算一事（劝农、断案、练兵、清丈…），产出直接写进城邑属性、
    /// 国库与度支总账；未到任者只有一句「在途」，无政绩。
    /// 另设军师、参军、长史三席幕僚（从无实职的能吏中择人），每日依实况献一策，
    /// 并自行办妥一桩小事（凝聚、补兵、节流），不是空话。
    /// </summary>
    internal static class IADuty
    {
        internal const string MenuId = "ia_duty";
        // 逐官明细日志默认关闭：136 人 × 每日一行，几分钟就把 4MB 日志滚一遍（白白耗 IO）。
        // 需要排查时把玩家 meta 的 verbose 设为 1 即可恢复明细。
        internal static bool Verbose;
        private const int PerPage = 8;
        private static List<Row> _cache;
        private static DateTime _cacheAt = DateTime.MinValue;

        // 六部键 → 部名
        private static readonly string[] BuKeys = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };
        private static readonly string[] BuNames = { "吏部", "户部", "礼部", "兵部", "刑部", "工部" };

        internal struct Row
        {
            public Hero H;
            public string Post;      // 官职
            public string Place;     // 任所
            public bool Arrived;     // 是否真在任所
            public Settlement Seat;  // 任所对象（京官为 null）
        }

        // ==================================================================
        // 名册
        // ==================================================================

        internal static void Invalidate() { _cache = null; _cacheAt = DateTime.MinValue; }

        internal static List<Row> Officials()
        {
            if (_cache != null && (DateTime.UtcNow - _cacheAt).TotalMilliseconds < 1000) return _cache;
            List<Row> built = IA.Safe("Duty.Officials", () =>
            {
                var list = new List<Row>();
                Hero p = IA.Player;
                Kingdom k = IA.PlayerKingdom;
                if (p == null || k == null) return list;

                // 同一英雄可能因宗门归籍（直接改 Clan 后旧家族的英雄表未同步）在 k.Heroes
                // 中出现两次，导致日结把同一个人结算两遍（日志实测：同城堡同一县丞一天两行、
                // 民兵翻倍）。按 StringId 去重，一人只办一件事。
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (Hero h in k.Heroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    string hid = h.StringId ?? "";
                    if (hid.Length > 0 && !seen.Add(hid)) continue;

                    // 六部堂官
                    string bu = IA.GetMeta(h, "bu");
                    if (!string.IsNullOrEmpty(bu))
                    {
                        list.Add(new Row { H = h, Post = BuName(bu) + "尚书", Place = "京", Arrived = true, Seat = null });
                        continue;
                    }
                    string buz = IA.GetMeta(h, "buz");
                    if (!string.IsNullOrEmpty(buz))
                    {
                        list.Add(new Row { H = h, Post = BuName(buz) + "侍郎", Place = "京", Arrived = true, Seat = null });
                        continue;
                    }
                    // 待诏（进士榜上听用之外另授的备顾问，有实事、有俸档）
                    if (IA.GetMeta(h, "instpost") == "daizhao")
                    {
                        list.Add(new Row { H = h, Post = "翰林待诏", Place = "京", Arrived = true, Seat = null });
                        continue;
                    }
                    // 锦衣卫
                    if (IA.GetMeta(h, "jy") == "1")
                    {
                        list.Add(new Row { H = h, Post = "锦衣卫指挥使", Place = "京", Arrived = true, Seat = null });
                        continue;
                    }
                    // 职官志实职（六部郎中/员外郎、御史、翰林、地方佐官等）
                    string zg = IAOfficials.RoleOf(h);
                    if (!string.IsNullOrEmpty(zg))
                    {
                        int zi = IAOfficials.IndexOf(zg);
                        if (zi >= 0)
                        {
                            IAOfficials.PostDef zd = IAOfficials.DefAt(zi);
                            Settlement zp = IAOfficials.PlaceOf(h);
                            list.Add(new Row
                            {
                                H = h,
                                Post = zd.Name,
                                Place = zp != null ? SetName(zp) + "（" + IAOfficials.TierName(zp) + "）" : "京（行在）",
                                Arrived = IAOfficials.IsAtPost(h),
                                Seat = zp
                            });
                            continue;
                        }
                    }
                    // 节度使
                    string jd = IA.GetMeta(h, "jd");
                    int ji;
                    if (!string.IsNullOrEmpty(jd) && int.TryParse(jd, out ji))
                    {
                        Settlement ft = IAKaoCheng.FortOf(ji);
                        list.Add(new Row
                        {
                            H = h,
                            Post = "节度使·第" + (ji + 1) + "镇",
                            Place = ft != null ? SetName(ft) + "（城镇）" : "节镇待拨",
                            Arrived = IAKaoCheng.IsAtPost(h),
                            Seat = ft
                        });
                        continue;
                    }
                    // 郡守 / 县令 / 郡丞 / 县丞
                    string dep = IAKaoCheng.DepOf(h);
                    if (!string.IsNullOrEmpty(dep))
                    {
                        Settlement f = IAKaoCheng.FiefOf(h);
                        list.Add(new Row
                        {
                            H = h,
                            Post = dep,
                            Place = f != null ? SetName(f) + "（" + (f.IsTown ? "城镇" : "城堡") + "）" : "任所待拨",
                            Arrived = IAKaoCheng.IsAtPost(h),
                            Seat = f
                        });
                        continue;
                    }
                    string o2 = IA.GetMeta(h, "office2");
                    if (o2 == "2" || o2 == "3")
                    {
                        Settlement f = IAKaoCheng.FiefOf(h);
                        list.Add(new Row
                        {
                            H = h,
                            Post = o2 == "2" ? "郡守" : "县令",
                            Place = f != null ? SetName(f) + "（" + (f.IsTown ? "城镇" : "城堡") + "）" : "任所待拨",
                            Arrived = IAKaoCheng.IsAtPost(h),
                            Seat = f
                        });
                    }
                }

                list.Sort((a, b) =>
                {
                    int c = Rank(a.Post).CompareTo(Rank(b.Post));
                    if (c != 0) return c;
                    string ia = a.H != null ? a.H.StringId ?? "" : "";
                    string ib = b.H != null ? b.H.StringId ?? "" : "";
                    return string.Compare(ia, ib, StringComparison.Ordinal);
                });
                return list;
            }, new List<Row>());
            _cache = built;
            _cacheAt = DateTime.UtcNow;
            return built;
        }

        private static int Rank(string post)
        {
            if (post == null) return 99;
            if (post.IndexOf("尚书", StringComparison.Ordinal) >= 0) return 0;
            if (post.IndexOf("侍郎", StringComparison.Ordinal) >= 0) return 1;
            if (post.IndexOf("锦衣卫", StringComparison.Ordinal) >= 0) return 2;
            if (post.IndexOf("节度使", StringComparison.Ordinal) >= 0) return 3;
            if (post.IndexOf("郡守", StringComparison.Ordinal) >= 0) return 4;
            if (post.IndexOf("县令", StringComparison.Ordinal) >= 0) return 5;
            if (post.IndexOf("郡丞", StringComparison.Ordinal) >= 0) return 6;
            if (post.IndexOf("县丞", StringComparison.Ordinal) >= 0) return 7;
            return 90;
        }

        private static string BuName(string key)
        {
            for (int i = 0; i < BuKeys.Length; i++) if (BuKeys[i] == key) return BuNames[i];
            return "六部";
        }

        private static string SetName(Settlement st)
        {
            try { return st != null ? st.Name.ToString() : ""; } catch { return ""; }
        }

        // ==================================================================
        // 日结：每人办一件事
        // ==================================================================

        internal static void OnDaily()
        {
            IA.Safe("Duty.OnDaily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                Verbose = IA.HasFlag(p, "verbose");

                int gold = 0, acts = 0, absent = 0, skippedZg = 0;
                var done = new HashSet<string>(StringComparer.Ordinal);   // 循环级去重，防任何来源的重复行
                foreach (Row r in Officials())
                {
                    Hero h = r.H;
                    if (h == null) continue;
                    string hid = h.StringId ?? "";
                    if (hid.Length > 0 && !done.Add(hid)) continue;

                    // ==== 职官志官员由 IAOfficials.OnDaily 独立结算，这里跳过 ====
                    // IAOfficials 有自己独立的 OncePerDay 日闩，金币/据点效应/政绩一整套都有。
                    // 若 ActZg 再跑一遍，就会双重发金、双重改据点繁荣/治安，造成通胀。
                    // 注：Officials() 把职官志官员也收进来了（Act 里靠 RoleOf 转 ActZg），
                    // 这里直接过滤掉，确保 IADuty 只处理非职官志路径（尚书/侍郎/锦衣卫/枢密）。
                    string zgRole = IAOfficials.RoleOf(h);
                    if (!string.IsNullOrEmpty(zgRole)) { skippedZg++; continue; }

                    if (!r.Arrived)
                    {
                        absent++;
                        IA.SetMeta(h, "duty", IATick.Today + "|在途，未至任所，无政无绩");
                        continue;
                    }

                    string what;
                    int gain = Act(h, r, out what, ref gold);
                    IA.SetMeta(h, "duty", IATick.Today + "|" + what);
                    if (gain > 0) IA.SetInt(h, "gov", IA.GetInt(h, "gov") + gain);
                    acts++;
                }

                if (gold > 0)
                {
                    try { p.ChangeHeroGold(gold); } catch { }
                    IABudget.Add("hubu", gold);
                }
                if (acts > 0 || absent > 0 || skippedZg > 0)
                    IA.Log("Duty daily: acted=" + acts + " absent=" + absent + " skippedZg=" + skippedZg + " gold=+" + gold);

                Invalidate();
                Advisors();
            });
        }

        /// <summary>在任者当日所办：按官职分派，全是真的数值变化。返回政绩。</summary>
        private static int Act(Hero h, Row r, out string what, ref int gold)
        {
            what = "视事";
            try
            {
                Settlement st = r.Seat;
                string post = r.Post ?? "";

                string zgRole = IAOfficials.RoleOf(h);
                if (!string.IsNullOrEmpty(zgRole))
                    return ActZg(h, zgRole, st, out what, ref gold);

                if (post.IndexOf("尚书", StringComparison.Ordinal) >= 0 || post.IndexOf("侍郎", StringComparison.Ordinal) >= 0)
                    return ActBu(h, post, out what, ref gold);

                if (post.IndexOf("锦衣卫", StringComparison.Ordinal) >= 0)
                {
                    // 缇骑巡查：京畿治安与积案
                    int n = 0;
                    foreach (Settlement s in Settlement.All)
                    {
                        if (s == null || !s.IsTown || s.OwnerClan == null) continue;
                        if (s.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                        if (n >= 2) break;
                        s.Town.Security += 0.25f;
                        n++;
                    }
                    what = "巡缉京畿，勘结积案 " + (2 + h.GetSkillValue(DefaultSkills.Roguery) / 25) + " 起";
                    gold += 10;
                    return 2;
                }

                if (post.IndexOf("翰林待诏", StringComparison.Ordinal) >= 0)
                {
                    // 待诏非闲职：备顾问、预机务，行在忠诚与文教有实进。
                    Settlement cap2 = IAOfficials.Capital();
                    float l2 = 0.08f + h.GetSkillValue(DefaultSkills.Charm) / 800f;
                    if (cap2 != null && cap2.Town != null)
                        cap2.Town.Loyalty = Math.Min(100f, Math.Max(0f, cap2.Town.Loyalty + l2));
                    int g2 = 4 + h.GetSkillValue(DefaultSkills.Steward) / 20;
                    gold += g2;
                    what = "备顾问、预机务，进策 " + (1 + h.GetSkillValue(DefaultSkills.Trade) / 40) + " 条，廪给 " + g2 + " 金";
                    return 1;
                }

                if (st == null)
                {
                    what = "在朝视事";
                    return 1;
                }

                if (post.IndexOf("节度使", StringComparison.Ordinal) >= 0)
                {
                    int gJD = AddGarrison(st, 6 + h.GetSkillValue(DefaultSkills.Leadership) / 40);
                    what = "整饬 " + SetName(st) + " 军务，拨守军 " + gJD + " 人";
                    string dJD = ApplyMetrics(st, 0f, 0.8f, 3f, 0.3f);
                    what += "（" + dJD + "）";
                    if (Verbose) IA.Log("Governance " + SetName(st) + "（城镇）: " + IARanks.Name(h) + "·节度使 ｜ " + what);
                    return 2;
                }

                if (post.IndexOf("郡守", StringComparison.Ordinal) >= 0)
                {
                    int tax = 6 + h.GetSkillValue(DefaultSkills.Steward) / 12;
                    gold += tax;
                    int gJS = AddGarrison(st, 3 + h.GetSkillValue(DefaultSkills.Leadership) / 50);
                    what = "劝课农桑于 " + SetName(st) + "，征常课 " + tax + " 金，补守军 " + gJS + " 人";
                    string dJS = ApplyMetrics(st, 1f + h.GetSkillValue(DefaultSkills.Steward) / 350f, 0.2f, 1.2f, 0.18f);
                    what += "（" + dJS + "）";
                    if (Verbose) IA.Log("Governance " + SetName(st) + "（城镇）: " + IARanks.Name(h) + "·郡守 ｜ " + what);
                    return 2;
                }

                if (post.IndexOf("郡丞", StringComparison.Ordinal) >= 0)
                {
                    int tax2 = 3 + h.GetSkillValue(DefaultSkills.Steward) / 25;
                    gold += tax2;
                    what = "佐 " + SetName(st) + " 治，勾稽簿书、催征杂课 " + tax2 + " 金";
                    string dJC = ApplyMetrics(st, 0.5f + h.GetSkillValue(DefaultSkills.Steward) / 600f, 0.1f, 0.6f, 0.1f);
                    what += "（" + dJC + "）";
                    if (Verbose) IA.Log("Governance " + SetName(st) + "（城镇）: " + IARanks.Name(h) + "·郡丞 ｜ " + what);
                    return 1;
                }

                if (post.IndexOf("县丞", StringComparison.Ordinal) >= 0)
                {
                    int t3 = 2 + h.GetSkillValue(DefaultSkills.Steward) / 30;
                    gold += t3;
                    int gXC = AddGarrison(st, 1);
                    what = "佐 " + SetName(st) + " 守土，点视民兵、补守军 " + gXC + " 人，征杂课 " + t3 + " 金";
                    string dXC = ApplyMetrics(st, 0f, 0.25f, 1f, 0.08f);
                    what += "（" + dXC + "）";
                    if (Verbose) IA.Log("Governance " + SetName(st) + "（城堡）: " + IARanks.Name(h) + "·县丞 ｜ " + what);
                    return 1;
                }

                // 县令
                int t2 = 3 + h.GetSkillValue(DefaultSkills.Steward) / 20;
                gold += t2;
                int gXL = AddGarrison(st, 2);
                what = "守 " + SetName(st) + "，补守军 " + gXL + " 人、解讼 " + (2 + h.GetSkillValue(DefaultSkills.Steward) / 30) + " 件";
                string dXL = ApplyMetrics(st, 0f, 0.5f, 1.8f, 0.12f);
                what += "（" + dXL + "）";
                if (Verbose) IA.Log("Governance " + SetName(st) + "（城堡）: " + IARanks.Name(h) + "·县令 ｜ " + what);
                return 1;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 职官志官员的履职：每项政绩都落到繁荣/治安/民兵/忠诚四个实数上。
        /// 政绩本身已在 IAOfficials.Duty 记账，这里只管据点实效与日志，不重复加政绩。
        /// </summary>
        private static int ActZg(Hero h, string role, Settlement st, out string what, ref int gold)
        {
            what = "视事";
            int idx = IAOfficials.IndexOf(role);
            if (idx < 0) return 0;
            IAOfficials.PostDef d = IAOfficials.DefAt(idx);
            int steward = h.GetSkillValue(DefaultSkills.Steward);
            int lead = h.GetSkillValue(DefaultSkills.Leadership);
            int rogue = h.GetSkillValue(DefaultSkills.Roguery);

            if (d.Kind == 1)
            {
                if (st == null) { what = d.Name + "：任所待拨，无政"; return 0; }
                float p = 0f, s = 0f, m = 0f, l = 0f;
                if (role == "df_bieba")
                {
                    p = 1.2f + steward / 200f; s = 0.2f; m = 0.8f; l = 0.25f;
                    int tax = 10 + steward / 12; gold += tax;
                    what = "佐 " + SetName(st) + " 治，巡属县、征赋 " + tax + " 金";
                }
                else if (role == "df_sima")
                {
                    s = 0.45f; m = 3f + lead / 35f; l = 0.15f;
                    int gSM = AddGarrison(st, 3 + lead / 50);
                    what = "掌 " + SetName(st) + " 兵，拨守军 " + gSM + " 人、阅操民兵 " + (int)(st.Militia + m) + " 众";
                }
                else if (role == "df_zhubu")
                {
                    p = 0.8f + steward / 320f; l = 0.18f;
                    int cash = 5 + steward / 25; gold += cash;
                    what = "勾稽 " + SetName(st) + " 簿籍，出纳 " + cash + " 金";
                }
                else if (role == "df_xianwei")
                {
                    s = 0.8f + rogue / 300f; m = 1.5f + lead / 80f; l = 0.12f;
                    int gXW = AddGarrison(st, 1 + lead / 80);
                    what = "巡 " + SetName(st) + " 缉盗，补守军 " + gXW + " 人，获贼 " + (1 + rogue / 30) + " 名";
                }
                string delta = ApplyMetrics(st, p, s, m, l);
                what += "（" + delta + "）";
                if (Verbose) IA.Log("Governance " + SetName(st) + "(" + IAOfficials.TierName(st) + "): " +
                       IARanks.Name(h) + "·" + d.Name + " ｜ " + what + " ｜ " + delta);
                return 0;
            }

            // 京官：在行在视事。职权皆落到真实状态——真兵、真金、真粮、真人、真人事、真关系。
            Settlement cap = st != null ? st : IAOfficials.Capital();
            float cp = 0f, cs = 0f, cm = 0f, cl = 0f;
            if (role.StartsWith("lzb_hubu", StringComparison.Ordinal) || role.StartsWith("yw_hubu", StringComparison.Ordinal))
            {
                int g = 12 + steward / 8;
                int swept = 0;
                foreach (Settlement s in OwnKingdomForts(true))
                {
                    if (swept >= 3) break;
                    try { g += (int)(s.Town.Prosperity * 0.02f) + steward / 20; } catch { }
                    swept++;
                }
                gold += g; cp = 0.5f;
                what = "催征 " + swept + " 镇赋税，入库 " + g + " 金";
            }
            else if (role.StartsWith("lzb_bingbu", StringComparison.Ordinal) || role.StartsWith("yw_bingbu", StringComparison.Ordinal))
            {
                int sent = 0;
                foreach (Settlement s in OwnKingdomForts(false))
                {
                    if (sent >= 2) break;
                    sent += AddGarrison(s, 4 + lead / 40);
                }
                cs = 0.4f; cm = 2f + lead / 50f;
                what = "点验军伍，拨守军 " + sent + " 人，行在民兵 " + (int)(cap != null ? cap.Militia + cm : cm) + " 众";
            }
            else if (role.StartsWith("lzb_gongbu", StringComparison.Ordinal) || role.StartsWith("yw_gongbu", StringComparison.Ordinal))
            {
                Settlement weak = WeakestFort();
                if (weak != null && weak.Town != null)
                {
                    weak.Town.Prosperity += 2f + steward / 150f;
                    try { weak.Town.FoodStocks += 10f; } catch { }
                    what = "督修 " + SetName(weak) + " 城郭粮储，工料已拨";
                }
                else
                {
                    cp = 2f + steward / 150f;
                    what = "督修行在城郭沟渠，工料已拨";
                }
            }
            else if (role.StartsWith("yz_", StringComparison.Ordinal) ||
                     role.StartsWith("lzb_xingbu", StringComparison.Ordinal) ||
                     role.StartsWith("yw_xingbu", StringComparison.Ordinal))
            {
                // 风宪刑名之权：政绩 < -3 的在职官员，黜落并追赃——御史台的牙印是真的。
                string me = IARanks.Name(h);
                Hero corrupt = null; int wg = 0; string wrole = null;
                foreach (IAOfficials.PostDef pd in IAOfficials.Defs())
                    foreach (Hero x in IAOfficials.Holders(pd.Key))
                    {
                        if (x == null || x == h || !IA.IsAliveAndActive(x)) continue;
                        int g = IA.GetInt(x, "gov");
                        if (g < -3 && (corrupt == null || g < wg)) { corrupt = x; wg = g; wrole = pd.Name; }
                    }
                if (corrupt == null)
                    foreach (Hero x in Hero.AllAliveHeroes)
                    {
                        if (x == null || x == h || !IA.IsAliveAndActive(x)) continue;
                        if (string.IsNullOrEmpty(IA.GetMeta(x, "kcf")) && string.IsNullOrEmpty(IA.GetMeta(x, "dep"))) continue;
                        int g = IA.GetInt(x, "gov");
                        if (g < -3 && (corrupt == null || g < wg)) { corrupt = x; wg = g; wrole = IA.GetMeta(x, "dep") ?? "守令"; }
                    }
                if (corrupt != null)
                {
                    string zgOld = IAOfficials.RoleOf(corrupt);
                    if (!string.IsNullOrEmpty(zgOld)) IAOfficials.Dismiss(corrupt, me + " 弹劾追赃");
                    else IAKaoCheng.StripOffice(corrupt, me + " 弹劾黜落");
                    int back = (-wg) * 3;
                    gold += back;
                    what = "纠劾 " + IARanks.Name(corrupt) + "（" + wrole + "），黜落追赃 " + back + " 金";
                }
                else
                {
                    cs = 0.6f + rogue / 250f; cl = 0.15f;
                    what = "巡按纠劾，朝无贪墨，行在治安得清";
                }
            }
            else if (role.EndsWith("_libu", StringComparison.Ordinal))
            {
                // 吏部铨选之权：每七日实补职官志缺员，注拟待缺。
                if (IATick.Today % 7 == 0)
                {
                    int n = IAOfficials.FillAll(2);
                    what = n > 0 ? "铨选守令，补授 " + n + " 员" : "铨选守令，暂无缺可补";
                }
                else
                {
                    int g = 6 + steward / 15; gold += g;
                    what = "注拟履历、考功簿书，纳银 " + g + " 金";
                }
                cl = 0.12f;
            }
            else if (role.EndsWith("_libu2", StringComparison.Ordinal))
            {
                // 礼部收心之权：与行在名流实通款曲——名流关系是真变化。
                int wined = 0;
                try
                {
                    if (cap != null)
                        foreach (Hero nb in cap.Notables)
                        {
                            if (nb == null || !IA.IsAliveAndActive(nb) || wined >= 2) continue;
                            try { ChangeRelationAction.ApplyPlayerRelation(nb, 1, true, false); wined++; } catch { }
                        }
                }
                catch { }
                int g = 4 + steward / 20; gold += g;
                what = "典仪怀柔，行在名流 " + wined + " 人亲善，仪程余银 " + g + " 金";
                cl = 0.12f;
            }
            else if (role.StartsWith("hl_", StringComparison.Ordinal))
            {
                // 翰林草诏之权：真的替御前拟票，票拟栏实添一道（首辅/御前可即批）。
                bool drafted = IAInstitutionBehavior.AutoDraftOnce();
                int g = 4 + steward / 20; gold += g;
                what = (drafted ? "草诏进呈，票拟添一道，" : "草诏 " + (1 + steward / 60) + " 道，") + "润笔 " + g + " 金";
            }
            else if (role.StartsWith("gj_", StringComparison.Ordinal))
            {
                // 国子育才之权：讲学考校真的造出可用之才——贡士入听选，吏部铨补自会起用。
                int chance = role == "gj_jijiu" ? 5 : 3;
                if (MBRandom.RandomInt(100) < chance)
                {
                    Hero sch = IAInstitutionBehavior.MakeScholar("贡士");
                    what = sch != null
                        ? "考校生徒，贡 " + (sch.Name != null ? sch.Name.ToString() : "士子") + " 于礼部听选"
                        : "考校生徒，贡于礼部";
                }
                else
                {
                    what = role == "gj_jijiu" ? "总领学政，考校生徒" : "分经讲授，考校生徒";
                }
            }
            else if (role == "tg_taishi")
            {
                // 太史备荒之权：观天象而知灾，粮储最薄的据点实增军粮。
                Settlement starve = LowestFoodFort();
                if (starve != null && starve.Town != null)
                {
                    starve.Town.FoodStocks += 25f;
                    what = "观天象奏备荒，发仓增 " + SetName(starve) + " 军粮";
                }
                else
                {
                    what = "观天象、定历法、奏灾异，修历一编";
                }
            }
            else
            {
                cp = 0.8f + steward / 400f; cl = 0.2f;
                what = "侍讲修史，行在文教日盛";
            }
            if (cap != null)
            {
                string delta = ApplyMetrics(cap, cp, cs, cm, cl);
                what += "（" + delta + "）";
                if (Verbose) IA.Log("Governance " + SetName(cap) + "(" + IAOfficials.TierName(cap) + "): " +
                       IARanks.Name(h) + "·" + d.Name + " ｜ " + what + " ｜ " + delta);
            }
            return 0;
        }

        /// <summary>本国据点：townsOnly=true 只取城镇，false 取城镇+城堡；繁荣降序。</summary>
        private static List<Settlement> OwnKingdomForts(bool townsOnly)
        {
            var list = new List<Settlement>();
            try
            {
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification || s.OwnerClan == null) continue;
                    if (s.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                    if (townsOnly && !s.IsTown) continue;
                    list.Add(s);
                }
                list.Sort((a, b) =>
                {
                    float pa = a.Town != null ? a.Town.Prosperity : 0f;
                    float pb = b.Town != null ? b.Town.Prosperity : 0f;
                    return pb.CompareTo(pa);
                });
            }
            catch { }
            return list;
        }

        private static Settlement WeakestFort()
        {
            Settlement weak = null; float wp = float.MaxValue;
            try
            {
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification || s.OwnerClan == null || s.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                    if (s.Town == null) continue;
                    if (s.Town.Prosperity < wp) { wp = s.Town.Prosperity; weak = s; }
                }
            }
            catch { }
            return weak;
        }

        private static Settlement LowestFoodFort()
        {
            Settlement low = null; float lf = float.MaxValue;
            try
            {
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification || s.OwnerClan == null || s.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                    if (s.Town == null) continue;
                    if (s.Town.FoodStocks < lf) { lf = s.Town.FoodStocks; low = s; }
                }
            }
            catch { }
            return low;
        }

        /// <summary>向据点守军拨入真兵（本国基础兵种）。返回实拨人数；无守军或无兵种时为 0。
        /// 严守上限：守军已达上限时不再增长。</summary>
        internal static int AddGarrison(Settlement st, int n)
        {
            if (st == null || n <= 0) return 0;
            return IA.Safe("Duty.AddGarrison", () =>
            {
                Town t = st.Town;
                Hero p = IA.Player;
                if (t == null || p == null || p.Clan == null || p.Clan.BasicTroop == null) return 0;
                MobileParty g = t.GarrisonParty;
                if (g == null || g.MemberRoster == null) return 0;
                int room = IA.GarrisonRoom(st);
                if (room <= 0) return 0;
                int add = Math.Min(n, room);
                g.MemberRoster.AddToCounts(p.Clan.BasicTroop, add);
                return add;
            }, 0);
        }

        /// <summary>写入据点四个实数，返回可读的前后差值。</summary>
        private static string ApplyMetrics(Settlement st, float dp, float ds, float dm, float dl)
        {
            if (st == null) return "无任所";
            float p0 = 0f, s0 = 0f, l0 = 0f;
            if (st.Town != null)
            {
                p0 = st.Town.Prosperity; s0 = st.Town.Security; l0 = st.Town.Loyalty;
                if (dp > 0f) st.Town.Prosperity = Math.Max(0f, p0 + dp);
                if (ds > 0f) st.Town.Security = Math.Min(100f, Math.Max(0f, s0 + ds));
                if (dl > 0f) st.Town.Loyalty = Math.Min(100f, Math.Max(0f, l0 + dl));
            }
            float m0 = st.Militia;
            if (dm > 0f) IA.AddMilitia(st, dm);
            float p1 = st.Town != null ? st.Town.Prosperity : p0;
            float s1 = st.Town != null ? st.Town.Security : s0;
            float l1 = st.Town != null ? st.Town.Loyalty : l0;
            return "繁+" + (p1 - p0).ToString("0.0") + " 治安+" + (s1 - s0).ToString("0.0") +
                   " 民兵+" + (st.Militia - m0).ToString("0.0") + " 忠诚+" + (l1 - l0).ToString("0.0");
        }

        private static int ActBu(Hero h, string post, out string what, ref int gold)
        {
            what = "在部视事";
            int st = h.GetSkillValue(DefaultSkills.Steward);
            if (post.IndexOf("户部", StringComparison.Ordinal) >= 0)
            {
                int g = 30 + st * 2;
                gold += g;
                what = "料量天下租赋，入库 " + g + " 金";
                return 2;
            }
            if (post.IndexOf("兵部", StringComparison.Ordinal) >= 0)
            {
                // 兵部不再往玩家部队里空投兵员：玩家兵力只能由本人主动招募增加。
                // 改为整饬京师守备，拨守军入城（受守军上限约束）。
                int want = 3 + h.GetSkillValue(DefaultSkills.Leadership) / 40;
                Settlement cap0 = IAOfficials.Capital();
                int got = AddGarrison(cap0, Math.Min(12, want));
                what = "整饬京师武备，拨守军 " + got + " 人入城";
                return 2;
            }
            if (post.IndexOf("工部", StringComparison.Ordinal) >= 0)
            {
                Settlement home = null;
                try { home = IA.Player != null && IA.Player.Clan != null ? IA.Player.Clan.HomeSettlement : null; } catch { }
                if (home != null && home.Town != null) home.Town.Prosperity += 3f;
                what = "督修城郭器械，工料已拨";
                return 1;
            }
            if (post.IndexOf("刑部", StringComparison.Ordinal) >= 0)
            {
                int n = 0;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsTown || s.OwnerClan == null || s.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                    if (n >= 2) break;
                    s.Town.Security += 0.2f;
                    n++;
                }
                what = "覆核刑名，结案 " + (3 + h.GetSkillValue(DefaultSkills.Roguery) / 30) + " 起";
                return 1;
            }
            if (post.IndexOf("吏部", StringComparison.Ordinal) >= 0)
            {
                if (IATick.Today % 7 == 0)
                {
                    IAKaoCheng.OneClickWardens();
                    what = "铨选守令，补授缺员";
                    return 2;
                }
                what = "核百官履历，注拟待缺";
                return 1;
            }
            if (post.IndexOf("礼部", StringComparison.Ordinal) >= 0)
            {
                int g = 8 + st;
                gold += g;
                what = "典仪度牒，纳银 " + g + " 金";
                return 1;
            }
            return 1;
        }

        // ==================================================================
        // 军师 · 参军 · 长史
        // ==================================================================

        internal enum Adv { Military = 0, Scout = 1, Steward = 2 }
        private static readonly string[] AdvKeys = { "adv_military", "adv_scout", "adv_steward" };
        private static readonly string[] AdvNames = { "军师", "参军", "长史" };

        internal static Hero Advisor(int kind)
        {
            return IA.Safe("Duty.Advisor", () =>
            {
                Hero p = IA.Player;
                string id = IA.GetMeta(p, AdvKeys[kind]);
                Hero h = string.IsNullOrEmpty(id) ? null : Hero.Find(id);
                if (h != null && IA.IsAliveAndActive(h)) return h;
                h = PickAdvisor(kind);
                if (h != null) IA.SetMeta(p, AdvKeys[kind], h.StringId ?? "");
                return h;
            }, null);
        }

        private static Hero PickAdvisor(int kind)
        {
            Hero p = IA.Player;
            Kingdom k = IA.PlayerKingdom;
            if (p == null || k == null) return null;
            SkillObject sk = kind == 0 ? DefaultSkills.Tactics
                           : kind == 1 ? DefaultSkills.Scouting
                           : DefaultSkills.Steward;
            Hero best = null; int bestV = -1;
            foreach (Hero h in k.Heroes)
            {
                if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                // 已有实职者不入幕（在职官员不得兼幕僚）
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) || !string.IsNullOrEmpty(IA.GetMeta(h, "buz"))) continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "kcf")) || !string.IsNullOrEmpty(IA.GetMeta(h, "jd"))) continue;
                if (IA.GetMeta(h, "jy") == "1") continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "office2")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "dep")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "xunfu")) ||
                    !string.IsNullOrEmpty(IAOfficials.RoleOf(h))) continue;
                Hero pp = IA.Player;
                string hid = h.StringId ?? "";
                bool posted = false;
                if (pp != null && hid.Length > 0)
                {
                    foreach (var kv in IA.ReadMeta(pp))
                    {
                        if (string.IsNullOrEmpty(kv.Value) || kv.Value != hid) continue;
                        if ((kv.Key ?? "").StartsWith("post_", StringComparison.Ordinal)) { posted = true; break; }
                    }
                }
                if (posted) continue;
                if (h.PartyBelongedTo != null && h.PartyBelongedTo.LeaderHero == h &&
                    h.PartyBelongedTo != MobileParty.MainParty) continue;   // 自带一军者不仕幕府
                int v = h.GetSkillValue(sk);
                // 已任他席者不重复
                bool taken = false;
                for (int i = 0; i < 3; i++)
                    if (i != kind && IA.GetMeta(h, AdvKeys[i]) == (h.StringId ?? "")) taken = true;
                if (taken) continue;
                if (v > bestV) { bestV = v; best = h; }
            }
            return best;
        }

        /// <summary>幕府日结：献一策（依实况）+ 办一事（凝聚/补兵/节流）。</summary>
        private static void Advisors()
        {
            Hero p = IA.Player;
            if (p == null) return;

            Hero mil = Advisor(0);
            if (mil != null)
            {
                string advice;
                Army a = null;
                try
                {
                    foreach (Hero l in IA.PlayerKingdom.Heroes)
                        if (l != null && IA.HasFlag(l, "iaarmyl") && l.PartyBelongedTo != null && l.PartyBelongedTo.Army != null)
                        { a = l.PartyBelongedTo.Army; break; }
                }
                catch { }
                if (a != null)
                {
                    try { a.Cohesion = Math.Min(100f, a.Cohesion + 4f); } catch { }
                    advice = "诸军凝聚已补至 " + (int)a.Cohesion + "，可续进兵";
                }
                else
                {
                    MobileParty foe = NearestEnemy(20f);
                    advice = foe != null
                        ? "敌 " + foe.Name + "（" + foe.MemberRoster.TotalManCount + " 人）在近，宜先结军"
                        : "四境无近敌，宜乘隙练兵积粮";
                }
                IA.SetMeta(p, "advice_mil", advice);
                IA.SetMeta(mil, "duty", IATick.Today + "|献计：" + advice);
            }

            Hero scout = Advisor(1);
            if (scout != null)
            {
                // 军师侦察不再把流亡者塞进玩家队伍：改为充实京师民兵（受民兵上限约束）。
                int want = 1 + scout.GetSkillValue(DefaultSkills.Scouting) / 100;
                Settlement cap1 = IAOfficials.Capital();
                float got = IA.AddMilitia(cap1, Math.Min(6, want));
                string t = "前出侦骑，招徕流亡充民兵 " + (int)got + " 众";
                IA.SetMeta(scout, "duty", IATick.Today + "|" + t);
            }

            Hero stw = Advisor(2);
            if (stw != null)
            {
                int g = 5 + stw.GetSkillValue(DefaultSkills.Steward) / 10;
                try { p.ChangeHeroGold(g); } catch { }
                IABudget.Add("hubu", g);
                IA.SetMeta(stw, "duty", IATick.Today + "|撙节用度，省出 " + g + " 金");
            }
        }

        private static MobileParty NearestEnemy(float radius)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                Kingdom k = IA.PlayerKingdom;
                if (main == null || k == null) return null;
                MobileParty best = null; float bd = radius;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || !mp.IsActive || mp.MapFaction == null) continue;
                    if (!k.IsAtWarWith(mp.MapFaction)) continue;
                    float d = mp.Position.Distance(main.Position);
                    if (d < bd) { bd = d; best = mp; }
                }
                return best;
            }
            catch { return null; }
        }

        // ==================================================================
        // 界面
        // ==================================================================

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Duty.Register", () =>
            {
                s.AddGameMenu(MenuId, "百官履职 · 谁在做事",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_dt_status", () => StatusLine());
                s.AddGameMenuOption(MenuId, "ia_dt_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Duty.noop", () => { }), false, 0, false, null);

                IAMenu.Text("ia_dt_adv", () => AdvisorLine());
                s.AddGameMenuOption(MenuId, "ia_dt_adv", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Duty.noop2", () => { }), false, 1, false, null);

                for (int i = 0; i < PerPage; i++)
                {
                    int idx = i;
                    string optId = "ia_dt_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Row> list = Officials();
                        int page = IAPick.ClampPage(IAPick.GetPage("dutypage"), list.Count);
                        int at = page * PerPage + idx;
                        if (at >= list.Count) return "";
                        Row r = list[at];
                        string gov = IA.GetInt(r.H, "gov").ToString();
                        string state = r.Arrived ? "在任" : "在途";
                        if (!r.Arrived)
                        {
                            // 赴任倒计时：有授职日就按已过日数显示，让玩家知道还要等多久。
                            int since = IA.GetInt(r.H, "kcday");
                            if (since <= 0) since = IA.GetInt(r.H, "zgday");
                            if (since > 0) state = "途" + Math.Max(1, IATick.Today - since + 1) + "日";
                        }
                        return IARanks.Name(r.H) + " " + r.Post + " " + r.Place +
                               " " + state + " 政" + gov;
                    });
                    s.AddGameMenuOption(MenuId, optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Row> list = Officials();
                            int at = IAPick.ClampPage(IAPick.GetPage("dutypage"), list.Count) * PerPage + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("Duty.row" + i, () => { }), false, 10 + i, false, null);
                }

                s.AddGameMenuOption(MenuId, "ia_dt_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("dutypage") > 0),
                    IAMenu.ActPage(MenuId, "Duty.prev", () => IAPick.SetPage("dutypage", IAPick.GetPage("dutypage") - 1)),
                    false, 30, false, null);
                s.AddGameMenuOption(MenuId, "ia_dt_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = Officials().Count;
                        return IAPick.ClampPage(IAPick.GetPage("dutypage"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage(MenuId, "Duty.next", () => IAPick.SetPage("dutypage", IAPick.GetPage("dutypage") + 1)),
                    false, 31, false, null);
                s.AddGameMenuOption(MenuId, "ia_dt_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Duty.leave", () => IAMenu.Open(IAEmpire.HubId)),
                    false, 99, false, null);

                IA.Log("IADuty menu registered: ia_duty");
            });
        }

        private static string StatusLine()
        {
            List<Row> list = Officials();
            int arrived = 0;
            foreach (Row r in list) if (r.Arrived) arrived++;
            int page = IAPick.ClampPage(IAPick.GetPage("dutypage"), list.Count);
            return "官 " + list.Count + " 到" + arrived + " 途" + (list.Count - arrived) +
                   " · " + (page + 1) + "/" + Math.Max(1, IAPick.PageCount(list.Count));
        }

        private static string AdvisorLine()
        {
            Hero mil = Advisor(0), scout = Advisor(1), stw = Advisor(2);
            string a = mil != null ? AdvNames[0] + " " + IARanks.Name(mil) : AdvNames[0] + " 缺";
            string b = scout != null ? AdvNames[1] + " " + IARanks.Name(scout) : AdvNames[1] + " 缺";
            string c = stw != null ? AdvNames[2] + " " + IARanks.Name(stw) : AdvNames[2] + " 缺";
            string adv = IA.GetMeta(IA.Player, "advice_mil") ?? "";
            return a + " · " + b + " · " + c + (string.IsNullOrEmpty(adv) ? "" : " ｜ " + adv);
        }
    }
}
