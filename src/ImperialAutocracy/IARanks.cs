using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace ImperialAutocracy
{
    /// <summary>
    /// 宋代爵制。
    ///
    /// 宋承唐制而更细，爵分十二等（王、嗣王、郡王、国公、郡公、县公、侯、伯、子、男）；
    /// 落到本 Mod 取其中用得上的八等（另加「白身」），次序一依宋制：
    ///   开国男 → 开国子 → 开国伯 → 开国侯 → 开国县公 → 开国郡公 → 开国国公 → 亲王
    /// 宋制异姓生前封王极罕（童贯以收复燕山之功封广阳郡王，为北宋唯一显例），
    /// 故异姓功臣止于国公；亲王唯宗室近属与朕之亲子得之。
    ///
    /// 三条实际待遇：
    ///   1) 食俸：每日由国库支给（亲王 600 金/日，开国男 10 金/日）；
    ///   2) 开府：开国侯以上可任郡守，国公以上可入三省六部，亲王可开府建牙；
    ///   3) 世袭：本人身故后由最年长子女降一等承袭，无子女则爵除。
    ///
    /// 爵位存于角色百科元数据 <c>nrank</c>；<c>nrv</c> 记录爵制版本，用于旧档折算。
    /// </summary>
    internal static class IARanks
    {
        internal const string MetaLevel = "nrank";
        internal const string MetaSeal = "seal";       // 封号（开封 / 陈留 …）
        internal const string MetaVer = "nrv";         // 爵制版本

        /// <summary>
        /// 0=白身，1..8 依宋制爵等：男 → 子 → 伯 → 侯 → 县公 → 郡公 → 国公 → 亲王。
        /// 宋爵十二级（王、嗣王、郡王、国公、郡公、县公、侯、伯、子、男），异姓生前封王极罕，
        /// 故异姓文武功臣止于国公，唯宗室与朕之亲子得封亲王。
        /// </summary>
        internal static readonly string[] Names =
        {
            "白身", "开国男", "开国子", "开国伯", "开国侯", "开国县公", "开国郡公", "开国国公", "亲王",
        };

        /// <summary>封号后缀，用于拼「开封开国男」「开封县公」「开封亲王」。</summary>
        internal static readonly string[] Suffix = { "", "男", "子", "伯", "侯", "公", "公", "公", "王" };

        /// <summary>菜单简写：一行放得下，不用全称。</summary>
        internal static readonly string[] ShortNames = { "白身", "男", "子", "伯", "侯", "县公", "郡公", "国公", "亲王" };

        /// <summary>晋爵所需军功。军功由军职按日累积（见 IAJunZhi），战功另有加成。</summary>
        internal static readonly int[] Thresholds = { 0, 60, 180, 420, 900, 1600, 2600, 4000, 6000 };

        /// <summary>食俸（金 / 日）。</summary>
        internal static readonly int[] Stipend = { 0, 10, 20, 40, 80, 140, 220, 350, 600 };

        /// <summary>食邑（户），仅作门第显示。</summary>
        internal static readonly int[] Shiyi = { 0, 300, 500, 700, 1000, 1500, 2000, 3000, 5000 };

        internal const int MaxLevel = 8;
        internal const int PrinceLevel = 8;

        /// <summary>
        /// 宋制：皇子、皇兄弟封亲王；亲王嗣子封郡王，余子封国公或授官。
        /// 故这里只认朕之亲子与同父（母）兄弟姊妹——孙辈、侄辈不得越级封亲王。
        /// 异姓功臣止于开国国公，生前封王（如童贯广阳郡王）是极罕特例，不走常轨。
        /// </summary>
        internal static bool CanBePrince(Hero h)
        {
            if (h == null) return false;
            try
            {
                Hero p = IA.Player;
                if (p == null || h == p) return false;
                if (h.Father == p || h.Mother == p) return true;
                bool sibling = false;
                if (p.Father != null && h.Father == p.Father) sibling = true;
                if (!sibling && p.Mother != null && h.Mother == p.Mother) sibling = true;
                return sibling;
            }
            catch { return false; }
        }

        /// <summary>按身份封顶：异姓最高国公；宗室方得亲王。</summary>
        internal static int CapFor(Hero h, int level)
        {
            if (level > 7 && !CanBePrince(h)) return 7;
            return level;
        }

        // ------------------------------------------------------------------
        // 读取 / 迁移
        // ------------------------------------------------------------------

        internal static int LevelOf(Hero h)
        {
            return IA.Safe("IARanks.LevelOf", () =>
            {
                if (h == null) return 0;

                string raw = IA.GetMeta(h, MetaLevel);
                int v;
                if (!string.IsNullOrEmpty(raw) && int.TryParse(raw, out v))
                {
                    if (IA.GetMeta(h, MetaVer) == null) v = UpgradeFromFive(v, h);
                    return Clamp(v);
                }

                // 更早的旧档：老 "rank" 是 0..9 的十级军衔，先折成五等爵。
                int old = IA.GetInt(h, "rank", -1);
                if (old < 0) return 0;
                int mapped;
                if (old <= 4) mapped = 0;        // 士卒..军侯 视为白身
                else if (old == 5) mapped = 1;   // 关内侯 → 开国男
                else if (old == 6) mapped = 2;   // 亭侯   → 开国子
                else if (old == 7) mapped = 3;   // 县侯   → 开国伯
                else if (old == 8) mapped = 7;   // 郡王   → 开国国公
                else mapped = 8;                 // 亲王   → 亲王
                IA.SetInt(h, MetaLevel, mapped);
                IA.SetMeta(h, MetaVer, "2");
                return mapped;
            }, 0);
        }

        /// <summary>1.7 的五等爵（公侯伯子男）折算到宋制八等；同时把军功补到门槛。</summary>
        private static int UpgradeFromFive(int old, Hero h)
        {
            int mapped;
            switch (old)
            {
                case 1: mapped = 1; break;   // 男 → 开国男
                case 2: mapped = 2; break;   // 子 → 开国子
                case 3: mapped = 3; break;   // 伯 → 开国伯
                case 4: mapped = 4; break;   // 侯 → 开国侯
                case 5: mapped = 6; break;   // 公 → 郡公
                default: mapped = 0; break;
            }
            if (h != null)
            {
                IA.SetInt(h, MetaLevel, mapped);
                IA.SetMeta(h, MetaVer, "2");
                int merit = IA.GetInt(h, "merit");
                if (merit < Thresholds[mapped]) IA.SetInt(h, "merit", Thresholds[mapped]);
            }
            return mapped;
        }

        private static int Clamp(int v)
        {
            if (v < 0) return 0;
            if (v > MaxLevel) return MaxLevel;
            return v;
        }

        internal static string NameOfLevel(int level)
        {
            return Names[Clamp(level)];
        }

        internal static string RankNameOf(Hero h)
        {
            return NameOfLevel(LevelOf(h));
        }

        /// <summary>封号：有封地用封地首二字（开封开国男 / 开封国公），无封地用姓氏。</summary>
        internal static string TitleOf(Hero h)
        {
            return IA.Safe("IARanks.TitleOf", () =>
            {
                int lv = LevelOf(h);
                if (lv <= 0) return "白身";
                string seal = IA.GetMeta(h, MetaSeal);
                if (string.IsNullOrEmpty(seal)) seal = DefaultSeal(h, lv);
                if (string.IsNullOrEmpty(seal)) return Names[lv];

                if (lv <= 4) return seal + "开国" + Suffix[lv];        // 开封开国男
                if (lv == 5) return seal + "县公";                     // 开封县公
                if (lv == 6) return seal + "郡公";                     // 开封郡公
                if (lv == 7) return seal + "国公";                     // 开封国公
                return seal + "亲王";                                  // 开封亲王
            }, "白身");
        }

        private static string DefaultSeal(Hero h, int lv)
        {
            // 有封地就用封地名的头两字，像「开封府」→「开封」。
            try
            {
                // 优先取此人实封的据点（册封/赐邑记下的 feoff），封号与实封严格对应。
                Settlement fief = IAClan.FeoffOf(h);
                if (fief != null)
                {
                    string fn = StripSuffix(fief.Name != null ? fief.Name.ToString() : "");
                    if (fn.Length >= 2) return fn.Substring(0, 2);
                    if (fn.Length == 1) return fn;
                }
                if (h != null && h.Clan != null)
                {
                    foreach (Settlement s in h.Clan.Settlements)
                    {
                        if (s == null || !s.IsFortification) continue;
                        string nm = s.Name != null ? s.Name.ToString() : "";
                        nm = StripSuffix(nm);
                        if (nm.Length >= 2) return nm.Substring(0, 2);
                        if (nm.Length == 1) return nm;
                    }
                }
            }
            catch { }
            try
            {
                string n = h != null && h.Name != null ? h.Name.ToString() : "";
                if (n.Length >= 1) return n.Substring(0, 1) + "氏";
            }
            catch { }
            return "";
        }

        private static string StripSuffix(string nm)
        {
            if (string.IsNullOrEmpty(nm)) return "";
            string[] tails = { "府", "州", "郡", "军", "堡", "关", "城", "县", "镇", "村", "寨" };
            foreach (string t in tails)
                if (nm.EndsWith(t, StringComparison.Ordinal) && nm.Length > 1)
                    return nm.Substring(0, nm.Length - t.Length);
            return nm;
        }

        // ------------------------------------------------------------------
        // 晋升
        // ------------------------------------------------------------------

        internal static int LevelForMerit(int merit)
        {
            int lv = 0;
            for (int i = 0; i < Thresholds.Length; i++)
                if (merit >= Thresholds[i]) lv = i;
            return lv;
        }

        /// <summary>
        /// 按军功升爵（自动考核出口）。武官「爵不逾勋」：军功达标之外，爵位还受
        /// 勋级封顶——忠武副尉（勋2）方可晋开国子，以此类推；文官不走此路
        /// （政绩达标由吏部奏请、皇帝亲裁，见 PetitionList / ApprovePetition）。
        /// </summary>
        internal static bool TryPromote(Hero h, bool notify)
        {
            return IA.Safe("IARanks.TryPromote", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) return false;
                if (IsCivilOfficial(h)) return false;                  // 文官奏请轨，不自动晋爵
                int merit = IA.GetInt(h, "merit");
                int target = LevelForMerit(merit);
                int cap = ImperialSystemBehavior.XunLevelOf(h);        // 爵不逾勋
                if (target > cap) target = cap;
                return PromoteTo(h, target, notify);
            }, false);
        }

        /// <summary>
        /// 晋升到指定爵等（文武双轨考核共用出口）：武官按军功（merit）算目标级，
        /// 文官按政绩（gov）算目标级，考核达标后调此函数落爵。
        /// </summary>
        internal static bool PromoteTo(Hero h, int targetLv, bool notify = true)
        {
            return IA.Safe("IARanks.PromoteTo", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) return false;
                targetLv = CapFor(h, Clamp(targetLv));
                int oldLv = LevelOf(h);
                if (targetLv <= oldLv) return false;

                IA.SetInt(h, MetaLevel, targetLv);
                IA.SetMeta(h, MetaVer, "2");
                IA.SetMeta(h, MetaSeal, "");         // 换爵位重新取封号
                try { h.AddPower((targetLv - oldLv) * 4f); } catch { }

                if (notify)
                {
                    IA.Notify("诏封 " + Name(h) + " 为「" + TitleOf(h) + "」");
                    IA.Log("Noble rank: " + Name(h) + " -> " + Names[targetLv]);
                }
                return true;
            }, false);
        }

        /// <summary>
        /// 降爵一等（考成连下／官员贬谪专用出口）：爵位下移一级，
        /// 不扣能力（能力是晋升攒下的，不因贬谪蒸发），换封号照常。
        /// </summary>
        internal static bool DemoteOne(Hero h, bool notify = true)
        {
            return IA.Safe("IARanks.DemoteOne", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) return false;
                int oldLv = LevelOf(h);
                if (oldLv <= 0) return false;               // 白身无可再贬
                int newLv = oldLv - 1;
                IA.SetInt(h, MetaLevel, newLv);
                IA.SetMeta(h, MetaVer, "2");
                IA.SetMeta(h, MetaSeal, "");
                if (notify)
                {
                    IA.Notify("诏贬 " + Name(h) + " 为「" + TitleOf(h) + "」。");
                    IA.Log("Noble demote: " + Name(h) + " -> " + Names[newLv]);
                }
                return true;
            }, false);
        }

        /// <summary>
        /// 文官判定：有文职在任（offcivil=1 / 六部侍郎文部）或进士出身者走政绩路线，
        /// 升官升爵只看政绩（gov），不看战功——文官不必上阵杀敌也能入公卿。
        /// </summary>
        internal static bool IsCivilOfficial(Hero h)
        {
            return IA.Safe("IARanks.IsCivilOfficial", () =>
            {
                if (h == null) return false;
                if (IA.HasFlag(h, "jinshi")) return true;
                if (IA.GetMeta(h, "offcivil") == "1") return true;
                // 六部/侍郎：兵部掌武选仍算文职衙门（宋制文臣知军事）
                string bu = IA.GetMeta(h, "bu");
                if (!string.IsNullOrEmpty(bu)) return true;
                string buz = IA.GetMeta(h, "buz");
                if (!string.IsNullOrEmpty(buz)) return true;
                return false;
            }, false);
        }

        // ------------------------------------------------------------------
        // 文官奏请升爵：政绩达标 → 吏部奏请（meta qjue）→ 皇帝亲裁准驳
        // ------------------------------------------------------------------

        /// <summary>政绩已及格但尚未亲裁的奏请名单。</summary>
        internal static List<Hero> PetitionList()
        {
            return IA.Safe("IARanks.PetitionList", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return list;
                foreach (Hero h in NobleHolders(p))
                {
                    if (h == null || !IA.IsAliveAndActive(h) || h == p) continue;
                    if (!IsCivilOfficial(h) || !IA.HasFlag(h, "qjue")) continue;
                    if (LevelForMerit(IA.GetInt(h, "gov")) <= LevelOf(h))
                    { IA.SetFlag(h, "qjue", false); continue; }        // 政绩回落或已过格，销奏
                    list.Add(h);
                }
                list.Sort((a, b) => LevelOf(b).CompareTo(LevelOf(a)));
                return list;
            }, new List<Hero>());
        }

        /// <summary>皇帝准奏：政绩定爵，落爵并销奏。返回是否真的晋了。</summary>
        internal static bool ApprovePetition(Hero h)
        {
            return IA.Safe("IARanks.ApprovePetition", () =>
            {
                if (h == null || !IA.HasFlag(h, "qjue")) return false;
                int oldLv = LevelOf(h);
                int target = LevelForMerit(IA.GetInt(h, "gov"));
                if (target <= oldLv) { IA.SetFlag(h, "qjue", false); return false; }
                if (PromoteTo(h, target, true))
                {
                    IA.SetFlag(h, "qjue", false);
                    try { IA.Rel(h, target - oldLv); } catch { }
                    IA.Log("Qjue approved: " + Name(h) + " -> " + Names[LevelOf(h)]);
                    return true;
                }
                return false;
            }, false);
        }

        /// <summary>驳回奏请（销奏，政绩若再涨会重新奏请）。</summary>
        internal static void RejectPetition(Hero h)
        {
            IA.Safe("IARanks.RejectPetition", () =>
            {
                if (h == null) return;
                IA.SetFlag(h, "qjue", false);
                try { IA.Rel(h, -1); } catch { }
                IA.Log("Qjue rejected: " + Name(h));
            });
        }

        /// <summary>主动册封（玩家花钱买爵），逐级累加费用。</summary>
        internal static bool Ennoble(Hero h, int level)
        {
            return IA.Safe("IARanks.Ennoble", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null || !IA.IsAliveAndActive(h)) return false;
                level = CapFor(h, Clamp(level));
                int cur = LevelOf(h);
                if (level <= cur)
                {
                    IA.Notify(Name(h) + " 现为" + Names[cur] + "，无须再封。" +
                              (level == 7 && cur >= 7 && !CanBePrince(h)
                                   ? " 亲王唯宗室近属可受，异姓功臣止于开国国公。"
                                   : ""));
                    return false;
                }

                int cost = 0;
                for (int i = cur + 1; i <= level; i++) cost += 500 + i * 250;
                if (p.Gold < cost)
                {
                    IA.Notify("国库不足：册封至" + Names[level] + "需 " + cost + " 金。");
                    return false;
                }
                p.ChangeHeroGold(-cost);
                IA.SetInt(h, MetaLevel, level);
                IA.SetMeta(h, MetaVer, "2");
                IA.SetMeta(h, MetaSeal, "");
                // 册封即视为功及此爵，军功补到门槛，免得下一日又被「按军功普升」顶回去
                int merit = IA.GetInt(h, "merit");
                if (merit < Thresholds[level]) IA.SetInt(h, "merit", Thresholds[level]);
                try { h.AddPower((level - cur) * 4f); } catch { }
                try { IA.Rel(h, level - cur); } catch { }
                IA.Notify("诰封 " + Name(h) + " 为「" + TitleOf(h) + "」，赐金印紫绶。");
                IA.Log("Ennobled " + Name(h) + " to " + Names[level] + " cost=" + cost);
                return true;
            }, false);
        }

        // ------------------------------------------------------------------
        // 食俸
        // ------------------------------------------------------------------

        /// <summary>由国库支给爵俸；国库不足则欠俸（不扣成负数）。manual=true 时每个分支都有明确反馈。</summary>
        internal static void PayStipends(bool manual = false)
        {
            IA.Safe("IARanks.PayStipends", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (p.Clan == null || p.Clan.Kingdom == null)
                {
                    if (manual) IA.Notify("尚未开朝建制，爵俸无从颁行。");
                    return;
                }
                if (p.Clan.Kingdom.RulingClan != p.Clan)
                {
                    if (manual) IA.Notify("爵俸由执政家族国库支给，非执政不可颁行。");
                    return;
                }

                // 俸以月给：手动颁俸按日拦截，防连点重复支给（每日自动发俸不受此限）。
                int lastPay = IA.GetInt(p, "stipend_day", -99);
                if (manual && IATick.Today - lastPay < 30)
                {
                    IA.Notify("爵俸月给，本月已颁（还需 " + (30 - (IATick.Today - lastPay)) + " 日）或俟岁末自动颁行。");
                    return;
                }
                if (manual) IA.SetInt(p, "stipend_day", IATick.Today);

                var nobles = new List<Hero>();
                int total = 0;
                foreach (Hero h in NobleHolders(p))
                {
                    int lv = LevelOf(h);
                    if (lv <= 0) continue;
                    nobles.Add(h);
                    total += Stipend[lv];
                }
                if (total <= 0)
                {
                    if (manual) IA.Notify("朝中暂无受爵之臣，无俸可发。可先在爵位册上晋封。");
                    return;
                }

                if (total <= p.Gold)
                {
                    p.ChangeHeroGold(-total);
                    // 俸禄实发到爵爷手上（旧版只扣不发，钱凭空消失）。
                    foreach (Hero h in nobles)
                    {
                        int lv = LevelOf(h);
                        if (lv <= 0) continue;
                        IA.Safe("IARanks.PayOne", () => h.ChangeHeroGold(Stipend[lv]));
                    }
                    IA.Log("Stipends paid: " + total + " for " + nobles.Count + " nobles");
                    if (manual) IA.Notify("本期爵俸颁行：共 " + total + " 金，受俸爵爷 " + nobles.Count + " 位（国库余 " + p.Gold + "）。");
                }
                else if (manual || IATick.Throttle("rank.stipend", 6f))
                {
                    // 国库不够：欠俸一日。
                    IA.Notify("国库空虚，爵俸 " + total + " 金无从支给，诸爵欠俸一日。（现有 " + p.Gold + " 金）");
                }
            });
        }

        /// <summary>此人实封的据点名；未实封返回空。</summary>
        internal static string FiefOfName(Hero h)
        {
            return IA.Safe("IARanks.FiefName", () =>
            {
                Settlement s = IAClan.FeoffOf(h);
                if (s == null) return "";
                try { return s.Name != null ? s.Name.ToString() : (s.StringId ?? ""); }
                catch { return ""; }
            }, "");
        }

        /// <summary>实封食邑月入（按该城繁荣计，受封者实得四成）；未实封为 0。</summary>
        internal static int FiefIncomeOf(Hero h)
        {
            return IA.Safe("IARanks.FiefIncomeOf", () =>
            {
                Settlement s = IAClan.FeoffOf(h);
                if (s == null || s.Town == null) return 0;
                int gross = Math.Max(10, (int)(s.Town.Prosperity * 0.05f));
                return Math.Max(1, gross * 2 / 5);   // 与 PayFiefIncome 的四六分成一致
            }, 0);
        }

        /// <summary>
        /// 食邑岁入：每 30 日，按受爵者<b>实封据点</b>的城镇繁荣抽取。
        /// 无实封则无食邑之入；封地易主则食邑随绝。四成归受封者，六成入国库。
        /// </summary>
        internal static void PayFiefIncome()
        {
            IA.Safe("IARanks.FiefIncome", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                if (IATick.Today % 30 != 0) return;
                int treasury = 0, paidOut = 0, n = 0;
                foreach (Hero h in NobleHolders(p))
                {
                    if (LevelOf(h) <= 0) continue;
                    Settlement fief = IAClan.FeoffOf(h);
                    if (fief == null || fief.Town == null) continue;          // 未实封：无食邑
                    if (fief.OwnerClan != p.Clan) continue;                  // 封地已失：食邑随绝
                    int income = Math.Max(10, (int)(fief.Town.Prosperity * 0.05f));
                    int toLord = income * 2 / 5;
                    treasury += income - toLord;
                    paidOut += toLord;
                    n++;
                    IA.Safe("IARanks.FiefPayOne", () => h.ChangeHeroGold(toLord));
                }
                if (treasury > 0)
                {
                    p.ChangeHeroGold(treasury);
                    IABudget.Add("tribute", treasury);
                }
                if (n > 0) IA.Log("Fief income: treasury=" + treasury + " lords=" + paidOut + " fiefs=" + n);
            });
        }

        /// <summary>夺爵：贬为白身（保留军功，爵位与封号清除）。</summary>
        internal static bool Revoke(Hero h)
        {
            return IA.Safe("IARanks.Revoke", () =>
            {
                if (h == null || !IA.IsAliveAndActive(h)) return false;
                int cur = LevelOf(h);
                if (cur <= 0) { IA.Notify(Name(h) + " 本是白身，无可夺之爵。"); return false; }
                IA.SetInt(h, MetaLevel, 0);
                IA.SetMeta(h, MetaVer, "2");
                IA.SetMeta(h, MetaSeal, "");
                try { IA.Rel(h, -(2 + cur)); } catch { }
                IA.Notify("诏削 " + Name(h) + " 爵位，贬为白身。");
                IA.Log("Rank revoked: " + Name(h) + " (was level " + cur + ")");
                return true;
            }, false);
        }

        private static int NobleCount(Hero p)
        {
            int n = 0;
            foreach (Hero h in NobleHolders(p)) if (LevelOf(h) > 0) n++;
            return n;
        }

        internal static List<Hero> NobleHolders(Hero p)
        {
            return IAPick.Cached("ranks|holders", () =>
            {
                var list = new List<Hero>();
                if (p == null || p.Clan == null) return list;
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h != p) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h != p && !list.Contains(h)) list.Add(h);
                }
                catch { }
                return list;
            });
        }

        // ------------------------------------------------------------------
        // 世袭
        // ------------------------------------------------------------------

        /// <summary>身故后由最年长子女降一等承袭；无子女则爵除。</summary>
        internal static void Inherit(Hero dead)
        {
            IA.Safe("IARanks.Inherit", () =>
            {
                if (dead == null) return;
                int lv = LevelOf(dead);
                if (lv <= 1) return;

                Hero heir = null;
                try
                {
                    foreach (Hero c in dead.Children)
                    {
                        if (c == null || !IA.IsAliveAndActive(c)) continue;
                        if (heir == null || c.Age > heir.Age) heir = c;
                    }
                }
                catch { }
                if (heir == null) return;

                int pass = lv - 1;
                // 继承不降级：若继承人已有更高爵位（例如因军功已封国公而父亲只是郡公），
                // 继承不应把他的爵位降回去。取 max(现有, 降等)。
                int heirCur = IA.GetInt(heir, MetaLevel);
                int finalLv = Math.Max(heirCur, pass);
                if (finalLv > pass)
                {
                    IA.SetMeta(heir, MetaVer, "2");
                    IA.SetMeta(heir, MetaSeal, IA.GetMeta(dead, MetaSeal) ?? "");
                    IA.Notify(Name(heir) + " 已因功晋爵，不承袭先爵（维持「" + TitleOf(heir) + "」）。");
                    IA.Log("Inherit skip: heir " + Name(heir) + " already level " + heirCur + " >= " + pass);
                    return;
                }
                IA.SetInt(heir, MetaLevel, pass);
                IA.SetMeta(heir, MetaVer, "2");
                IA.SetMeta(heir, MetaSeal, IA.GetMeta(dead, MetaSeal) ?? "");
                int merit = IA.GetInt(heir, "merit");
                if (merit < Thresholds[pass]) IA.SetInt(heir, "merit", Thresholds[pass]);
                IA.Notify(Name(heir) + " 承袭先爵，降封为「" + TitleOf(heir) + "」。");
                IA.Log("Inherit: " + Name(heir) + " <- " + Name(dead) + " level " + pass);
            });
        }

        internal static string Name(Hero h)
        {
            return IA.Safe("IARanks.Name", () => (h != null && h.Name != null) ? h.Name.ToString() : "（无名）", "（无名）");
        }

        /// <summary>菜单用一行：封号 · 军功 · 实封食邑。</summary>
        internal static string Line(Hero h)
        {
            string fief = FiefOfName(h);
            string tail = fief.Length > 0
                ? " 实封" + fief + " 月" + FiefIncomeOf(h) + "金"
                : " 未实封";
            return TitleOf(h) + " 功" + IA.GetInt(h, "merit") + tail;
        }
    }
}
