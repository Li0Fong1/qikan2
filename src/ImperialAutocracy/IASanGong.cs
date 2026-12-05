using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 三公九卿（宋制三师三公 + 九寺监），与三省六部合为朝廷百官。
    ///
    /// 三师（极品加官，各一员，爵需开国国公 7）：
    ///   太师 —— 百官之师：吏部自动铨叙由七日一次加速为三日一次；
    ///   太傅 —— 帝师：储君监国岁入 80 → 100 金/日；延太傅教导储君效果翻倍；
    ///   太保 —— 保社稷：每日全国城镇忠诚 +0.2、民兵 +3。
    /// 九寺（各一员，爵需开国侯 4）：
    ///   太常寺卿 —— 礼乐：每日全国城镇忠诚 +0.3；郡守政绩七日结算 +2；
    ///   宗正寺卿 —— 皇族：每七日宗室（玩家家族成员）与朕关系 +1；
    ///   光禄寺卿 —— 宿卫：每日御前（玩家部队）补充卫队 3 人；
    ///   卫尉寺卿 —— 宫城屯兵：每日全国城塞民兵 +4；
    ///   太仆寺卿 —— 车马：诸军行军索敌半径 +15（追歼/随驾接敌更快）；
    ///   大理寺卿 —— 刑狱：每日全国城镇忠诚 +0.2；
    ///   鸿胪寺卿 —— 外交：每七日怀柔远人，随机三名他国领主与朕关系 +1；
    ///   司农寺卿 —— 钱谷：郡县征赋 ×1.25；
    ///   太府寺卿 —— 度支：每日国库生息 1%（上限 150 金）。
    ///
    /// 品级俸禄：三师 = 丞相档（100 金/日），九卿 = 尚书档（40 金/日），
    /// 全部走 office2 俸禄与考课体系；文官考核路线（offcivil=1）。
    /// 任命状态存玩家 meta post_&lt;key&gt;，与三省六部同构，随存档保存。
    /// </summary>
    internal static class IASanGong
    {
        // ---------------- 表 ----------------

        internal static readonly string[] GongKeys = { "taishi", "taifu", "taibao" };
        internal static readonly string[] GongNames = { "太师", "太傅", "太保" };
        internal static readonly string[] GongDuty =
        {
            "百官之师 · 吏部铨叙三日一察",
            "帝师 · 储君监国增十金 · 教导加倍",
            "保社稷 · 城镇忠诚民兵日增",
        };

        internal static readonly string[] QingKeys =
        {
            "taichang", "zongzheng", "guanglu", "weiwei",
            "taipu", "dali", "honglu", "sinong", "taifusi",
        };
        internal static readonly string[] QingNames =
        {
            "太常寺卿", "宗正寺卿", "光禄寺卿", "卫尉寺卿",
            "太仆寺卿", "大理寺卿", "鸿胪寺卿", "司农寺卿", "太府寺卿",
        };
        internal static readonly string[] QingDuty =
        {
            "礼乐 · 城镇忠诚日增 · 郡守政绩倍增",
            "皇族 · 宗室每七日与朕亲善",
            "宿卫 · 御前每日补充卫队",
            "宫禁 · 城塞民兵日增",
            "车马 · 诸军索敌半径加阔",
            "刑狱 · 城镇忠诚日增",
            "外交 · 每七日怀柔远人",
            "钱谷 · 郡县征赋加一四",
            "度支 · 国库日息百分之一",
        };

        internal const int GongRankNeed = 7;   // 开国国公
        internal const int QingRankNeed = 4;   // 开国侯
        internal const int GongGrade = 4;      // 加官档：与三省首辅同列，不再占丞相员额
        internal const int QingGrade = 1;      // 尚书档俸
        internal const int GongSalary = 100;
        internal const int QingSalary = 40;

        // ---------------- 查询 ----------------

        internal static Hero HolderOf(string key)
        {
            return IA.Safe("SanGong.HolderOf", () =>
            {
                Hero p = IA.Player;
                if (p == null) return null;
                string id = IA.GetMeta(p, "post_" + key);
                if (string.IsNullOrEmpty(id)) return null;
                Hero h = Hero.Find(id);
                return IA.IsAliveAndActive(h) ? h : null;
            }, null);
        }

        internal static string NameOf(string key)
        {
            int i = Array.IndexOf(GongKeys, key);
            if (i >= 0) return GongNames[i];
            i = Array.IndexOf(QingKeys, key);
            return i >= 0 ? QingNames[i] : "公卿";
        }

        internal static string DutyOf(string key)
        {
            int i = Array.IndexOf(GongKeys, key);
            if (i >= 0) return GongDuty[i];
            i = Array.IndexOf(QingKeys, key);
            return i >= 0 ? QingDuty[i] : "";
        }

        internal static int RankNeedOf(string key)
        {
            return Array.IndexOf(GongKeys, key) >= 0 ? GongRankNeed : QingRankNeed;
        }

        /// <summary>三师在任数（供状态行）。</summary>
        internal static int GongCount()
        {
            int n = 0;
            foreach (string k in GongKeys) if (HolderOf(k) != null) n++;
            return n;
        }

        /// <summary>九卿在任数。</summary>
        internal static int QingCount()
        {
            int n = 0;
            foreach (string k in QingKeys) if (HolderOf(k) != null) n++;
            return n;
        }

        // ---------------- 效果钩子 ----------------

        /// <summary>司农寺卿在任 → 郡县征赋 ×1.25。</summary>
        internal static float TaxMultiplier()
        {
            return HolderOf("sinong") != null ? 1.25f : 1f;
        }

        /// <summary>太常寺卿在任 → 郡守政绩七日结算 +2（否则 +1）。</summary>
        internal static int GovGain()
        {
            return HolderOf("taichang") != null ? 2 : 1;
        }

        /// <summary>太师在任 → 吏部自动铨叙三日一察（否则七日）。</summary>
        internal static int StaffInterval()
        {
            return HolderOf("taishi") != null ? 3 : 7;
        }

        /// <summary>太仆寺卿在任 → 诸军索敌半径加阔。</summary>
        internal static float MarchBonus()
        {
            return HolderOf("taipu") != null ? 15f : 0f;
        }

        /// <summary>太傅在任 → 储君监国每日 100 金（否则 80）。</summary>
        internal static int RegentBonus()
        {
            return HolderOf("taifu") != null ? 100 : 80;
        }

        /// <summary>太傅在任 → 延太傅教导储君的效果倍数。</summary>
        internal static float EducateMultiplier()
        {
            return HolderOf("taifu") != null ? 2f : 1f;
        }

        /// <summary>九卿铨叙评分：按职掌取所长。</summary>
        internal static int ScoreOf(Hero h, string key)
        {
            return IA.Safe("SanGong.ScoreOf", () =>
            {
                if (h == null) return 0;
                switch (key)
                {
                    case "taishi": return h.GetSkillValue(DefaultSkills.Charm) + h.GetSkillValue(DefaultSkills.Steward);
                    case "taifu": return h.GetSkillValue(DefaultSkills.Charm) + IA.GetInt(h, "gov") / 4;
                    case "taibao": return h.GetSkillValue(DefaultSkills.Leadership);
                    case "taichang": return h.GetSkillValue(DefaultSkills.Charm);
                    case "zongzheng": return h.GetSkillValue(DefaultSkills.Charm) + h.GetSkillValue(DefaultSkills.Steward) / 2;
                    case "guanglu": return h.GetSkillValue(DefaultSkills.Leadership);
                    case "weiwei": return h.GetSkillValue(DefaultSkills.Leadership);
                    case "taipu": return h.GetSkillValue(DefaultSkills.Scouting);
                    case "dali": return h.GetSkillValue(DefaultSkills.Roguery) / 2 + h.GetSkillValue(DefaultSkills.Steward);
                    case "honglu": return h.GetSkillValue(DefaultSkills.Trade) + h.GetSkillValue(DefaultSkills.Charm) / 2;
                    case "sinong": return h.GetSkillValue(DefaultSkills.Trade) + h.GetSkillValue(DefaultSkills.Steward) / 2;
                    case "taifusi": return h.GetSkillValue(DefaultSkills.Trade);
                    default: return 0;
                }
            }, 0);
        }

        // ---------------- 任命 / 罢免 ----------------

        /// <summary>授三师九卿职：写 post_ 键 + office2 品级 + 文官标记。</summary>
        internal static void Appoint(string key, Hero h, bool quiet = false, bool grace = false)
        {
            IA.Safe("SanGong.Appoint", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                bool isGong = Array.IndexOf(GongKeys, key) >= 0;
                int need = isGong ? GongRankNeed : QingRankNeed;
                // grace：一键铨叙时的破格用人，免爵位门槛；常规授职仍按爵位卡。
                if (!grace && IARanks.LevelOf(h) < need)
                {
                    if (!quiet) IA.Notify(IARanks.Name(h) + " 爵未及" + IARanks.Names[need] +
                                          "，不可拜" + NameOf(key) + "。");
                    return;
                }
                // 一人一职：已任其他公卿/三省/首辅/御史/六部/大学士/枢密/殿前者不得再拜公卿，
                // 旧版无校验，同一人可兼多槽、内阁与 PayAll 双份俸禄，且武官被永久改成文官档。
                string hid = h.StringId ?? "";
                string[] busyKeys =
                {
                    "post_zhongshu", "post_menxia", "post_shangshu", "post_shoufu", "post_yushi",
                    "post_shumi", "post_dianqian",
                    "bu_libu", "bu_hubu", "bu_libu2", "bu_bingbu", "bu_xingbu", "bu_gongbu",
                    "buz_libu", "buz_hubu", "buz_libu2", "buz_bingbu", "buz_xingbu", "buz_gongbu",
                    "post_daxue0", "post_daxue1", "post_daxue2", "post_daxue3"
                };
                foreach (string bk in busyKeys)
                    if (IA.GetMeta(p, bk) == hid)
                    { if (!quiet) IA.Notify(IARanks.Name(h) + " 已居要职，不可再拜" + NameOf(key) + "。"); return; }
                foreach (string gk in GongKeys) if (gk != key && IA.GetMeta(p, "post_" + gk) == hid) return;
                foreach (string qk in QingKeys) if (qk != key && IA.GetMeta(p, "post_" + qk) == hid) return;

                // 覆盖旧任：摘掉其品级与文官标记，否则旧任失去 post 键后仍按 office2 白领俸禄、仍入考课。
                string oldId = IA.GetMeta(p, "post_" + key);
                if (!string.IsNullOrEmpty(oldId) && oldId != hid)
                {
                    Hero old = Hero.Find(oldId);
                    if (old != null)
                    {
                        IA.SetMeta(old, "office2", ""); IA.SetMeta(old, "offcivil", "");
                        IA.Log("SanGong: predecessor " + IARanks.Name(old) + " stripped grade for " + key);
                    }
                }
                ImperialCabinetBehavior.StripAllOfficials(h);   // 一人一职：先摘旧任，再拜新职
                IA.SetMeta(p, "post_" + key, hid);
                IA.SetMeta(h, "office2", (isGong ? GongGrade : QingGrade).ToString());
                IA.SetMeta(h, "offcivil", "1");                IAPolitics.OnAppointed(h);
                // 京官也须身在行在：无队伍者真住进京城（HeroesWithoutParty），
                // 否则「在任」只剩一个 post 键，人在天涯也照领俸、照享九寺之效。
                try
                {
                    Settlement cap = IAOfficials.Capital();
                    if (cap != null && h.PartyBelongedTo == null && h.StayingInSettlement != cap)
                        h.StayingInSettlement = cap;
                }
                catch { }
                // 吏部每日自动补缺是静默流程，逐人报一遍只会刷屏；手动补授才提示。
                if (!quiet) IA.Notify("诏拜 " + IARanks.Name(h) + " 为" + NameOf(key) + "。");
                IA.Log("SanGong appoint " + key + " = " + IARanks.Name(h) +
                       " grade=" + (isGong ? GongGrade : QingGrade));
            });
        }

        /// <summary>剥官时清玩家侧的公卿任职键（供 StripAllPosts 调用）。</summary>
        internal static void StripPlayerKeys(Hero p, string heroId)
        {
            IA.Safe("SanGong.StripKeys", () =>
            {
                if (p == null || string.IsNullOrEmpty(heroId)) return;
                foreach (string k in GongKeys) Clear(p, "post_" + k, heroId);
                foreach (string k in QingKeys) Clear(p, "post_" + k, heroId);
            });
        }

        private static void Clear(Hero p, string key, string heroId)
        {
            string v = IA.GetMeta(p, key);
            if (!string.IsNullOrEmpty(v) && v == heroId) IA.SetMeta(p, key, "");
        }

        /// <summary>发三师九卿俸禄（并入百官俸禄结算）：实发到官、国库不足欠俸不造钱。</summary>
        internal static int PayAll(Hero p)
        {
            return IA.Safe("SanGong.PayAll", () =>
            {
                if (p == null) return 0;
                int total = 0;
                foreach (string k in GongKeys)
                {
                    Hero h = HolderOf(k);
                    if (h == null) continue;
                    if (p.Gold < GongSalary) { IA.SetMeta(p, "qianfu_note", "1"); return total; }
                    p.ChangeHeroGold(-GongSalary);
                    h.ChangeHeroGold(GongSalary);
                    total += GongSalary;
                }
                foreach (string k in QingKeys)
                {
                    Hero h = HolderOf(k);
                    if (h == null) continue;
                    if (p.Gold < QingSalary) { IA.SetMeta(p, "qianfu_note", "1"); return total; }
                    p.ChangeHeroGold(-QingSalary);
                    h.ChangeHeroGold(QingSalary);
                    total += QingSalary;
                }
                return total;
            }, 0);
        }

        // ==================================================================
        // 每日实效
        // ==================================================================

        /// <summary>每日由朝廷日结算调用：九卿诸寺的日常政务落到实处。</summary>
        internal static void OnDaily()
        {
            IA.Safe("SanGong.Daily", () =>
            {
                Hero p = IA.Player;
                Kingdom k = IA.PlayerKingdom;
                if (p == null || k == null) return;

                // 旧档自愈：已拜公卿者若散居外地且无队伍，补驻行在。
                // 有队伍者不夺其兵（行军途中、领兵在外皆正常），不强拽回京。
                Settlement seat = IAOfficials.Capital();
                if (seat != null)
                    foreach (string key in GongKeys)
                    {
                        Hero h = HolderOf(key);
                        if (h == null || h.PartyBelongedTo != null) continue;
                        try { if (h.StayingInSettlement != seat) h.StayingInSettlement = seat; } catch { }
                    }
                foreach (string key in QingKeys)
                {
                    Hero h = HolderOf(key);
                    if (h == null || h.PartyBelongedTo != null) continue;
                    try { if (seat != null && h.StayingInSettlement != seat) h.StayingInSettlement = seat; } catch { }
                }

                // 太常寺卿 / 大理寺卿 / 太保：城镇忠诚
                float loyalty = 0f;
                if (HolderOf("taichang") != null) loyalty += 0.3f;
                if (HolderOf("dali") != null) loyalty += 0.2f;
                if (HolderOf("taibao") != null) loyalty += 0.2f;
                if (loyalty > 0f)
                {
                    foreach (Settlement st in Settlement.All)
                    {
                        if (st == null || st.Town == null || st.OwnerClan == null) continue;
                        if (st.OwnerClan.Kingdom != k) continue;
                        st.Town.Loyalty += loyalty;
                    }
                }

                // 太保：民兵
                if (HolderOf("taibao") != null)
                {
                    foreach (Settlement st in Settlement.All)
                    {
                        if (st == null || !st.IsFortification || st.OwnerClan == null) continue;
                        if (st.OwnerClan.Kingdom != k) continue;
                        IA.AddMilitia(st, 3f);
                    }
                }

                // 卫尉寺卿：宫城屯兵（全国城塞民兵 +4）
                if (HolderOf("weiwei") != null)
                {
                    foreach (Settlement st in Settlement.All)
                    {
                        if (st == null || !st.IsFortification || st.OwnerClan == null) continue;
                        if (st.OwnerClan.Kingdom != k) continue;
                        IA.AddMilitia(st, 4f);
                    }
                }

                // 光禄寺卿：御前宿卫（改为充实京师守军，玩家兵力只由本人招募增加）
                Hero gl = HolderOf("guanglu");
                if (gl != null)
                {
                    IADuty.AddGarrison(IAOfficials.Capital(), 3);
                }

                // 太府寺卿（taifusi）：国库日息 1%（上限 150）。注意太傅键为 taifu，勿混。
                if (HolderOf("taifusi") != null && p.Gold > 0)
                {
                    int gain = Math.Min(150, p.Gold / 100);
                    if (gain > 0) p.ChangeHeroGold(gain);
                }

                // 宗正寺卿：每七日宗室亲善
                if (IATick.Today % 7 == 0 && HolderOf("zongzheng") != null && p.Clan != null)
                {
                    foreach (Hero h in p.Clan.Heroes)
                    {
                        if (h == null || h == p || IAClan.IsCompanion(h) || !IA.IsAliveAndActive(h)) continue;
                        IA.Rel(h, 1);
                    }
                }

                // 鸿胪寺卿：每七日怀柔远人（随机三名他国领主）
                if (IATick.Today % 7 == 0 && HolderOf("honglu") != null)
                {
                    var foreign = new List<Hero>();
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || !IA.IsAliveAndActive(h) || h.Clan == null) continue;
                        Kingdom hk = h.Clan.Kingdom;
                        if (hk == null || hk == k) continue;
                        foreign.Add(h);
                    }
                    for (int i = 0; i < 3 && foreign.Count > 0; i++)
                    {
                        int at = MBRandom.RandomInt(foreign.Count);
                        IA.Rel(foreign[at], 1);
                        foreign.RemoveAt(at);
                    }
                }
            });
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        internal static void RegisterMenus(CampaignGameStarter s)
        {
            IA.Safe("SanGong.RegisterMenus", () =>
            {
                s.AddGameMenu("ia_sangong", "三公九卿",
                    a => IAMenu.RefreshMenu("ia_sangong"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_sg_status", () =>
                    "三师 " + GongCount() + "/3 · 九寺 " + QingCount() + "/9 在任");
                s.AddGameMenuOption("ia_sangong", "ia_sg_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("sg.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < GongKeys.Length; i++)
                {
                    string key = GongKeys[i];
                    string nm = GongNames[i];
                    string optId = "ia_sg_" + key;
                    IAMenu.Text(optId, () =>
                    {
                        Hero h = HolderOf(key);
                        return nm + "：" + (h != null ? IARanks.Name(h) : "缺");
                    });
                    s.AddGameMenuOption("ia_sangong", optId, " ",
                        IAMenu.Cond(() => IA.Player != null && IA.Player.Clan != null),
                        IAMenu.Act("sg.pick:" + key, () =>
                        {
                            IA.SetMeta(IA.Player, "instpick_target", "sg:" + key);
                            IA.SetMeta(IA.Player, "instpick_back", "ia_sangong");
                            IAPick.SetPage("instpick", 0);
                            IAPick.Invalidate();
                            IAMenu.Open("ia_inst_pick");
                        }), false, 1 + i, false, null);
                }

                for (int i = 0; i < QingKeys.Length; i++)
                {
                    string key = QingKeys[i];
                    string nm = QingNames[i];
                    string optId = "ia_sg_" + key;
                    IAMenu.Text(optId, () =>
                    {
                        Hero h = HolderOf(key);
                        return nm + "：" + (h != null ? IARanks.Name(h) : "缺");
                    });
                    s.AddGameMenuOption("ia_sangong", optId, " ",
                        IAMenu.Cond(() => IA.Player != null && IA.Player.Clan != null),
                        IAMenu.Act("sg.pick:" + key, () =>
                        {
                            IA.SetMeta(IA.Player, "instpick_target", "sg:" + key);
                            IA.SetMeta(IA.Player, "instpick_back", "ia_sangong");
                            IAPick.SetPage("instpick", 0);
                            IAPick.Invalidate();
                            IAMenu.Open("ia_inst_pick");
                        }), false, 4 + i, false, null);
                }

                s.AddGameMenuOption("ia_sangong", "ia_sg_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("sg.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);

                IA.Log("SanGong menus registered: ia_sangong");
            });
        }

        /// <summary>百官总览：把三师九卿在任者汇入名册。</summary>
        internal static void AddRosterEntries(Action<Hero, string> add)
        {
            IA.Safe("SanGong.Roster", () =>
            {
                if (add == null) return;
                for (int i = 0; i < GongKeys.Length; i++)
                    add(HolderOf(GongKeys[i]), GongNames[i]);
                for (int i = 0; i < QingKeys.Length; i++)
                    add(HolderOf(QingKeys[i]), QingNames[i]);
            });
        }
    }
}
