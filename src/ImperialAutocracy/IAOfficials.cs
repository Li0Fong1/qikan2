using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.CampaignSystem.GameMenus;

namespace ImperialAutocracy
{
    /// <summary>
    /// 职官志：把朝廷官职按中国古代制度编成一份「员额固定、职掌分明、能者上庸者下」的实职表。
    /// 六部郎中/员外郎、御史台、翰林院、国子监为京官；别驾/司马/主簿/县尉为地方佐官。
    /// 每位官员都须到任（京官驻京、外官驻任所）方可履职，日结写进城镇属性、国库与政绩。
    /// 考成每 30 日一行：才具优于现任者补缺，政绩垫底且既无才具者黜落——不是白送官。
    /// </summary>
    internal static class IAOfficials
    {
        internal const string MenuId = "ia_offices";
        internal const string DetailMenuId = "ia_office_detail";
        private const int PerPage = 8;

        // 技能索引：0理事 1统兵 2仪礼 3学问 4风宪 5医农 6营造 7战阵 8斥候
        private static readonly SkillObject[] Skills =
        {
            DefaultSkills.Steward, DefaultSkills.Leadership, DefaultSkills.Charm,
            DefaultSkills.Trade, DefaultSkills.Roguery, DefaultSkills.Medicine,
            DefaultSkills.Engineering, DefaultSkills.Tactics, DefaultSkills.Scouting
        };

        internal struct PostDef
        {
            internal string Key;
            internal string Name;
            internal int Grade;        // 品级，1 最高
            internal int Quota;        // 员额；地方官为「每据点员额」
            internal int RankNeed;     // 起用爵位门槛
            internal int Skill;        // 铨选主技能索引
            internal string Duty;      // 职掌（界面可见）
            internal int Kind;         // 0 京官 / 1 地方
            internal string Group;     // 分组标题
        }

        // ------------------------------------------------------------------
        // 职官目录（员额固定）
        // ------------------------------------------------------------------
        private static readonly PostDef[] Catalog =
        {
            // 六部郎中：各部 2 员，佐尚书分司
            new PostDef { Key="lzb_libu",   Name="吏部郎中", Grade=5, Quota=2, RankNeed=3, Skill=0, Duty="佐吏部掌铨选考课，月核百官功过", Kind=0, Group="六部·郎中" },
            new PostDef { Key="lzb_hubu",   Name="户部郎中", Grade=5, Quota=2, RankNeed=3, Skill=0, Duty="佐户部勾稽钱粮，催征赋税", Kind=0, Group="六部·郎中" },
            new PostDef { Key="lzb_libu2",  Name="礼部郎中", Grade=5, Quota=2, RankNeed=3, Skill=2, Duty="佐礼部典仪注、修乐律，怀柔远人", Kind=0, Group="六部·郎中" },
            new PostDef { Key="lzb_bingbu", Name="兵部郎中", Grade=5, Quota=2, RankNeed=3, Skill=1, Duty="佐兵部点兵籍、核军实", Kind=0, Group="六部·郎中" },
            new PostDef { Key="lzb_xingbu", Name="刑部郎中", Grade=5, Quota=2, RankNeed=3, Skill=4, Duty="佐刑部覆核刑名、平反冤狱", Kind=0, Group="六部·郎中" },
            new PostDef { Key="lzb_gongbu", Name="工部郎中", Grade=5, Quota=2, RankNeed=3, Skill=6, Duty="佐工部督造城郭器械、修水利", Kind=0, Group="六部·郎中" },
            // 六部员外郎：各部 2 员，为郎中之副
            new PostDef { Key="yw_libu",    Name="吏部员外郎", Grade=6, Quota=2, RankNeed=2, Skill=0, Duty="佐郎中核履历、注拟待缺", Kind=0, Group="六部·员外郎" },
            new PostDef { Key="yw_hubu",    Name="户部员外郎", Grade=6, Quota=2, RankNeed=2, Skill=0, Duty="佐郎中盘仓廪、查隐漏", Kind=0, Group="六部·员外郎" },
            new PostDef { Key="yw_libu2",   Name="礼部员外郎", Grade=6, Quota=2, RankNeed=2, Skill=2, Duty="佐郎中掌仪仗、给度牒", Kind=0, Group="六部·员外郎" },
            new PostDef { Key="yw_bingbu",  Name="兵部员外郎", Grade=6, Quota=2, RankNeed=2, Skill=1, Duty="佐郎中点验军伍、给军需", Kind=0, Group="六部·员外郎" },
            new PostDef { Key="yw_xingbu",  Name="刑部员外郎", Grade=6, Quota=2, RankNeed=2, Skill=4, Duty="佐郎中录囚、巡狱", Kind=0, Group="六部·员外郎" },
            new PostDef { Key="yw_gongbu",  Name="工部员外郎", Grade=6, Quota=2, RankNeed=2, Skill=6, Duty="佐郎中估工料、验工程", Kind=0, Group="六部·员外郎" },
            // 御史台：风宪之官，纠劾百僚
            new PostDef { Key="yz_zhongcheng", Name="御史中丞", Grade=4, Quota=2, RankNeed=4, Skill=4, Duty="佐御史大夫纠劾百官，考成黜陟", Kind=0, Group="御史台" },
            new PostDef { Key="yz_shiyushi",   Name="侍御史",   Grade=6, Quota=4, RankNeed=2, Skill=4, Duty="巡按京畿，弹劾不法", Kind=0, Group="御史台" },
            new PostDef { Key="yz_jiancha",    Name="监察御史", Grade=7, Quota=6, RankNeed=1, Skill=4, Duty="分道巡按，访察民隐", Kind=0, Group="御史台" },
            // 翰林院与国子监：文书、顾问、育才
            new PostDef { Key="hl_xueshi",  Name="翰林学士",   Grade=5, Quota=4, RankNeed=3, Skill=3, Duty="起草诏令、备禁中顾问", Kind=0, Group="翰林国子" },
            new PostDef { Key="hl_shidu",   Name="侍读学士",   Grade=5, Quota=2, RankNeed=3, Skill=3, Duty="侍讲经史，辅导储君", Kind=0, Group="翰林国子" },
            new PostDef { Key="gj_jijiu",   Name="国子监祭酒", Grade=5, Quota=1, RankNeed=3, Skill=3, Duty="总领学政，育材取士", Kind=0, Group="翰林国子" },
            new PostDef { Key="gj_boshi",   Name="国子监博士", Grade=7, Quota=2, RankNeed=1, Skill=3, Duty="分经讲授，考校生徒", Kind=0, Group="翰林国子" },
            new PostDef { Key="tg_taishi",  Name="太史令",     Grade=6, Quota=1, RankNeed=2, Skill=3, Duty="观天象、定历法、奏灾异", Kind=0, Group="翰林国子" },
            // 地方佐官：每据点固定员额
            new PostDef { Key="df_bieba",  Name="别驾", Grade=6, Quota=1, RankNeed=2, Skill=0, Duty="佐郡守总理一郡之政，代巡属县", Kind=1, Group="地方佐官" },
            new PostDef { Key="df_sima",   Name="司马", Grade=6, Quota=1, RankNeed=2, Skill=1, Duty="掌一郡之兵，协守城池", Kind=1, Group="地方佐官" },
            new PostDef { Key="df_zhubu",  Name="主簿", Grade=8, Quota=1, RankNeed=0, Skill=0, Duty="掌文书簿籍、勾稽出纳", Kind=1, Group="地方佐官" },
            new PostDef { Key="df_xianwei",Name="县尉", Grade=8, Quota=2, RankNeed=0, Skill=1, Duty="掌治安捕盗、巡城缉奸", Kind=1, Group="地方佐官" },
        };

        internal static int Count { get { return Catalog.Length; } }
        internal static PostDef DefAt(int i) { return i >= 0 && i < Catalog.Length ? Catalog[i] : Catalog[0]; }
        internal static IEnumerable<PostDef> Defs()
        {
            foreach (PostDef d in Catalog) yield return d;
        }

        internal static int IndexOf(string key)
        {
            for (int i = 0; i < Catalog.Length; i++) if (Catalog[i].Key == key) return i;
            return -1;
        }

        // ------------------------------------------------------------------
        // 存储：玩家侧 zg_<key> = "id1,id2,..."；官员侧 zgrole / zgplace / zgcarr
        // ------------------------------------------------------------------

        internal static List<Hero> Holders(string key)
        {
            return IA.Safe("Offices.Holders." + key, () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return list;
                string raw = IA.GetMeta(p, "zg_" + key);
                if (string.IsNullOrEmpty(raw)) return list;
                foreach (string id in raw.Split(','))
                {
                    if (string.IsNullOrEmpty(id)) continue;
                    Hero h = Hero.Find(id);
                    if (h != null && IA.IsAliveAndActive(h) && !list.Contains(h)) list.Add(h);
                }
                return list;
            }, new List<Hero>());
        }

        private static void SaveHolders(string key, List<Hero> list)
        {
            var sb = new StringBuilder();
            if (list != null)
                foreach (Hero h in list)
                {
                    if (h == null) continue;
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(h.StringId ?? "");
                }
            IA.SetMeta(IA.Player, "zg_" + key, sb.ToString());
        }

        internal static string RoleOf(Hero h) { return h == null ? "" : (IA.GetMeta(h, "zgrole") ?? ""); }
        internal static bool IsAtPost(Hero h) { return h != null && IA.GetMeta(h, "zgcarr") == "1"; }

        internal static Settlement PlaceOf(Hero h)
        {
            return IA.Safe("Offices.PlaceOf", () =>
            {
                string id = IA.GetMeta(h, "zgplace");
                if (string.IsNullOrEmpty(id)) return null;
                foreach (Settlement s in Settlement.All)
                    if (s != null && s.StringId == id) return s;
                return null;
            }, null);
        }

        private static string SetName(Settlement st)
        {
            try { return st != null ? st.Name.ToString() : ""; } catch { return ""; }
        }

        /// <summary>任所等级：城镇 2、城堡 1；京官以 0 表示无需地方任所。高品级不得下投低一级任所。</summary>
        internal static int TierOf(Settlement st)
        {
            if (st == null) return 0;
            if (st.IsTown) return 2;
            if (st.IsCastle) return 1;
            return 0;
        }

        internal static string TierName(Settlement st)
        {
            int t = TierOf(st);
            return t == 2 ? "城镇" : t == 1 ? "城堡" : "京";
        }

        /// <summary>某地方职的最低任所等级：别驾、司马为郡佐，必须在城镇；主簿、县尉可守城堡。</summary>
        internal static int MinSeatTier(PostDef d)
        {
            if (d.Kind != 1) return 0;
            return (d.Key == "df_bieba" || d.Key == "df_sima") ? 2 : 1;
        }

        // ------------------------------------------------------------------
        // 员额与缺位
        // ------------------------------------------------------------------

        /// <summary>某京官职位的空缺数。</summary>
        internal static int VacancyOf(PostDef d)
        {
            if (d.Kind != 0) return 0;
            return Math.Max(0, d.Quota - Holders(d.Key).Count);
        }

        /// <summary>所有据点（本国城镇+城堡）某地方职位的空缺数。</summary>
        private static int LocalVacancy(PostDef d, Settlement st)
        {
            if (st == null || d.Kind != 1) return 0;
            int taken = 0;
            foreach (Hero h in Holders(d.Key))
                if (PlaceOf(h) == st) taken++;
            return Math.Max(0, d.Quota - taken);
        }

        /// <summary>校正旧存档：高品级地方官若被派在城堡，收回任所重拨城镇；未到任者一并取消到任标记。</summary>
        internal static int EnsurePostTiers()
        {
            return IA.Safe("Offices.EnsurePostTiers", () =>
            {
                int fixedCount = 0;
                foreach (PostDef d in Catalog)
                {
                    if (d.Kind != 1) continue;
                    foreach (Hero h in Holders(d.Key))
                    {
                        Settlement pl = PlaceOf(h);
                        if (pl == null || TierOf(pl) >= MinSeatTier(d)) continue;
                        Remove(h);   // 连同 zgrole 一并摘除，否则仍占员额却无任所，无法重拨
                        IA.Log("Offices tier corrected: " + IARanks.Name(h) + "(" + d.Name + ") left " +
                               SetName(pl) + "(" + TierName(pl) + "), needs " + TierNameFromInt(MinSeatTier(d)));
                        fixedCount++;
                    }
                }
                if (fixedCount > 0) Invalidate();
                return fixedCount;
            }, 0);
        }

        private static string TierNameFromInt(int tier)
        {
            return tier == 2 ? "城镇" : tier == 1 ? "城堡" : "京";
        }

        internal static int TotalVacancy()
        {
            return IA.Safe("Offices.TotalVacancy", () =>
            {
                int n = 0;
                foreach (PostDef d in Catalog)
                {
                    if (d.Kind == 0) { n += VacancyOf(d); continue; }
                    foreach (Settlement st in OwnForts()) n += LocalVacancy(d, st);
                }
                return n;
            }, 0);
        }

        private static List<Settlement> OwnForts()
        {
            return IA.Safe("Offices.OwnForts", () =>
            {
                var list = new List<Settlement>();
                Kingdom k = IA.PlayerKingdom;
                if (k == null) return list;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification || s.OwnerClan == null) continue;
                    if (s.OwnerClan.Kingdom == k) list.Add(s);
                }
                list.Sort((a, b) =>
                {
                    int t = TierOf(b).CompareTo(TierOf(a));   // 城镇在城堡之前
                    if (t != 0) return t;
                    return string.Compare(a.StringId ?? "", b.StringId ?? "", StringComparison.Ordinal);
                });
                return list;
            }, new List<Settlement>());
        }

        // ------------------------------------------------------------------
        // 才具与铨选（能者上、庸者下）
        // ------------------------------------------------------------------

        private static int Merit(Hero h, PostDef d)
        {
            if (h == null) return -9999;
            try
            {
                int skill = h.GetSkillValue(Skills[d.Skill]);
                int gov = IA.GetInt(h, "gov");
                int rank = IARanks.LevelOf(h);
                return skill + gov * 2 + rank * 5;
            }
            catch { return -9999; }
        }

        /// <summary>
        /// 可用于铨选的人：本国在世、无实职、无军团、爵位达标。
        /// 本国名册之外，还扫族中伙伴（招揽的辅臣）与全体进士——
        /// 这两类人往往不在 Kingdom.Heroes 名册里，漏扫就永无实职，等于白养。
        /// 科举取士与招贤入仕者不设爵位门槛：进士初授即入品流，能者上庸者下自有考成。
        /// </summary>
        private static List<Hero> Pool(PostDef d)
        {
            return IA.Safe("Offices.Pool." + d.Key, () =>
            {
                var list = new List<Hero>();
                Kingdom k = IA.PlayerKingdom;
                Hero p = IA.Player;
                if (k == null || p == null) return list;
                foreach (Hero h in k.Heroes)
                {
                    if (h == null || h == p || list.Contains(h)) continue;
                    if (EligibleFor(h, d)) list.Add(h);
                }
                try
                {
                    if (p.Clan != null)
                        foreach (Hero h in p.Clan.Companions)
                        {
                            if (h == null || h == p || list.Contains(h)) continue;
                            if (EligibleFor(h, d)) list.Add(h);
                        }
                }
                catch { }
                // 兜底：进士/辅臣可能不在任何名册中（Clan 挂载失败等），全局按标记再扫一遍。
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || h == p || list.Contains(h)) continue;
                        if (!IA.HasFlag(h, "jinshi") && string.IsNullOrEmpty(IA.GetMeta(h, "aux"))) continue;
                        if (EligibleFor(h, d)) list.Add(h);
                    }
                }
                catch { }
                list.Sort((a, b) => Merit(b, d).CompareTo(Merit(a, d)));
                return list;
            }, new List<Hero>());
        }

        /// <summary>单职资格：在世、性别、无实职冲突、无自带一军；进士/辅臣豁免爵位门槛。</summary>
        private static bool EligibleFor(Hero h, PostDef d)
        {
            if (h == null || h == IA.Player || !IA.IsAliveAndActive(h) || h.IsFemale) return false;
            bool talent = IA.HasFlag(h, "jinshi") || !string.IsNullOrEmpty(IA.GetMeta(h, "aux"));
            if (!talent && IARanks.LevelOf(h) < d.RankNeed) return false;   // 取士招贤，不问门第
            // 藩王已出镇一方，不再入朝兼职；否则 StripAllOfficials 会破坏其封藩状态。
            if (IA.HasFlag(h, "vassal") || !string.IsNullOrEmpty(IA.GetMeta(h, "feoff"))) return false;
            // 诏狱在案/已流放者不得入仕：让立案与「永不叙用」真正产生后果。
            if (IA.HasFlag(h, "exiled") || IAJail.HasOpenCase(h)) return false;
            if (!string.IsNullOrEmpty(RoleOf(h))) return false;             // 已有职官志实职
            if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "buz")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "dep")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "jd")) ||
                IA.GetMeta(h, "jy") == "1") return false;                   // 已有六部/地方/军职
            if (!string.IsNullOrEmpty(IA.GetMeta(h, "kcf"))) return false;  // 已是守令
            if (!string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"))) return false;// 已抚一省
            if (!string.IsNullOrEmpty(IA.GetMeta(h, "instpost"))) return false; // 已据三省/六部等中央职
            // 已任中央官职/太守/巡抚（玩家侧 post_/jx_/xunfu_ 键指向本人）者不入选，免得一人双职。
            Hero p = IA.Player;
            string hid = h.StringId ?? "";
            if (p != null && hid.Length > 0)
            {
                foreach (var kv in IA.ReadMeta(p))
                {
                    if (string.IsNullOrEmpty(kv.Value) || kv.Value != hid) continue;
                    string k = kv.Key ?? "";
                    if (k.StartsWith("post_", StringComparison.Ordinal) ||
                        k.StartsWith("jx_", StringComparison.Ordinal) ||
                        k.StartsWith("xunfu_", StringComparison.Ordinal)) return false;
                }
            }
            if (h.PartyBelongedTo != null && h.PartyBelongedTo != MobileParty.MainParty &&
                h.PartyBelongedTo.LeaderHero == h) return false;            // 自带一军者不仕
            return true;
        }

        /// <summary>授职：清旧职、写新职、记任所。</summary>
        internal static bool Assign(Hero h, PostDef d, Settlement place)
        {
            if (h == null) return false;
            return IA.Safe("Offices.Assign." + d.Key, () =>
            {
                Remove(h);                                     // 一人一职，先摘旧（清本志名册）
                // 再清掉其在中央/地方/军职的其它任命键，避免「一人在两处领俸、两处考课」。
                ImperialCabinetBehavior.StripAllOfficials(h);
                var list = Holders(d.Key);
                if (!list.Contains(h)) list.Add(h);
                SaveHolders(d.Key, list);
                IA.SetMeta(h, "zgrole", d.Key);
                IA.SetMeta(h, "zgplace", place != null ? (place.StringId ?? "") : "");
                IA.SetMeta(h, "zgcarr", "");
                IA.SetMeta(h, "zgday", IATick.Today.ToString());
                // 职官志为文官之途：本无品级者标文官，免得日结/晋爵按武官误判。
                if (string.IsNullOrEmpty(IA.GetMeta(h, "office2"))) IA.SetMeta(h, "offcivil", "1");
                Invalidate();
                return true;
            }, false);
        }

        private static void Remove(Hero h)
        {
            if (h == null) return;
            IA.Safe("Offices.Remove", () =>
            {
                string old = RoleOf(h);
                if (!string.IsNullOrEmpty(old))
                {
                    var list = Holders(old);
                    list.Remove(h);
                    SaveHolders(old, list);
                }
                IA.SetMeta(h, "zgrole", "");
                IA.SetMeta(h, "zgplace", "");
                IA.SetMeta(h, "zgday", "");
                IA.SetMeta(h, "zgcarr", "");
                Invalidate();
            });
        }

        /// <summary>风宪纠劾出口：摘除职官志实职（含员额回收），供御史/刑部追赃黜落调用。</summary>
        internal static void Dismiss(Hero h, string reason)
        {
            if (h == null) return;
            IA.Safe("Offices.Dismiss", () =>
            {
                string old = RoleOf(h);
                Remove(h);
                Invalidate();
                IA.Log("Offices dismissed: " + IARanks.Name(h) +
                       (string.IsNullOrEmpty(old) ? "" : "(曾任" + old + ")") +
                       " ｜ " + (string.IsNullOrEmpty(reason) ? "黜落" : reason));
            });
        }

        /// <summary>京官补缺：按才具从高到低取人。</summary>
        internal static int FillCapitals(int max)
        {
            return IA.Safe("Offices.FillCapitals", () =>
            {
                int filled = 0;
                foreach (PostDef d in Catalog)
                {
                    if (d.Kind != 0) continue;
                    int vac = VacancyOf(d);
                    if (vac <= 0) continue;
                    List<Hero> pool = Pool(d);
                    foreach (Hero h in pool)
                    {
                        if (vac <= 0 || filled >= max) break;
                        if (Assign(h, d, null)) { filled++; vac--; }
                    }
                    if (filled >= max) break;
                }
                if (filled > 0) { IA.Log("Offices fill: capital +" + filled); Invalidate(); }
                return filled;
            }, 0);
        }

        /// <summary>地方佐官补缺：逐据点、逐职位填员额。</summary>
        internal static int FillLocals(int max)
        {
            return IA.Safe("Offices.FillLocals", () =>
            {
                int filled = 0;
                EnsurePostTiers();
                List<Settlement> forts = OwnForts();
                foreach (PostDef d in Catalog)
                {
                    if (d.Kind != 1) continue;
                    // 高品级先占城镇；低品级先守城堡，城堡满员后再补城镇。
                    int need = MinSeatTier(d);
                    int preferred = need == 2 ? 2 : 1;
                    var ordered = new List<Settlement>();
                    foreach (Settlement st in forts) if (TierOf(st) == preferred && TierOf(st) >= need) ordered.Add(st);
                    foreach (Settlement st in forts) if (TierOf(st) != preferred && TierOf(st) >= need) ordered.Add(st);
                    foreach (Settlement st in ordered)
                    {
                        int vac = LocalVacancy(d, st);
                        if (vac <= 0) continue;
                        List<Hero> pool = Pool(d);
                        foreach (Hero h in pool)
                        {
                            if (vac <= 0 || filled >= max) break;
                            if (Assign(h, d, st)) { filled++; vac--; }
                        }
                        if (filled >= max) break;
                    }
                    if (filled >= max) break;
                }
                if (filled > 0) { IA.Log("Offices fill: local +" + filled + " (tier matched)"); Invalidate(); }
                return filled;
            }, 0);
        }

        internal static int FillAll(int max)
        {
            // 京官与地方佐官各占一半名额交替补，避免京官先占满导致地方永缺。
            if (max <= 0) return 0;
            int half = Math.Max(1, max / 2);
            int n = FillCapitals(half);
            // 旧版 Math.Max(1, max-n) 在名额用尽时仍再补一员，员额上限形同虚设。
            if (max - n > 0) n += FillLocals(max - n);
            if (n < max) n += FillCapitals(max - n);
            return n;
        }

        /// <summary>为指定职位铨补一人（详情页「为此职铨补一人」用），补的正是所选之职，而非全表第一个空缺。</summary>
        internal static int FillOne(PostDef d)
        {
            return IA.Safe("Offices.FillOne." + d.Key, () =>
            {
                if (d.Kind == 0)
                {
                    if (VacancyOf(d) <= 0) return 0;
                    foreach (Hero h in Pool(d))
                        if (Assign(h, d, null)) return 1;
                    return 0;
                }
                EnsurePostTiers();
                int need = MinSeatTier(d);
                int preferred = need == 2 ? 2 : 1;
                List<Settlement> forts = OwnForts();
                var ordered = new List<Settlement>();
                foreach (Settlement st in forts) if (TierOf(st) == preferred && TierOf(st) >= need) ordered.Add(st);
                foreach (Settlement st in forts) if (TierOf(st) != preferred && TierOf(st) >= need) ordered.Add(st);
                foreach (Settlement st in ordered)
                {
                    if (LocalVacancy(d, st) <= 0) continue;
                    foreach (Hero h in Pool(d))
                        if (Assign(h, d, st)) return 1;
                }
                return 0;
            }, 0);
        }

        /// <summary>考成：每 30 日一次，才具优者顶替庸者，庸者黜落为民。</summary>
        internal static void Review()
        {
            IA.Safe("Offices.Review", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int promoted = 0, demoted = 0;
                foreach (PostDef d in Catalog)
                {
                    if (d.Kind != 0) continue;                  // 京官按员额考成，地方随据点稳定
                    var holders = Holders(d.Key);
                    List<Hero> pool = Pool(d);
                    foreach (Hero h in new List<Hero>(holders))
                    {
                        if (!IA.IsAliveAndActive(h)) { holders.Remove(h); demoted++; continue; }
                        int mine = Merit(h, d);
                        int gov = IA.GetInt(h, "gov");
                        // 政绩长期为负的庸吏：无论有无候补，一律黜落为民。
                        if (gov < 0)
                        {
                            holders.Remove(h);
                            Remove(h);
                            demoted++;
                            continue;
                        }
                        if (pool.Count == 0) continue;
                        Hero best = pool[0];
                        // 现任明显不如候选（才具差 25 以上）且有更优者：易之
                        if (Merit(best, d) > mine + 25)
                        {
                            holders.Remove(h);
                            Remove(h);
                            if (Assign(best, d, null)) { holders.Add(best); promoted++; pool.Remove(best); }
                            demoted++;
                        }
                    }
                    SaveHolders(d.Key, holders);
                }
                if (promoted + demoted > 0)
                {
                    IA.Log("Offices review: promoted=" + promoted + " demoted=" + demoted);
                    IA.Notify("朝考：黜陟 " + promoted + " 员，能者上庸者下。");
                }
                Invalidate();
            });
        }

        // ------------------------------------------------------------------
        // 到任：京官驻京，地方佐官驻任所
        // ------------------------------------------------------------------

        internal static Settlement Capital()
        {
            return IA.Safe("Offices.Capital", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return null;
                Settlement home = p.Clan.HomeSettlement;
                if (home != null && home.IsTown) return home;
                // 没有本家城镇时，取本国最繁荣的城镇为行在
                Settlement best = null; float bp = -1;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsTown || s.OwnerClan == null || s.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                    if (s.Town != null && s.Town.Prosperity > bp) { bp = s.Town.Prosperity; best = s; }
                }
                return best;
            }, null);
        }

        internal static int NudgeAll()
        {
            return IA.Safe("Offices.NudgeAll", () =>
            {
                int moved = 0, arrived = 0;
                EnsurePostTiers();
                Settlement cap = Capital();
                foreach (PostDef d in Catalog)
                {
                    foreach (Hero h in Holders(d.Key))
                    {
                        if (!IA.IsAliveAndActive(h) || IsAtPost(h)) continue;
                        Settlement post = d.Kind == 0 ? cap : PlaceOf(h);
                        if (post == null) continue;
                        // 地方任所已非本国所有：该官即日去职，绝不再被派往敌方据点。
                        if (d.Kind == 1)
                        {
                            bool own = false;
                            try { own = post.OwnerClan != null && post.OwnerClan.Kingdom == IA.PlayerKingdom; } catch { }
                            if (!own)
                            {
                                Remove(h);
                                IA.Log("Offices lost seat: " + IARanks.Name(h) + "(" + d.Name + ") dismissed, " +
                                       SetName(post) + " 不在本国");
                                continue;
                            }
                        }
                        MobileParty mp = h.PartyBelongedTo;
                        if (mp == null)
                        {
                            try { if (h.StayingInSettlement != post) h.StayingInSettlement = post; } catch { }
                            IA.SetMeta(h, "zgcarr", "1");
                            arrived++;
                            continue;
                        }
                        // 不查 IsActive：驻城队伍在引擎里是 inactive，旧版据此 continue，
                        // 有队伍的京官永远卡在「在途」（日志 moved=2 arrived=0 反复出现）。
                        if (mp == MobileParty.MainParty) continue;
                        bool leads = false; try { leads = mp.LeaderHero == h; } catch { }
                        if (!leads) continue;
                        if (mp.MapEvent != null || mp.BesiegedSettlement != null || mp.Army != null) continue;
                        bool inside = false;
                        try { inside = mp.CurrentSettlement == post; } catch { }
                        if (!inside && mp.Position.Distance(post.Position) > 8f)
                        {
                            try { mp.SetMoveGoToSettlement(post, MobileParty.NavigationType.Default, false); } catch { }
                            moved++;
                        }
                        else
                        {
                            // 有队伍者不写 StayingInSettlement：引擎传送队列会把
                            // 「有 MobileParty 又驻留」的英雄重复登记，HourlyTick 越界崩溃。
                            IA.SetMeta(h, "zgcarr", "1");
                            arrived++;
                        }
                    }
                }
                if (moved + arrived > 0) IA.Log("Offices nudge: moved=" + moved + " arrived=" + arrived);
                return moved + arrived;
            }, 0);
        }

        // ------------------------------------------------------------------
        // 日结：在任者各办一事，产生真实数值
        // ------------------------------------------------------------------

        internal static void OnDaily()
        {
            IA.Safe("Offices.OnDaily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int gold = 0, acts = 0, absent = 0;
                EnsurePostTiers();
                foreach (PostDef d in Catalog)
                {
                    foreach (Hero h in Holders(d.Key))
                    {
                        if (!IA.IsAliveAndActive(h)) continue;
                        if (!IsAtPost(h))
                        {
                            absent++;
                            IA.SetMeta(h, "zgday", IATick.Today + "|在途，未至任所，无政无绩");
                            continue;
                        }
                        string what;
                        int gain = Duty(h, d, PlaceOf(h), out what, ref gold);
                        IA.SetMeta(h, "zgday", IATick.Today + "|" + what);
                        if (gain > 0) IA.SetInt(h, "gov", IA.GetInt(h, "gov") + gain);
                        acts++;
                    }
                }
                if (gold > 0)
                {
                    try { p.ChangeHeroGold(gold); } catch { }
                    IABudget.Add("hubu", gold);
                }
                if (acts + absent > 0) IA.Log("Offices daily: acted=" + acts + " absent=" + absent + " gold=+" + gold);

                // 到任与考成：到任每日催，考成三十日一考
                NudgeAll();
                if (IATick.Today % 30 == 0) Review();
            });
        }

        private static int Duty(Hero h, PostDef d, Settlement place, out string what, ref int gold)
        {
            what = "视事";
            try
            {
                int st = h.GetSkillValue(Skills[d.Skill]);
                string k = d.Key;

                if (k.StartsWith("lzb_", StringComparison.Ordinal) || k.StartsWith("yw_", StringComparison.Ordinal))
                    return BuDuty(h, k, st, out what, ref gold);

                if (k.StartsWith("yz_", StringComparison.Ordinal))
                {
                    // 风宪：巡按治安，纠劾贪墨
                    int n = 0;
                    foreach (Settlement s in OwnForts())
                    {
                        if (n >= (k == "yz_zhongcheng" ? 3 : 2)) break;
                        if (s.Town != null) s.Town.Security += 0.15f;
                        n++;
                    }
                    int cases = 2 + st / 25;
                    what = "巡按 " + n + " 处，纠劾 " + cases + " 案";
                    return k == "yz_zhongcheng" ? 2 : 1;
                }

                if (k.StartsWith("hl_", StringComparison.Ordinal))
                {
                    int g = 6 + st / 10;
                    gold += g;
                    what = k == "hl_shidu" ? "侍讲储君，进读经史" : "草诏 " + (1 + st / 60) + " 道，润笔 " + g + " 金";
                    return 1;
                }

                if (k.StartsWith("gj_", StringComparison.Ordinal) || k == "tg_taishi")
                {
                    int scholars = 1 + st / 80;
                    what = k == "gj_jijiu" ? "考校生徒 " + scholars + " 人，贡于礼部"
                         : k == "gj_boshi" ? "分经讲授 " + scholars + " 人"
                         : "观天象、奏灾异，修历一编";
                    gold += 3;
                    return 1;
                }

                // 地方佐官：任所属性当日即变，并把前后数值写进日志，便于核账。
                if (place != null)
                {
                    if (k == "df_bieba")
                    {
                        int g = 8 + st / 15; gold += g;
                        what = "佐 " + SetName(place) + " 治，巡属县、征赋 " + g + " 金";
                        ApplyLocal(place, h, d.Name, 0.8f + st / 250f, 0.1f, 0.6f, 0.15f, what);
                        return 2;
                    }
                    if (k == "df_sima")
                    {
                        what = "掌 " + SetName(place) + " 兵，阅操民兵 " + (int)place.Militia + " 众";
                        ApplyLocal(place, h, d.Name, 0f, 0.25f, 2f + st / 40f, 0.1f, what);
                        return 2;
                    }
                    if (k == "df_zhubu")
                    {
                        int g = 4 + st / 25; gold += g;
                        what = "勾稽 " + SetName(place) + " 簿籍，出纳 " + g + " 金";
                        ApplyLocal(place, h, d.Name, 0.5f + st / 400f, 0f, 0f, 0.1f, what);
                        return 1;
                    }
                    if (k == "df_xianwei")
                    {
                        what = "巡 " + SetName(place) + " 缉盗，获贼 " + (1 + st / 30) + " 名";
                        ApplyLocal(place, h, d.Name, 0f, 0.4f, 1f + st / 60f, 0.08f, what);
                        return 1;
                    }
                }
                return 1;
            }
            catch { return 0; }
        }

        /// <summary>把一名在任官员的当日政效写进真实据点属性，并记录前后数值。</summary>
        private static void ApplyLocal(Settlement st, Hero h, string post, float dp, float ds, float dm, float dl, string what)
        {
            IA.Safe("Offices.ApplyLocal", () =>
            {
                if (st == null) return;
                float p0 = 0f, s0 = 0f, l0 = 0f;
                if (st.Town != null)
                {
                    p0 = st.Town.Prosperity;
                    s0 = st.Town.Security;
                    l0 = st.Town.Loyalty;
                    if (dp > 0f) st.Town.Prosperity = Math.Max(0f, p0 + dp);
                    if (ds > 0f) st.Town.Security = Math.Min(100f, Math.Max(0f, s0 + ds));
                    if (dl > 0f) st.Town.Loyalty = Math.Min(100f, Math.Max(0f, l0 + dl));
                }
                float m0 = st.Militia;
                if (dm > 0f) IA.AddMilitia(st, dm);
                IA.Log("Governance " + SetName(st) + "(" + TierName(st) + "): " + IARanks.Name(h) + "·" + post +
                       " ｜ " + what +
                       " ｜ 繁荣 " + p0.ToString("0.0") + "→" + (st.Town != null ? st.Town.Prosperity.ToString("0.0") : "-") +
                       " 治安 " + s0.ToString("0.0") + "→" + (st.Town != null ? st.Town.Security.ToString("0.0") : "-") +
                       " 民兵 " + m0.ToString("0.0") + "→" + st.Militia.ToString("0.0") +
                       " 忠诚 " + l0.ToString("0.0") + "→" + (st.Town != null ? st.Town.Loyalty.ToString("0.0") : "-"));
            });
        }

        private static int BuDuty(Hero h, string key, int st, out string what, ref int gold)
        {
            what = "在司视事";
            bool asst = key.StartsWith("yw_", StringComparison.Ordinal);
            float scale = asst ? 0.6f : 1f;
            if (key.EndsWith("hubu", StringComparison.Ordinal))
            {
                int g = (int)((20 + st * 2) * scale); gold += g;
                what = "勾稽钱粮，入库 " + g + " 金"; return asst ? 1 : 2;
            }
            if (key.EndsWith("bingbu", StringComparison.Ordinal))
            {
                // 兵部不再向玩家部队空投兵员：改为拨守军入京师，且不得超过守军上限。
                int want = Math.Max(1, (int)((3 + st / 30) * scale));
                int got = IADuty.AddGarrison(Capital(), Math.Min(8, want));
                what = "整饬京师守备，拨守军 " + got + " 人入城"; return asst ? 1 : 2;
            }
            if (key.EndsWith("gongbu", StringComparison.Ordinal))
            {
                Settlement home = null;
                try { home = IA.Player != null && IA.Player.Clan != null ? IA.Player.Clan.HomeSettlement : null; } catch { }
                if (home != null && home.Town != null) home.Town.Prosperity += 2f * scale;
                what = "督造器械、修浚沟渠"; return 1;
            }
            if (key.EndsWith("xingbu", StringComparison.Ordinal))
            {
                int n = 0;
                foreach (Settlement s in OwnForts())
                {
                    if (n >= 2) break;
                    if (s.Town != null) s.Town.Security += 0.2f * scale;
                    n++;
                }
                what = "覆核刑名 " + (2 + st / 30) + " 起"; return 1;
            }
            if (key.EndsWith("libu2", StringComparison.Ordinal))
            {
                int g = (int)((8 + st) * scale); gold += g;
                what = "典仪给牒，纳银 " + g + " 金"; return 1;
            }
            // 吏部
            if (IATick.Today % 7 == 0 && !asst)
            {
                int n = FillCapitals(1);
                what = "铨选京官，补授 " + n + " 缺"; return 2;
            }
            what = "核百官履历，注拟待缺"; return 1;
        }

        internal static string DutyLine(Hero h)
        {
            string v = IA.GetMeta(h, "zgday");
            if (string.IsNullOrEmpty(v)) return "";
            int bar = v.IndexOf('|');
            if (bar <= 0) return "";
            return v.Substring(0, bar) == IATick.Today.ToString() ? v.Substring(bar + 1) : "（昨日：" + v.Substring(bar + 1) + "）";
        }

        // ------------------------------------------------------------------
        // 界面
        // ------------------------------------------------------------------

        private static List<Row> _rows;
        private struct Row { internal PostDef D; internal int Filled; internal int Quota; }

        private static List<Row> Rows()
        {
            if (_rows != null) return _rows;
            var list = new List<Row>();
            foreach (PostDef d in Catalog)
            {
                if (d.Kind == 0)
                    list.Add(new Row { D = d, Filled = Holders(d.Key).Count, Quota = d.Quota });
                else
                {
                    int q = 0, f = 0;
                    foreach (Settlement st in OwnForts())
                    {
                        q += d.Quota;
                        foreach (Hero h in Holders(d.Key)) if (PlaceOf(h) == st) f++;
                    }
                    list.Add(new Row { D = d, Filled = f, Quota = q });
                }
            }
            _rows = list;
            return list;
        }

        private static string SelectedKey()
        {
            string id = IA.GetMeta(IA.Player, "zgsel");
            return string.IsNullOrEmpty(id) ? Catalog[0].Key : id;
        }

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Offices.Register", () =>
            {
                s.AddGameMenu(MenuId, "职官志 · 员额与职掌",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("zg_status", () =>
                {
                    int filled = 0, quota = 0;
                    foreach (Row r in Rows()) { filled += r.Filled; quota += r.Quota; }
                    int page = IAPick.ClampPage(IAPick.GetPage("zgpage"), Rows().Count);
                    return "在任 " + filled + "/" + quota + " · 缺" + (quota - filled) +
                           " · " + (page + 1) + "/" + Math.Max(1, IAPick.PageCount(Rows().Count));
                });
                s.AddGameMenuOption(MenuId, "zg_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("zg.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < PerPage; i++)
                {
                    int idx = i;
                    string optId = "zg_row" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Row> rows = Rows();
                        int at = IAPick.ClampPage(IAPick.GetPage("zgpage"), rows.Count) * PerPage + idx;
                        if (at >= rows.Count) return "";
                        Row r = rows[at];
                        return r.D.Name + " " + r.D.Grade + "品 " + r.Filled + "/" + r.Quota;
                    });
                    s.AddGameMenuOption(MenuId, optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Row> rows = Rows();
                            return IAPick.ClampPage(IAPick.GetPage("zgpage"), rows.Count) * PerPage + idx < rows.Count;
                        }),
                        IAMenu.ActPage(MenuId, "zg.row" + i, () =>
                        {
                            List<Row> rows = Rows();
                            int at = IAPick.ClampPage(IAPick.GetPage("zgpage"), rows.Count) * PerPage + idx;
                            if (at < rows.Count) IA.SetMeta(IA.Player, "zgsel", rows[at].D.Key);
                            IAPick.SetPage("zgdetail", 0);
                        }), false, 10 + i, false, null);
                }

                s.AddGameMenuOption(MenuId, "zg_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("zgpage") > 0),
                    IAMenu.ActPage(MenuId, "zg.prev", () => IAPick.SetPage("zgpage", IAPick.GetPage("zgpage") - 1)),
                    false, 30, false, null);
                s.AddGameMenuOption(MenuId, "zg_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = Rows().Count;
                        return IAPick.ClampPage(IAPick.GetPage("zgpage"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage(MenuId, "zg.next", () => IAPick.SetPage("zgpage", IAPick.GetPage("zgpage") + 1)),
                    false, 31, false, null);
                s.AddGameMenuOption(MenuId, "zg_fill", "铨补缺员（能者补缺）",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("zg.fill", () =>
                    {
                        int n = FillAll(6);
                        if (n > 0) IA.Notify("铨补 " + n + " 员，已移文赴任。");
                        else IA.Notify("暂无可补：或员额已满，或无才具足任之人。");
                    }), false, 20, false, null);
                s.AddGameMenuOption(MenuId, "zg_review", "考成黜陟（能者上庸者下）",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("zg.review", () => Review()), false, 21, false, null);
                s.AddGameMenuOption(MenuId, "zg_nudge", "催赴任",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("zg.nudge", () =>
                    {
                        int n = NudgeAll();
                        IA.Notify(n > 0 ? "已移文 " + n + " 员赴任。" : "无在途之员。");
                    }), false, 22, false, null);
                s.AddGameMenuOption(MenuId, "zg_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("zg.leave", () => IAMenu.Open(IAEmpire.HubId)), false, 99, false, null);

                // 详情
                s.AddGameMenu(DetailMenuId, "职官 · 任者与政绩",
                    a => IAMenu.RefreshMenu(DetailMenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("zgd_head", () =>
                {
                    int i = IndexOf(SelectedKey());
                    if (i < 0) return "";
                    PostDef d = Catalog[i];
                    return d.Name + "（" + d.Grade + "品 · 定额 " + d.Quota + "）｜ " + d.Duty;
                });
                s.AddGameMenuOption(DetailMenuId, "zgd_head", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("zgd.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < PerPage; i++)
                {
                    int idx = i;
                    string optId = "zgd_row" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> hs = Holders(SelectedKey());
                        int at = IAPick.ClampPage(IAPick.GetPage("zgdetail"), Math.Max(1, hs.Count)) + idx;
                        if (at >= hs.Count) return "";
                        Hero h = hs[at];
                        Settlement pl = PlaceOf(h);
                        return IARanks.Name(h) + " · " + (pl != null ? SetName(pl) + "（" + TierName(pl) + "）" : "京（行在）") +
                               (IsAtPost(h) ? " 在任" : " 在途") + " ｜ 政绩 " + IA.GetInt(h, "gov") +
                               " ｜ " + DutyLine(h);
                    });
                    s.AddGameMenuOption(DetailMenuId, optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> hs = Holders(SelectedKey());
                            return IAPick.ClampPage(IAPick.GetPage("zgdetail"), Math.Max(1, hs.Count)) + idx < hs.Count;
                        }),
                        IAMenu.Act("zgd.row" + i, () => { }), false, 10 + i, false, null);
                }
                s.AddGameMenuOption(DetailMenuId, "zgd_fill", "为此职铨补一人",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("zgd.fill", () =>
                    {
                        int i = IndexOf(SelectedKey());
                        if (i < 0) return;
                        PostDef d = Catalog[i];
                        int n = FillOne(d);
                        IA.Notify(n > 0 ? "已补一员。" : "无人可补。");
                    }), false, 30, false, null);
                s.AddGameMenuOption(DetailMenuId, "zgd_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("zgd.leave", () => IAMenu.Open(MenuId)), false, 99, false, null);

                IA.Log("Offices menus registered: ia_offices / ia_office_detail");
            });
        }

        internal static void Invalidate() { _rows = null; }
    }

    /// <summary>职官志Behavior：注册菜单、日结履职与到任、开局补缺。</summary>
    public class IAOfficialsBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDaily);
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSession);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSession(CampaignGameStarter s)
        {
            IA.Safe("Offices.OnSession", () =>
            {
                IAOfficials.Register(s);
                IAProvinces.Register(s);   // 行省志：省级政区与巡抚
                // 仅开局首次补一轮京官与佐官；此后每次读档只催赴任，绝不覆盖玩家有意留空的员额。
                Hero p = IA.Player;
                if (p != null && IA.GetInt(p, "zg_inited") == 0)
                {
                    IAOfficials.FillAll(6);
                    IA.SetInt(p, "zg_inited", 1);
                }
                IAOfficials.NudgeAll();
            });
        }

        private void OnDaily()
        {
            IA.Safe("Offices.Daily", () =>
            {
                // DailyTickEvent 在快进/等待时同日会重复触发多次（同 court.daily / cabinet.daily）。
                // 职官志与行省日结都会产生真实金币与繁荣/治安数值，缺门闩会导致快进时经济与晋升失控。
                if (!IATick.OncePerDay("offices.daily")) return;
                // 度支归档不受君主身份限制：后宫等支出在封臣/无王国时也会登记，必须照常归档清零。
                IABudget.BeginDay();
                // 官职体系只在玩家执掌王国时运转（与朝堂菜单一致）；封臣时不得后台发俸/升黜。
                if (!IA.IsRuler()) return;
                IAOfficials.OnDaily();
                IAProvinces.OnDaily();   // 巡抚日结：整省得治 + 省课
            });
        }
    }
}
