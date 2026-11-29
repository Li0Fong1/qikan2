using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 朝廷制度：三省六部、郡县、科举、内阁票拟、五等爵。
    ///
    /// 设计原则：
    ///   - 每个菜单行文字不超过一行（引擎的菜单选项不会换行，长句会被截断并压住下一行）；
    ///   - 所有任命状态挂在玩家百科元数据上，随存档保存；
    ///   - 每个回调都用 IA.Safe 包裹，异常只进日志，不进引擎。
    /// </summary>
    public class IAInstitutionBehavior : CampaignBehaviorBase
    {
        // ---------------- 三省 ----------------
        private static readonly string[] SSKeys = { "zhongshu", "menxia", "shangshu" };
        private static readonly string[] SSNames = { "中书令", "门下侍中", "尚书令" };
        private static readonly string[] SSDuty =
        {
            "草拟诏令，七日一议",
            "审议封驳，可驳失政",
            "统摄六部，部务增益",
        };

        // ---------------- 政令（中书草诏） ----------------
        private const int DecreeCount = 8;
        private static readonly string[] DecreeName =
        {
            "轻徭薄赋", "劝课农桑", "整军经武", "兴学重教",
            "清理刑狱", "通商惠工", "修缮城郭", "开仓赈济",
        };
        private static readonly string[] DecreeDesc =
        {
            "减税安民，民心大悦", "劝农桑，城邑繁荣", "整军伍，得兵补员", "兴学校，士人归心",
            "清刑狱，盗贼减少", "通商旅，岁入增加", "修城郭，防御更固", "赈饥民，流亡复业",
        };

        // ---------------- 科举 ----------------
        private const int KejuIntervalDays = 90;
        private const int XiangCost = 300;
        private const int HuiCost = 800;
        private const int DianCost = 1500;

        // ==================================================================
        // 事件
        // ==================================================================

        public override void RegisterEvents()
        {
            IA.Safe("RegisterEvents.Institution", () =>
            {
                CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
                CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
                CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, OnHeroKilled);
                IA.Log("IAInstitutionBehavior events registered.");
            });
        }

        public override void SyncData(IDataStore dataStore)
        {
            // 状态全部存在英雄百科元数据里，随存档序列化，无需额外字段。
        }

        // ==================================================================
        // 菜单注册
        // ==================================================================

        private void OnSessionLaunched(CampaignGameStarter s)
        {
            IA.Safe("Institution.RegisterMenus", () =>
            {
                // 地名宋化：全图城镇 / 城堡 / 村庄改为宋朝府州县名。
                IASongNames.Apply();

                // 人物宋化：全图英雄改汉名，家族改「X氏」（玩家自定名与本 Mod 生成的人不动）。
                IAHeroNames.Apply();

                // 装备库按当前 Mod 环境重建（换装 Mod 后重进即可刷新）
                IAEquip.Reset();

                // 进档先自愈一遍藩国：历史上建坏的家族（缺旗 / 缺族名 / 缺族长）
                // 会让「家族」界面在原生层直接崩溃，这里提前补齐。
                IA.Safe("Institution.RepairClans", () => IAClan.RepairAll());

                // 旧档遗留的明文元数据段在百科人物页可见（玩家看到的「乱码」）：一次性转成零宽编码。
                IA.Safe("Institution.MigrateMeta", () => IA.MigrateLegacyMeta());

                AddEntry(s, "town");
                AddEntry(s, "castle");
                AddEntry(s, "village");

                RegisterMain(s);
                RegisterSanSheng(s);
                RegisterPick(s);
                RegisterJunXian(s);
                RegisterKeju(s);
                RegisterNeige(s);
                RegisterNoble(s);

                IA.Safe("Institution.SelfTest", () =>
                {
                    IA.Log("SELFTEST institution: " + SSStatusLine());
                    IA.Log("SELFTEST junxian: 共 " + Commanderies().Count + " 郡 · 已任太守 " + AppointedCount());
                    IA.Log("SELFTEST keju: 进士 " + JinshiList().Count + " 人 · 下科 " + DaysToKeju() + " 日");
                    IA.Log("SELFTEST ranks: " + NobleSummary());
                    IA.Log("SELFTEST decree: " + DecreeLine());
                });
            });
        }

        private void AddEntry(CampaignGameStarter s, string menuId)
        {
            IA.Safe("Institution.AddEntry:" + menuId, () =>
            {
                if (s.GetPresumedGameMenu(menuId) == null) return;
                s.AddGameMenuOption(menuId, "ia_inst_entry", "朝廷制度",
                    IAMenu.Cond(() => IA.Player != null && IA.Player.Clan != null),
                    IAMenu.Act("Institution.open", () => IAMenu.Open("ia_inst")), false, 3, false, null);
            });
        }

        private void RegisterMain(CampaignGameStarter s)
        {
            s.AddGameMenu("ia_inst", "朝廷制度 · 三省六部 · 郡县 · 科举",
                a => IAMenu.RefreshMenu("ia_inst"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_inst_status", () => SSShortLine());
            s.AddGameMenuOption("ia_inst", "ia_inst_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("inst.noop", () => { }), false, 0, false, null);

            string[] keys = SSKeys;
            string[] names = SSNames;
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                string nm = names[i];
                string optId = "ia_inst_" + key;
                IAMenu.Text(optId, () =>
                {
                    Hero h = PostHolder(key);
                    return nm + "：" + (h != null ? IARanks.Name(h) : "缺") + " ｜ " + SSDuty[Array.IndexOf(SSKeys, key)];
                });
                s.AddGameMenuOption("ia_inst", optId, " ",
                    IAMenu.Cond(() => CanHoldOffice()),
                    IAMenu.Act("inst.pick:" + key, () =>
                    {
                        IA.SetMeta(IA.Player, "instpick_back", "ia_inst");
                        BeginPick(key);
                    }), false, 1 + i, false, null);
            }

            s.AddGameMenuOption("ia_inst", "ia_inst_decree", "中书诏草 · 御笔批红",
                IAMenu.Cond(() => true), IAMenu.Act("inst.decree", () => IAMenu.Open("ia_decree")), false, 5, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_six", "六部官署（吏户礼兵刑工）",
                IAMenu.Cond(() => true), IAMenu.Act("inst.six", () => IAMenu.Open("ia_six")), false, 6, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_jx", "郡县图籍",
                IAMenu.Cond(() => true), IAMenu.Act("inst.jx", () => IAMenu.Open("ia_jx")), false, 7, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_keju", "科举取士",
                IAMenu.Cond(() => true), IAMenu.Act("inst.keju", () => IAMenu.Open("ia_keju")), false, 8, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_neige", "内阁票拟",
                IAMenu.Cond(() => true), IAMenu.Act("inst.neige", () => IAMenu.Open("ia_neige")), false, 9, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_noble", "宋制爵位（开国男 … 亲王）",
                IAMenu.Cond(() => true), IAMenu.Act("inst.noble", () => IAMenu.Open("ia_noble")), false, 10, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_pol", "朝堂党争（党争 · 廷议 · 荐举）",
                IAMenu.Cond(() => true),
                IAMenu.Act("inst.pol", () => { IAPolitics.SetBack("ia_inst"); IAMenu.Open("ia_pol"); }), false, 11, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_army", "军府（兵权 · 领兵 · 随军参赞）",
                IAMenu.Cond(() => true), IAMenu.Act("inst.army", () => IAMenu.Open("ia_mil")), false, 12, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_leave", "退朝",
                IAMenu.Cond(() => true), IAMenu.Act("inst.leave", () => GameMenu.ExitToLast()), true, 99, false, null);
        }

        private void RegisterSanSheng(CampaignGameStarter s)
        {
            // 三省菜单并入主菜单，这里只处理「政令」子页。
            s.AddGameMenu("ia_decree", "中书草诏 · 御笔批红",
                a => IAMenu.RefreshMenu("ia_decree"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_dec_status", () => DecreeLine());
            s.AddGameMenuOption("ia_decree", "ia_dec_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("dec.noop", () => { }), false, 0, false, null);

            IAMenu.Text("ia_dec_ok", () => CurrentDecree() >= 0
                ? "批红：准奏施行「" + DecreeName[CurrentDecree()] + "」"
                : "批红：（今无待批之诏）");
            s.AddGameMenuOption("ia_decree", "ia_dec_ok", " ",
                IAMenu.Cond(() => CurrentDecree() >= 0),
                IAMenu.Act("dec.ok", () => ApproveDecree()), false, 1, false, null);

            IAMenu.Text("ia_dec_no", () => CurrentDecree() >= 0
                ? "封驳：门下驳回「" + DecreeName[CurrentDecree()] + "」"
                : "封驳：（无可驳之诏）");
            s.AddGameMenuOption("ia_decree", "ia_dec_no", " ",
                IAMenu.Cond(() => CurrentDecree() >= 0),
                IAMenu.Act("dec.no", () => RejectDecree()), false, 2, false, null);
            s.AddGameMenuOption("ia_decree", "ia_dec_draft", "命中书另拟一诏（100 金）",
                IAMenu.Cond(() => PostHolder("zhongshu") != null),
                IAMenu.Act("dec.draft", () => DraftDecree()), false, 3, false, null);
            s.AddGameMenuOption("ia_decree", "ia_dec_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("dec.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);
        }

        // ---------------- 通用人选页 ----------------

        private void RegisterPick(CampaignGameStarter s)
        {
            s.AddGameMenu("ia_inst_pick", "择人授职",
                a => IAMenu.RefreshMenu("ia_inst_pick"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_ip_scope", () =>
            {
                string scope = IAPick.GetScope("instpick");
                int total = PickList().Count;
                int page = IAPick.ClampPage(IAPick.GetPage("instpick"), total);
                return "范围 " + IAPick.ScopeLabel(scope) + "（点此切换） · 共 " + total +
                       " 人 · 第 " + (page + 1) + "/" + IAPick.PageCount(total) + " 页";
            });
            s.AddGameMenuOption("ia_inst_pick", "ia_ip_scope", " ",
                IAMenu.Cond(() => true),
                IAMenu.ActPage("ia_inst_pick", "ip.scope", () =>
                {
                    IAPick.SetScope("instpick", IAPick.NextScope(IAPick.GetScope("instpick")));
                    IAPick.SetPage("instpick", 0);
                    IAPick.Invalidate();
                }), false, 8, false, null);

            for (int i = 0; i < IAPick.PageSize; i++)
            {
                int idx = i;
                string optId = "ia_ip_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = PickList();
                    int page = IAPick.ClampPage(IAPick.GetPage("instpick"), list.Count);
                    int at = page * IAPick.PageSize + idx;
                    if (at >= list.Count) return "";
                    Hero h = list[at];
                    return IAPick.RelationTag(h, IA.Player) + "·" + IARanks.Name(h) +
                           " · " + IARanks.RankNameOf(h) + " · 才 " + PickScore(h);
                });
                s.AddGameMenuOption("ia_inst_pick", optId, " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = PickList();
                        int page = IAPick.ClampPage(IAPick.GetPage("instpick"), list.Count);
                        return page * IAPick.PageSize + idx < list.Count;
                    }),
                    IAMenu.Act("ip.take:" + i, () =>
                    {
                        List<Hero> list = PickList();
                        int page = IAPick.ClampPage(IAPick.GetPage("instpick"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at < list.Count) TakePick(list[at]);
                    }), false, i, false, null);
            }

            IAMenu.Text("ia_ip_prev", () =>
            {
                List<Hero> list = PickList();
                int page = IAPick.ClampPage(IAPick.GetPage("instpick"), list.Count);
                return "上一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
            });
            s.AddGameMenuOption("ia_inst_pick", "ia_ip_prev", " ",
                IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("instpick"), PickList().Count) > 0),
                IAMenu.ActPage("ia_inst_pick", "ip.prev", () =>
                {
                    int total = PickList().Count;
                    IAPick.SetPage("instpick", IAPick.ClampPage(IAPick.GetPage("instpick"), total) - 1);
                }), false, 9, false, null);

            IAMenu.Text("ia_ip_next", () =>
            {
                List<Hero> list = PickList();
                int page = IAPick.ClampPage(IAPick.GetPage("instpick"), list.Count);
                return "下一页（" + (page + 1) + "/" + IAPick.PageCount(list.Count) + "）";
            });
            s.AddGameMenuOption("ia_inst_pick", "ia_ip_next", " ",
                IAMenu.Cond(() =>
                {
                    List<Hero> list = PickList();
                    int page = IAPick.ClampPage(IAPick.GetPage("instpick"), list.Count);
                    return page + 1 < IAPick.PageCount(list.Count);
                }),
                IAMenu.ActPage("ia_inst_pick", "ip.next", () =>
                {
                    int total = PickList().Count;
                    IAPick.SetPage("instpick", IAPick.ClampPage(IAPick.GetPage("instpick"), total) + 1);
                }), false, 10, false, null);

            IAMenu.Text("ia_ip_hint", () => PickList().Count == 0
                ? "无人可择：先招揽伙伴、或让族人成年。"
                : "点人名即授职。");
            s.AddGameMenuOption("ia_inst_pick", "ia_ip_hint", " ",
                IAMenu.Cond(() => PickList().Count == 0),
                IAMenu.Act("ip.noop", () => { }), false, 20, false, null);

            s.AddGameMenuOption("ia_inst_pick", "ia_ip_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("ip.leave", () => IAMenu.Open(PickBackMenu())), false, 99, false, null);
        }

        // ---------------- 郡县 ----------------

        private void RegisterJunXian(CampaignGameStarter s)
        {
            s.AddGameMenu("ia_jx", "郡县图籍 · 守令牧民",
                a => IAMenu.RefreshMenu("ia_jx"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_jx_status", () =>
            {
                List<Settlement> list = Commanderies();
                int page = IAPick.ClampPage(IAPick.GetPage("jxpage"), list.Count);
                return "凡 " + list.Count + " 郡 · 第 " + (page + 1) + "/" + IAPick.PageCount(list.Count) + " 页";
            });
            s.AddGameMenuOption("ia_jx", "ia_jx_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("jx.noop", () => { }), false, 0, false, null);

            for (int i = 0; i < IAPick.PageSize; i++)
            {
                int idx = i;
                string optId = "ia_jx_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Settlement> list = Commanderies();
                    int page = IAPick.ClampPage(IAPick.GetPage("jxpage"), list.Count);
                    int at = page * IAPick.PageSize + idx;
                    if (at >= list.Count) return "";
                    return CommanderyLine(list[at]);
                });
                s.AddGameMenuOption("ia_jx", optId, " ",
                    IAMenu.Cond(() =>
                    {
                        List<Settlement> list = Commanderies();
                        int page = IAPick.ClampPage(IAPick.GetPage("jxpage"), list.Count);
                        return page * IAPick.PageSize + idx < list.Count;
                    }),
                    IAMenu.Act("jx.open:" + i, () =>
                    {
                        List<Settlement> list = Commanderies();
                        int page = IAPick.ClampPage(IAPick.GetPage("jxpage"), list.Count);
                        int at = page * IAPick.PageSize + idx;
                        if (at >= list.Count) return;
                        IA.SetMeta(IA.Player, "jxpick", list[at].StringId ?? "");
                        IAMenu.Open("ia_jx_one");
                    }), false, 1 + i, false, null);
            }

            s.AddGameMenuOption("ia_jx", "ia_jx_prev", "上一页",
                IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("jxpage"), Commanderies().Count) > 0),
                IAMenu.ActPage("ia_jx", "jx.prev", () =>
                {
                    int total = Commanderies().Count;
                    IAPick.SetPage("jxpage", IAPick.ClampPage(IAPick.GetPage("jxpage"), total) - 1);
                }), false, 9, false, null);
            s.AddGameMenuOption("ia_jx", "ia_jx_next", "下一页",
                IAMenu.Cond(() =>
                {
                    int total = Commanderies().Count;
                    int page = IAPick.ClampPage(IAPick.GetPage("jxpage"), total);
                    return page + 1 < IAPick.PageCount(total);
                }),
                IAMenu.ActPage("ia_jx", "jx.next", () =>
                {
                    int total = Commanderies().Count;
                    IAPick.SetPage("jxpage", IAPick.ClampPage(IAPick.GetPage("jxpage"), total) + 1);
                }), false, 10, false, null);
            s.AddGameMenuOption("ia_jx", "ia_jx_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("jx.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);

            // 单郡
            s.AddGameMenu("ia_jx_one", "郡治",
                a => IAMenu.RefreshMenu("ia_jx_one"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            IAMenu.Text("ia_jx1_status", () => JxOneLine());
            s.AddGameMenuOption("ia_jx_one", "ia_jx1_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("jx1.noop", () => { }), false, 0, false, null);

            s.AddGameMenuOption("ia_jx_one", "ia_jx1_appoint", "任命太守",
                IAMenu.Cond(() => JxTarget() != null),
                IAMenu.Act("jx1.appoint", () =>
                {
                    IA.SetMeta(IA.Player, "instpick_target", "junshou");
                    IA.SetMeta(IA.Player, "instpick_back", "ia_jx_one");
                    BeginPick("junshou");
                }), false, 1, false, null);
            s.AddGameMenuOption("ia_jx_one", "ia_jx1_tax", "征收本郡赋税",
                IAMenu.Cond(() => JxTarget() != null),
                IAMenu.Act("jx1.tax", () => CollectTax(JxTarget())), false, 2, false, null);
            s.AddGameMenuOption("ia_jx_one", "ia_jx1_work", "兴修水利（500 金）",
                IAMenu.Cond(() => JxTarget() != null),
                IAMenu.Act("jx1.work", () => BuildWaterworks(JxTarget())), false, 3, false, null);
            s.AddGameMenuOption("ia_jx_one", "ia_jx1_leave", "返回郡县图籍",
                IAMenu.Cond(() => true), IAMenu.Act("jx1.leave", () => IAMenu.Open("ia_jx")), false, 99, false, null);
        }

        // ---------------- 科举 ----------------

        private void RegisterKeju(CampaignGameStarter s)
        {
            s.AddGameMenu("ia_keju", "科举取士 · 乡试会试殿试",
                a => IAMenu.RefreshMenu("ia_keju"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_kj_status", () =>
            {
                int next = DaysToKeju();
                return "本届：" + KejuStageName() + " · " + (next <= 0 ? "已可开科" : next + " 日后开科") +
                       " · 进士 " + JinshiList().Count + " 人";
            });
            s.AddGameMenuOption("ia_keju", "ia_kj_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("kj.noop", () => { }), false, 0, false, null);

            s.AddGameMenuOption("ia_keju", "ia_kj_xiang", "乡试（300 金，取举人 4 名）",
                IAMenu.Cond(() => CanExam(XiangCost)),
                IAMenu.Act("kj.xiang", () => HoldExam(0)), false, 1, false, null);
            s.AddGameMenuOption("ia_keju", "ia_kj_hui", "会试（800 金，取贡士 2 名）",
                IAMenu.Cond(() => CanExam(HuiCost)),
                IAMenu.Act("kj.hui", () => HoldExam(1)), false, 2, false, null);
            s.AddGameMenuOption("ia_keju", "ia_kj_dian", "殿试（1500 金，钦点状元）",
                IAMenu.Cond(() => CanExam(DianCost)),
                IAMenu.Act("kj.dian", () => HoldExam(2)), false, 3, false, null);

            s.AddGameMenuOption("ia_keju", "ia_kj_list", "进士榜",
                IAMenu.Cond(() => true), IAMenu.Act("kj.list", () => { IAPick.SetPage("kjpage", 0); IAMenu.Open("ia_keju_list"); }), false, 4, false, null);
            s.AddGameMenuOption("ia_keju", "ia_kj_appoint", "授进士以官",
                IAMenu.Cond(() => JinshiList().Count > 0),
                IAMenu.Act("kj.appoint", () =>
                {
                    IA.SetMeta(IA.Player, "instpick_target", "jinshi");
                    IA.SetMeta(IA.Player, "instpick_back", "ia_keju");
                    BeginPick("jinshi");
                }), false, 5, false, null);
            s.AddGameMenuOption("ia_keju", "ia_kj_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("kj.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);

            s.AddGameMenu("ia_keju_list", "进士榜",
                a => IAMenu.RefreshMenu("ia_keju_list"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            for (int i = 0; i < IAPick.PageSize; i++)
            {
                int idx = i;
                string optId = "ia_kjl_" + i;
                IAMenu.Text(optId, () =>
                {
                    List<Hero> list = JinshiList();
                    int page = IAPick.ClampPage(IAPick.GetPage("kjpage"), list.Count);
                    int at = page * IAPick.PageSize + idx;
                    if (at >= list.Count) return "";
                    Hero h = list[at];
                    return (at + 1) + ". " + IARanks.Name(h) + " · 才学 " + IA.GetInt(h, "caixue") +
                           " · " + EdictOf(h);
                });
                s.AddGameMenuOption("ia_keju_list", optId, " ",
                    IAMenu.Cond(() =>
                    {
                        List<Hero> list = JinshiList();
                        int page = IAPick.ClampPage(IAPick.GetPage("kjpage"), list.Count);
                        return page * IAPick.PageSize + idx < list.Count;
                    }),
                    IAMenu.Act("kjl.noop:" + i, () => { }), false, i, false, null);
            }
            s.AddGameMenuOption("ia_keju_list", "ia_kjl_prev", "上一页",
                IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("kjpage"), JinshiList().Count) > 0),
                IAMenu.ActPage("ia_keju_list", "kjl.prev", () =>
                {
                    int total = JinshiList().Count;
                    IAPick.SetPage("kjpage", IAPick.ClampPage(IAPick.GetPage("kjpage"), total) - 1);
                }), false, 9, false, null);
            s.AddGameMenuOption("ia_keju_list", "ia_kjl_next", "下一页",
                IAMenu.Cond(() =>
                {
                    int total = JinshiList().Count;
                    int page = IAPick.ClampPage(IAPick.GetPage("kjpage"), total);
                    return page + 1 < IAPick.PageCount(total);
                }),
                IAMenu.ActPage("ia_keju_list", "kjl.next", () =>
                {
                    int total = JinshiList().Count;
                    IAPick.SetPage("kjpage", IAPick.ClampPage(IAPick.GetPage("kjpage"), total) + 1);
                }), false, 10, false, null);
            IAMenu.Text("ia_kjl_hint", () => JinshiList().Count == 0 ? "本科尚无中试者。" : "");
            s.AddGameMenuOption("ia_keju_list", "ia_kjl_hint", " ",
                IAMenu.Cond(() => JinshiList().Count == 0),
                IAMenu.Act("kjl.noop", () => { }), false, 20, false, null);
            s.AddGameMenuOption("ia_keju_list", "ia_kjl_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("kjl.leave", () => IAMenu.Open("ia_keju")), false, 99, false, null);
        }

        // ---------------- 内阁 ----------------

        private void RegisterNeige(CampaignGameStarter s)
        {
            s.AddGameMenu("ia_neige", "内阁 · 首辅票拟 · 御笔批红",
                a => IAMenu.RefreshMenu("ia_neige"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_ng_status", () =>
            {
                Hero h = PostHolder("shoufu");
                return "内阁首辅：" + (h != null ? IARanks.Name(h) : "缺") + " ｜ 票拟 " + DraftCount() + " 条待批";
            });
            s.AddGameMenuOption("ia_neige", "ia_ng_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("ng.noop", () => { }), false, 0, false, null);

            s.AddGameMenuOption("ia_neige", "ia_ng_shoufu", "拜内阁首辅",
                IAMenu.Cond(() => CanHoldOffice()),
                IAMenu.Act("ng.shoufu", () =>
                {
                    IA.SetMeta(IA.Player, "instpick_target", "shoufu");
                    IA.SetMeta(IA.Player, "instpick_back", "ia_neige");
                    BeginPick("shoufu");
                }), false, 1, false, null);

            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                string optId = "ia_ng_d" + i;
                IAMenu.Text(optId, () =>
                {
                    int d = DraftAt(idx);
                    if (d < 0) return "";
                    return "票拟" + (idx + 1) + "：" + DecreeName[d] + " —— " + DecreeDesc[d];
                });
                s.AddGameMenuOption("ia_neige", optId, " ",
                    IAMenu.Cond(() => DraftAt(idx) >= 0),
                    IAMenu.Act("ng.draft:" + i, () => ApproveDraft(idx)), false, 2 + i, false, null);
            }

            IAMenu.Text("ia_ng_draft", () => "命内阁拟票（200 金）");
            s.AddGameMenuOption("ia_neige", "ia_ng_draft", " ",
                IAMenu.Cond(() => PostHolder("shoufu") != null && DraftCount() < 3),
                IAMenu.Act("ng.draftnew", () => MakeDrafts()), false, 6, false, null);
            s.AddGameMenuOption("ia_neige", "ia_ng_clear", "留中不发（清空票拟）",
                IAMenu.Cond(() => DraftCount() > 0),
                IAMenu.Act("ng.clear", () => ClearDrafts()), false, 7, false, null);
            s.AddGameMenuOption("ia_neige", "ia_ng_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("ng.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);
        }

        // ---------------- 五等爵 ----------------

        private void RegisterNoble(CampaignGameStarter s)
        {
            s.AddGameMenu("ia_noble", "宋制爵位 · 开国男至亲王",
                a => IAMenu.RefreshMenu("ia_noble"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

            IAMenu.Text("ia_nb_status", () => NobleSummary());
            s.AddGameMenuOption("ia_noble", "ia_nb_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("nb.noop", () => { }), false, 0, false, null);

            for (int lv = 1; lv <= IARanks.MaxLevel; lv++)
            {
                int level = lv;
                string optId = "ia_nb_lv" + lv;
                IAMenu.Text(optId, () => "封「" + IARanks.Names[level] + "」· 军功 " + IARanks.Thresholds[level] +
                                        " · " + IARanks.Privilege[level]);
                s.AddGameMenuOption("ia_noble", optId, " ",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("nb.pick:" + lv, () =>
                    {
                        IA.SetMeta(IA.Player, "instpick_target", "ennoble:" + level);
                        IA.SetMeta(IA.Player, "instpick_back", "ia_noble");
                        BeginPick("ennoble:" + level);
                    }), false, lv, false, null);
            }

            s.AddGameMenuOption("ia_noble", "ia_nb_pay", "发放本年爵俸",
                IAMenu.Cond(() => true), IAMenu.Act("nb.pay", () => IARanks.PayStipends()), false, 12, false, null);
            s.AddGameMenuOption("ia_noble", "ia_nb_leave", "返回上一步",
                IAMenu.Cond(() => true), IAMenu.Act("nb.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);
        }

        // ==================================================================
        // 三省 / 政令逻辑
        // ==================================================================

        /// <summary>尚书令在任 → 六部实效 ×1.5；朋党专权 / 皇权威望再作修正。</summary>
        internal static float SixBuMultiplier()
        {
            return IA.Safe("Inst.SixBuMultiplier", () =>
            {
                float m = PostHolder("shangshu") != null ? 1.5f : 1f;
                m *= IAPolitics.CabinetMultiplier();
                return m;
            }, 1f);
        }

        /// <summary>诏令名（供政治系统组议案文字）。</summary>
        internal static string DecreeNameOf(int idx)
        {
            return (idx >= 0 && idx < DecreeName.Length) ? DecreeName[idx] : "政令";
        }

        private static Hero PostHolder(string key)
        {
            return IA.Safe("Inst.PostHolder", () =>
            {
                Hero p = IA.Player;
                if (p == null) return null;
                string id = IA.GetMeta(p, "post_" + key);
                if (string.IsNullOrEmpty(id)) return null;
                Hero h = Hero.Find(id);
                return IA.IsAliveAndActive(h) ? h : null;
            }, null);
        }

        private static string PostName(string key)
        {
            int i = Array.IndexOf(SSKeys, key);
            if (i >= 0) return SSNames[i];
            if (key == "shoufu") return "内阁首辅";
            return "官职";
        }

        private static bool CanHoldOffice()
        {
            return IA.Safe("Inst.CanHoldOffice", () => IA.Player != null && IA.Player.Clan != null, false);
        }

        private static string SSShortLine()
        {
            return IA.Safe("Inst.SSShortLine", () =>
            {
                int have = 0;
                foreach (string k in SSKeys) if (PostHolder(k) != null) have++;
                return "三省 " + have + "/3 在任 ｜ 中书出诏、门下封驳、尚书统部";
            }, "");
        }

        private static string SSStatusLine()
        {
            var parts = new List<string>();
            foreach (string k in SSKeys)
            {
                Hero h = PostHolder(k);
                parts.Add(PostName(k) + "=" + (h != null ? IARanks.Name(h) : "缺"));
            }
            return string.Join(" · ", parts.ToArray());
        }

        private static int CurrentDecree()
        {
            return IA.Safe("Inst.CurrentDecree", () =>
            {
                Hero p = IA.Player;
                if (p == null) return -1;
                int v = IA.GetInt(p, "decree", -1);
                return (v >= 0 && v < DecreeCount) ? v : -1;
            }, -1);
        }

        private static int DecreeDay()
        {
            return IA.GetInt(IA.Player, "decree_day");
        }

        private static string DecreeLine()
        {
            int d = CurrentDecree();
            if (d < 0) return "中书无待批之诏。";
            return "待批：" + DecreeName[d] + " —— " + DecreeDesc[d];
        }

        internal static void DraftDecree()
        {
            IA.Safe("Inst.DraftDecree", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (PostHolder("zhongshu") == null) { IA.Notify("中书令空缺，无人草诏。"); return; }
                if (p.Gold < 100) { IA.Notify("国库不足 100 金。"); return; }
                p.ChangeHeroGold(-100);
                int d = MBRandom.RandomInt(DecreeCount);
                IA.SetInt(p, "decree", d);
                IA.SetInt(p, "decree_day", IATick.Today);
                IA.Notify("中书拟诏：" + DecreeName[d] + "。请御笔批红。");
                IA.Log("Decree drafted: " + DecreeName[d]);
            });
        }

        internal static void ApproveDecree()
        {
            IA.Safe("Inst.ApproveDecree", () =>
            {
                Hero p = IA.Player;
                int d = CurrentDecree();
                if (p == null || d < 0) return;

                float mult = 1f;
                if (PostHolder("zhongshu") != null) mult += 0.5f;      // 中书令在任，诏令更周详
                if (PostHolder("menxia") != null) mult += 0.3f;        // 门下审议，去其弊病
                ApplyDecree(d, mult);
                IAPolitics.OnDecree(d);

                IA.SetInt(p, "decree", -1);
                IA.Notify("准奏：" + DecreeName[d] + "（增益 ×" + mult.ToString("0.0") + "）");
                IA.Log("Decree approved: " + DecreeName[d] + " mult=" + mult);
            });
        }

        internal static void RejectDecree()
        {
            IA.Safe("Inst.RejectDecree", () =>
            {
                Hero p = IA.Player;
                int d = CurrentDecree();
                if (p == null || d < 0) return;
                Hero sx = PostHolder("menxia");
                if (sx != null) sx.AddPower(3f);
                IA.SetInt(p, "decree", -1);
                IA.Notify("门下封驳：" + DecreeName[d] + " 留中不发。");
            });
        }

        internal static void ApplyDecree(int d, float mult)
        {
            Hero p = IA.Player;
            if (p == null) return;
            switch (d)
            {
                case 0: // 轻徭薄赋
                    foreach (Settlement st in OwnedForts())
                        IA.Safe("dec.tax", () => ChangeRelationAction.ApplyPlayerRelation(st.Owner, 2, true, true));
                    break;
                case 1: // 劝课农桑
                    foreach (Settlement st in OwnedForts())
                        IA.Safe("dec.farm", () => { if (st.Town != null) st.Town.Prosperity += 40f * mult; });
                    break;
                case 2: // 整军经武
                    IA.Safe("dec.army", () =>
                    {
                        if (p.PartyBelongedTo != null && p.Clan != null && p.Clan.BasicTroop != null)
                            p.PartyBelongedTo.AddElementToMemberRoster(p.Clan.BasicTroop, (int)(8 * mult), false);
                    });
                    break;
                case 3: // 兴学重教
                    foreach (Hero h in NobleHoldersSafe())
                        IA.Safe("dec.school", () => IA.SetInt(h, "gov", IA.GetInt(h, "gov") + (int)(2 * mult)));
                    break;
                case 4: // 清理刑狱
                    IA.Safe("dec.jail", () =>
                    {
                        foreach (Settlement st in OwnedForts())
                            if (st.Town != null) st.Town.Loyalty += 3f * mult;
                    });
                    break;
                case 5: // 通商惠工
                    IA.Safe("dec.trade", () => p.ChangeHeroGold((int)(600 * mult)));
                    break;
                case 6: // 修缮城郭
                    IA.Safe("dec.wall", () =>
                    {
                        foreach (Settlement st in OwnedForts())
                            if (st.IsFortification) st.Militia += 30f * mult;
                    });
                    break;
                case 7: // 开仓赈济
                    IA.Safe("dec.food", () =>
                    {
                        int cost = Math.Min(p.Gold, (int)(300 * mult));
                        p.ChangeHeroGold(-cost);
                        foreach (Settlement st in OwnedForts())
                            if (st.Town != null) st.Town.Prosperity += 20f * mult;
                    });
                    break;
            }
        }

        // ==================================================================
        // 内阁票拟
        // ==================================================================

        internal static int DraftCount()
        {
            return IA.Safe("Inst.DraftCount", () =>
            {
                Hero p = IA.Player;
                if (p == null) return 0;
                int n = 0;
                for (int i = 0; i < 3; i++) if (DraftAt(i) >= 0) n++;
                return n;
            }, 0);
        }

        internal static int DraftAt(int idx)
        {
            return IA.Safe("Inst.DraftAt", () =>
            {
                Hero p = IA.Player;
                if (p == null) return -1;
                int v = IA.GetInt(p, "draft" + idx, -1);
                return (v >= 0 && v < DecreeCount) ? v : -1;
            }, -1);
        }

        internal static void MakeDrafts()
        {
            IA.Safe("Inst.MakeDrafts", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (PostHolder("shoufu") == null) { IA.Notify("未拜首辅，内阁无从票拟。"); return; }
                if (p.Gold < 200) { IA.Notify("国库不足 200 金。"); return; }
                p.ChangeHeroGold(-200);
                for (int i = 0; i < 3; i++) IA.SetInt(p, "draft" + i, MBRandom.RandomInt(DecreeCount));
                IA.Notify("内阁票拟三条，恭候圣裁。");
                IA.Log("Cabinet drafts ready");
            });
        }

        internal static void ClearDrafts()
        {
            IA.Safe("Inst.ClearDrafts", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                for (int i = 0; i < 3; i++) IA.SetInt(p, "draft" + i, -1);
                IA.Notify("票拟留中不发。");
            });
        }

        internal static void ApproveDraft(int idx)
        {
            IA.Safe("Inst.ApproveDraft", () =>
            {
                Hero p = IA.Player;
                int d = DraftAt(idx);
                if (p == null || d < 0) return;
                ApplyDecree(d, 1.2f);
                IAPolitics.OnDecree(d);
                IA.SetInt(p, "draft" + idx, -1);
                IA.Notify("批红：" + DecreeName[d] + " 依议施行。");
            });
        }

        // ==================================================================
        // 郡县
        // ==================================================================

        private static List<Settlement> _jxCache;
        private static DateTime _jxAt = DateTime.MinValue;

        internal static List<Settlement> Commanderies()
        {
            // IAPick.Cached 只缓存 Hero，这里自己缓存一版 Settlement（0.8 秒）。
            DateTime now = DateTime.UtcNow;
            if (_jxCache != null && (now - _jxAt).TotalMilliseconds < 800) return _jxCache;

            var list = new List<Settlement>();
            IA.Safe("Inst.Commanderies", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null || p.Clan.Kingdom == null) return;
                foreach (Settlement st in Settlement.All)
                {
                    if (st == null || !st.IsFortification) continue;
                    if (st.OwnerClan == null) continue;
                    if (st.OwnerClan != p.Clan && st.OwnerClan.Kingdom != p.Clan.Kingdom) continue;
                    list.Add(st);
                }
                list.Sort((a, b) => string.CompareOrdinal(a.Name != null ? a.Name.ToString() : "",
                                                          b.Name != null ? b.Name.ToString() : ""));
            });

            _jxCache = list;
            _jxAt = now;
            return list;
        }

        internal static void InvalidateJx()
        {
            _jxCache = null;
            _jxAt = DateTime.MinValue;
        }

        private static List<Settlement> OwnedForts()
        {
            return Commanderies();
        }

        internal static int AppointedCount()
        {
            int n = 0;
            foreach (Settlement st in Commanderies())
                if (Governor(st) != null) n++;
            return n;
        }

        internal static string CommanderyName(Settlement st)
        {
            string nm = IA.Safe("Inst.CmdName", () => st != null && st.Name != null ? st.Name.ToString() : "", "");
            string[] tails = { "府", "州", "军", "堡", "关", "城", "县" };
            foreach (string t in tails)
                if (nm.EndsWith(t, StringComparison.Ordinal) && nm.Length > 1)
                { nm = nm.Substring(0, nm.Length - t.Length); break; }
            return nm + "郡";
        }

        internal static Hero Governor(Settlement st)
        {
            return IA.Safe("Inst.Governor", () =>
            {
                Hero p = IA.Player;
                if (p == null || st == null) return null;
                string id = IA.GetMeta(p, "jx_" + (st.StringId ?? ""));
                if (string.IsNullOrEmpty(id)) return null;
                Hero h = Hero.Find(id);
                return IA.IsAliveAndActive(h) ? h : null;
            }, null);
        }

        private static int VillageCount(Settlement st)
        {
            return IA.Safe("Inst.VillageCount", () => st != null && st.BoundVillages != null ? st.BoundVillages.Count : 0, 0);
        }

        private static int TaxOf(Settlement st)
        {
            return IA.Safe("Inst.TaxOf", () =>
            {
                if (st == null) return 0;
                float pros = st.Town != null ? st.Town.Prosperity : 300f;
                Hero g = Governor(st);
                float bonus = 1f;
                if (g != null) bonus += g.GetSkillValue(DefaultSkills.Steward) / 200f;
                return (int)(pros * 0.5f * bonus) + VillageCount(st) * 15;
            }, 0);
        }

        internal static string CommanderyLine(Settlement st)
        {
            return IA.Safe("Inst.CommanderyLine", () =>
            {
                Hero g = Governor(st);
                return CommanderyName(st) + " · " + (st.Name != null ? st.Name.ToString() : "") +
                       " · 属县 " + VillageCount(st) +
                       " · 守 " + (g != null ? IARanks.Name(g) : "缺") +
                       " · 岁入 " + TaxOf(st);
            }, "");
        }

        private static Settlement JxTarget()
        {
            return IA.Safe("Inst.JxTarget", () =>
            {
                Hero p = IA.Player;
                if (p == null) return null;
                string id = IA.GetMeta(p, "jxpick");
                if (string.IsNullOrEmpty(id)) return null;
                foreach (Settlement st in Commanderies())
                    if (st.StringId == id) return st;
                return null;
            }, null);
        }

        private static string JxOneLine()
        {
            Settlement st = JxTarget();
            if (st == null) return "郡治已失。";
            Hero g = Governor(st);
            string pros = IA.Safe("Inst.pros", () => st.Town != null ? ((int)st.Town.Prosperity).ToString() : "-", "-");
            return CommanderyName(st) + " ｜ 太守 " + (g != null ? IARanks.Name(g) : "缺") +
                   " ｜ 繁荣 " + pros + " ｜ 属县 " + VillageCount(st) + " ｜ 岁入 " + TaxOf(st);
        }

        internal static void CollectTax(Settlement st)
        {
            IA.Safe("Inst.CollectTax", () =>
            {
                Hero p = IA.Player;
                if (p == null || st == null) return;
                int day = IATick.Today;
                int last = IA.GetInt(p, "jxtax_" + (st.StringId ?? ""), -99);
                if (day - last < 30)
                {
                    IA.Notify("本郡距上次征赋不足一月（" + (30 - (day - last)) + " 日）。");
                    return;
                }
                int tax = TaxOf(st);
                p.ChangeHeroGold(tax);
                IA.SetInt(p, "jxtax_" + (st.StringId ?? ""), day);
                IA.Notify(CommanderyName(st) + " 输赋 " + tax + " 金入库。");
                IA.Log("Tax collected " + CommanderyName(st) + " = " + tax);
            });
        }

        internal static void BuildWaterworks(Settlement st)
        {
            IA.Safe("Inst.BuildWaterworks", () =>
            {
                Hero p = IA.Player;
                if (p == null || st == null) return;
                if (p.Gold < 500) { IA.Notify("国库不足 500 金。"); return; }
                p.ChangeHeroGold(-500);
                if (st.Town != null) st.Town.Prosperity += 60f;
                if (st.Town != null) st.Town.Loyalty += 2f;
                IA.Notify(CommanderyName(st) + " 兴修水利，田畴沃衍。");
            });
        }

        // ==================================================================
        // 科举
        // ==================================================================

        private static int KejuNextDay()
        {
            return IA.GetInt(IA.Player, "keju_next");
        }

        internal static int DaysToKeju()
        {
            return Math.Max(0, KejuNextDay() - IATick.Today);
        }

        private static string KejuStageName()
        {
            int stage = IA.GetInt(IA.Player, "keju_stage");
            if (stage <= 0) return "乡试";
            if (stage == 1) return "会试";
            return "殿试";
        }

        private static bool CanExam(int cost)
        {
            return IA.Safe("Inst.CanExam", () =>
            {
                Hero p = IA.Player;
                if (p == null) return false;
                if (p.Gold < cost) return false;
                int stage = IA.GetInt(p, "keju_stage");
                if (cost == HuiCost) return stage >= 1;
                if (cost == DianCost) return stage >= 2;
                return true;
            }, false);
        }

        internal static List<Hero> JinshiList()
        {
            return IAPick.Cached("keju|list", () =>
            {
                var list = new List<Hero>();
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || !IA.IsAliveAndActive(h)) continue;
                        if (!IA.HasFlag(h, "jinshi")) continue;
                        list.Add(h);
                    }
                }
                catch (Exception ex) { IA.LogException("Inst.JinshiList", ex); }
                list.Sort((a, b) => IA.GetInt(b, "caixue").CompareTo(IA.GetInt(a, "caixue")));
                return list;
            });
        }

        private static string EdictOf(Hero h)
        {
            string r = IA.GetMeta(h, "keju_rank");
            if (string.IsNullOrEmpty(r)) return "进士";
            return r;
        }

        internal static void HoldExam(int stage)
        {
            IA.Safe("Inst.HoldExam", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;

                int cost = stage == 0 ? XiangCost : (stage == 1 ? HuiCost : DianCost);
                if (p.Gold < cost) { IA.Notify("国库不足 " + cost + " 金。"); return; }
                if (stage == 1 && IA.GetInt(p, "keju_stage") < 1) { IA.Notify("须先开乡试。"); return; }
                if (stage == 2 && IA.GetInt(p, "keju_stage") < 2) { IA.Notify("须先开会试。"); return; }

                p.ChangeHeroGold(-cost);
                int take = stage == 0 ? 4 : (stage == 1 ? 2 : 3);
                var made = new List<Hero>();
                for (int i = 0; i < take; i++)
                {
                    Hero h = CreateScholar(stage, i);
                    if (h != null) made.Add(h);
                }

                IA.SetInt(p, "keju_stage", stage + 1);
                if (stage >= 2) { IA.SetInt(p, "keju_next", IATick.Today + KejuIntervalDays); IA.SetInt(p, "keju_stage", 0); }

                if (made.Count == 0) { IA.Notify("科场舞弊，无人中试。"); return; }
                string head = made[0] != null ? IARanks.Name(made[0]) : "";
                string title = stage == 0 ? "乡试" : (stage == 1 ? "会试" : "殿试");
                IA.Notify(title + "放榜：取 " + made.Count + " 人，榜首 " + head + "。");
                IA.Log("Keju " + title + ": " + made.Count + " passed, top=" + head);
                IAPolitics.OnExamHeld();
                IAPick.Invalidate();
            });
        }

        private static Hero CreateScholar(int stage, int idx)
        {
            return IA.Safe("Inst.CreateScholar", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return null;
                CharacterObject template = null;
                try { template = CharacterObject.CreateFrom(p.Clan.BasicTroop, null); } catch { }
                if (template == null) return null;

                string id = "ia_jinshi_" + IATick.Today + "_" + stage + "_" + idx + "_" + MBRandom.RandomInt(9999);
                Hero hero = null;
                bool ok = false;
                try { ok = HeroCreator.CreateBasicHero(id, template, out hero, true); } catch { ok = false; }
                if (!ok || hero == null) return null;

                string full = IA.RandomChineseName();
                try { hero.SetName(new TextObject(full), new TextObject(full.Substring(0, 1))); } catch { }
                try { hero.Clan = p.Clan; } catch { }
                try { hero.SetNewOccupation(Occupation.Lord); } catch { }

                int caixue = 55 + MBRandom.RandomInt(40) + stage * 8;
                IA.SetInt(hero, "caixue", caixue);
                IA.SetFlag(hero, "jinshi", true);
                IA.SetInt(hero, "merit", 30);

                string rank = "进士";
                if (stage == 2)
                {
                    if (idx == 0) rank = "状元";
                    else if (idx == 1) rank = "榜眼";
                    else rank = "探花";
                }
                else if (stage == 1) rank = "贡士";
                else rank = "举人";
                IA.SetMeta(hero, "keju_rank", rank);

                try { hero.SetSkillValue(DefaultSkills.Charm, Math.Min(100, caixue + 10)); } catch { }
                try { hero.SetSkillValue(DefaultSkills.Steward, Math.Min(100, caixue)); } catch { }
                try { hero.SetSkillValue(DefaultSkills.Trade, Math.Min(100, caixue - 10)); } catch { }
                return hero;
            }, null);
        }

        // ==================================================================
        // 人选页逻辑
        // ==================================================================

        private static string PickTarget()
        {
            Hero p = IA.Player;
            if (p == null) return "";
            return IA.GetMeta(p, "instpick_target") ?? "";
        }

        private static string PickBackMenu()
        {
            Hero p = IA.Player;
            string v = p != null ? IA.GetMeta(p, "instpick_back") : null;
            return string.IsNullOrEmpty(v) ? "ia_inst" : v;
        }

        internal static void BeginPick(string target)
        {
            IA.Safe("Inst.BeginPick", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                IA.SetMeta(p, "instpick_target", target);
                IAPick.SetPage("instpick", 0);
                IAPick.Invalidate();
                IAMenu.Open("ia_inst_pick");
            });
        }

        private static int PickScore(Hero h)
        {
            return IA.Safe("Inst.PickScore", () =>
            {
                if (h == null) return 0;
                int s = h.GetSkillValue(DefaultSkills.Charm) + h.GetSkillValue(DefaultSkills.Steward) +
                        h.GetSkillValue(DefaultSkills.Tactics) / 2;
                s += IA.GetInt(h, "caixue") / 2;
                s += IA.GetInt(h, "gov") * 3;
                s += IARanks.LevelOf(h) * 12;
                return s;
            }, 0);
        }

        private static List<Hero> PickList()
        {
            string target = PickTarget();
            string scope = IAPick.GetScope("instpick");
            return IAPick.Cached("inst|" + target + "|" + scope, () =>
            {
                var pool = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return pool;

                if (target == "jinshi")
                {
                    foreach (Hero h in JinshiList()) pool.Add(h);
                }
                else
                {
                    foreach (Hero h in CandidatePool(p))
                        pool.Add(h);
                }
                pool.Sort((a, b) => PickScore(b).CompareTo(PickScore(a)));
                return IAPick.Filter(pool, scope, p);
            });
        }

        private static List<Hero> CandidatePool(Hero p)
        {
            var list = new List<Hero>();
            try
            {
                if (p.Clan != null)
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                }
                if (p.Clan != null && p.Clan.Kingdom != null)
                {
                    foreach (Clan c in p.Clan.Kingdom.Clans)
                    {
                        if (c == null) continue;
                        foreach (Hero h in c.Heroes)
                            if (IA.IsAliveAndActive(h) && h != p && h.Age >= 16f && !list.Contains(h)) list.Add(h);
                    }
                }
            }
            catch (Exception ex) { IA.LogException("Inst.CandidatePool", ex); }
            return list;
        }

        private static List<Hero> NobleHoldersSafe()
        {
            return IARanks.NobleHolders(IA.Player);
        }

        private static void TakePick(Hero h)
        {
            IA.Safe("Inst.TakePick", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                string target = PickTarget();

                if (target.StartsWith("ennoble:", StringComparison.Ordinal))
                {
                    int lv;
                    int.TryParse(target.Substring(8), out lv);
                    IARanks.Ennoble(h, lv);
                    IAPick.Invalidate();
                    return;
                }

                if (target == "jinshi")
                {
                    string post = BestVacantPost();
                    IA.SetFlag(h, "jinshi", false);
                    IA.SetMeta(h, "office2", post);
                    IA.SetMeta(p, "post_" + post, h.StringId ?? "");
                    IA.Notify("授 " + IARanks.Name(h) + " 为" + PostName(post) + "。");
                    IA.Log("Jinshi appointed " + IARanks.Name(h) + " -> " + post);
                    IAPolitics.OnAppointed(h);
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                // 三省 / 首辅 / 太守
                if (target == "junshou")
                {
                    Settlement st = JxTarget();
                    if (st == null) return;
                    IA.SetMeta(p, "jx_" + (st.StringId ?? ""), h.StringId ?? "");
                    IA.Notify("除授 " + IARanks.Name(h) + " 为" + CommanderyName(st) + "太守。");
                    IA.Log("Governor " + CommanderyName(st) + " = " + IARanks.Name(h));
                }
                else
                {
                    IA.SetMeta(p, "post_" + target, h.StringId ?? "");
                    IA.Notify("诏拜 " + IARanks.Name(h) + " 为" + PostName(target) + "。");
                    IA.Log("Post " + target + " = " + IARanks.Name(h));
                }
                IAPolitics.OnAppointed(h);
                IAPick.Invalidate();
                IAMenu.Open(PickBackMenu());
            });
        }

        private static string BestVacantPost()
        {
            // 先补三省，再补六部，最后给个「待诏」。
            foreach (string k in SSKeys)
                if (PostHolder(k) == null) return k;
            if (PostHolder("shoufu") == null) return "shoufu";
            string[] bu = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };
            foreach (string k in bu)
                if (string.IsNullOrEmpty(IA.GetMeta(IA.Player, "bu_" + k))) return k;
            return "daizhao";
        }

        // ==================================================================
        // 每日结算
        // ==================================================================

        private void OnDailyTick()
        {
            IA.Safe("Institution.OnDailyTick", () =>
            {
                if (!IATick.OncePerDay("inst.daily")) return;
                Hero p = IA.Player;
                if (p == null) return;

                // 爵俸
                IARanks.PayStipends();

                // 中书每七日自动草诏一道（免费）
                if (IATick.Today % 7 == 0 && CurrentDecree() < 0 && PostHolder("zhongshu") != null)
                {
                    int d = MBRandom.RandomInt(DecreeCount);
                    IA.SetInt(p, "decree", d);
                    IA.SetInt(p, "decree_day", IATick.Today);
                    IA.Notify("中书进呈诏草：" + DecreeName[d] + "，恭候批红。");
                }

                // 郡守政绩：每七日按治理成效涨政绩
                if (IATick.Today % 7 == 0)
                {
                    foreach (Settlement st in Commanderies())
                    {
                        Hero g = Governor(st);
                        if (g == null) continue;
                        IA.SetInt(g, "gov", IA.GetInt(g, "gov") + 1);
                        if (st.Town != null) st.Town.Prosperity += 3f;
                    }
                }
            });
        }

        private void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail, bool showNotification)
        {
            IA.Safe("Institution.OnHeroKilled", () =>
            {
                if (victim == null) return;
                IARanks.Inherit(victim);
            });
        }

        // ==================================================================
        // 文本
        // ==================================================================

        internal static string NobleSummary()
        {
            return IA.Safe("Inst.NobleSummary", () =>
            {
                var list = IARanks.NobleHolders(IA.Player);
                var counts = new int[IARanks.MaxLevel + 1];
                foreach (Hero x in list)
                {
                    int lv = IARanks.LevelOf(x);
                    if (lv >= 0 && lv <= IARanks.MaxLevel) counts[lv]++;
                }
                string s = "";
                for (int i = IARanks.MaxLevel; i >= 1; i--)
                    if (counts[i] > 0) s += IARanks.Names[i] + " " + counts[i] + " · ";
                return s.Length == 0 ? "朝中尚无封爵（军职计功，功到自封）" : s.TrimEnd(' ', '·');
            }, "");
        }
    }
}
