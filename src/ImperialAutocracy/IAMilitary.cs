using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 军府 —— 兵权、领兵、随军参赞。
    ///
    /// 设计取法宋制（以文制武、兵权三分）：
    ///   · **兵权（节钺）** 是「能不能掌兵」的授权，与军职（武阶）分离：
    ///     无节者不得掌兵，有节才有统兵上限。唐末五代节度使跋扈，宋太祖收其兵权、
    ///     改以「差遣」发兵，正是此意。故兵权与军职两条线并行：
    ///       兵权定「可领多少」，军职定「军中第几等」。
    ///   · **领兵** 不再是「凭空给三十人」：军府有兵源池，按本国城邑与兵部实效募兵，
    ///     授兵、增兵皆从池中拨付；军饷按月自内库支出，欠饷则士气坠、军心离。
    ///   · **随军参赞** 是文臣监临武臣的差遣：参军谋画、监军监察、司马粮秣、都监练兵。
    ///     参赞与主将同党则同心，异党则内耗 —— 这就是「将相不和」。
    ///
    /// 一切都是真实数值：兵员真的进队伍，士气真的改，军功真的涨，钱真的扣。
    /// 全部状态写入玩家/主将的百科元数据，随存档保存。
    /// </summary>
    internal static class IAMil
    {
        // ==================================================================
        // 常量
        // ==================================================================

        /// <summary>兵权（节钺）五等。</summary>
        internal static readonly string[] JieNames =
        {
            "无节", "假节", "持节", "都督", "大都督", "兵马大元帅",
        };

        /// <summary>该级兵权本身的统兵上限。</summary>
        internal static readonly int[] JieCap = { 0, 300, 800, 2000, 5000, 12000 };

        /// <summary>授该级节钺所需金（赐节仪式、印信、仪仗）。</summary>
        internal static readonly int[] JieCost = { 0, 300, 900, 2000, 4000, 8000 };

        /// <summary>授该级节钺所需军功。</summary>
        internal static readonly int[] JieMerit = { 0, 120, 400, 900, 1700, 2800 };

        internal static readonly string[] JieDesc =
        {
            "无节钺者，不得掌兵",
            "许领一军，统兵上限 300",
            "许领大军，统兵上限 800",
            "许督数军，统兵上限 2000",
            "总一路兵马，上限 5000",
            "总天下兵马，上限 12000",
        };

        /// <summary>军职对统兵上限的加成（职越高，能带的越多）。</summary>
        private static readonly int[] JunBonus = { 0, 50, 100, 200, 400, 800, 1500, 2500, 4000 };

        /// <summary>军令（每军单独一道，取代过去「全军一个姿态」的粗放做法）。</summary>
        internal static readonly string[] TaskNames =
        {
            "自主征战", "随驾护驾", "镇守本土", "进讨敌城", "追歼近敌",
        };

        internal static readonly string[] TaskShort = { "自主", "随驾", "镇守", "进讨", "追歼" };

        internal static readonly string[] TaskDuty =
        {
            "自择战机：见敌即击，无敌则攻其城",
            "紧随御驾，护驾左右，遇敌先登",
            "驻防本土城塞，不轻出",
            "直趋最近敌城，围而攻之",
            "专追最近敌军，务求歼灭",
        };

        /// <summary>随军参赞四职。</summary>
        internal static readonly string[] CzNames = { "无", "参军", "监军", "司马", "都监" };

        internal static readonly string[] CzDuty =
        {
            "未派参赞",
            "参赞军谋：日增军功二成，谋略愈高愈多",
            "监临诸将：遏其跋扈，日减其怨望；军功稍损",
            "总理粮秣：该军饷减半，兵源日增",
            "训练士卒：日补兵员，伤者可渐复",
        };

        /// <summary>军号：取宋禁军番号（上四军与诸班直），立军时取一个未用的。</summary>
        internal static readonly string[] ArmyNames =
        {
            "捧日", "天武", "龙卫", "神卫", "拱圣", "骁骑",
            "神武", "龙骧", "虎贲", "鹰扬", "镇远", "定边",
            "靖海", "宣威", "振武", "宁朔",
        };

        /// <summary>
        /// 武阶官：宋制「官、职、差遣」三分里的「官」（寄禄官）。
        /// 与军职（差遣）并行：军职是差遣，武阶是品秩。此表只作显示，按军功自动叙。
        /// </summary>
        internal static readonly string[] WuJieNames =
        {
            "三班使臣", "诸司副使", "诸司使", "横行", "节度使", "使相",
        };

        private static readonly int[] WuJieMerit = { 0, 120, 400, 900, 1800, 3200 };

        internal static string WuJieOf(Hero h)
        {
            int m = IA.GetInt(h, "merit");
            int lv = 0;
            for (int i = WuJieMerit.Length - 1; i >= 0; i--)
                if (m >= WuJieMerit[i]) { lv = i; break; }
            return WuJieNames[lv];
        }

        // ---- 宋制军权三分：枢密院掌调兵，三衙掌统兵 ----
        internal const string PostShumi = "post_shumi";       // 枢密使（文臣，掌发兵之符）
        internal const string PostDianqian = "post_dianqian"; // 殿前都指挥使（三衙之长，掌统兵训练）

        internal static Hero PostHolder(string key)
        {
            Hero p = P;
            if (p == null) return null;
            string id = IA.GetMeta(p, key);
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        internal static bool HasPost(string key) { return PostHolder(key) != null; }

        internal const string PageKey = "milpage";

        // ==================================================================
        // 基础存取
        // ==================================================================

        private static Hero P { get { return IA.Player; } }

        private static string IdOf(Hero h) { return h == null ? "" : (h.StringId ?? ""); }

        internal static int Jie(Hero h)
        {
            if (h == null) return 0;
            int v = IA.GetInt(h, "quan");
            if (v < 0) return 0;
            return v > 5 ? 5 : v;
        }

        internal static void SetJie(Hero h, int v)
        {
            if (h == null) return;
            IA.SetInt(h, "quan", v < 0 ? 0 : (v > 5 ? 5 : v));
        }

        internal static int CapOf(Hero h)
        {
            int j = Jie(h);
            if (j <= 0) return 0;
            int cap = JieCap[j] + JunBonus[IAJunZhi.LevelOf(h)];
            // 亲王开府建牙：亲王统兵上限额外 +800；郡公以上 +300。
            int rk = IARanks.LevelOf(h);
            if (rk >= 8) cap += 800;
            else if (rk >= 6) cap += 300;
            return cap;
        }

        internal static int TaskOf(Hero h)
        {
            if (h == null) return 0;
            int v = IA.GetInt(h, "task");
            if (v < 0) return 0;
            return v > 4 ? 4 : v;
        }

        internal static string ArmyNameOf(Hero h)
        {
            if (h == null) return "";
            string v = IA.GetMeta(h, "army");
            return string.IsNullOrEmpty(v) ? "" : v;
        }

        internal static string MilName(Hero h)
        {
            if (h == null) return "某军";
            string a = ArmyNameOf(h);
            return a.Length > 0 ? a + "军" : "某军";
        }

        // ==================================================================
        // 军队
        // ==================================================================

        /// <summary>
        /// 该将所领之军。三种认法，缺一不可：
        ///   1) 新授之军 id 带 ia_cmd_ 前缀；
        ///   2) 出镇藩王（有藩地或旧标记）——旧档里他的队伍 id 是随机的，只有靠身份认；
        ///   3) 元数据 cmdparty 与队伍 id 相符（读档后前缀可能对不上）。
        /// 少认一种，藩王或旧档诸将就会显示「兵 0」，军令也发不下去。
        /// </summary>
        internal static MobileParty PartyOf(Hero h)
        {
            if (h == null) return null;
            MobileParty mp = h.PartyBelongedTo;
            if (mp == null || mp.StringId == null) return null;
            // 只认「亲自统率」之军：PartyBelongedTo 也可能指向被俘/随行的他人队伍，
            // 若不校验 LeaderHero，会把俘获者或玩家队伍误当成他的本军。
            if (mp.LeaderHero != h) return null;
            if (mp.StringId.StartsWith("ia_cmd_", StringComparison.Ordinal)) return mp;

            bool byFeoff = !string.IsNullOrEmpty(IA.GetMeta(h, IAClan.MetaFief)) ||
                           IA.HasFlag(h, IAClan.FlagVassal);
            if (byFeoff) return mp;

            string pid = IA.GetMeta(h, "cmdparty");
            if (!string.IsNullOrEmpty(pid) && pid == mp.StringId) return mp;
            return null;
        }

        internal static bool Commands(Hero h) { return PartyOf(h) != null; }

        // ------------------------------------------------------------------
        // 跋扈（藩镇抗命）
        //
        // 宋人记节度使跋扈，最重者不在叛，而在「托故不出、不受代、不奉调」。
        // 故武勋怨望积至八十五以上者，不叛而跋扈：军令不奉、私吞兵源，
        // 须由朕亲加削藩或厚赏安抚，方复听命。此制不动家族归属，最稳。
        // ------------------------------------------------------------------

        internal static bool IsRestive(Hero h)
        {
            if (h == null) return false;
            int today = IATick.Today;
            if (today < 0) return false;
            return IA.GetInt(h, "rest", 0) > today;
        }

        internal static int RestDaysLeft(Hero h)
        {
            if (h == null) return 0;
            int left = IA.GetInt(h, "rest", 0) - IATick.Today;
            return left > 0 ? left : 0;
        }

        internal static void SetRestive(Hero h, int days)
        {
            if (h == null) return;
            int today = IATick.Today;
            if (today < 0) return;
            IA.SetInt(h, "rest", today + (days < 1 ? 1 : days));
        }

        internal static void ClearRestive(Hero h)
        {
            if (h == null) return;
            if (IA.GetInt(h, "rest", 0) != 0) IA.SetInt(h, "rest", 0);
        }

        /// <summary>
        /// 军府在册诸将：御营命将（ia_cmd_ 前缀）与出镇藩王（有藩地者）一并纳管。
        /// 藩王虽在本家宗籍，其兵仍归朝廷调遣，故必须出现在军府名册里。
        /// </summary>
        internal static List<Hero> Leaders()
        {
            var list = new List<Hero>();
            IA.Safe("Mil.Leaders", () =>
            {
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (mp == null || mp.StringId == null) continue;
                    Hero h = mp.LeaderHero;
                    if (h == null || !IA.IsAliveAndActive(h)) continue;

                    bool byPrefix = mp.StringId.StartsWith("ia_cmd_", StringComparison.Ordinal);
                    bool byFeoff = !string.IsNullOrEmpty(IA.GetMeta(h, IAClan.MetaFief)) ||
                                   IA.HasFlag(h, IAClan.FlagVassal);
                    if (!byPrefix && !byFeoff) continue;
                    if (!list.Contains(h)) list.Add(h);
                }
                list.Sort((a, b) =>
                {
                    int c = string.CompareOrdinal(ArmyNameOf(a), ArmyNameOf(b));
                    if (c != 0) return c;
                    return string.CompareOrdinal(IdOf(a), IdOf(b));
                });
            });
            return list;
        }

        internal static int Men(Hero h)
        {
            MobileParty mp = PartyOf(h);
            if (mp == null || mp.MemberRoster == null) return 0;
            return mp.MemberRoster.TotalManCount;
        }

        internal static int TotalMen()
        {
            int n = 0;
            foreach (Hero h in Leaders()) n += Men(h);
            return n;
        }

        internal static int Morale(Hero h)
        {
            MobileParty mp = PartyOf(h);
            if (mp == null) return 0;
            return IA.Safe("Mil.Morale", () => (int)Math.Round(mp.Morale), 0);
        }

        internal static int Wounded(Hero h)
        {
            MobileParty mp = PartyOf(h);
            if (mp == null || mp.MemberRoster == null) return 0;
            return IA.Safe("Mil.Wounded", () => mp.MemberRoster.TotalWounded, 0);
        }

        private static void NudgeMorale(Hero h, float delta)
        {
            IA.Safe("Mil.NudgeMorale", () =>
            {
                MobileParty mp = PartyOf(h);
                if (mp == null) return;
                float v = mp.RecentEventsMorale + delta;
                if (v < -30f) v = -30f;
                if (v > 30f) v = 30f;
                mp.RecentEventsMorale = v;
            });
        }

        internal static Hero Selected()
        {
            Hero p = P;
            if (p == null) return null;
            string id = IA.GetMeta(p, "milsel");
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return (h != null && Commands(h)) ? h : null;
        }

        internal static void Select(Hero h)
        {
            Hero p = P;
            if (p == null || h == null) return;
            IA.SetMeta(p, "milsel", IdOf(h));
        }

        // ==================================================================
        // 兵源池
        // ==================================================================

        internal static int Towns()
        {
            return IA.Safe("Mil.Towns", () =>
            {
                Kingdom k = IA.PlayerKingdom;
                if (k == null) return 0;
                int n = 0;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    try { if (s.MapFaction == k) n++; } catch { }
                }
                return n;
            }, 0);
        }

        internal static int Pool()
        {
            Hero p = P;
            if (p == null) return 0;
            int v = IA.GetInt(p, "milpool");
            return v < 0 ? 0 : v;
        }

        internal static void SetPool(int v)
        {
            Hero p = P;
            if (p == null) return;
            int cap = PoolCap();
            if (v < 0) v = 0;
            if (v > cap) v = cap;
            IA.SetInt(p, "milpool", v);
        }

        internal static void AddPool(int d) { SetPool(Pool() + d); }

        internal static int PoolCap() { return 400 + Towns() * 60; }

        /// <summary>每日募兵：本国城邑为基，兵部尚书与枢密使在任则大增，皇权威望再乘一个系数。</summary>
        internal static int RecruitRate()
        {
            return IA.Safe("Mil.RecruitRate", () =>
            {
                float f = 1f + Towns() * 0.5f;
                if (ImperialCabinetBehavior.HasBu("bingbu")) f += 4f;
                if (HasPost(PostShumi)) f += 2f;      // 枢密院掌兵籍、调发，募兵更有序
                f *= 0.75f + IAPolitics.Authority() / 200f;
                int v = (int)Math.Round(f);
                return v < 1 ? 1 : v;
            }, 1);
        }

        // ==================================================================
        // 参赞
        // ==================================================================

        internal static Hero CzOf(Hero h)
        {
            if (h == null) return null;
            string id = IA.GetMeta(h, "cz");
            if (string.IsNullOrEmpty(id)) return null;
            Hero c = Hero.Find(id);
            return IA.IsAliveAndActive(c) ? c : null;
        }

        internal static int CzRole(Hero h)
        {
            if (h == null) return 0;
            int v = IA.GetInt(h, "czr");
            if (v < 0) return 0;
            return v > 4 ? 4 : v;
        }

        internal static void SetCz(Hero main, Hero cz, int role)
        {
            if (main == null) return;
            if (cz == null) { IA.SetMeta(main, "cz", ""); IA.SetInt(main, "czr", 0); return; }
            IA.SetMeta(main, "cz", IdOf(cz));
            IA.SetInt(main, "czr", role < 1 ? 1 : (role > 4 ? 4 : role));
        }

        /// <summary>此人是否已在他军任参赞（或本身即主将）。</summary>
        internal static bool IsCzElsewhere(Hero cz)
        {
            if (cz == null) return false;
            if (Commands(cz)) return true;
            foreach (Hero m in Leaders())
                if (CzOf(m) == cz) return true;
            return false;
        }

        /// <summary>按才具择其最宜之职：谋略→参军，忠直→监军，理财→司马，统御→都监。</summary>
        internal static int BestRole(Hero cz)
        {
            if (cz == null) return 1;
            return IA.Safe("Mil.BestRole", () =>
            {
                float tac = cz.GetSkillValue(DefaultSkills.Tactics);
                float lead = cz.GetSkillValue(DefaultSkills.Leadership);
                float stew = cz.GetSkillValue(DefaultSkills.Steward);
                float trade = cz.GetSkillValue(DefaultSkills.Trade);
                int honor = cz.GetTraitLevel(DefaultTraits.Honor);
                int calc = cz.GetTraitLevel(DefaultTraits.Calculating);

                float s1 = tac * 1.3f + calc * 4f;                  // 参军
                float s2 = honor * 26f + lead * 0.6f;               // 监军
                float s3 = stew * 0.9f + trade * 0.7f;              // 司马
                float s4 = lead * 1.1f + tac * 0.3f;                // 都监

                int best = 1;
                float bs = s1;
                if (s2 > bs) { bs = s2; best = 2; }
                if (s3 > bs) { bs = s3; best = 3; }
                if (s4 > bs) { best = 4; }
                return best;
            }, 1);
        }

        internal static string CzLine(Hero main)
        {
            Hero cz = CzOf(main);
            if (cz == null) return "参赞 无";
            return "参" + CzNames[CzRole(main)] + " " + IARanks.Name(cz);
        }

        /// <summary>参军所增军功（谋略越高越多）。</summary>
        private static int BonusMerit(Hero main, Hero cz)
        {
            return IA.Safe("Mil.BonusMerit", () =>
            {
                int tac = cz.GetSkillValue(DefaultSkills.Tactics);
                float r = 0.2f + tac / 400f;
                int lv = IAJunZhi.LevelOf(main);
                int baseGain = lv > 0 ? IAJunZhi.MeritPerDay[lv] : 1;
                int v = (int)Math.Round(baseGain * r);
                return v < 1 ? 1 : v;
            }, 1);
        }

        /// <summary>参赞与主将是否同心（同党为同心，异党为内耗）。</summary>
        internal static int CzHarmony(Hero main, Hero cz)
        {
            if (main == null || cz == null) return 0;
            string a = IAPolitics.FacOf(main);
            string b = IAPolitics.FacOf(cz);
            if (!IAPolitics.IsValidFac(a) || !IAPolitics.IsValidFac(b)) return 0;
            return a == b ? 1 : -1;
        }

        // ==================================================================
        // 授兵 · 增兵 · 犒赏 · 调令
        // ==================================================================

        internal static List<Hero> MusterCandidates()
        {
            return IAPick.Cached("mil|muster", () =>
            {
                var list = new List<Hero>();
                Hero p = P;
                if (p == null || p.Clan == null) return list;
                try
                {
                    // 只列「身上没有队伍」的人：已在军中的（含出镇藩王、御营亲随）无从再授兵，
                    // 列出来点了也只会得到一句「已在军中效力」，白占名单。
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h.Age >= 18f && h != p &&
                            h.PartyBelongedTo == null && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h.Age >= 18f &&
                            h.PartyBelongedTo == null && !list.Contains(h)) list.Add(h);
                }
                catch { }
                list.Sort((a, b) =>
                {
                    int c = Jie(b).CompareTo(Jie(a));
                    if (c != 0) return c;
                    return IAJunZhi.LevelOf(b).CompareTo(IAJunZhi.LevelOf(a));
                });
                return list;
            });
        }

        internal static void Muster(Hero h)
        {
            IA.Safe("Mil.Muster", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) { IA.Notify("此人不在了。"); return; }
                if (Commands(h)) { IA.Notify(MilName(h) + "已立，无须再授。"); return; }
                int jie = Jie(h);
                if (jie <= 0)
                {
                    IA.Notify("无节钺者不得掌兵。请先在「兵权除授」授其假节以上。");
                    return;
                }
                int cap = CapOf(h);
                int pool = Pool();
                int want = cap / 2 + 40;
                if (want > 160) want = 160;
                // 宋制：枢密院掌发兵之符。枢密院虚位则「调兵无符」，拨付打八五折。
                if (!HasPost(PostShumi)) want = want * 85 / 100;
                if (want > pool) want = pool;
                if (want < 20)
                {
                    IA.Notify("军府兵源不足（现有 " + pool + "）。待募兵或先裁他军。");
                    return;
                }
                MobileParty party = ImperialCourtBehavior.CreateCommanderParty(h, want);
                if (party == null) return;
                SetPool(pool - want);
                // 三衙掌统兵训练：殿前都指挥使在任，则新军多配锐士、士气更盛。
                bool dianqian = HasPost(PostDianqian);
                if (dianqian)
                {
                    Hero p = P;
                    IA.Safe("Mil.Muster.Elite", () =>
                    {
                        if (p != null && p.Clan != null && p.Clan.Culture != null &&
                            p.Clan.Culture.EliteBasicTroop != null)
                        {
                            int extra = want / 10;
                            if (extra < 2) extra = 2;
                            party.AddElementToMemberRoster(p.Clan.Culture.EliteBasicTroop, extra, false);
                        }
                        NudgeMorale(h, 3f);
                    });
                }
                IA.SetMeta(h, "army", NextArmyName());
                IA.SetInt(h, "task", 0);
                string nm = MilName(h);
                IA.Notify("授 " + IARanks.Name(h) + " 兵 " + want + "，立「" + nm + "」，授" + JieNames[jie] + "。");
                Log("立" + nm + "：以" + IARanks.Name(h) + "为将，拨兵 " + want + "。");
                IAPolitics.BumpAuthority(1);
                IAPick.Invalidate();
            });
        }

        private static string NextArmyName()
        {
            var used = new HashSet<string>();
            foreach (Hero h in Leaders())
            {
                string n = ArmyNameOf(h);
                if (n.Length > 0) used.Add(n);
            }
            foreach (string n in ArmyNames) if (!used.Contains(n)) return n;
            return "新编";
        }

        internal static void Reinforce(Hero h)
        {
            IA.Safe("Mil.Reinforce", () =>
            {
                if (h == null || !Commands(h)) { IA.Notify("该军已散。"); return; }
                int cap = CapOf(h);
                int men = Men(h);
                int room = cap - men;
                if (room <= 0)
                {
                    IA.Notify(MilName(h) + "已满编（" + men + "/" + cap + "）。欲多领，须先擢兵权。");
                    return;
                }
                int pool = Pool();
                int give = room < 120 ? room : 120;
                if (give > pool) give = pool;
                if (give < 10) { IA.Notify("军府兵源不足（现有 " + pool + "）。"); return; }
                if (!Feed(h, give, true)) return;
                SetPool(pool - give);
                IA.Notify("拨兵 " + give + " 入" + MilName(h) + "，现存 " + Men(h) + "/" + cap + "。");
                Log("增兵：" + MilName(h) + " 得兵 " + give + "。");
                IAPick.Invalidate();
            });
        }

        /// <summary>把 n 人补入该军（按七三配新募与锐士）；fromPool 由调用方决定是否扣池。</summary>
        private static bool Feed(Hero h, int n, bool eliteMix)
        {
            return IA.Safe("Mil.Feed", () =>
            {
                MobileParty mp = PartyOf(h);
                Hero p = P;
                if (mp == null || p == null || p.Clan == null) return false;
                int elite = 0;
                if (eliteMix)
                {
                    try { if (p.Clan.Culture != null && p.Clan.Culture.EliteBasicTroop != null) elite = n * 3 / 10; }
                    catch { elite = 0; }
                }
                int basic = n - elite;
                if (basic > 0 && p.Clan.BasicTroop != null)
                    mp.AddElementToMemberRoster(p.Clan.BasicTroop, basic, false);
                if (elite > 0)
                    try { mp.AddElementToMemberRoster(p.Clan.Culture.EliteBasicTroop, elite, false); }
                    catch (Exception ex) { IA.LogException("Mil.Feed.Elite", ex); }
                return true;
            }, false);
        }

        internal static void Reward(Hero h)
        {
            IA.Safe("Mil.Reward", () =>
            {
                Hero p = P;
                if (h == null || p == null) return;
                int men = Men(h);
                int cost = 200 + men;
                if (p.Gold < cost) { IA.Notify("内库不足 " + cost + " 金，犒赏未行。"); return; }
                p.ChangeHeroGold(-cost);
                NudgeMorale(h, 8f);
                bool wasRestive = IsRestive(h);
                if (wasRestive) ClearRestive(h);
                string fac = IAPolitics.FacOf(h);
                IAPolitics.BumpAnger(fac, -6);
                IA.Notify("犒赏" + MilName(h) + "钱 " + cost + "，三军踊跃。" +
                          (wasRestive ? "跋扈之将谢恩听命。" : ""));
                Log("犒赏：" + MilName(h) + " 费 " + cost + " 金。");
            });
        }

        internal static void CycleTask(Hero h)
        {
            IA.Safe("Mil.CycleTask", () =>
            {
                if (h == null) return;
                if (IsRestive(h))
                {
                    IA.Notify(MilName(h) + "托故抗命，军令不下。可削其藩，或厚赏安抚。");
                    return;
                }
                int t = (TaskOf(h) + 1) % 5;
                IA.SetInt(h, "task", t);
                IA.Notify(MilName(h) + "受令：" + TaskNames[t] + "。");
                Log("军令：" + MilName(h) + " → " + TaskNames[t] + "。");
                MobileParty mp = PartyOf(h);
                if (mp != null) ImperialWarAi.ApplyToParty(mp);
            });
        }

        internal static void SetTask(Hero h, int t)
        {
            IA.Safe("Mil.SetTask", () =>
            {
                if (h == null) return;
                if (t < 0) t = 0;
                if (t > 4) t = 4;
                IA.SetInt(h, "task", t);
                // 与 CycleTask 一致：写完军令立即下发引擎移动指令，否则要等下一次每小时纠偏。
                MobileParty mp = PartyOf(h);
                if (mp != null) ImperialWarAi.ApplyToParty(mp);
            });
        }

        /// <summary>班师：回最近的本国城塞休整。</summary>
        internal static void Recall(Hero h)
        {
            IA.Safe("Mil.Recall", () =>
            {
                MobileParty mp = PartyOf(h);
                if (mp == null || !mp.IsActive) { IA.Notify("该军不在行伍。"); return; }
                if (IsRestive(h)) { IA.Notify(MilName(h) + "拥兵自重，奉诏不班。"); return; }
                Settlement home = NearestOwnFort(mp);
                if (home == null) { IA.Notify("未有可归之城。"); return; }
                mp.SetMoveGoToSettlement(home, MobileParty.NavigationType.Default, false);
                IA.Notify(MilName(h) + "班师，退保 " + home.Name + "。");
                Log("班师：" + MilName(h) + " → " + home.Name + "。");
            });
        }

        private static Settlement NearestOwnFort(MobileParty mp)
        {
            Settlement best = null;
            float bd = float.MaxValue;
            Kingdom k = IA.PlayerKingdom;
            foreach (Settlement s in Settlement.All)
            {
                if (s == null || !s.IsFortification) continue;
                try { if (k == null || s.MapFaction != k) continue; } catch { continue; }
                float d = s.Position.Distance(mp.Position);
                if (d < bd) { bd = d; best = s; }
            }
            return best;
        }

        /// <summary>
        /// 更戍：宋制禁军轮番戍守，兵不识将、将不识兵，正为防兵将合一。
        /// 调防他城，短期士气稍损（跋涉之劳），却能消其久驻之根、缓其跋扈之心。
        /// </summary>
        internal static void Rotate(Hero h)
        {
            IA.Safe("Mil.Rotate", () =>
            {
                MobileParty mp = PartyOf(h);
                if (mp == null || !mp.IsActive) { IA.Notify("该军不在行伍。"); return; }
                if (IsRestive(h)) { IA.Notify(MilName(h) + "托言边警，不受更戍之调。"); return; }
                Settlement cur = null;
                try { cur = mp.CurrentSettlement; } catch { }
                Settlement best = null;
                float bd = float.MaxValue;
                Kingdom k = IA.PlayerKingdom;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    try { if (k == null || s.MapFaction != k) continue; } catch { continue; }
                    if (cur != null && s == cur) continue;
                    float d = s.Position.Distance(mp.Position);
                    if (d < bd) { bd = d; best = s; }
                }
                if (best == null) { IA.Notify("无可调防之城。"); return; }
                mp.SetMoveGoToSettlement(best, MobileParty.NavigationType.Default, false);
                NudgeMorale(h, -3f);
                IAPolitics.BumpAnger(IAPolitics.FacOf(h), -3);
                IAPolitics.BumpAuthority(1);
                IA.Notify(MilName(h) + "更戍 " + best.Name + "，跋涉之劳，军心稍损。");
                Log("更戍：" + MilName(h) + " → " + best.Name + "。");
            });
        }

        // ==================================================================
        // 兵权除授 · 夺节 · 斩将
        // ==================================================================

        internal static List<Hero> JieCandidates(int level)
        {
            return IAPick.Cached("mil|jie|" + level, () =>
            {
                var list = new List<Hero>();
                Hero p = P;
                if (p == null || p.Clan == null) return list;
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h.Age >= 16f && h != p && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                }
                catch { }
                list.Sort((a, b) => IA.GetInt(b, "merit").CompareTo(IA.GetInt(a, "merit")));
                return list;
            });
        }

        internal static int TargetJie()
        {
            Hero p = P;
            if (p == null) return 1;
            int v = IA.GetInt(p, "miltarget", 1);
            return (v < 1 || v > 5) ? 1 : v;
        }

        internal static void SetTargetJie(int v) { Hero p = P; if (p != null) IA.SetInt(p, "miltarget", v); }

        internal static bool CanGrantJie(Hero h, int level)
        {
            if (h == null || level <= 0 || level > 5) return false;
            if (!IA.IsAliveAndActive(h)) return false;
            if (Jie(h) >= level) return false;
            return IA.GetInt(h, "merit") >= JieMerit[level];
        }

        internal static void GrantJie(Hero h, int level)
        {
            IA.Safe("Mil.GrantJie", () =>
            {
                Hero p = P;
                if (h == null || p == null || level <= 0 || level > 5) return;
                if (Jie(h) >= level) { IA.Notify(IARanks.Name(h) + "已持" + JieNames[Jie(h)] + "，无须再授。"); return; }
                if (IA.GetInt(h, "merit") < JieMerit[level])
                {
                    IA.Notify("军功不足：授" + JieNames[level] + "须军功 " + JieMerit[level] +
                              "，此人现有 " + IA.GetInt(h, "merit") + "。");
                    return;
                }
                int cost = JieCost[level];
                if (p.Gold < cost)
                {
                    IA.Notify("赐节须 " + cost + " 金（印信仪仗），内库不足。");
                    return;
                }
                p.ChangeHeroGold(-cost);
                SetJie(h, level);
                try { h.AddPower(3f * level); } catch { }
                IAPolitics.BumpAuthority(2);
                IAPolitics.BumpMom(IAPolitics.FacOf(h), 2);
                IA.Notify("赐 " + IARanks.Name(h) + " " + JieNames[level] + "，许领兵 " + CapOf(h) + "。");
                Log("赐节：" + IARanks.Name(h) + " → " + JieNames[level] + "。");
                IAPick.Invalidate();
            });
        }

        /// <summary>皇恩赐节：免军功，仍须印信钱，兵权按节级上限提升。</summary>
        internal static void GrantJieByGrace(Hero h, int level)
        {
            IA.Safe("Mil.GrantJieByGrace", () =>
            {
                Hero p = P;
                if (h == null || p == null || level <= 0 || level > 5) return;
                if (Jie(h) >= level) { IA.Notify(IARanks.Name(h) + "已持" + JieNames[Jie(h)] + "，无须再授。"); return; }
                int cost = JieCost[level];
                if (p.Gold < cost) { IA.Notify("赐节须 " + cost + " 金（印信仪仗），内库不足。"); return; }
                p.ChangeHeroGold(-cost);
                SetJie(h, level);
                try { h.AddPower(3f * level); } catch { }
                IAPolitics.BumpAuthority(2);
                IAPolitics.BumpMom(IAPolitics.FacOf(h), 2);
                IA.Notify("皇恩：赐 " + IARanks.Name(h) + " " + JieNames[level] + "，许领兵 " + CapOf(h) + "。");
                Log("皇恩赐节：" + IARanks.Name(h) + " → " + JieNames[level] + "。");
                IAPick.Invalidate();
            });
        }

        /// <summary>皇恩赐兵：按其队伍上限补入精兵，满员即止，绝不越限。</summary>
        internal static int GrantTroops(Hero h, int want)
        {
            return IA.Safe("Mil.GrantTroops", () =>
            {
                if (h == null || want <= 0) return 0;
                MobileParty mp = h.PartyBelongedTo;
                if (mp == null || mp.MemberRoster == null) { IA.Notify("其无独立队伍，无法赐兵。"); return 0; }
                int cap = 0;
                try { cap = mp.Party != null ? mp.Party.PartySizeLimit : 0; } catch { }
                int men = 0;
                try { men = mp.MemberRoster.TotalManCount; } catch { }
                if (cap <= 0) cap = men + want;
                int room = cap - men;
                if (room <= 0) { IA.Notify("其军已满员，无法再赐兵。"); return 0; }
                int n = Math.Min(want, room);
                CharacterObject troop = null;
                try { troop = h.Clan != null ? h.Clan.BasicTroop : null; } catch { }
                if (troop == null) { IA.Notify("无合适兵源可拨。"); return 0; }
                try { mp.MemberRoster.AddToCounts(troop, n); } catch { return 0; }
                IA.Notify("皇恩：赐 " + IARanks.Name(h) + " 精兵 " + n + " 人。");
                IAPick.Invalidate();
                return n;
            }, 0);
        }

        /// <summary>夺节：兵权降一级，裁兵四成归池，怨望大涨。君主收兵权的正法。</summary>
        internal static void TakeJie(Hero h)
        {
            IA.Safe("Mil.TakeJie", () =>
            {
                if (h == null) return;
                int j = Jie(h);
                if (j <= 0) { IA.Notify("此人本无节钺。"); return; }
                int nv = j - 1;
                SetJie(h, nv);
                if (nv <= 0)
                {
                    // 节钺尽夺（→0）：只清 cmdparty 不够——其队伍 id 带 ia_cmd_ 前缀，
                    // 军府仍会认作在册，军权实际未收回。故一并清军号标记并解散该军，
                    // 兵员归入兵源池，避免「无节而仍统兵」。
                    IA.SetMeta(h, "cmdparty", "");
                    IA.SetMeta(h, "army", "");
                    IA.SetInt(h, "task", 0);
                    int remain = 0;
                    MobileParty mp = PartyOf(h);
                    if (mp != null && mp != MobileParty.MainParty && mp.LeaderHero == h)
                    {
                        try { remain = mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0; } catch { }
                        try { DestroyPartyAction.Apply(mp.Party, mp); }
                        catch (Exception ex) { IA.LogException("Mil.TakeJie.destroy", ex); }
                        if (remain > 0) AddPool(remain);
                    }
                    IAPolitics.BumpAnger(IAPolitics.FacOf(h), 10);
                    IAPolitics.BumpAuthority(2);
                    IA.Notify("收 " + IARanks.Name(h) + " 节钺，尽夺兵权" +
                              (remain > 0 ? "，兵 " + remain + " 归军府。" : "，其军已散。"));
                    Log("夺节：" + IARanks.Name(h) + " " + JieNames[j] + " → 无节，裁 " + remain + "。");
                    IAPick.Invalidate();
                    return;
                }
                int cut = TrimTroops(h, 40);
                IAPolitics.BumpAnger(IAPolitics.FacOf(h), 10);
                IAPolitics.BumpAuthority(2);
                IA.Notify("收 " + IARanks.Name(h) + " 节钺，改授" + JieNames[nv] +
                          (cut > 0 ? "，裁兵 " + cut + " 归军府。" : "。"));
                Log("夺节：" + IARanks.Name(h) + " " + JieNames[j] + " → " + JieNames[nv] + "，裁 " + cut + "。");
                IAPick.Invalidate();
            });
        }

        /// <summary>裁兵 pct 成（不伤将校），归入兵源池。</summary>
        internal static int TrimTroops(Hero h, int pct)
        {
            return IA.Safe("Mil.Trim", () =>
            {
                MobileParty mp = PartyOf(h);
                if (mp == null || mp.MemberRoster == null) return 0;
                int men = mp.MemberRoster.TotalManCount;
                int cut = men * pct / 100;
                if (cut <= 0) return 0;
                mp.MemberRoster.RemoveNumberOfNonHeroTroopsRandomly(cut);
                AddPool(cut);
                return cut;
            }, 0);
        }

        /// <summary>斩将：军法从事。全营解散，皇权大涨，诸将生惧。</summary>
        internal static void Execute(Hero h)
        {
            IA.Safe("Mil.Execute", () =>
            {
                Hero p = P;
                if (h == null || p == null) return;
                if (IAPolitics.Authority() < 40)
                {
                    IA.Notify("皇权不足四十，斩将恐激诸军哗变。先立威再言军法。");
                    return;
                }
                string nm = MilName(h);
                string who = IARanks.Name(h);
                TrimTroops(h, 100);
                try { KillCharacterAction.ApplyByExecution(h, p, true, true); }
                catch (Exception ex) { IA.LogException("Mil.Execute.Kill", ex); }
                IAPolitics.BumpAuthority(8);
                foreach (string f in IAPolitics.FacIds) if (f != "di") IAPolitics.BumpAnger(f, 4);
                IA.Notify("斩 " + who + " 于辕门，" + nm + "散，诸将股栗。");
                Log("军法：" + who + " 伏诛，" + nm + " 散。");
                IAPick.Invalidate();
            });
        }

        // ==================================================================
        // 军报
        // ==================================================================

        internal static void Log(string line)
        {
            Hero p = P;
            if (p == null || string.IsNullOrEmpty(line)) return;
            IA.Safe("Mil.Log", () =>
            {
                string raw = IA.GetMeta(p, "millog") ?? "";
                var list = new List<string>();
                foreach (string s in raw.Split('|')) if (!string.IsNullOrEmpty(s)) list.Add(s);
                list.Add(line);
                while (list.Count > 8) list.RemoveAt(0);
                IA.SetMeta(p, "millog", string.Join("|", list));
                IA.Log("MIL: " + line);
            });
        }

        internal static List<string> LogLines()
        {
            var list = new List<string>();
            Hero p = P;
            if (p == null) return list;
            string raw = IA.GetMeta(p, "millog") ?? "";
            foreach (string s in raw.Split('|')) if (!string.IsNullOrEmpty(s)) list.Add(s);
            return list;
        }

        // ==================================================================
        // 每日结算
        // ==================================================================

        /// <summary>每日军饷：兵二分、参赞一钱，户部在任省两成。</summary>
        internal static int DailyPay()
        {
            return IA.Safe("Mil.DailyPay", () =>
            {
                int men = TotalMen();
                int cz = 0;
                foreach (Hero h in Leaders()) if (CzOf(h) != null) cz++;
                float f = ImperialCabinetBehavior.HasBu("hubu") ? 0.8f : 1f;
                return (int)Math.Ceiling((men * 0.02f + cz) * f);
            }, 0);
        }

        /// <summary>
        /// 军团账目对账：删掉已经不存在之军的军号/军令残键，并把兵源池收敛到上限。
        /// 军府拨兵（-池）与夺节/裁兵（+池）本来就是双向记账，真正的失真来自
        /// 队伍战殁或被引擎销毁后 army/cmdparty 仍留在档案里——这里每日一次清账。
        /// </summary>
        internal static void Reconcile()
        {
            IA.Safe("Mil.Reconcile", () =>
            {
                Hero p = P;
                if (p == null) return;
                int ghost = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null) continue;
                    bool hasArmy = !string.IsNullOrEmpty(IA.GetMeta(h, "army"));
                    bool hasCmd = !string.IsNullOrEmpty(IA.GetMeta(h, "cmdparty"));
                    if (!hasArmy && !hasCmd) continue;
                    if (IA.IsAliveAndActive(h) && PartyOf(h) != null) continue;   // 军仍在册，不动

                    IA.SetMeta(h, "army", "");
                    IA.SetMeta(h, "cmdparty", "");
                    IA.SetInt(h, "task", 0);
                    IA.SetMeta(p, "iawait_" + (h.StringId ?? ""), "");
                    IA.SetFlag(h, "iaarmy", false);
                    IA.SetFlag(h, "iaarmyl", false);
                    IA.SetFlag(h, "iaarmygo", false);
                    ghost++;
                }
                int cap = PoolCap();
                if (Pool() > cap) SetPool(cap);
                if (ghost > 0)
                {
                    IA.Log("Mil reconcile: cleared " + ghost + " ghost armies, pool=" + Pool() + "/" + cap);
                    IAPick.Invalidate();
                }
            });
        }

        internal static void DailyTick()
        {
            IA.Safe("Mil.DailyTick", () =>
            {
                if (!IATick.OncePerDay("mil.daily")) return;
                Hero p = P;
                if (p == null) return;

                Reconcile();   // 先对账：清掉已不存在之军的残键，池额收敛
                AddPool(RecruitRate());
                // 藩镇战损逐日回补：按爵位与食邑规模补足，不再靠一次授兵定终身。
                IA.Safe("Mil.RefillClan", () => IAClan.RefillClanParties());

                var leaders = Leaders();
                if (leaders.Count == 0) return;

                int men = 0;
                foreach (Hero h in leaders) men += Men(h);

                // 武阶（寄禄官）按阶每日发俸：一阶 10 金、每进一阶加 10，至五阶 50。
                // 国库实发到将（旧版武阶只是显示），国库不足则欠俸一日。
                IA.Safe("Mil.WuJiePay", () =>
                {
                    int total = 0;
                    foreach (Hero h in leaders)
                    {
                        int m = IA.GetInt(h, "merit");
                        int lv = 0;
                        for (int i = WuJieMerit.Length - 1; i >= 0; i--)
                            if (m >= WuJieMerit[i]) { lv = i; break; }
                        if (lv > 0) total += lv * 10;
                    }
                    if (total <= 0) return;
                    if (p.Gold >= total)
                    {
                        foreach (Hero h in leaders)
                        {
                            IA.Safe("Mil.WuJiePayOne", () =>
                            {
                                int m = IA.GetInt(h, "merit");
                                int lv = 0;
                                for (int i = WuJieMerit.Length - 1; i >= 0; i--)
                                    if (m >= WuJieMerit[i]) { lv = i; break; }
                                if (lv > 0) h.ChangeHeroGold(lv * 10);
                            });
                        }
                        p.ChangeHeroGold(-total);
                        IABudget.Set("wujie", total);
                        IA.Log("WuJie stipend paid: " + total);
                    }
                    else if (IATick.Throttle("mil.wujie.qianfu", 6f))
                        IA.Notify("国库空虚，武阶寄禄欠俸一日。");
                });

                // 军饷：每兵每日二分，参赞每人每日一钱；户部掌钱粮，在任则可省两成
                int pay = DailyPay();
                IABudget.Set("milpay", pay);
                bool shortPay = false;
                if (pay > 0)
                {
                    if (p.Gold >= pay) p.ChangeHeroGold(-pay);
                    else
                    {
                        int have = p.Gold;
                        if (have > 0) p.ChangeHeroGold(-have);
                        shortPay = true;
                    }
                }

                bool atWar = AtWar();
                int totalGain = 0;

                foreach (Hero h in leaders)
                {
                    IA.Safe("Mil.DailyOne", () =>
                    {
                        Hero cz = CzOf(h);
                        int role = CzRole(h);

                        if (cz != null && role > 0)
                        {
                            switch (role)
                            {
                                case 1: // 参军
                                    {
                                        int g = BonusMerit(h, cz);
                                        IA.SetInt(h, "merit", IA.GetInt(h, "merit") + g);
                                        totalGain += g;
                                        break;
                                    }
                                case 2: // 监军：压制怨望，然掣肘军务，军功稍损
                                    if (IATick.Today % 2 == 0)
                                        IAPolitics.BumpAnger(IAPolitics.FacOf(h), -1);
                                    {
                                        int mg = IA.GetInt(h, "merit") - 1;
                                        IA.SetInt(h, "merit", mg < 0 ? 0 : mg);
                                    }
                                    break;
                                case 3: // 司马：兵源与饷
                                    AddPool(2);
                                    break;
                                case 4: // 都监：补员
                                    {
                                        int cap = CapOf(h);
                                        if (Men(h) < cap)
                                        {
                                            int need = cap - Men(h);
                                            int add = need < 2 ? need : 2;
                                            if (add > 0) Feed(h, add, false);
                                        }
                                        break;
                                    }
                            }

                            // 将相不和：异党参赞，军心不附
                            if (CzHarmony(h, cz) < 0 && IATick.Today % 7 == 0)
                            {
                                NudgeMorale(h, -4f);
                                Log("将相不和：" + MilName(h) + "主将与参" + CzNames[role] +
                                    IARanks.Name(cz) + "异议，军心不附。");
                            }
                        }

                        // 战时额外军功：兵多者功厚
                        if (atWar)
                        {
                            int extra = 1 + Men(h) / 300;
                            IA.SetInt(h, "merit", IA.GetInt(h, "merit") + extra);
                            totalGain += extra;
                        }

                        if (shortPay) NudgeMorale(h, -3f);

                        // 跋扈：受命而不奉行。私吞兵源、耗损皇权；削藩或犒赏方解。
                        if (IsRestive(h))
                        {
                            AddPool(-4);
                            if (IATick.Today % 5 == 0)
                            {
                                IAPolitics.BumpAuthority(-1);
                                IAPolitics.BumpAnger(IAPolitics.FacOf(h), 1);
                            }
                        }
                        else if (IA.GetInt(h, "rest", 0) != 0)
                        {
                            // 期限已满，气亦渐平，自复听调。
                            ClearRestive(h);
                            Log("跋扈已解：" + MilName(h) + " 复听调遣。");
                            if (IATick.Throttle("mil.rest.end", 8f))
                                IA.Notify(MilName(h) + "跋扈之气渐平，复听朝廷调遣。");
                        }
                    });
                }

                if (shortPay && IATick.Throttle("mil.pay", 8f))
                    IA.Notify("内库不足，军饷欠发" + pay + "金，诸军皆有怨言。");

                if (totalGain > 0) IA.Log("Mil daily: pay=" + pay + " pool=" + Pool() +
                                          " men=" + men + " merit+" + totalGain + " atWar=" + atWar);
            });
        }

        internal static bool AtWar()
        {
            return IA.Safe("Mil.AtWar", () =>
            {
                Kingdom k = IA.PlayerKingdom;
                if (k == null) return false;
                foreach (Kingdom o in Kingdom.All)
                {
                    if (o == null || o == k) continue;
                    try { if (k.IsAtWarWith(o)) return true; } catch { }
                }
                return false;
            }, false);
        }

        // ==================================================================
        // 文本
        // ==================================================================

        internal static string StatusLine()
        {
            return IA.Safe("Mil.Status", () =>
            {
                var leaders = Leaders();
                int men = 0, cap = 0;
                foreach (Hero h in leaders) { men += Men(h); cap += CapOf(h); }
                int pay = DailyPay();
                // 一行放得下：皇权/兵源分别在朝堂与授兵页显示，这里只留军中概览。
                return "军 " + leaders.Count + " 支 · 兵 " + men + "/" + cap + " · 日饷 " + pay;
            }, "");
        }

        internal static string ArmyLine(int idx)
        {
            return IA.Safe("Mil.ArmyLine", () =>
            {
                List<Hero> list = Leaders();
                if (idx < 0 || idx >= list.Count) return "";
                Hero h = list[idx];
                int cap = CapOf(h);
                // 无节者无统兵上限，只报实有兵数，免得出现「兵36/0」这种怪相。
                string men = Men(h) + (cap > 0 ? "/" + cap : "");
                // 一行放得下：军号 姓名 兵额 军令。士气/伤兵/兵权点开详页看，
                // 旧版把「气61 自主」也塞进来，宽度溢出后「自主」被折到第二行，
                // 每条军占两行，26 页翻起来全是断行。
                return ArmyNameOf(h) + " " + IARanks.Name(h) + " " + men +
                       " " + (IsRestive(h) ? "抗命" : TaskShort[TaskOf(h)]);
            }, "");
        }

        internal static string DetailLine(Hero h)
        {
            if (h == null) return "未择军";
            return IA.Safe("Mil.Detail", () =>
            {
                Settlement feoff = IAClan.FeoffOf(h);
                return MilName(h) + " ｜ " + IARanks.Name(h) + " " + IAJunZhi.NameOf(h) +
                       " · 兵权" + JieNames[Jie(h)] +
                       (feoff != null ? " ｜ 镇 " + feoff.Name : "");
            }, "");
        }

        internal static string DetailLine2(Hero h)
        {
            if (h == null) return "";
            return IA.Safe("Mil.Detail2", () =>
            {
                MobileParty mp = PartyOf(h);
                string where = "";
                try
                {
                    if (mp != null && mp.BesiegedSettlement != null) where = " 围" + mp.BesiegedSettlement.Name;
                    else if (mp != null && mp.CurrentSettlement != null) where = " 驻" + mp.CurrentSettlement.Name;
                    else if (mp != null) where = " 在途";
                }
                catch { }
                return "兵" + Men(h) + "/" + CapOf(h) + " 伤" + Wounded(h) + " 气" + Morale(h) +
                       " 武阶" + WuJieOf(h) + where;
            }, "");
        }

        internal static string DetailLine3(Hero h)
        {
            if (h == null) return "";
            return IA.Safe("Mil.Detail3", () =>
            {
                Hero cz = CzOf(h);
                string c = cz == null
                    ? "参赞 未派"
                    : "参" + CzNames[CzRole(h)] + " " + IARanks.Name(cz) +
                      (CzHarmony(h, cz) > 0 ? " 同心" : CzHarmony(h, cz) < 0 ? " 异党内耗" : "");
                string task = IsRestive(h)
                    ? "军令不奉 · 尚余 " + RestDaysLeft(h) + " 日"
                    : "军令 " + TaskNames[TaskOf(h)];
                return c + " ｜ " + task;
            }, "");
        }

        /// <summary>藩镇名册的一行：爵 + 名 + 镇所 + 兵 + 军令。</summary>
        internal static string FeoffLine(int idx)
        {
            return IA.Safe("Mil.FeoffLine", () =>
            {
                List<Hero> list = IAClan.FeoffLords();
                if (idx < 0 || idx >= list.Count) return "";
                Hero h = list[idx];
                Settlement f = IAClan.FeoffOf(h);
                return IARanks.Name(h) + " ｜ 镇 " + (f != null ? f.Name.ToString() : "未定") +
                       " ｜ 兵 " + Men(h) + " ｜ " + (IsRestive(h) ? "抗命" : TaskShort[TaskOf(h)]);
            }, "");
        }

        /// <summary>藩镇总览一行。</summary>
        internal static string FeoffStatus()
        {
            return IA.Safe("Mil.FeoffStatus", () =>
            {
                List<Hero> list = IAClan.FeoffLords();
                int men = 0, rest = 0;
                foreach (Hero h in list) { men += Men(h); if (IsRestive(h)) rest++; }
                return "藩王 " + list.Count + " 人 ｜ 兵 " + men +
                       (rest > 0 ? " ｜ 跋扈 " + rest : "") + " ｜ 皆隶宗籍，听朕调令";
            }, "");
        }

        internal static string MusterLine(int idx)
        {
            return IA.Safe("Mil.MusterLine", () =>
            {
                List<Hero> list = MusterCandidates();
                if (idx < 0 || idx >= list.Count) return "";
                Hero h = list[idx];
                bool ok = Jie(h) > 0;
                return IARanks.Name(h) + " · " + IAJunZhi.NameOf(h) + " · " + JieNames[Jie(h)] +
                       " · 兵 " + Men(h) + "/" + (ok ? CapOf(h) : 0) +
                       (ok ? "" : "（无节不可领兵）");
            }, "");
        }

        internal static string JieLine(int level)
        {
            return "授「" + JieNames[level] + "」· 需军功 " + JieMerit[level] +
                   " · " + JieCost[level] + " 金 · 上限 " + JieCap[level] +
                   " · 现任 " + CountJie(level) + " 人";
        }

        internal static int CountJie(int level)
        {
            int n = 0;
            foreach (Hero h in JieCandidates(level)) if (Jie(h) == level) n++;
            return n;
        }

        internal static string CzPickLine(int idx)
        {
            return IA.Safe("Mil.CzPickLine", () =>
            {
                List<Hero> list = CzCandidates();
                if (idx < 0 || idx >= list.Count) return "";
                Hero h = list[idx];
                int role = BestRole(h);
                Hero main = Selected();
                string harmony = "";
                if (main != null)
                {
                    int hm = CzHarmony(main, h);
                    harmony = hm > 0 ? " · 同党" : (hm < 0 ? " · 异党" : "");
                }
                return IARanks.Name(h) + " · 宜任" + CzNames[role] +
                       "（谋" + h.GetSkillValue(DefaultSkills.Tactics) +
                       " 统" + h.GetSkillValue(DefaultSkills.Leadership) +
                       " 管" + h.GetSkillValue(DefaultSkills.Steward) + "）" + harmony;
            }, "");
        }

        internal static List<Hero> CzCandidates()
        {
            return IAPick.Cached("mil|cz", () =>
            {
                var list = new List<Hero>();
                Hero p = P;
                if (p == null || p.Clan == null) return list;
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h.Age >= 16f && h != p && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                }
                catch { }
                list.Sort((a, b) =>
                {
                    int c = (BestRole(b)).CompareTo(BestRole(a));
                    if (c != 0) return c;
                    return IARanks.LevelOf(b).CompareTo(IARanks.LevelOf(a));
                });
                return list;
            });
        }

        internal static void AssignCz(Hero main, Hero cz)
        {
            IA.Safe("Mil.AssignCz", () =>
            {
                if (main == null || cz == null) return;
                if (cz == main) { IA.Notify("主将不可自任参赞。"); return; }
                if (Commands(cz)) { IA.Notify(IARanks.Name(cz) + "已领一军，不能为参赞。"); return; }
                if (IsCzElsewhere(cz)) { IA.Notify(IARanks.Name(cz) + "已在他军参赞。"); return; }
                int role = BestRole(cz);
                SetCz(main, cz, role);
                int hm = CzHarmony(main, cz);
                IA.Notify(MilName(main) + "以" + IARanks.Name(cz) + "为" + CzNames[role] +
                          (hm > 0 ? "，同党同心。" : hm < 0 ? "，异党恐生龃龉。" : "。"));
                Log("参赞：" + MilName(main) + " 以 " + IARanks.Name(cz) + " 为" + CzNames[role] + "。");
                IAPick.Invalidate();
            });
        }

        internal static void CycleCzRole(Hero main)
        {
            IA.Safe("Mil.CycleCzRole", () =>
            {
                if (main == null) return;
                Hero cz = CzOf(main);
                if (cz == null) { IA.Notify("此军未派参赞。"); return; }
                int r = CzRole(main) + 1;
                if (r > 4) r = 1;
                IA.SetInt(main, "czr", r);
                IA.Notify(MilName(main) + "参赞改为" + CzNames[r] + "。");
            });
        }

        internal static void DismissCz(Hero main)
        {
            IA.Safe("Mil.DismissCz", () =>
            {
                if (main == null) return;
                Hero cz = CzOf(main);
                if (cz == null) { IA.Notify("此军本无参赞。"); return; }
                SetCz(main, null, 0);
                IAPolitics.BumpAnger(IAPolitics.FacOf(cz), 6);
                IA.Notify("罢" + IARanks.Name(cz) + "参赞之职。");
            });
        }

        // ==================================================================
        // 枢密院 · 三衙（宋制军权三分）
        // ==================================================================

        internal static string PostLine()
        {
            return IA.Safe("Mil.PostLine", () =>
            {
                Hero s = PostHolder(PostShumi);
                Hero d = PostHolder(PostDianqian);
                return "枢密院：" + (s != null ? IARanks.Name(s) + "（掌发兵之符）" : "虚位 · 调兵无符") +
                       " ｜ 三衙：" + (d != null ? IARanks.Name(d) : "虚位");
            }, "");
        }

        /// <summary>短行：军府主页用，避免文字过长被截断。</summary>
        internal static string PostShort()
        {
            return IA.Safe("Mil.PostShort", () =>
            {
                Hero s = PostHolder(PostShumi);
                Hero d = PostHolder(PostDianqian);
                return "枢密" + (s != null ? IARanks.Name(s) : "虚位") +
                       " ｜ 三衙" + (d != null ? IARanks.Name(d) : "虚位") +
                       (TotalMen() > 800 ? " ｜ 冗兵" : "");
            }, "");
        }

        internal static string PostName(string key)
        {
            return key == PostDianqian ? "殿前都指挥使" : "枢密使";
        }

        internal static string PostDuty(string key)
        {
            return key == PostDianqian
                ? "三衙之长，掌统兵、训练：新军多配锐士，士气更盛"
                : "文臣掌兵籍与调发之符：募兵更速，授兵不减";
        }

        private static string PostTargetKey()
        {
            Hero p = P;
            string v = p != null ? IA.GetMeta(p, "milpost") : null;
            return v == PostDianqian ? PostDianqian : PostShumi;
        }

        private static void SetPostTarget(string key)
        {
            Hero p = P;
            if (p != null) IA.SetMeta(p, "milpost", key);
        }

        internal static List<Hero> PostCandidates()
        {
            return IAPick.Cached("mil|post", () =>
            {
                var list = new List<Hero>();
                Hero p = P;
                Kingdom k = IA.PlayerKingdom;
                if (p == null || k == null) return list;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                    if (h.Clan == null || h.Clan.Kingdom != k) continue;
                    if (h.IsChild || h.Age < 16f) continue;
                    // 已任枢密/殿前或六部尚书/侍郎者不再列入，避免菜单里出现必被拒绝的人选。
                    string hid = h.StringId ?? "";
                    if (IA.GetMeta(p, PostShumi) == hid || IA.GetMeta(p, PostDianqian) == hid) continue;
                    bool buBusy = false;
                    foreach (string bu in new[] { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" })
                        if (IA.GetMeta(p, "bu_" + bu) == hid || IA.GetMeta(p, "buz_" + bu) == hid) { buBusy = true; break; }
                    if (buBusy) continue;
                    if (!list.Contains(h)) list.Add(h);
                }
                list.Sort((a, b) =>
                {
                    float sa = a.GetSkillValue(DefaultSkills.Steward) + a.GetSkillValue(DefaultSkills.Charm) +
                               a.GetSkillValue(DefaultSkills.Tactics) * 0.6f + IARanks.LevelOf(a) * 8f;
                    float sb = b.GetSkillValue(DefaultSkills.Steward) + b.GetSkillValue(DefaultSkills.Charm) +
                               b.GetSkillValue(DefaultSkills.Tactics) * 0.6f + IARanks.LevelOf(b) * 8f;
                    return sb.CompareTo(sa);
                });
                return list;
            });
        }

        internal static string PostPickLine(int idx)
        {
            return IA.Safe("Mil.PostPickLine", () =>
            {
                List<Hero> list = PostCandidates();
                if (idx < 0 || idx >= list.Count) return "";
                Hero h = list[idx];
                string key = PostTargetKey();
                bool cur = PostHolder(key) == h;
                return IARanks.Name(h) + " · 谋" + h.GetSkillValue(DefaultSkills.Tactics) +
                       " 统" + h.GetSkillValue(DefaultSkills.Leadership) +
                       " 管" + h.GetSkillValue(DefaultSkills.Steward) +
                       " 魅" + h.GetSkillValue(DefaultSkills.Charm) +
                       (cur ? " ｜ 现任" : "");
            }, "");
        }

        internal static void AppointPost(Hero h)
        {
            IA.Safe("Mil.AppointPost", () =>
            {
                Hero p = P;
                if (p == null || h == null) return;
                string key = PostTargetKey();
                if (Commands(h)) { IA.Notify(IARanks.Name(h) + "现领一军，不宜兼枢要。"); return; }
                string hid = IdOf(h);
                // 一人不兼数要职：已任另一军职（枢密/殿前）或六部尚书/侍郎者不得再授，否则同一人占多槽。
                string otherKey = key == PostShumi ? PostDianqian : PostShumi;
                if (IA.GetMeta(p, otherKey) == hid)
                {
                    IA.Notify(IARanks.Name(h) + "已任" + PostName(otherKey) + "，不可再兼" + PostName(key) + "。");
                    return;
                }
                foreach (string bu in new[] { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" })
                    if (IA.GetMeta(p, "bu_" + bu) == hid || IA.GetMeta(p, "buz_" + bu) == hid)
                    {
                        IA.Notify(IARanks.Name(h) + "已任六部之职，不可兼" + PostName(key) + "。");
                        return;
                    }
                Hero old = PostHolder(key);
                if (old == h) { IA.Notify(IARanks.Name(h) + "已任" + PostName(key) + "。"); return; }
                // 被替换的旧任须摘掉全部旧职，否则失去 post 键后仍按 office2 白领俸禄、仍入考课。
                if (old != null) ImperialCabinetBehavior.StripAllOfficials(old);
                ImperialCabinetBehavior.StripAllOfficials(h);   // 一人一职：新任亦先摘旧任
                IA.SetMeta(p, key, hid);
                // 枢密/殿前同列宰执：写入尚书档 office2，纳入俸禄与考课；枢密使为文臣，殿前为武职。
                IA.SetMeta(h, "office2", "1");
                IA.SetMeta(h, "offcivil", key == PostShumi ? "1" : "");
                IAPolitics.BumpAuthority(2);
                IAPolitics.BumpMom(IAPolitics.FacOf(h), 3);
                if (old != null) IAPolitics.BumpAnger(IAPolitics.FacOf(old), 6);
                IA.Notify("以 " + IARanks.Name(h) + " 为" + PostName(key) + "。");
                Log("除授：" + IARanks.Name(h) + " 为" + PostName(key) + "。");
                IAPick.Invalidate();
            });
        }

        /// <summary>一键铨叙军府要职：枢密使、殿前都指挥使虚位时择优补任。</summary>
        internal static int AutoStaffPost(List<Hero> used, bool autoRun)
        {
            return IA.Safe("Mil.AutoStaffPost", () =>
            {
                Hero p = P;
                if (p == null) return 0;
                int done = 0;
                foreach (string key in new[] { PostShumi, PostDianqian })
                {
                    if (PostHolder(key) != null) continue;
                    Hero pick = null;
                    foreach (Hero h in PostCandidates())
                    {
                        if (h == null || (used != null && used.Contains(h))) continue;
                        if (Commands(h)) continue;
                        pick = h;
                        break;
                    }
                    if (pick == null && !autoRun)
                    {
                        // 将才都已有军职时，依宋制以文臣充枢密，开恩科取一人补授，
                        // 否则枢密使/殿前都指挥使会长期空悬。
                        Hero nw = IAInstitutionBehavior.MakeScholar("恩科进士");
                        if (nw != null) { IA.SetInt(nw, "gov", 10); pick = nw; }
                    }
                    if (pick == null) continue;
                    IA.SetMeta(p, "milpost", key);
                    AppointPost(pick);
                    if (PostHolder(key) == pick)
                    {
                        done++;
                        if (used != null) used.Add(pick);
                    }
                }
                return done;
            }, 0);
        }

        internal static void DismissPost()
        {
            IA.Safe("Mil.DismissPost", () =>
            {
                Hero p = P;
                if (p == null) return;
                string key = PostTargetKey();
                Hero old = PostHolder(key);
                if (old == null) { IA.Notify(PostName(key) + "本已虚位。"); return; }
                IA.SetMeta(p, key, "");
                IAPolitics.BumpAnger(IAPolitics.FacOf(old), 8);
                IA.Notify("罢 " + IARanks.Name(old) + " " + PostName(key) + "。");
                Log("罢：" + IARanks.Name(old) + " " + PostName(key) + "。");
                IAPick.Invalidate();
            });
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Mil.Register", () =>
            {
                // ---------------- 军府总览 ----------------
                s.AddGameMenu("ia_mil", "军府 · 兵权 · 领兵 · 参赞",
                    a => IAMenu.RefreshMenu("ia_mil"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mil_status", () => StatusLine());
                s.AddGameMenuOption("ia_mil", "ia_mil_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_mil_a" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = Leaders();
                        int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                        return ArmyLine(page * IAPick.PageSize + idx);
                    });
                    s.AddGameMenuOption("ia_mil", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = Leaders();
                            int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.Act("mil.open:" + i, () =>
                        {
                            List<Hero> list = Leaders();
                            int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) { Select(list[at]); IAMenu.Open("ia_mil_one"); }
                        }), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_mil_empty", () => Leaders().Count == 0
                    ? "尚无成军。先「兵权除授」赐节，再「授兵立军」。"
                    : "");
                s.AddGameMenuOption("ia_mil", "ia_mil_empty", " ",
                    IAMenu.Cond(() => Leaders().Count == 0),
                    IAMenu.Act("mil.noop2", () => { }), false, 20, false, null);

                IAMenu.Text("ia_mil_prev", () =>
                {
                    List<Hero> list = Leaders();
                    int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil", "ia_mil_prev", " ",
                    IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage(PageKey), Leaders().Count) > 0),
                    IAMenu.ActPage("ia_mil", "mil.prev", () =>
                    {
                        int total = Leaders().Count;
                        IAPick.SetPage(PageKey, IAPick.ClampPage(IAPick.GetPage(PageKey), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_mil_next", () =>
                {
                    List<Hero> list = Leaders();
                    int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil", "ia_mil_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = Leaders();
                        int page = IAPick.ClampPage(IAPick.GetPage(PageKey), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_mil", "mil.next", () =>
                    {
                        int total = Leaders().Count;
                        IAPick.SetPage(PageKey, IAPick.ClampPage(IAPick.GetPage(PageKey), total) + 1);
                    }), false, 10, false, null);

                s.AddGameMenuOption("ia_mil", "ia_mil_raise", "授兵立军 · 择人拨兵",
                    IAMenu.Cond(() => IA.Player != null && IA.PlayerKingdom != null),
                    IAMenu.Act("mil.toRaise", () =>
                    {
                        IAPick.SetPage("milraise", 0);
                        IAPick.Invalidate();
                        IAMenu.Open("ia_mil_raise");
                    }), false, 21, false, null);

                s.AddGameMenuOption("ia_mil", "ia_mil_jie", "兵权除授 · 节钺",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toJie", () => IAMenu.Open("ia_mil_jie")), false, 22, false, null);

                s.AddGameMenuOption("ia_mil", "ia_mil_jz", "军职除授 · 队将至太尉",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toJz", () => IAMenu.Open("ia_jz")), false, 23, false, null);

                s.AddGameMenuOption("ia_mil", "ia_mil_cz", "随军参赞",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toCz", () => IAMenu.Open("ia_mil_cz")), false, 24, false, null);

                IAMenu.Text("ia_mil_note", () => PostShort());
                s.AddGameMenuOption("ia_mil", "ia_mil_note", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.note.noop", () => { }), false, 19, false, null);

                // 引擎每屏最多 18 行：军府总览原本 21 行，末尾「返回王庭」被截掉，
                // 四个二级入口收进本页，保证主菜单 18 行以内。
                s.AddGameMenuOption("ia_mil", "ia_mil_more", "藩镇 · 三衙 · 军报 · 旧制",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toMore", () => IAMenu.Open("ia_mil_more")), false, 26, false, null);

                s.AddGameMenuOption("ia_mil", "ia_mil_leave", "返回王庭",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.leave", () => IAMenu.Open("ia_court")), false, 99, false, null);

                s.AddGameMenu("ia_mil_more", "军府 · 藩镇与旧制",
                    a => IAMenu.RefreshMenu("ia_mil_more"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                s.AddGameMenuOption("ia_mil_more", "ia_mm_grace", "皇恩浩荡 · 恩赏诸将",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("mil.grace", () => IAMenu.Open("ia_grace")), false, 10, false, null);
                s.AddGameMenuOption("ia_mil_more", "ia_mm_fief", "藩镇",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toFief", () =>
                    {
                        IAPick.SetPage("milfief", 0);
                        IAMenu.Open("ia_mil_fief");
                    }), false, 1, false, null);
                s.AddGameMenuOption("ia_mil_more", "ia_mm_post", "枢密三衙",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toPost", () => { SetPostTarget(PostShumi); IAMenu.Open("ia_mil_post"); }), false, 2, false, null);
                s.AddGameMenuOption("ia_mil_more", "ia_mm_log", "军报纪事",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toLog", () => IAMenu.Open("ia_mil_log")), false, 3, false, null);
                s.AddGameMenuOption("ia_mil_more", "ia_mm_old", "诸将姿态 · 旧制",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.toOld", () => IAMenu.Open("ia_commander")), false, 4, false, null);
                s.AddGameMenuOption("ia_mil_more", "ia_mm_back", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.more.back", () => IAMenu.Open("ia_mil")), true, 99, false, null);

                IAEnGao.Register(s);

                // ---------------- 藩镇名册 ----------------
                s.AddGameMenu("ia_mil_fief", "军府 · 藩镇",
                    a => IAMenu.RefreshMenu("ia_mil_fief"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mf_status", () => FeoffStatus());
                s.AddGameMenuOption("ia_mil_fief", "ia_mf_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.fief.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_mf_a" + i;
                    IAMenu.Text(optId, () =>
                    {
                        int page = IAPick.ClampPage(IAPick.GetPage("milfief"), IAClan.FeoffLords().Count);
                        return FeoffLine(page * IAPick.PageSize + idx);
                    });
                    s.AddGameMenuOption("ia_mil_fief", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            int page = IAPick.ClampPage(IAPick.GetPage("milfief"), IAClan.FeoffLords().Count);
                            return page * IAPick.PageSize + idx < IAClan.FeoffLords().Count;
                        }),
                        IAMenu.Act("mil.fief.open:" + i, () =>
                        {
                            List<Hero> list = IAClan.FeoffLords();
                            int page = IAPick.ClampPage(IAPick.GetPage("milfief"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) { Select(list[at]); IAMenu.Open("ia_mil_one"); }
                        }), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_mf_empty", () => IAClan.FeoffLords().Count == 0
                    ? "尚无藩王。册封后其仍隶宗籍，兵听朝廷调遣。"
                    : "");
                s.AddGameMenuOption("ia_mil_fief", "ia_mf_empty", " ",
                    IAMenu.Cond(() => IAClan.FeoffLords().Count == 0),
                    IAMenu.Act("mil.fief.noop2", () => { }), false, 20, false, null);

                IAMenu.Text("ia_mf_prev", () =>
                {
                    int page = IAPick.ClampPage(IAPick.GetPage("milfief"), IAClan.FeoffLords().Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(IAClan.FeoffLords().Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_fief", "ia_mf_prev", " ",
                    IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("milfief"), IAClan.FeoffLords().Count) > 0),
                    IAMenu.ActPage("ia_mil_fief", "mil.fief.prev", () =>
                    {
                        int total = IAClan.FeoffLords().Count;
                        IAPick.SetPage("milfief", IAPick.ClampPage(IAPick.GetPage("milfief"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_mf_next", () =>
                {
                    int page = IAPick.ClampPage(IAPick.GetPage("milfief"), IAClan.FeoffLords().Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(IAClan.FeoffLords().Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_fief", "ia_mf_next", " ",
                    IAMenu.Cond(() =>
                    {
                        int total = IAClan.FeoffLords().Count;
                        int page = IAPick.ClampPage(IAPick.GetPage("milfief"), total);
                        return page + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_mil_fief", "mil.fief.next", () =>
                    {
                        int total = IAClan.FeoffLords().Count;
                        IAPick.SetPage("milfief", IAPick.ClampPage(IAPick.GetPage("milfief"), total) + 1);
                    }), false, 10, false, null);

                s.AddGameMenuOption("ia_mil_fief", "ia_mf_leave", "返回军府",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.fief.leave", () => IAMenu.Open("ia_mil")), false, 99, false, null);

                // ---------------- 单军详情 ----------------
                s.AddGameMenu("ia_mil_one", "军府 · 一军之政",
                    a => IAMenu.RefreshMenu("ia_mil_one"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mo_l1", () => DetailLine(Selected()));
                s.AddGameMenuOption("ia_mil_one", "ia_mo_l1", " ",
                    IAMenu.Cond(() => Selected() != null), IAMenu.Act("mil.one.noop1", () => { }), false, 0, false, null);

                IAMenu.Text("ia_mo_l2", () => DetailLine2(Selected()));
                s.AddGameMenuOption("ia_mil_one", "ia_mo_l2", " ",
                    IAMenu.Cond(() => Selected() != null), IAMenu.Act("mil.one.noop2", () => { }), false, 1, false, null);

                IAMenu.Text("ia_mo_l3", () => DetailLine3(Selected()));
                s.AddGameMenuOption("ia_mil_one", "ia_mo_l3", " ",
                    IAMenu.Cond(() => Selected() != null), IAMenu.Act("mil.one.noop3", () => { }), false, 2, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_reinforce", "拨兵增补 · 军府兵源",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.ActPage("ia_mil_one", "mil.reinforce", () => Reinforce(Selected())), false, 3, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_reward", "犒赏三军 · 内库出钱",
                    IAMenu.Cond(() => Selected() != null && IA.Player != null && IA.Player.Gold >= 300),
                    IAMenu.ActPage("ia_mil_one", "mil.reward", () => Reward(Selected())), false, 4, false, null);

                IAMenu.Text("ia_mo_task", () =>
                {
                    Hero h = Selected();
                    if (h == null) return "";
                    int next = (TaskOf(h) + 1) % 5;
                    return "更易军令：今「" + TaskNames[TaskOf(h)] + "」→「" + TaskNames[next] + "」";
                });
                s.AddGameMenuOption("ia_mil_one", "ia_mo_task", " ",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.ActPage("ia_mil_one", "mil.task", () => CycleTask(Selected())), false, 5, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_cz", "派参赞 · 文臣监临",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.Act("mil.toCzPick", () =>
                    {
                        IAPick.SetPage("milcz", 0);
                        IAPick.Invalidate();
                        IAMenu.Open("ia_mil_cz_pick");
                    }), false, 6, false, null);

                IAMenu.Text("ia_mo_czrole", () =>
                {
                    Hero h = Selected();
                    if (h == null || CzOf(h) == null) return "";
                    int next = CzRole(h) + 1;
                    if (next > 4) next = 1;
                    return "更易参赞职名：今「" + CzNames[CzRole(h)] + "」→「" + CzNames[next] + "」";
                });
                s.AddGameMenuOption("ia_mil_one", "ia_mo_czrole", " ",
                    IAMenu.Cond(() => Selected() != null && CzOf(Selected()) != null),
                    IAMenu.ActPage("ia_mil_one", "mil.czrole", () => CycleCzRole(Selected())), false, 7, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_czdrop", "罢参赞",
                    IAMenu.Cond(() => Selected() != null && CzOf(Selected()) != null),
                    IAMenu.ActPage("ia_mil_one", "mil.czdrop", () => DismissCz(Selected())), false, 8, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_jie", "擢其兵权 · 节钺",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.Act("mil.one.jie", () =>
                    {
                        Hero h = Selected();
                        if (h == null) return;
                        SetTargetJie(Jie(h) + 1 > 5 ? 5 : Jie(h) + 1);
                        IAPick.Invalidate();
                        IAMenu.Open("ia_mil_jie_pick");
                    }), false, 9, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_takejie", "收其节钺 · 裁兵归府",
                    IAMenu.Cond(() => Selected() != null && Jie(Selected()) > 0),
                    IAMenu.ActPage("ia_mil_one", "mil.takejie", () => TakeJie(Selected())), false, 10, false, null);

                IAMenu.Text("ia_mo_feoff", () =>
                {
                    Hero h = Selected();
                    Settlement f = h != null ? IAClan.FeoffOf(h) : null;
                    return f == null ? "" : "藩镇：" + f.Name + "（人仍隶宗籍，削藩≠除籍）";
                });
                s.AddGameMenuOption("ia_mil_one", "ia_mo_feoff", " ",
                    IAMenu.Cond(() => Selected() != null && IAClan.FeoffOf(Selected()) != null),
                    IAMenu.Act("mil.one.noopf", () => { }), false, 14, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_unfeoff", "削其藩镇 · 收地裁兵",
                    IAMenu.Cond(() => Selected() != null && IAClan.FeoffOf(Selected()) != null),
                    IAMenu.ActPage("ia_mil_one", "mil.unfeoff", () =>
                    {
                        Hero h = Selected();
                        if (h == null) return;
                        string why;
                        if (IAClan.RecallFeoff(h, out why))
                        {
                            IA.Notify("收" + IARanks.Name(h) + "藩镇之任，人仍隶宗籍。");
                            IAPolitics.BumpAuthority(2);
                            IAPolitics.BumpAnger(IAPolitics.FacOf(h), 8);
                        }
                        else IA.Notify("未削：" + why + "。");
                    }), false, 15, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_recall", "班师回朝 · 退保近城",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.ActPage("ia_mil_one", "mil.recall", () => Recall(Selected())), false, 11, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_rotate", "更戍调防 · 轮戍他城",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.ActPage("ia_mil_one", "mil.rotate", () => Rotate(Selected())), false, 12, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_exec", "军法从事 · 斩将散营",
                    IAMenu.Cond(() => Selected() != null && IAPolitics.Authority() >= 40),
                    IAMenu.Act("mil.exec", () =>
                    {
                        Hero h = Selected();
                        if (h == null) return;
                        Execute(h);
                        IAMenu.Reopen("ia_mil_one");
                    }), false, 13, false, null);

                s.AddGameMenuOption("ia_mil_one", "ia_mo_back", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.one.back", () => IAMenu.Open("ia_mil")), false, 99, false, null);

                // ---------------- 授兵择人 ----------------
                s.AddGameMenu("ia_mil_raise", "军府 · 授兵立军 · 择人",
                    a => IAMenu.RefreshMenu("ia_mil_raise"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mr_status", () =>
                {
                    List<Hero> list = MusterCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milraise"), list.Count);
                    return "兵源 " + Pool() + "/" + PoolCap() + " · 日募 " + RecruitRate() +
                           " · 共 " + list.Count + " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_raise", "ia_mr_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mr.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_mr_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = MusterCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("milraise"), list.Count);
                        return MusterLine(page * IAPick.PageSize + idx);
                    });
                    s.AddGameMenuOption("ia_mil_raise", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = MusterCandidates();
                            int page = IAPick.ClampPage(IAPick.GetPage("milraise"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.ActPage("ia_mil_raise", "mil.muster:" + i, () =>
                        {
                            List<Hero> list = MusterCandidates();
                            int page = IAPick.ClampPage(IAPick.GetPage("milraise"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) Muster(list[at]);
                        }), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_mr_prev", () =>
                {
                    List<Hero> list = MusterCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milraise"), list.Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_raise", "ia_mr_prev", " ",
                    IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("milraise"), MusterCandidates().Count) > 0),
                    IAMenu.ActPage("ia_mil_raise", "mil.mr.prev", () =>
                    {
                        int total = MusterCandidates().Count;
                        IAPick.SetPage("milraise", IAPick.ClampPage(IAPick.GetPage("milraise"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_mr_next", () =>
                {
                    List<Hero> list = MusterCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milraise"), list.Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_raise", "ia_mr_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = MusterCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("milraise"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_mil_raise", "mil.mr.next", () =>
                    {
                        int total = MusterCandidates().Count;
                        IAPick.SetPage("milraise", IAPick.ClampPage(IAPick.GetPage("milraise"), total) + 1);
                    }), false, 10, false, null);

                s.AddGameMenuOption("ia_mil_raise", "ia_mr_back", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mr.back", () => IAMenu.Open("ia_mil")), false, 99, false, null);

                // ---------------- 兵权除授 ----------------
                s.AddGameMenu("ia_mil_jie", "兵权除授 · 节钺五等",
                    a => IAMenu.RefreshMenu("ia_mil_jie"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mj_status", () => "兵权定统兵之数，军职定军中次序；无节者不得掌兵。");
                s.AddGameMenuOption("ia_mil_jie", "ia_mj_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mj.noop", () => { }), false, 0, false, null);

                for (int lv = 1; lv <= 5; lv++)
                {
                    int level = lv;
                    string optId = "ia_mj_lv" + lv;
                    IAMenu.Text(optId, () => JieLine(level));
                    s.AddGameMenuOption("ia_mil_jie", optId, " ",
                        IAMenu.Cond(() => IA.Player != null),
                        IAMenu.Act("mil.mj.pick:" + lv, () =>
                        {
                            SetTargetJie(level);
                            IAPick.Invalidate();
                            IAMenu.Open("ia_mil_jie_pick");
                        }), false, lv, false, null);
                }

                s.AddGameMenuOption("ia_mil_jie", "ia_mj_back", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mj.back", () => IAMenu.Open("ia_mil")), false, 99, false, null);

                // ---------------- 兵权择人 ----------------
                s.AddGameMenu("ia_mil_jie_pick", "兵权除授 · 择人赐节",
                    a => IAMenu.RefreshMenu("ia_mil_jie_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mjp_status", () =>
                {
                    int level = TargetJie();
                    List<Hero> list = JieCandidates(level);
                    int page = IAPick.ClampPage(IAPick.GetPage("miljie"), list.Count);
                    return "授「" + JieNames[level] + "」需军功 " + JieMerit[level] + " · " + JieCost[level] +
                           " 金 · 共 " + list.Count + " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_jie_pick", "ia_mjp_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mjp.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_mjp_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        int level = TargetJie();
                        List<Hero> list = JieCandidates(level);
                        int page = IAPick.ClampPage(IAPick.GetPage("miljie"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        bool ok = CanGrantJie(h, level);
                        return IAPick.RelationTag(h, IA.Player) + "·" + IARanks.Name(h) +
                               " · 今" + JieNames[Jie(h)] + " · 军功 " + IA.GetInt(h, "merit") +
                               (ok ? "" : "（不合）");
                    });
                    s.AddGameMenuOption("ia_mil_jie_pick", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = JieCandidates(TargetJie());
                            int page = IAPick.ClampPage(IAPick.GetPage("miljie"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.ActPage("ia_mil_jie_pick", "mil.jp.take:" + i, () =>
                        {
                            int level = TargetJie();
                            List<Hero> list = JieCandidates(level);
                            int page = IAPick.ClampPage(IAPick.GetPage("miljie"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) GrantJie(list[at], level);
                        }), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_mjp_prev", () =>
                {
                    List<Hero> list = JieCandidates(TargetJie());
                    int page = IAPick.ClampPage(IAPick.GetPage("miljie"), list.Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_jie_pick", "ia_mjp_prev", " ",
                    IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("miljie"), JieCandidates(TargetJie()).Count) > 0),
                    IAMenu.ActPage("ia_mil_jie_pick", "mil.jp.prev", () =>
                    {
                        int total = JieCandidates(TargetJie()).Count;
                        IAPick.SetPage("miljie", IAPick.ClampPage(IAPick.GetPage("miljie"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_mjp_next", () =>
                {
                    List<Hero> list = JieCandidates(TargetJie());
                    int page = IAPick.ClampPage(IAPick.GetPage("miljie"), list.Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_jie_pick", "ia_mjp_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = JieCandidates(TargetJie());
                        int page = IAPick.ClampPage(IAPick.GetPage("miljie"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_mil_jie_pick", "mil.jp.next", () =>
                    {
                        int total = JieCandidates(TargetJie()).Count;
                        IAPick.SetPage("miljie", IAPick.ClampPage(IAPick.GetPage("miljie"), total) + 1);
                    }), false, 10, false, null);

                s.AddGameMenuOption("ia_mil_jie_pick", "ia_mjp_back", "返回（重择等第）",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.jp.back", () => IAMenu.Open("ia_mil_jie")), false, 99, false, null);

                // ---------------- 参赞总览 ----------------
                s.AddGameMenu("ia_mil_cz", "随军参赞 · 文臣监临",
                    a => IAMenu.RefreshMenu("ia_mil_cz"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mc_status", () =>
                {
                    return "参军谋画 · 监军监察 · 司马粮秣 · 都监练兵　（各自在详情页选派）";
                });
                s.AddGameMenuOption("ia_mil_cz", "ia_mc_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mc.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_mc_a" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = Leaders();
                        int page = IAPick.ClampPage(IAPick.GetPage("milczlist"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return "";
                        Hero h = list[at];
                        Hero cz = CzOf(h);
                        return MilName(h) + "·" + IARanks.Name(h) + " ｜ " +
                               (cz == null ? "未派参赞" : CzNames[CzRole(h)] + " " + IARanks.Name(cz));
                    });
                    s.AddGameMenuOption("ia_mil_cz", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = Leaders();
                            int page = IAPick.ClampPage(IAPick.GetPage("milczlist"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.Act("mil.mc.open:" + i, () =>
                        {
                            List<Hero> list = Leaders();
                            int page = IAPick.ClampPage(IAPick.GetPage("milczlist"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) { Select(list[at]); IAMenu.Open("ia_mil_one"); }
                        }), false, 1 + i, false, null);
                }

                s.AddGameMenuOption("ia_mil_cz", "ia_mc_back", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mc.back", () => IAMenu.Open("ia_mil")), false, 99, false, null);

                // ---------------- 参赞择人 ----------------
                s.AddGameMenu("ia_mil_cz_pick", "随军参赞 · 择人",
                    a => IAMenu.RefreshMenu("ia_mil_cz_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mcp_status", () =>
                {
                    Hero main = Selected();
                    if (main == null) return "未择军";
                    List<Hero> list = CzCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milcz"), list.Count);
                    return "为" + MilName(main) + "择参赞 · 共 " + list.Count +
                           " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_cz_pick", "ia_mcp_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mcp.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_mcp_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = CzCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("milcz"), list.Count);
                        return CzPickLine(page * IAPick.PageSize + idx);
                    });
                    s.AddGameMenuOption("ia_mil_cz_pick", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = CzCandidates();
                            int page = IAPick.ClampPage(IAPick.GetPage("milcz"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.Act("mil.mcp.take:" + i, () =>
                        {
                            Hero main = Selected();
                            List<Hero> list = CzCandidates();
                            int page = IAPick.ClampPage(IAPick.GetPage("milcz"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (main != null && at < list.Count)
                            {
                                AssignCz(main, list[at]);
                                IAMenu.Open("ia_mil_one");
                            }
                        }), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_mcp_prev", () =>
                {
                    List<Hero> list = CzCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milcz"), list.Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_cz_pick", "ia_mcp_prev", " ",
                    IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("milcz"), CzCandidates().Count) > 0),
                    IAMenu.ActPage("ia_mil_cz_pick", "mil.mcp.prev", () =>
                    {
                        int total = CzCandidates().Count;
                        IAPick.SetPage("milcz", IAPick.ClampPage(IAPick.GetPage("milcz"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_mcp_next", () =>
                {
                    List<Hero> list = CzCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milcz"), list.Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_cz_pick", "ia_mcp_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = CzCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("milcz"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_mil_cz_pick", "mil.mcp.next", () =>
                    {
                        int total = CzCandidates().Count;
                        IAPick.SetPage("milcz", IAPick.ClampPage(IAPick.GetPage("milcz"), total) + 1);
                    }), false, 10, false, null);

                s.AddGameMenuOption("ia_mil_cz_pick", "ia_mcp_back", "返回单军",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mcp.back", () => IAMenu.Open("ia_mil_one")), false, 99, false, null);

                // ---------------- 枢密院 · 三衙 ----------------
                s.AddGameMenu("ia_mil_post", "枢密院 · 三衙 —— 调兵与统兵分权",
                    a => IAMenu.RefreshMenu("ia_mil_post"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mp_status", () => PostLine());
                s.AddGameMenuOption("ia_mil_post", "ia_mp_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mp.noop", () => { }), false, 0, false, null);

                IAMenu.Text("ia_mp_note", () =>
                    "宋制：枢密院有发兵之权而无统兵之重，三衙有统兵之重而无发兵之权，互制而听命于朕。");
                s.AddGameMenuOption("ia_mil_post", "ia_mp_note", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mp.noop2", () => { }), false, 1, false, null);

                s.AddGameMenuOption("ia_mil_post", "ia_mp_shumi", "择枢密使（文臣掌调兵之符）",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mp.shumi", () =>
                    {
                        SetPostTarget(PostShumi);
                        IAPick.SetPage("milpostpk", 0);
                        IAPick.Invalidate();
                        IAMenu.Open("ia_mil_post_pick");
                    }), false, 2, false, null);

                s.AddGameMenuOption("ia_mil_post", "ia_mp_dianqian", "择殿前都指挥使",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mp.dianqian", () =>
                    {
                        SetPostTarget(PostDianqian);
                        IAPick.SetPage("milpostpk", 0);
                        IAPick.Invalidate();
                        IAMenu.Open("ia_mil_post_pick");
                    }), false, 3, false, null);

                IAMenu.Text("ia_mp_drop", () =>
                {
                    Hero h = PostHolder(PostShumi);
                    return h != null ? "罢枢密使（今 " + IARanks.Name(h) + "）" : "";
                });
                s.AddGameMenuOption("ia_mil_post", "ia_mp_drop", " ",
                    IAMenu.Cond(() => PostHolder(PostShumi) != null),
                    IAMenu.ActPage("ia_mil_post", "mil.mp.drop", () =>
                    {
                        SetPostTarget(PostShumi);
                        DismissPost();
                    }), false, 4, false, null);

                IAMenu.Text("ia_mp_drop2", () =>
                {
                    Hero h = PostHolder(PostDianqian);
                    return h != null ? "罢殿前都指挥使（今 " + IARanks.Name(h) + "）" : "";
                });
                s.AddGameMenuOption("ia_mil_post", "ia_mp_drop2", " ",
                    IAMenu.Cond(() => PostHolder(PostDianqian) != null),
                    IAMenu.ActPage("ia_mil_post", "mil.mp.drop2", () =>
                    {
                        SetPostTarget(PostDianqian);
                        DismissPost();
                    }), false, 5, false, null);

                s.AddGameMenuOption("ia_mil_post", "ia_mp_back", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mp.back", () => IAMenu.Open("ia_mil")), false, 99, false, null);

                // ---------------- 枢密院择人 ----------------
                s.AddGameMenu("ia_mil_post_pick", "枢密院 · 择人除授",
                    a => IAMenu.RefreshMenu("ia_mil_post_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_mpp_status", () =>
                {
                    string key = PostTargetKey();
                    List<Hero> list = PostCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milpostpk"), list.Count);
                    return "除授「" + PostName(key) + "」· " + PostDuty(key) +
                           " · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_post_pick", "ia_mpp_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("mil.mpp.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < IAPick.PageSize; i++)
                {
                    int idx = i;
                    string optId = "ia_mpp_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Hero> list = PostCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("milpostpk"), list.Count);
                        return PostPickLine(page * IAPick.PageSize + idx);
                    });
                    s.AddGameMenuOption("ia_mil_post_pick", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Hero> list = PostCandidates();
                            int page = IAPick.ClampPage(IAPick.GetPage("milpostpk"), list.Count);
                            return page * IAPick.PageSize + idx < list.Count;
                        }),
                        IAMenu.ActPage("ia_mil_post_pick", "mil.mpp.take:" + i, () =>
                        {
                            List<Hero> list = PostCandidates();
                            int page = IAPick.ClampPage(IAPick.GetPage("milpostpk"), list.Count);
                            int at = page * IAPick.PageSize + idx;
                            if (at < list.Count) AppointPost(list[at]);
                        }), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_mpp_prev", () =>
                {
                    List<Hero> list = PostCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milpostpk"), list.Count);
                    return "上一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_post_pick", "ia_mpp_prev", " ",
                    IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("milpostpk"), PostCandidates().Count) > 0),
                    IAMenu.ActPage("ia_mil_post_pick", "mil.mpp.prev", () =>
                    {
                        int total = PostCandidates().Count;
                        IAPick.SetPage("milpostpk", IAPick.ClampPage(IAPick.GetPage("milpostpk"), total) - 1);
                    }), false, 9, false, null);

                IAMenu.Text("ia_mpp_next", () =>
                {
                    List<Hero> list = PostCandidates();
                    int page = IAPick.ClampPage(IAPick.GetPage("milpostpk"), list.Count);
                    return "下一页 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
                });
                s.AddGameMenuOption("ia_mil_post_pick", "ia_mpp_next", " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = PostCandidates();
                        int page = IAPick.ClampPage(IAPick.GetPage("milpostpk"), list.Count);
                        return page + 1 < IAPick.PageCount(list.Count);
                    }),
                    IAMenu.ActPage("ia_mil_post_pick", "mil.mpp.next", () =>
                    {
                        int total = PostCandidates().Count;
                        IAPick.SetPage("milpostpk", IAPick.ClampPage(IAPick.GetPage("milpostpk"), total) + 1);
                    }), false, 10, false, null);

                s.AddGameMenuOption("ia_mil_post_pick", "ia_mpp_back", "返回枢密院",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.mpp.back", () => IAMenu.Open("ia_mil_post")), false, 99, false, null);

                // ---------------- 军报 ----------------
                s.AddGameMenu("ia_mil_log", "军报纪事 · 辕门簿",
                    a => IAMenu.RefreshMenu("ia_mil_log"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                for (int i = 0; i < 6; i++)
                {
                    int idx = i;
                    string optId = "ia_mlog_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<string> lines = LogLines();
                        int at = lines.Count - 1 - idx;
                        return (at >= 0 && at < lines.Count) ? lines[at] : "";
                    });
                    s.AddGameMenuOption("ia_mil_log", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<string> lines = LogLines();
                            return lines.Count - 1 - idx >= 0;
                        }),
                        IAMenu.Act("mil.log.noop:" + i, () => { }), false, i, false, null);
                }

                IAMenu.Text("ia_mlog_hint", () => LogLines().Count == 0 ? "尚无军报。" : "");
                s.AddGameMenuOption("ia_mil_log", "ia_mlog_hint", " ",
                    IAMenu.Cond(() => LogLines().Count == 0),
                    IAMenu.Act("mil.log.noop2", () => { }), false, 10, false, null);

                s.AddGameMenuOption("ia_mil_log", "ia_mlog_back", "返回军府",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("mil.log.back", () => IAMenu.Open("ia_mil")), false, 99, false, null);

                IA.Log("IAMil menus registered: ia_mil / ia_mil_one / ia_mil_raise / ia_mil_jie / ia_mil_jie_pick / ia_mil_cz / ia_mil_cz_pick / ia_mil_log");
                IA.Log("SELFTEST mil: " + StatusLine() + " · 可授兵 " + MusterCandidates().Count + " 人");
            });
        }
    }

    /// <summary>军府挂载：注册菜单，每日结算兵源、军饷、参赞与拥兵自重。</summary>
    public class IAMilBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            IA.Safe("Mil.RegisterEvents", () =>
            {
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
                IA.Log("IAMilBehavior events registered.");
            });
        }

        public override void SyncData(IDataStore dataStore)
        {
            // 状态存于玩家/主将百科元数据，随存档保存。
        }

        private void OnSessionLaunched(CampaignGameStarter s)
        {
            IA.Safe("Mil.Session", () =>
            {
                IAMil.Register(s);
                IA.Safe("Mil.Session.Seal", () =>
                {
                    // 旧档自愈：成军而无军号者补一个；兵权超限者压下。
                    foreach (Hero h in IAMil.Leaders())
                    {
                        if (IAMil.ArmyNameOf(h).Length == 0) IA.SetMeta(h, "army", "新编");
                        if (IAMil.Jie(h) > 5) IAMil.SetJie(h, 5);
                    }
                });
            });
        }

        private void OnDailyTick()
        {
            IAMil.DailyTick();
        }
    }
}
