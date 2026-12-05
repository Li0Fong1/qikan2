using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 按「官职 / 爵位 / 军功 / 军职」四类自动颁赐装备。
    ///
    /// 取物思路：不写死物品 ID（会被其它 Mod 改掉），而是开场扫一遍全部 ItemObject，
    /// 按槽位分池、按 Value（市价）升序排列，再把 1..8 品映射到价格的百分位：
    /// 一品取最贵的一档，八品取最次的军用货。这样无论装了什么装备 Mod 都能自洽。
    /// 四类各自算一个「品」，取其中最高者定装——官职显赫者不会因为没打过仗就披布衣。
    /// </summary>
    internal static class IAEquip
    {
        private const int MaxGrade = 8;

        private class Pool
        {
            internal List<ItemObject> OneHand = new List<ItemObject>();
            internal List<ItemObject> TwoHand = new List<ItemObject>();
            internal List<ItemObject> Polearm = new List<ItemObject>();
            internal List<ItemObject> Bow = new List<ItemObject>();
            internal List<ItemObject> Crossbow = new List<ItemObject>();
            internal List<ItemObject> Arrows = new List<ItemObject>();
            internal List<ItemObject> Bolts = new List<ItemObject>();
            internal List<ItemObject> Shield = new List<ItemObject>();
            internal List<ItemObject> Head = new List<ItemObject>();
            internal List<ItemObject> Body = new List<ItemObject>();
            internal List<ItemObject> Leg = new List<ItemObject>();
            internal List<ItemObject> Gloves = new List<ItemObject>();
            internal List<ItemObject> Cape = new List<ItemObject>();
            internal List<ItemObject> Horse = new List<ItemObject>();
            internal List<ItemObject> Harness = new List<ItemObject>();

            internal List<ItemObject> CivilBody = new List<ItemObject>();
            internal List<ItemObject> CivilHead = new List<ItemObject>();
            internal List<ItemObject> CivilLeg = new List<ItemObject>();
            internal List<ItemObject> CivilGloves = new List<ItemObject>();
            internal List<ItemObject> CivilCape = new List<ItemObject>();
        }

        private static Pool _pool;
        private static bool _failed;

        internal static void Reset()
        {
            _pool = null;
            _failed = false;
        }

        private static Pool P
        {
            get
            {
                if (_pool != null || _failed) return _pool;
                _pool = IA.Safe("IAEquip.Build", Build, null);
                if (_pool == null) _failed = true;
                return _pool;
            }
        }

        private static Pool Build()
        {
            var pool = new Pool();
            var all = new List<ItemObject>();
            try
            {
                var mgr = MBObjectManager.Instance;
                if (mgr != null)
                    foreach (ItemObject it in mgr.GetObjectTypeList<ItemObject>())
                        if (it != null) all.Add(it);
            }
            catch (Exception ex) { IA.LogException("IAEquip.Enumerate", ex); }

            foreach (ItemObject it in all)
            {
                try
                {
                    if (it.Value <= 0) continue;
                    if (it.NotMerchandise) continue;
                    if (it.IsUniqueItem) continue;
                    if (it.IsFood || it.IsBannerItem) continue;
                    // 旧版这里写的是「IsAnimal 一律跳过」，可战马本身就是 Animal，
                    // 于是 Horse 池恒为空，赐装永远配不上坐骑（日志实测 马=0）。
                    // 只排掉真正的牲口（牛羊猪鸡），马与马具照收。
                    if (it.IsAnimal && it.ItemType != ItemObject.ItemTypeEnum.Horse) continue;

                    switch (it.ItemType)
                    {
                        case ItemObject.ItemTypeEnum.OneHandedWeapon: if (!it.IsCivilian) pool.OneHand.Add(it); break;
                        case ItemObject.ItemTypeEnum.TwoHandedWeapon: if (!it.IsCivilian) pool.TwoHand.Add(it); break;
                        case ItemObject.ItemTypeEnum.Polearm: if (!it.IsCivilian) pool.Polearm.Add(it); break;
                        case ItemObject.ItemTypeEnum.Bow: if (!it.IsCivilian) pool.Bow.Add(it); break;
                        case ItemObject.ItemTypeEnum.Crossbow: if (!it.IsCivilian) pool.Crossbow.Add(it); break;
                        case ItemObject.ItemTypeEnum.Arrows: if (!it.IsCivilian) pool.Arrows.Add(it); break;
                        case ItemObject.ItemTypeEnum.Bolts: if (!it.IsCivilian) pool.Bolts.Add(it); break;
                        case ItemObject.ItemTypeEnum.Shield: if (!it.IsCivilian) pool.Shield.Add(it); break;
                        case ItemObject.ItemTypeEnum.HeadArmor:
                            pool.Head.Add(it); if (it.IsCivilian) pool.CivilHead.Add(it); break;
                        case ItemObject.ItemTypeEnum.BodyArmor:
                        case ItemObject.ItemTypeEnum.ChestArmor:
                            pool.Body.Add(it); if (it.IsCivilian) pool.CivilBody.Add(it); break;
                        case ItemObject.ItemTypeEnum.LegArmor:
                            pool.Leg.Add(it); if (it.IsCivilian) pool.CivilLeg.Add(it); break;
                        case ItemObject.ItemTypeEnum.HandArmor:
                            pool.Gloves.Add(it); if (it.IsCivilian) pool.CivilGloves.Add(it); break;
                        case ItemObject.ItemTypeEnum.Cape:
                            pool.Cape.Add(it); if (it.IsCivilian) pool.CivilCape.Add(it); break;
                        case ItemObject.ItemTypeEnum.Horse: if (!it.IsCivilian) pool.Horse.Add(it); break;
                        case ItemObject.ItemTypeEnum.HorseHarness: if (!it.IsCivilian) pool.Harness.Add(it); break;
                    }
                }
                catch { }
            }

            Sort(pool.OneHand); Sort(pool.TwoHand); Sort(pool.Polearm); Sort(pool.Bow); Sort(pool.Crossbow);
            Sort(pool.Arrows); Sort(pool.Bolts); Sort(pool.Shield); Sort(pool.Head); Sort(pool.Body);
            Sort(pool.Leg); Sort(pool.Gloves); Sort(pool.Cape); Sort(pool.Horse); Sort(pool.Harness);
            Sort(pool.CivilBody); Sort(pool.CivilHead); Sort(pool.CivilLeg); Sort(pool.CivilGloves); Sort(pool.CivilCape);

            IA.Log("IAEquip pools: 1H=" + pool.OneHand.Count + " 2H=" + pool.TwoHand.Count +
                   " 弓=" + pool.Bow.Count + " 弩=" + pool.Crossbow.Count + " 甲=" + pool.Body.Count +
                   " 盔=" + pool.Head.Count + " 马=" + pool.Horse.Count);
            return pool;
        }

        private static void Sort(List<ItemObject> l)
        {
            l.Sort((a, b) => a.Value.CompareTo(b.Value));
        }

        // ------------------------------------------------------------------
        // 四类各算一品
        // ------------------------------------------------------------------

        /// <summary>官职：三省/首辅 8、六部 7、太守 6、随驾五职 5，其余 0。</summary>
        internal static int OfficeGrade(Hero h)
        {
            return IA.Safe("IAEquip.OfficeGrade", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return 0;
                string id = h.StringId;
                if (string.IsNullOrEmpty(id)) return 0;
                int best = 0;
                foreach (var kv in IA.ReadMeta(p))
                {
                    if (kv.Value != id) continue;
                    string k = kv.Key ?? "";
                    // 旧版只认三省+首辅与 bu_，于是身兼大学士、御史大夫、节度使、
                    // 三师九卿的人一律被判成「0 品」（实测日志：朕：官职品 0），
                    // 赐装等级也就永远按最低档给。这里按职务实权完整分档。
                    if (k == "post_taishi" || k == "post_taifu" || k == "post_taibao" ||
                        k == "post_zhongshu" || k == "post_menxia" || k == "post_shangshu" ||
                        k == "post_shoufu" || k == "post_yushi" || k == "post_dianqian" || k == "post_shumi")
                        best = Math.Max(best, 8);   // 枢密使与殿前同列：旧版漏档致枢密使赐装/官品按白身计
                    else if (k.StartsWith("post_daxue", StringComparison.Ordinal)) best = Math.Max(best, 7);
                    else if (k.StartsWith("bu_", StringComparison.Ordinal)) best = Math.Max(best, 7);
                    else if (k.StartsWith("buz_", StringComparison.Ordinal)) best = Math.Max(best, 6);
                    else if (k.StartsWith("post_taichang", StringComparison.Ordinal) ||
                             k.StartsWith("post_guanglu", StringComparison.Ordinal) ||
                             k.StartsWith("post_weiwei", StringComparison.Ordinal) ||
                             k.StartsWith("post_taipu", StringComparison.Ordinal) ||
                             k.StartsWith("post_dali", StringComparison.Ordinal) ||
                             k.StartsWith("post_honglu", StringComparison.Ordinal) ||
                             k.StartsWith("post_sinong", StringComparison.Ordinal) ||
                             k.StartsWith("post_taifusi", StringComparison.Ordinal) ||
                             k.StartsWith("post_zongzheng", StringComparison.Ordinal))
                        best = Math.Max(best, 6);
                    else if (k.StartsWith("post_jd", StringComparison.Ordinal)) best = Math.Max(best, 6);
                    else if (k.StartsWith("jx_", StringComparison.Ordinal)) best = Math.Max(best, 6);
                    else if (k.StartsWith("office_", StringComparison.Ordinal)) best = Math.Max(best, 5);
                }
                // 无具体职务者，按品级档位折算（郡守 4 / 县令 3 / 尚书档 7）
                if (best == 0)
                {
                    int o2;
                    if (int.TryParse(IA.GetMeta(h, "office2") ?? "", out o2))
                    {
                        if (o2 == 0) best = 8;
                        else if (o2 == 1) best = 7;
                        else if (o2 == 2) best = 4;
                        else if (o2 == 3) best = 3;
                    }
                }
                return best;
            }, 0);
        }

        internal static int RankGrade(Hero h)
        {
            return IARanks.LevelOf(h);
        }

        internal static int MeritGrade(Hero h)
        {
            return IARanks.LevelForMerit(IA.GetInt(h, "merit"));
        }

        internal static int JunGrade(Hero h)
        {
            return IAJunZhi.LevelOf(h);
        }

        /// <summary>原始品级（不 clamp 到 [1,8]）：无官无爵无功者按 0 计。</summary>
        private static int RawGradeOf(Hero h, string mode)
        {
            switch (mode)
            {
                case "office": return OfficeGrade(h);
                case "rank": return IARanks.LevelOf(h);
                case "merit": return IARanks.LevelForMerit(IA.GetInt(h, "merit"));
                case "junzhi": return IAJunZhi.LevelOf(h);
                default:
                    return Math.Max(Math.Max(OfficeGrade(h), IARanks.LevelOf(h)),
                                    Math.Max(IAJunZhi.LevelOf(h), IARanks.LevelForMerit(IA.GetInt(h, "merit"))));
            }
        }

        /// <summary>按某一类定品；max 取四类中最高者。</summary>
        internal static int GradeOf(Hero h, string mode)
        {
            return IA.Safe("IAEquip.GradeOf", () =>
            {
                if (h == null) return 1;
                int g = RawGradeOf(h, mode);
                if (g < 1) g = 1;
                if (g > MaxGrade) g = MaxGrade;
                return g;
            }, 1);
        }

        internal static string ModeName(string mode)
        {
            switch (mode)
            {
                case "office": return "官职";
                case "rank": return "爵位";
                case "merit": return "军功";
                case "junzhi": return "军职";
                default: return "综合（取最高）";
            }
        }

        // ------------------------------------------------------------------
        // 取物 / 着装
        // ------------------------------------------------------------------

        private static ItemObject Pick(List<ItemObject> pool, int grade, Hero h)
        {
            if (pool == null || pool.Count == 0) return null;
            double pct = (grade - 0.5) / MaxGrade;          // 1 品约 6%，8 品约 94%
            int idx = (int)(pct * pool.Count);
            // 同一档内按人物做点扰动，免得全军一个模子
            int jitter = 0;
            try { jitter = Math.Abs((h != null && h.StringId != null ? h.StringId.GetHashCode() : 0) % 3) - 1; } catch { }
            idx += jitter;
            if (idx < 0) idx = 0;
            if (idx >= pool.Count) idx = pool.Count - 1;
            return pool[idx];
        }

        private static void Set(Equipment eq, EquipmentIndex slot, ItemObject item)
        {
            if (eq == null || item == null) return;
            IA.Safe("IAEquip.Set", () => eq[slot] = new EquipmentElement(item));
        }

        /// <summary>给一名角色按品级换装（战阵装 + 常服）。</summary>
        internal static void Equip(Hero h, int grade)
        {
            IA.Safe("IAEquip.Equip", () =>
            {
                Pool p = P;
                if (h == null || p == null) return;
                if (grade < 1) grade = 1;
                if (grade > MaxGrade) grade = MaxGrade;

                Equipment be = h.BattleEquipment;
                if (be != null)
                {
                    bool twoHanded = false;
                    try { twoHanded = h.GetSkillValue(DefaultSkills.TwoHanded) > h.GetSkillValue(DefaultSkills.OneHanded) + 20; } catch { }

                    if (twoHanded && p.TwoHand.Count > 0)
                    {
                        Set(be, EquipmentIndex.Weapon0, Pick(p.TwoHand, grade, h));
                    }
                    else
                    {
                        Set(be, EquipmentIndex.Weapon0, Pick(p.OneHand, grade, h));
                        Set(be, EquipmentIndex.Weapon1, Pick(p.Shield, grade, h));
                    }
                    // 远程：弩手用弩，其余用弓
                    bool crossbow = false;
                    try { crossbow = h.GetSkillValue(DefaultSkills.Crossbow) > h.GetSkillValue(DefaultSkills.Bow) + 20; } catch { }
                    if (crossbow && p.Crossbow.Count > 0)
                    {
                        Set(be, EquipmentIndex.Weapon2, Pick(p.Crossbow, grade, h));
                        Set(be, EquipmentIndex.Weapon3, Pick(p.Bolts, grade, h));
                    }
                    else if (p.Bow.Count > 0)
                    {
                        Set(be, EquipmentIndex.Weapon2, Pick(p.Bow, grade, h));
                        Set(be, EquipmentIndex.Weapon3, Pick(p.Arrows, grade, h));
                    }

                    Set(be, EquipmentIndex.Head, Pick(p.Head, grade, h));
                    Set(be, EquipmentIndex.Body, Pick(p.Body, grade, h));
                    Set(be, EquipmentIndex.Leg, Pick(p.Leg, grade, h));
                    Set(be, EquipmentIndex.Gloves, Pick(p.Gloves, grade, h));
                    Set(be, EquipmentIndex.Cape, Pick(p.Cape, grade, h));
                    Set(be, EquipmentIndex.Horse, Pick(p.Horse, grade, h));
                    Set(be, EquipmentIndex.HorseHarness, Pick(p.Harness, grade, h));
                }

                // 常服：只选 IsCivilian 的衣物，免得进城/比武时被判违规着装
                Equipment ce = h.CivilianEquipment;
                if (ce != null)
                {
                    Set(ce, EquipmentIndex.Body, Pick(p.CivilBody, grade, h));
                    Set(ce, EquipmentIndex.Head, Pick(p.CivilHead, grade, h));
                    Set(ce, EquipmentIndex.Leg, Pick(p.CivilLeg, grade, h));
                    Set(ce, EquipmentIndex.Gloves, Pick(p.CivilGloves, grade, h));
                    Set(ce, EquipmentIndex.Cape, Pick(p.CivilCape, grade, h));
                }
            });
        }

        // ------------------------------------------------------------------
        // 颁赐
        // ------------------------------------------------------------------

        internal static List<Hero> Targets()
        {
            return IAPick.Cached("equip|targets", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return list;
                try
                {
                    // 皇帝本人不进一键颁赐名单（御体换装另有专钮，绝不混颁）
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                }
                catch { }
                return list;
            });
        }

        internal static int GrantAll(string mode)
        {
            return IA.Safe("IAEquip.GrantAll", () =>
            {
                int n = 0;
                foreach (Hero h in Targets())
                {
                    // 与菜单人数口径（CountByMode）一致：无品白身不参与「按品定装」，否则会被压低品换装。
                    if (RawGradeOf(h, mode) <= 0) continue;
                    IA.Safe("IAEquip.GrantOne", () =>
                    {
                        Equip(h, GradeOf(h, mode));
                        n++;
                    });
                }
                if (n > 0)
                {
                    IA.Notify("按" + ModeName(mode) + "颁赐装备：共 " + n + " 人受赐。");
                    IA.Log("Equip granted by " + mode + " to " + n + " heroes");
                }
                else IA.Notify("无可颁赐之人（需族中成年成员或伙伴）。");
                return n;
            }, 0);
        }

        // ------------------------------------------------------------------
        // 菜单
        // ------------------------------------------------------------------

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("IAEquip.Register", () =>
            {
                s.AddGameMenu("ia_equip", "颁赐装备 · 按品定装",
                    a => IAMenu.RefreshMenu("ia_equip"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_eq_status", () => StatusLine());
                s.AddGameMenuOption("ia_equip", "ia_eq_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("eq.noop", () => { }), false, 0, false, null);

                string[] modes = { "office", "rank", "merit", "junzhi", "max" };
                for (int i = 0; i < modes.Length; i++)
                {
                    string mode = modes[i];
                    string optId = "ia_eq_" + mode;
                    IAMenu.Text(optId, () =>
                        "按" + ModeName(mode) + "定装颁赐（" + CountByMode(mode) + " 人，各按本品）");
                    s.AddGameMenuOption("ia_equip", optId, " ",
                        IAMenu.Cond(() => Targets().Count > 0),
                        IAMenu.Act("eq.grant:" + mode, () => { GrantAll(mode); IAPick.Invalidate(); }), false, 1 + i, false, null);
                }

                IAMenu.Text("ia_eq_self", () =>
                {
                    Hero p = IA.Player;
                    int g = GradeOf(p, "max");
                    return "为朕换装（今 " + g + " 品：" + OfficeGrade(p) + " 官 / " +
                           IARanks.LevelOf(p) + " 爵 / " + IAJunZhi.LevelOf(p) + " 职）";
                });
                s.AddGameMenuOption("ia_equip", "ia_eq_self", " ",
                    IAMenu.Cond(() => IA.Player != null),
                    IAMenu.Act("eq.self", () => { Equip(IA.Player, GradeOf(IA.Player, "max")); IA.Notify("已为陛下换装。"); }),
                    false, 7, false, null);

                s.AddGameMenuOption("ia_equip", "ia_eq_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("eq.leave", () => IAMenu.Open("ia_rank")), false, 99, false, null);

                IA.Log("IAEquip menus registered: ia_equip");

                // 开场即建一次装备库并把家底写进日志：不必打开菜单也能核对是否取到物品
                IA.Safe("IAEquip.SelfTest", () =>
                {
                    string line = StatusLine();
                    Hero p = IA.Player;
                    string sample = "";
                    if (p != null) sample = " · 朕：官职品 " + OfficeGrade(p) + " 爵 " + IARanks.LevelOf(p) +
                                            " 职 " + IAJunZhi.LevelOf(p) + " → 综合 " + GradeOf(p, "max") + " 品";
                    IA.Log("SELFTEST equip: " + line + sample);
                });
            });
        }

        private static string StatusLine()
        {
            return IA.Safe("IAEquip.StatusLine", () =>
            {
                Pool p = P;
                if (p == null) return "装备库读取失败：详见 mod.log。";
                int n = Targets().Count;
                return "可颁赐 " + n + " 人 · 库中甲 " + p.Body.Count + " · 盔 " + p.Head.Count +
                       " · 刀剑 " + p.OneHand.Count + " · 弓弩 " + (p.Bow.Count + p.Crossbow.Count) + " 种";
            }, "");
        }

        private static int CountByMode(string mode)
        {
            return IA.Safe("IAEquip.CountByMode", () =>
            {
                int n = 0;
                foreach (Hero h in Targets()) if (RawGradeOf(h, mode) > 0) n++;   // 有品者才计，白身不计
                return n;
            }, 0);
        }
    }
}
