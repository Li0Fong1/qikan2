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
        internal static readonly string[] SSKeys = { "zhongshu", "menxia", "shangshu" };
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
                IASanGong.RegisterMenus(s);
                IAKaoCheng.RegisterMenus(s);
                IAJinyiwei.RegisterMenus(s);
                IAJail.Register(s);

                IA.Safe("Institution.SelfTest", () =>
                {
                    IA.Log("SELFTEST institution: " + SSStatusLine());
                    IA.Log("SELFTEST junxian: 共 " + Commanderies().Count + " 郡 · 已任太守 " + AppointedCount());
                    IA.Log("SELFTEST keju: 进士 " + JinshiList().Count + " 人 · 下科 " + DaysToKeju() + " 日");
                    IA.Log("SELFTEST ranks: " + NobleSummary());
                    IA.Log("SELFTEST decree: " + DecreeLine());
                    IA.Log("SELFTEST sangong: 三师 " + IASanGong.GongCount() + "/3 · 九卿 " + IASanGong.QingCount() + "/9");
                    int jdN = 0; for (int i = 0; i < 3; i++) if (IAKaoCheng.JdHolder(i) != null) jdN++;
                    IA.Log("SELFTEST kao: 节度使 " + jdN + "/3 · 锦衣卫指挥使 " + (IAKaoCheng.JyHolder() != null ? "在任" : "缺") +
                           " · 下次考成 " + (IAKaoCheng.CheckInterval - IATick.Today % IAKaoCheng.CheckInterval) + " 日后");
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
            s.AddGameMenu("ia_inst", "朝廷制度",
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
                    return nm + "：" + (h != null ? IARanks.Name(h) : "缺");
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
            IAMenu.Text("ia_inst_yushi", () =>
            {
                Hero h = PostHolder("yushi");
                return h != null ? "御史台：改任" : "拜御史大夫";
            });
            s.AddGameMenuOption("ia_inst", "ia_inst_yushi", " ",
                IAMenu.Cond(() => CanHoldOffice()),
                IAMenu.Act("inst.yushi", () =>
                {
                    IA.SetMeta(IA.Player, "instpick_back", "ia_inst");
                    BeginPick("yushi");
                }), false, 13, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_staff", "一键铨叙",
                IAMenu.Cond(() => CanHoldOffice()),
                IAMenu.ActPage("ia_inst", "inst.staff", () => OneClickStaffing(false)), false, 14, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_six", "六部",
                IAMenu.Cond(() => true), IAMenu.Act("inst.six", () => IAMenu.Open("ia_six")), false, 6, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_jx", "郡县图籍",
                IAMenu.Cond(() => true), IAMenu.Act("inst.jx", () => IAMenu.Open("ia_jx")), false, 7, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_keju", "科举取士",
                IAMenu.Cond(() => true), IAMenu.Act("inst.keju", () => IAMenu.Open("ia_keju")), false, 8, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_neige", "内阁票拟",
                IAMenu.Cond(() => true), IAMenu.Act("inst.neige", () => IAMenu.Open("ia_neige")), false, 9, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_noble", "爵位",
                IAMenu.Cond(() => true), IAMenu.Act("inst.noble", () => IAMenu.Open("ia_noble")), false, 10, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_pol", "朝堂党争",
                IAMenu.Cond(() => true),
                IAMenu.Act("inst.pol", () => { IAPolitics.SetBack("ia_inst"); IAMenu.Open("ia_pol"); }), false, 11, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_army", "军府",
                IAMenu.Cond(() => true), IAMenu.Act("inst.army", () => IAMenu.Open("ia_mil")), false, 12, false, null);
            // 引擎每屏只渲染 18 行：把三个二级机构收进「 more 」页，
            // 否则这条以上的「退朝」会被截掉，玩家点了没反应还出不来。
            s.AddGameMenuOption("ia_inst", "ia_inst_more", "三公九卿 · 考成 · 锦衣卫",
                IAMenu.Cond(() => true), IAMenu.Act("inst.more", () => IAMenu.Open("ia_inst_more")), false, 15, false, null);
            s.AddGameMenuOption("ia_inst", "ia_inst_notify", " ",
                IAMenu.Cond(() => true),
                IAMenu.Act("Inst.notify", () =>
                {
                    int m = (IA.NotifyMode + 1) % 3;
                    IA.NotifyMode = m;
                    IA.Notify(m == 0 ? "提示：详尽" : m == 1 ? "提示：精简" : "提示：要闻");
                    IAMenu.Reopen("ia_inst");
                }), false, 90, false, null);
            IAMenu.Text("ia_inst_notify", () =>
            {
                int m = IA.NotifyMode;
                return "提示：" + (m == 0 ? "详尽" : m == 1 ? "精简" : "要闻") + "（点击切换）";
            });
            s.AddGameMenuOption("ia_inst", "ia_inst_leave", "退朝",
                IAMenu.Cond(() => true), IAMenu.Act("inst.leave", () => IAMenu.SettlementBack()), true, 99, false, null);

            s.AddGameMenu("ia_inst_more", "朝廷制度 · 寺监台卫",
                a => IAMenu.RefreshMenu("ia_inst_more"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
            s.AddGameMenuOption("ia_inst_more", "ia_im_sg", "三公九卿",
                IAMenu.Cond(() => true), IAMenu.Act("inst.sg", () => IAMenu.Open("ia_sangong")), false, 1, false, null);
            s.AddGameMenuOption("ia_inst_more", "ia_im_kao", "考成法",
                IAMenu.Cond(() => true), IAMenu.Act("inst.kao", () => IAMenu.Open("ia_kao")), false, 2, false, null);
            s.AddGameMenuOption("ia_inst_more", "ia_im_jy", "锦衣卫",
                IAMenu.Cond(() => true), IAMenu.Act("inst.jy", () => IAMenu.Open("ia_jy")), false, 3, false, null);
            s.AddGameMenuOption("ia_inst_more", "ia_im_back", "返回朝廷制度",
                IAMenu.Cond(() => true), IAMenu.Act("inst.more.back", () => IAMenu.Open("ia_inst")), true, 99, false, null);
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
            IAMenu.Text("ia_dec_draft", () => DecreeCooldownLeft() > 0
                ? "命中书另拟一诏（还需 " + DecreeCooldownLeft() + " 日，前诏尚未奉行）"
                : "命中书另拟一诏（100 金 · 十日一诏）");
            s.AddGameMenuOption("ia_decree", "ia_dec_draft", " ",
                IAMenu.Cond(() => PostHolder("zhongshu") != null),
                IAMenu.Act("dec.draft", () => DraftDecree()), false, 3, false, null);
            s.AddGameMenuOption("ia_decree", "ia_dec_leave", "返回",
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
                return "范围：" + IAPick.ScopeLabel(scope) + " · " + total + " 人 · " +
                       (page + 1) + "/" + IAPick.PageCount(total) + " 页";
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

            IAMenu.Text("ia_ip_prev", () => "上一页");
            s.AddGameMenuOption("ia_inst_pick", "ia_ip_prev", " ",
                IAMenu.Cond(() => IAPick.ClampPage(IAPick.GetPage("instpick"), PickList().Count) > 0),
                IAMenu.ActPage("ia_inst_pick", "ip.prev", () =>
                {
                    int total = PickList().Count;
                    IAPick.SetPage("instpick", IAPick.ClampPage(IAPick.GetPage("instpick"), total) - 1);
                }), false, 9, false, null);

            IAMenu.Text("ia_ip_next", () => "下一页");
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

            s.AddGameMenuOption("ia_inst_pick", "ia_ip_leave", "返回",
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
            s.AddGameMenuOption("ia_jx", "ia_jx_leave", "返回",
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
                return "本届" + KejuStageName() +
                       (next <= 0 ? " · 可开科" : " · " + next + "日") +
                       " · 进士" + JinshiList().Count;
            });
            s.AddGameMenuOption("ia_keju", "ia_kj_status", " ",
                IAMenu.Cond(() => true), IAMenu.Act("kj.noop", () => { }), false, 0, false, null);

            IAMenu.Text("ia_kj_xiang", () => DaysToKeju() > 0
                ? "乡试（还需 " + DaysToKeju() + " 日开科）"
                : "乡试（300 金，取举人 4 名）");
            s.AddGameMenuOption("ia_keju", "ia_kj_xiang", " ",
                IAMenu.Cond(() => CanExam(XiangCost) && DaysToKeju() <= 0),
                IAMenu.Act("kj.xiang", () => HoldExam(0)), false, 1, false, null);
            s.AddGameMenuOption("ia_keju", "ia_kj_hui", "会试（800 金）",
                IAMenu.Cond(() => CanExam(HuiCost)),
                IAMenu.Act("kj.hui", () => HoldExam(1)), false, 2, false, null);
            s.AddGameMenuOption("ia_keju", "ia_kj_dian", "殿试（1500 金）",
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
            s.AddGameMenuOption("ia_keju", "ia_kj_leave", "返回",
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
            s.AddGameMenuOption("ia_keju_list", "ia_kjl_leave", "返回",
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
            s.AddGameMenuOption("ia_neige", "ia_ng_leave", "返回",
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
                IAMenu.Text(optId, () => IARanks.ShortNames[level] +
                                        " 功" + IARanks.Thresholds[level] +
                                        " 邑" + IARanks.Shiyi[level] + "户" +
                                        " 俸" + IARanks.Stipend[level] +
                                        (level == IARanks.PrinceLevel ? " 宗室" : ""));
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
                IAMenu.Cond(() => true), IAMenu.Act("nb.pay", () => IARanks.PayStipends(true)), false, 12, false, null);
            IAMenu.Text("ia_nb_revoke", () => "夺爵：削一人爵位，贬为白身");
            s.AddGameMenuOption("ia_noble", "ia_nb_revoke", " ",
                IAMenu.Cond(() => true),
                IAMenu.Act("nb.revoke", () =>
                {
                    IA.SetMeta(IA.Player, "instpick_back", "ia_noble");
                    BeginPick("duojue");
                }), false, 13, false, null);
            s.AddGameMenuOption("ia_noble", "ia_nb_leave", "返回",
                IAMenu.Cond(() => true), IAMenu.Act("nb.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);
        }

        // ==================================================================
        // 三省 / 政令逻辑
        // ==================================================================

        /// <summary>尚书令在任 → 六部实效 ×1.5；首辅在任再 ×1.15；朋党专权 / 皇权威望再作修正。</summary>
        internal static float SixBuMultiplier()
        {
            return IA.Safe("Inst.SixBuMultiplier", () =>
            {
                float m = PostHolder("shangshu") != null ? 1.5f : 1f;
                if (PostHolder("shoufu") != null) m *= 1.15f;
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

        /// <summary>此人是否中央在任（三省/首辅/御史/六部/侍郎/大学士），供京官驻京自愈用。</summary>
        private static bool IsCentralHolder(Hero h)
        {
            Hero p = IA.Player;
            if (h == null || p == null) return false;
            string hid = h.StringId ?? "";
            if (hid.Length == 0) return false;
            foreach (string k in SSKeys)
                if (IA.GetMeta(p, "post_" + k) == hid) return true;
            if (IA.GetMeta(p, "post_shoufu") == hid || IA.GetMeta(p, "post_yushi") == hid) return true;
            foreach (string k in StaffBuKeys)
                if (IA.GetMeta(p, "bu_" + k) == hid || IA.GetMeta(p, "buz_" + k) == hid) return true;
            for (int i = 0; i < 4; i++)
                if (IA.GetMeta(p, "post_daxue" + i) == hid) return true;
            return false;
        }

        internal static string PostName(string key)
        {
            int i = Array.IndexOf(SSKeys, key);
            if (i >= 0) return SSNames[i];
            if (key == "shoufu") return "内阁首辅";
            if (key == "yushi") return "御史大夫";
            if (key == "jy") return "锦衣卫指挥使";
            if (key.Length == 3 && key.StartsWith("jd", StringComparison.Ordinal))
            {
                int idx; int.TryParse(key.Substring(2), out idx);
                return "节度使·第" + (idx + 1) + "镇";
            }
            return "官职";
        }

        /// <summary>供外部系统（内阁/军府）查询某职是否在任。</summary>
        internal static Hero PostHolderOf(string key)
        {
            return PostHolder(key);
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
                return "三省 " + have + "/3 在任";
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

        internal const int DecreeCooldown = 10;   // 草诏冷却（日）：防批红-草诏循环刷增益

        internal static int DecreeCooldownLeft()
        {
            Hero p = IA.Player;
            if (p == null) return 0;
            int left = DecreeCooldown - (IATick.Today - IA.GetInt(p, "decree_day"));
            return left > 0 ? left : 0;
        }

        internal static void DraftDecree()
        {
            IA.Safe("Inst.DraftDecree", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (PostHolder("zhongshu") == null) { IA.Notify("中书令空缺，无人草诏。"); return; }
                int left = DecreeCooldownLeft();
                if (left > 0) { IA.Notify("前诏刚下，中外尚未奉行（还需 " + left + " 日方可再草新诏）。"); return; }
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
                        IA.Safe("dec.tax", () => IA.Rel(st.Owner, 2));
                    break;
                case 1: // 劝课农桑
                    foreach (Settlement st in OwnedForts())
                        IA.Safe("dec.farm", () => { if (st.Town != null) st.Town.Prosperity += 40f * mult; });
                    break;
                case 2: // 整军经武：拨守军入京师，不向玩家队伍投兵
                    IA.Safe("dec.army", () =>
                    {
                        IADuty.AddGarrison(IAOfficials.Capital(), (int)(8 * mult));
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
                            if (st.IsFortification) IA.AddMilitia(st, 30f * mult);
                    });
                    break;
                case 7: // 开仓赈济
                    IA.Safe("dec.food", () =>
                    {
                        int need = (int)(300 * mult);
                        // 旧版 Math.Min(p.Gold, need) 让 0 金也能免费赈济（cost=0 照常加繁荣）。
                        if (p.Gold < need) { IA.Notify("内库不足 " + need + " 金，开仓赈济未行。"); return; }
                        p.ChangeHeroGold(-need);
                        IABudget.Add("misc", need);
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
                // 已有票拟未批：不得覆盖重拟（旧版会静默丢弃待批票拟并再扣 200 金）。
                if (DraftCount() > 0) { IA.Notify("先有票拟待批。"); return; }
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
                if (!string.IsNullOrEmpty(id))
                {
                    Hero h = Hero.Find(id);
                    if (IA.IsAliveAndActive(h)) return h;
                }
                // 一键铨叙任命的「郡守」与这里手工任命的「太守」本是同一职守：
                // 旧档/自动任命只写了 kcf+office2，若无此回退，郡县图籍会一律显示「守缺」，
                // 太守税赋加成也永远吃不到。
                foreach (Hero o in Hero.AllAliveHeroes)
                {
                    if (o == null || !IA.IsAliveAndActive(o)) continue;
                    if (IA.GetMeta(o, "office2") != "2") continue;
                    if (IA.GetMeta(o, "kcf") == (st.StringId ?? "")) return o;
                }
                return null;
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
                return (int)(pros * 0.5f * bonus * IASanGong.TaxMultiplier()) + VillageCount(st) * 15;
            }, 0);
        }

        internal static string CommanderyLine(Settlement st)
        {
            return IA.Safe("Inst.CommanderyLine", () =>
            {
                Hero g = Governor(st);
                string tier = st.IsTown ? "城镇" : st.IsCastle ? "城堡" : "据点";
                return CommanderyName(st) + " · " + (st.Name != null ? st.Name.ToString() : "") + "（" + tier + "）" +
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
            string tier = st.IsTown ? "城镇" : st.IsCastle ? "城堡" : "据点";
            return CommanderyName(st) + "（" + tier + "） ｜ 太守 " + (g != null ? IARanks.Name(g) : "缺") +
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
                // 征赋取之于郡：库银来自市井，重征则繁荣受损（30 日一征，损而可复）。
                IA.Safe("Inst.TaxDrain", () =>
                {
                    if (st.Town != null) st.Town.Prosperity = Math.Max(100f, st.Town.Prosperity - tax * 0.02f);
                });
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
                if (stage == 0 && DaysToKeju() > 0)
                { IA.Notify("科举自有定期（还需 " + DaysToKeju() + " 日），不可岁岁连开。"); return; }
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
                if (stage >= 2) IAMendi.BindMaster(made);   // 殿试放榜：记座师，成师门
                IAPick.Invalidate();
            });
        }

        /// <summary>
        /// 恩科取士（考成法简派守令、缺人补授时调用）：造一个真进士，归本族。
        /// 造出来的人和科举取中的一样要走马上任，不是凭空多一行文字。
        /// </summary>
        /// <summary>全局造人总闸：所有自动取士（恩科/贡士/国子监考校/枢密补授）都经此入口，
        /// 在这里统一封顶，杜绝任一调用点忘了自查就把伙伴名册涨到数千。
        /// 判据用「mod 造英雄总数」而非 jinshi flag——旧档里大量造人并未打 jinshi 标记，
        /// 只数 jinshi 会让闸形同虚设。只拦「新增」，绝不删任何已有角色。</summary>
        private const int ScholarHardCap = 900;

        /// <summary>数所有 id 以 ia_/CharacterObject_ 开头的活英雄——这正是所有造人路径的
        /// 统称（CreateBasicHero 传入的 stringId 都带这些前缀，引擎改写也保留前缀）。</summary>
        private static int CountModHeroes()
        {
            int n = 0;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (h == null) continue;
                string id = h.StringId;
                if (string.IsNullOrEmpty(id)) continue;
                if (id.StartsWith("ia_", StringComparison.Ordinal) ||
                    id.StartsWith("CharacterObject_", StringComparison.Ordinal)) n++;
            }
            return n;
        }

        private static int _capLoggedAt = -1;

        /// <summary>宗室/造人总闸（2026-12-13 裁决）：mod 造活英雄(ia_/CharacterObject_ 前缀)
        /// 达到硬顶后，一切新增生育/赐嗣路径统一停闸。存档膨胀根因是宗室指数繁衍
        /// （saveauto1→3 三天 +278 人），封顶只拦新增，绝不删已有角色。</summary>
        internal const int ModHeroHardCap = 4050;

        /// <summary>达到硬顶返回 true，并把拦截记进日志（每 100 人次记一行，防刷屏）。</summary>
        internal static bool ModHeroesCapped(string scene)
        {
            int n = CountModHeroes();
            if (n < ModHeroHardCap) return false;
            if (_capLoggedAt < 0 || n - _capLoggedAt >= 100)
            {
                _capLoggedAt = n;
                IA.Log("offspring capped (" + scene + "): mod heroes=" + n +
                       " >= " + ModHeroHardCap + " (存档瘦身裁决：只拦新增不删人)");
            }
            return true;
        }

        internal static Hero MakeScholar(string rankTag)
        {
            return IA.Safe("Inst.MakeScholar", () =>
            {
                int modHeroes = CountModHeroes();
                if (modHeroes >= ScholarHardCap)
                {
                    // 每 100 次拦截记一行，便于观察又不刷屏。
                    if (_capLoggedAt < 0 || modHeroes - _capLoggedAt >= 100)
                    {
                        _capLoggedAt = modHeroes;
                        IA.Log("MakeScholar capped: mod heroes=" + modHeroes + " >= " + ScholarHardCap + " (no hero removed)");
                    }
                    return null;
                }
                Hero h = CreateScholar(2, 9);
                if (h == null) return null;
                IA.SetMeta(h, "keju_rank", string.IsNullOrEmpty(rankTag) ? "恩科进士" : rankTag);
                IAPick.Invalidate();
                return h;
            }, null);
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
                IAHeroNames.Stamp(hero, full);   // 命名 + 名册同步 + cn 标志
                // 进士/辅臣是门客，不是家人亲戚：只登伙伴名册，不入玩家宗族。
                // 旧版既 MoveClan 又 AddCompanion，导致「伙伴混在家族里」。
                try { AddCompanionAction.Apply(p.Clan, hero); } catch { }
                IAClan.MarkChenzi(hero);   // 2026-12-13：官员是臣子，不是酒馆伙伴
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

        /// <summary>外部菜单（考成法/锦衣卫）择人授职入口。</summary>
        internal static void BeginPickExternal(string target, string back)
        {
            IA.Safe("Inst.BeginPickExt", () =>
            {
                IA.SetMeta(IA.Player, "instpick_back", back);
                BeginPick(target);
            });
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
                else if (target == "duojue")
                {
                    // 夺爵只看在册有爵者，不必把一千多名白身都列进来。
                    foreach (Hero h in NobleHoldersSafe()) pool.Add(h);
                }
                else if (target == "xunfu")
                {
                    foreach (Hero h in IAProvinces.XunfuPool()) pool.Add(h);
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

                // 夺爵：贬为白身。
                if (target == "duojue")
                {
                    if (IARanks.Revoke(h)) IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                // 罢免军职。
                if (target == "jzrm")
                {
                    if (IAJunZhi.LevelOf(h) <= 0) { IA.Notify(IARanks.Name(h) + " 本无军职。"); return; }
                    // 走 IAJunZhi.Strip：除降为白身外，还按 jzpow 扣回授职所加权望。
                    IAJunZhi.Strip(h);
                    IA.Notify("已罢 " + IARanks.Name(h) + " 军职，归白衣之身。");
                    IA.Log("JunZhi stripped: " + IARanks.Name(h));
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                // 三公九卿（三师/九寺）：sg:<key>，唯才是举，不拘爵位。
                if (target.StartsWith("sg:", StringComparison.Ordinal))
                {
                    string sgKey = target.Substring(3);
                    IASanGong.Appoint(sgKey, h);
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                // 官职任免不设爵位门槛：任官以才干为凭，爵位是恩荣不是资格。

                // 拜大学士（内阁 4 员）。
                if (target.StartsWith("daxue:", StringComparison.Ordinal))
                {
                    int idx;
                    int.TryParse(target.Substring(6), out idx);
                    if (idx < 0 || idx > 3) return;
                    Hero oldDx = FromId(IA.GetMeta(p, "post_daxue" + idx));
                    StripCentralPosts(h, p);      // 一人不兼数职：先摘其旧任
                    IA.SetMeta(p, "post_daxue" + idx, h.StringId ?? "");
                    ApplyPostGrade(h, "daxue");   // 手动拜相也要入品级/俸禄，否则是个没有待遇的空衔
                    ClearReplacedHolder(p, oldDx, h);
                    IA.SetFlag(h, "jinshi", false);
                    IA.Notify("诏拜 " + IARanks.Name(h) + " 为内阁大学士（第" + (idx + 1) + "员）。");
                    IA.Log("DaXueShi appointed: " + IARanks.Name(h) + " -> slot " + idx);
                    IAPolitics.OnAppointed(h);
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                if (target == "jinshi")
                {
                    string post = BestVacantPost();
                    if (post == null)
                    {
                        // 三省六部与职官志皆满：榜上听用，吏部铨补时自当起用（保留 jinshi 标记进候补池）。
                        IA.Notify("百官员额已满，" + IARanks.Name(h) + " 榜上听用，吏部铨补时自当起用。");
                        IA.Log("Jinshi benched: " + IARanks.Name(h));
                        IAPick.Invalidate();
                        IAMenu.Open(PickBackMenu());
                        return;
                    }
                    if (post.StartsWith("zg:", StringComparison.Ordinal))
                    {
                        // 授职官志实职：郎中/员外郎/御史/翰林国子……有员额、有实效、有考成。
                        string key = post.Substring(3);
                        int idx = IAOfficials.IndexOf(key);
                        var od = IAOfficials.DefAt(idx);
                        if (idx < 0 || !IAOfficials.Assign(h, od, null))
                        { IA.Notify("铨选未成，" + IARanks.Name(h) + " 榜上听用。"); return; }
                        IA.SetFlag(h, "jinshi", false);
                        IA.SetMeta(h, "office2", od.Grade.ToString());
                        IA.SetMeta(h, "offcivil", "1");
                        IA.Notify("授 " + IARanks.Name(h) + " 为" + od.Name + "，即日赴任。");
                        IA.Log("Jinshi appointed " + IARanks.Name(h) + " -> zg_" + key);
                        IAPolitics.OnAppointed(h);
                        IAPick.Invalidate();
                        IAMenu.Open(PickBackMenu());
                        return;
                    }
                    IA.SetFlag(h, "jinshi", false);
                    IA.SetMeta(h, "instpost", post);
                    ApplyPostGrade(h, post);            // office2 写对应品级，纳入俸禄与考课体系
                    if (post == "daizhao")
                    {
                        IA.Notify("授 " + IARanks.Name(h) + " 为翰林待诏，备顾问。");
                    }
                    else
                    {
                        ApplyJinshiPost(p, h, post);
                        IA.Notify("授 " + IARanks.Name(h) + " 为" + PostName(post) + "。");
                    }
                    IA.Log("Jinshi appointed " + IARanks.Name(h) + " -> " + post);
                    IAPolitics.OnAppointed(h);
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                // 巡抚（行省主官，一人抚一省）
                if (target == "xunfu")
                {
                    string capId = IA.GetMeta(p, "instpick_xunfu");
                    if (string.IsNullOrEmpty(capId)) return;
                    IAProvinces.AppointXunfu(capId, h);
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                // 节度使（3 镇）与锦衣卫指挥使
                if (target.Length == 3 && target.StartsWith("jd", StringComparison.Ordinal))
                {
                    int idx;
                    int.TryParse(target.Substring(2), out idx);
                    IAKaoCheng.AppointJd(idx, h);
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }
                if (target == "jy")
                {
                    IAKaoCheng.AppointJy(h);
                    IAPick.Invalidate();
                    IAMenu.Open(PickBackMenu());
                    return;
                }

                // 三省 / 首辅 / 御史 / 太守
                if (target == "junshou")
                {
                    Settlement st = JxTarget();
                    if (st == null) return;
                    if (!st.IsTown)
                    {
                        IA.Notify("太守须镇城镇；城堡只授县令，请另择城池。");
                        return;
                    }
                    string jxKey = "jx_" + (st.StringId ?? "");
                    Hero oldJx = FromId(IA.GetMeta(p, jxKey));
                    StripCentralPosts(h, p);      // 一人不兼数职：先摘其旧任
                    IA.SetMeta(p, jxKey, h.StringId ?? "");
                    ClearReplacedHolder(p, oldJx, h);
                    IA.SetFlag(h, "jinshi", false);
                    IA.Notify("除授 " + IARanks.Name(h) + " 为" + CommanderyName(st) + "太守。");
                    IA.Log("Governor " + CommanderyName(st) + " = " + IARanks.Name(h));
                }
                else
                {
                    Hero oldPost = PostHolder(target);
                    StripCentralPosts(h, p);      // 一人不兼数职：先摘其旧任
                    IA.SetMeta(p, "post_" + target, h.StringId ?? "");
                    ApplyPostGrade(h, target);    // 授职即入品级，摘旧职后须重写
                    ClearReplacedHolder(p, oldPost, h);
                    IA.SetFlag(h, "jinshi", false);
                    IA.Notify("诏拜 " + IARanks.Name(h) + " 为" + PostName(target) + "。");
                    IA.Log("Post " + target + " = " + IARanks.Name(h));
                }
                IAPolitics.OnAppointed(h);
                IAPick.Invalidate();
                IAMenu.Open(PickBackMenu());
            });
        }

        /// <summary>进士授实职：三省/首辅走 post_ 键，六部走 bu_ 键（与内阁任命同构）。</summary>
        private static void ApplyJinshiPost(Hero p, Hero h, string post)
        {
            string[] buKeys = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };
            if (Array.IndexOf(buKeys, post) >= 0)
            {
                StripCentralPosts(h, p);   // 一人不兼数职：先摘其旧任（会清旧 office2）
                Hero old = FromId(IA.GetMeta(p, "bu_" + post));
                IA.SetMeta(p, "bu_" + post, h.StringId ?? "");
                IA.SetMeta(h, "bu", post);
                ApplyPostGrade(h, post);   // 摘旧职会清品级，此处重写入部品级与文官标记
                if (old != null && old != h)
                {
                    IA.SetMeta(old, "bu", "");
                    ClearReplacedHolder(p, old, h);
                }
            }
            else
            {
                StripCentralPosts(h, p);
                Hero old = FromId(IA.GetMeta(p, "post_" + post));
                IA.SetMeta(p, "post_" + post, h.StringId ?? "");
                ApplyPostGrade(h, post);
                if (old != null && old != h) ClearReplacedHolder(p, old, h);
            }
            IA.SetFlag(h, "jinshi", false);   // 授实职即脱去候补身份
        }

        /// <summary>被替换的旧任：若已不兼任何官职，则收回其品级与文官标记，免得留任领俸。</summary>
        private static void ClearReplacedHolder(Hero p, Hero oldH, Hero newH)
        {
            if (p == null || oldH == null || oldH == newH) return;
            IA.Safe("Inst.ClearReplaced", () =>
            {
                string oid = oldH.StringId ?? "";
                if (oid.Length == 0) return;
                // 仍据其他中央任职键者，不动其品级
                foreach (var kv in IA.ReadMeta(p))
                {
                    if (string.IsNullOrEmpty(kv.Value) || kv.Value != oid) continue;
                    string k = kv.Key ?? "";
                    if (k.StartsWith("post_", StringComparison.Ordinal) ||
                        k.StartsWith("bu_", StringComparison.Ordinal) ||
                        k.StartsWith("buz_", StringComparison.Ordinal)) return;
                }
                // 另有地方/军职者亦不动
                if (!string.IsNullOrEmpty(IA.GetMeta(oldH, "jd")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(oldH, "jy")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(oldH, "dep")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(oldH, "xunfu")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(oldH, "kcf")) ||
                    !string.IsNullOrEmpty(IAOfficials.RoleOf(oldH))) return;
                IA.SetMeta(oldH, "office2", "");
                IA.SetMeta(oldH, "offcivil", "");
                IA.SetMeta(oldH, "instpost", "");
            });
        }

        /// <summary>授职同时写入品级（office2 int）与文武标记，使其进入俸禄与考课体系。</summary>
        private static void ApplyPostGrade(Hero h, string post)
        {
            int grade;
            // 品级 0 留给「左右丞相」（考成法普升，员额 2）；首辅是内阁加官，
            // 与三师同列加官档 4，不再算丞相，否则一个朝廷冒出好几个「宰相」。
            if (post == "shoufu") grade = 4;
            else if (post == "daizhao") grade = 3;                 // 待诏＝县令档
            else if (post == "daxue") grade = 1;                   // 大学士＝宰执档（旧版误作待诏，结果被当县令派去守城堡）
            else if (Array.IndexOf(SSKeys, post) >= 0) grade = 1;  // 三省＝尚书档
            else grade = 1;                                        // 六部＝尚书档
            IA.SetMeta(h, "office2", grade.ToString());
            IA.SetMeta(h, "offcivil", "1");
        }

        /// <summary>大学士每日自动票拟：首辅在任且票拟未满时免费拟一道（供内阁每日结算调用）。</summary>
        internal static bool AutoDraftOnce()
        {
            return IA.Safe("Inst.AutoDraftOnce", () =>
            {
                Hero p = IA.Player;
                if (p == null) return false;
                if (PostHolder("shoufu") == null) return false;
                if (DraftCount() >= 3) return false;
                for (int i = 0; i < 3; i++)
                    if (DraftAt(i) < 0)
                    {
                        IA.SetInt(p, "draft" + i, MBRandom.RandomInt(DecreeCount));
                        return true;
                    }
                return false;
            }, false);
        }

        private static string BestVacantPost()
        {
            // 先补三省，再补六部；再满则授职官志空缺京职（郎中/员外郎/御史/翰林国子），
            // 进士入仕即有实职，不再一律堆进「待诏」闲衔。待诏限 2 员，满则榜上听用（返回 null）。
            foreach (string k in SSKeys)
                if (PostHolder(k) == null) return k;
            if (PostHolder("shoufu") == null) return "shoufu";
            string[] bu = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };
            foreach (string k in bu)
                if (string.IsNullOrEmpty(IA.GetMeta(IA.Player, "bu_" + k))) return k;

            // 职官志京职空缺：从品级高到低找第一个有空缺的。
            int bestGrade = int.MaxValue; string bestKey = null;
            foreach (IAOfficials.PostDef d in IAOfficials.Defs())
            {
                if (d.Kind != 0) continue;
                if (IAOfficials.VacancyOf(d) <= 0) continue;
                if (d.Grade < bestGrade) { bestGrade = d.Grade; bestKey = d.Key; }
            }
            if (bestKey != null) return "zg:" + bestKey;

            int daizhao = 0;
            foreach (Hero x in Hero.AllAliveHeroes)
                if (x != null && IA.IsAliveAndActive(x) && IA.GetMeta(x, "instpost") == "daizhao") daizhao++;
            if (daizhao < 2) return "daizhao";
            return null;
        }

        // ==================================================================
        // 一键铨叙百官：能者居之 —— 补空缺 + 劣汰更替
        // ==================================================================

        private static readonly string[] StaffPostKeys = { "zhongshu", "menxia", "shangshu", "shoufu", "yushi" };
        private static readonly string[] StaffBuKeys = { "libu", "hubu", "libu2", "bingbu", "xingbu", "gongbu" };

        private static readonly string[] BuTitles = { "吏部", "户部", "礼部", "兵部", "刑部", "工部" };

        private static string BuTitleOf(string key)
        {
            int i = Array.IndexOf(StaffBuKeys, key);
            return i >= 0 ? BuTitles[i] : "六部";
        }

        private static Hero FromId(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Hero h = Hero.Find(id);
            return IA.IsAliveAndActive(h) ? h : null;
        }

        /// <summary>铨叙候选池：本族成年子弟 + 全体进士出身者。</summary>
        private static List<Hero> StaffPool()
        {
            return IA.Safe("Inst.StaffPool", () =>
            {
                var pool = new List<Hero>();
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return pool;
                try
                {
                foreach (Hero h in p.Clan.Heroes)
                    if (IA.IsAliveAndActive(h) && h.Age >= 16f && h != p && !pool.Contains(h) &&
                        !IA.HasFlag(h, "vassal") && string.IsNullOrEmpty(IA.GetMeta(h, "feoff")) &&
                        !IA.HasFlag(h, "exiled") && !IAJail.HasOpenCase(h)) pool.Add(h);
                    // 招揽的辅臣经 AddCompanionAction 入伙伴名录，不在 Clan.Heroes 中；
                    // 不纳入铨叙池会导致「待授」辅臣永远无人问津。
                    foreach (Hero h in p.Clan.Companions)
                        if (IA.IsAliveAndActive(h) && h.Age >= 16f && h != p && !pool.Contains(h) &&
                            !IA.HasFlag(h, "vassal") && string.IsNullOrEmpty(IA.GetMeta(h, "feoff")) &&
                        !IA.HasFlag(h, "exiled") && !IAJail.HasOpenCase(h)) pool.Add(h);
                }
                catch { }
                foreach (Hero h in Hero.AllAliveHeroes)
                    if (IA.IsAliveAndActive(h) && IA.HasFlag(h, "jinshi") && !pool.Contains(h) &&
                        !IA.HasFlag(h, "vassal") && string.IsNullOrEmpty(IA.GetMeta(h, "feoff")) &&
                        !IA.HasFlag(h, "exiled") && !IAJail.HasOpenCase(h)) pool.Add(h);
                return pool;
            }, new List<Hero>());
        }

        /// <summary>铨叙评分：才干为主 + 政绩资历；御史重纠劾、兵部重统御、工部重营造。</summary>
        private static int StaffScore(Hero h, string key)
        {
            return IA.Safe("Inst.StaffScore", () =>
            {
                if (h == null) return 0;
                int sc = h.GetSkillValue(DefaultSkills.Steward) * 2 + h.GetSkillValue(DefaultSkills.Charm)
                         + IA.GetInt(h, "gov") / 5;
                if (key == "yushi") sc += h.GetSkillValue(DefaultSkills.Roguery) / 2;
                if (key == "bingbu") sc += h.GetSkillValue(DefaultSkills.Leadership);
                if (key == "gongbu") sc += h.GetSkillValue(DefaultSkills.Engineering);
                return sc;
            }, 0);
        }

        /// <summary>从候选池挑此职最优者（无职在身、爵达门槛、分数为正）。</summary>
        private static Hero BestFor(List<Hero> pool, List<Hero> used, string key, int rankNeed)
        {
            Hero best = null;
            int bs = -1;
            foreach (Hero h in pool)
            {
                if (h == null || used.Contains(h) || h == IA.Player) continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) || !string.IsNullOrEmpty(IA.GetMeta(h, "buz"))) continue;
                if (IARanks.LevelOf(h) < rankNeed) continue;
                int sc = StaffScore(h, key);
                if (sc > bs) { bs = sc; best = h; }
            }
            if (bs > 0) return best;

            // 破格：有爵位者都已占职时，宁取才具最优者补缺，也不让官署长期空转。
            // 否则进士、门客皆白身，尚书/侍郎的爵位门槛会把空缺永远卡死。
            foreach (Hero h in pool)
            {
                if (h == null || used.Contains(h) || h == IA.Player) continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) || !string.IsNullOrEmpty(IA.GetMeta(h, "buz"))) continue;
                int sc = StaffScore(h, key);
                if (sc > bs) { bs = sc; best = h; }
            }
            return bs <= 0 ? null : best;
        }

        /// <summary>一人不兼数职：授新职前先把他从所有中央职位上摘下来。
        /// 旧版只覆盖一个 post_ 键，旧职仍留在别的键上，于是同一人在名册里
        /// 反复以「尚书」「侍郎」「大学士」出现，看起来像一堆重复官。</summary>
        private static void StripCentralPosts(Hero h, Hero p)
        {
            if (h == null) return;
            // 一人一职：中央铨叙也一并收掉其地方任所与军职，
            // 否则会出现「县令兼尚书」——旧版特意保留地方职，反成兼职源头。
            ImperialCabinetBehavior.StripAllOfficials(h);
        }

        /// <summary>京官赴任：无队伍者真住进行在；有队伍者不夺兵（领军在外照常办事）。</summary>
        private static void StationAtCapital(Hero h)
        {
            if (h == null) return;
            IA.Safe("Inst.StationAtCapital", () =>
            {
                if (h.PartyBelongedTo != null) return;
                Settlement cap = IAOfficials.Capital();
                if (cap != null && h.StayingInSettlement != cap) h.StayingInSettlement = cap;
            });
        }

        private static void FillPost(Hero h, string key, Hero p, bool notify)
        {
            StripCentralPosts(h, p);
            IA.SetMeta(p, "post_" + key, h.StringId ?? "");
            ApplyPostGrade(h, key);
            StationAtCapital(h);
            IAPolitics.OnAppointed(h);
            if (notify) IA.Notify("铨叙：除 " + IARanks.Name(h) + " 为" + PostName(key) + "。");
            IA.Log("Staffing post " + key + " = " + IARanks.Name(h));
        }

        private static void FillBu(Hero h, string key, Hero p, bool notify)
        {
            StripCentralPosts(h, p);
            IA.SetMeta(p, "bu_" + key, h.StringId ?? "");
            IA.SetMeta(h, "bu", key);
            ApplyPostGrade(h, key);
            StationAtCapital(h);
            IAPolitics.OnAppointed(h);
            if (notify) IA.Notify("铨叙：诏拜 " + IARanks.Name(h) + " 为" + BuTitleOf(key) + "尚书。");
            IA.Log("Staffing bu_" + key + " = " + IARanks.Name(h));
        }

        private static void FillBuFu(Hero h, string key, Hero p, bool notify)
        {
            StripCentralPosts(h, p);
            IA.SetMeta(p, "buz_" + key, h.StringId ?? "");
            IA.SetMeta(h, "buz", key);
            ApplyPostGrade(h, key);
            StationAtCapital(h);
            IAPolitics.OnAppointed(h);
            if (notify) IA.Notify("铨叙：诏拜 " + IARanks.Name(h) + " 为" + BuTitleOf(key) + "侍郎。");
            IA.Log("Staffing buz_" + key + " = " + IARanks.Name(h));
        }

        private static void FillDx(Hero h, int idx, Hero p)
        {
            StripCentralPosts(h, p);
            IA.SetMeta(p, "post_daxue" + idx, h.StringId ?? "");
            ApplyPostGrade(h, "daxue");
            StationAtCapital(h);
            IAPolitics.OnAppointed(h);
            IA.Notify("铨叙：拜 " + IARanks.Name(h) + " 为内阁大学士。");
            IA.Log("Staffing daxue" + idx + " = " + IARanks.Name(h));
        }

        /// <summary>
        /// 更替下台者真正降为待诏：清净旧职后重设县令档品级与文官标记。
        /// 旧版只清一个 post_/bu_ 键，被罢者仍留 office2 与俸禄，
        /// 通知说「罢为待诏」而名册里他还是尚书。
        /// </summary>
        private static void DemoteToDaizhao(Hero h)
        {
            IA.Safe("Inst.DemoteDaizhao", () =>
            {
                if (h == null) return;
                ImperialCabinetBehavior.StripAllOfficials(h);
                IA.SetMeta(h, "office2", "3");
                IA.SetMeta(h, "offcivil", "1");
                IA.SetMeta(h, "instpost", "daizhao");
                IA.SetInt(h, "gov", Math.Min(IA.GetInt(h, "gov"), 39));
            });
        }

        /// <summary>
        /// 一键铨叙百官：遍历三省／首辅／御史／六部／侍郎／大学士。
        /// 空缺由才能最高者补任；手动铨叙时，现任才能显著低于新选（差 20 分以上）则更替（罢为待诏）。
        /// autoRun=true 为吏部每七日自动铨叙（只补缺、不更替）。
        /// </summary>
        internal static void OneClickStaffing(bool autoRun)
        {
            IA.Safe("Inst.OneClickStaffing", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                var pool = StaffPool();
                var used = new List<Hero>();
                int filled = 0, replaced = 0;
                // 人才池不足时按需开恩科：三省六部定额数十员，若池中只有寥寥数人，
                // 无论怎么点都会留下大批空位。每次至多补 16 人，避免一夕冗官。
                int created = 0;
                while (pool.Count < 24 && created < 16 && IAKaoCheng.JinshiAlive() < IAKaoCheng.MaxJinshi)
                {
                    Hero nw = MakeScholar("恩科进士");
                    if (nw == null) break;
                    IA.SetInt(nw, "gov", 10);
                    pool.Add(nw);
                    created++;
                }
                if (created > 0) IA.Notify("铨叙：人才不足，恩科取士 " + created + " 人。");
                // 一键即补满：不再限制一次只补 3 职。空缺多时由调用者自行重复点击已无意义，
                // 所以一次把三省、六部、九卿、军府、行省、郡县的空缺全部补上。
                Func<bool> quota = () => true;

                // 现任全部入册，防止一人被两职争夺
                foreach (string k in StaffPostKeys) { Hero c = PostHolder(k); if (c != null) used.Add(c); }
                foreach (string k in StaffBuKeys)
                {
                    Hero c = FromId(IA.GetMeta(p, "bu_" + k)); if (c != null) used.Add(c);
                    Hero f = FromId(IA.GetMeta(p, "buz_" + k)); if (f != null) used.Add(f);
                }
                for (int i = 0; i < 4; i++) { Hero c = FromId(IA.GetMeta(p, "post_daxue" + i)); if (c != null) used.Add(c); }
                foreach (string k in IASanGong.GongKeys) { Hero c = IASanGong.HolderOf(k); if (c != null) used.Add(c); }
                foreach (string k in IASanGong.QingKeys) { Hero c = IASanGong.HolderOf(k); if (c != null) used.Add(c); }

                // 1) 三省 / 首辅 / 御史大夫（爵位门槛：开国县公 5）
                foreach (string k in StaffPostKeys)
                {
                    IA.Safe("Inst.StaffSS", () =>
                    {
                            if (!quota()) return;
                        Hero cur = PostHolder(k);
                        Hero best = BestFor(pool, used, k, 5);
                        if (best == null) return;
                        if (cur == null) { FillPost(best, k, p, !autoRun); used.Add(best); filled++; }
                        else if (!autoRun && StaffScore(best, k) > StaffScore(cur, k) + 20)
                        {
                            DemoteToDaizhao(cur);
                            used.Remove(cur);
                            FillPost(best, k, p, !autoRun);
                            used.Add(best);
                            replaced++;
                            IA.Notify("铨叙：" + IARanks.Name(cur) + " 才不及新选，罢为待诏。");
                        }
                    });
                }

                // 2) 六部尚书（5）与侍郎（3）：逐部补缺/更替
                foreach (string k in StaffBuKeys)
                {
                    IA.Safe("Inst.StaffBu", () =>
                    {
                            if (!quota()) return;
                        Hero cur = FromId(IA.GetMeta(p, "bu_" + k));
                        Hero best = BestFor(pool, used, k, 5);
                        if (best == null) return;
                        if (cur == null) { FillBu(best, k, p, !autoRun); used.Add(best); filled++; }
                        else if (!autoRun && StaffScore(best, k) > StaffScore(cur, k) + 20)
                        {
                            DemoteToDaizhao(cur);
                            used.Remove(cur);
                            FillBu(best, k, p, !autoRun);
                            used.Add(best);
                            replaced++;
                            IA.Notify("铨叙：" + IARanks.Name(cur) + " 罢" + BuTitleOf(k) + "尚书（才不及新选）。");
                        }

                        Hero curFu = FromId(IA.GetMeta(p, "buz_" + k));
                        Hero bestFu = BestFor(pool, used, k, 3);
                        if (bestFu == null) return;
                        if (curFu == null) { FillBuFu(bestFu, k, p, !autoRun); used.Add(bestFu); filled++; }
                        else if (!autoRun && StaffScore(bestFu, k) > StaffScore(curFu, k) + 20)
                        {
                            DemoteToDaizhao(curFu);
                            used.Remove(curFu);
                            FillBuFu(bestFu, k, p, !autoRun);
                            used.Add(bestFu);
                            replaced++;
                            IA.Notify("铨叙：" + IARanks.Name(curFu) + " 罢" + BuTitleOf(k) + "侍郎（才不及新选）。");
                        }
                    });
                }

                // 3) 大学士 4 员（爵位门槛：开国伯 4）
                IA.Safe("Inst.StaffDx", () =>
                {
                        if (!quota()) return;
                    int free = -1;
                    Hero worst = null;
                    int worstSc = int.MaxValue, worstIdx = -1;
                    for (int i = 0; i < 4; i++)
                    {
                        Hero c = FromId(IA.GetMeta(p, "post_daxue" + i));
                        if (c == null) { if (free < 0) free = i; continue; }
                        int sc = StaffScore(c, "hubu");
                        if (sc < worstSc) { worstSc = sc; worst = c; worstIdx = i; }
                    }
                    Hero best = BestFor(pool, used, "hubu", 4);
                    if (best == null) return;
                    if (free >= 0) { FillDx(best, free, p); used.Add(best); filled++; }
                    else if (!autoRun && worst != null && StaffScore(best, "hubu") > worstSc + 20)
                    {
                        DemoteToDaizhao(worst);
                        used.Remove(worst);
                        FillDx(best, worstIdx, p);
                        used.Add(best);
                        replaced++;
                        IA.Notify("铨叙：罢 " + IARanks.Name(worst) + " 大学士（才不及新选）。");
                    }
                });

                // 4) 三师（太师/太傅/太保，爵需开国国公 7）：只补缺。
                foreach (string k in IASanGong.GongKeys)
                {
                    IA.Safe("Inst.StaffGong", () =>
                    {
                            if (!quota()) return;
                        string key = k;
                        if (IASanGong.HolderOf(key) != null) return;
                        Hero best = null;
                        int bs = -1;
                        foreach (Hero h in pool)
                        {
                            if (h == null || used.Contains(h) || h == p) continue;
                            if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) || !string.IsNullOrEmpty(IA.GetMeta(h, "buz"))) continue;
                            int sc = IASanGong.ScoreOf(h, key);
                            if (sc > bs) { bs = sc; best = h; }
                        }
                        if (best == null || bs <= 0) return;
                        IASanGong.Appoint(key, best, autoRun, true);
                        used.Add(best);
                        filled++;
                        IA.Notify("铨叙：拜 " + IARanks.Name(best) + " 为" + IASanGong.NameOf(key) + "。");
                    });
                }

                // 5) 九卿（九寺监，爵需开国侯 4）：只补缺。
                foreach (string k in IASanGong.QingKeys)
                {
                    IA.Safe("Inst.StaffQing", () =>
                    {
                            if (!quota()) return;
                        string key = k;
                        if (IASanGong.HolderOf(key) != null) return;
                        Hero best = null;
                        int bs = -1;
                        foreach (Hero h in pool)
                        {
                            if (h == null || used.Contains(h) || h == p) continue;
                            if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) || !string.IsNullOrEmpty(IA.GetMeta(h, "buz"))) continue;
                            int sc = IASanGong.ScoreOf(h, key);
                            if (sc > bs) { bs = sc; best = h; }
                        }
                        if (best == null || bs <= 0) return;
                        IASanGong.Appoint(key, best, autoRun, true);
                        used.Add(best);
                        filled++;
                        IA.Notify("铨叙：拜 " + IARanks.Name(best) + " 为" + IASanGong.NameOf(key) + "。");
                    });
                }

                // 6) 节度使三镇（含行军司马/节度判官属官）与锦衣卫指挥使：只补缺
                if (quota()) filled += IAKaoCheng.AutoStaff(pool, used, autoRun);

                // 7) 军府要职：枢密使、殿前都指挥使
                filled += IAMil.AutoStaffPost(used, autoRun);

                // 8) 行省巡抚：空省一省一抚，择优补授
                if (!autoRun) filled += IAProvinces.AutoAppoint();

                // 9) 郡守/县令/佐贰：逐级递补，最低阶可授白身
                if (!autoRun) filled += IA.Safe("Inst.OneClickLocal", () => IAKaoCheng.AutoFillPositions(), 0);

                IAPick.Invalidate();
                if (!autoRun)
                    IA.Notify(filled + replaced > 0
                        ? "一键铨叙完成：补缺 " + filled + " 职，更替 " + replaced + " 职，能者居之。"
                        : "百官皆称其职，无可更补。");
                else if (filled > 0)
                    IA.Notify("吏部自动铨叙：补缺 " + filled + " 职。");
            });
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
                // 与朝堂菜单同一门槛：非君主时，整套朝堂经济不得在后台偷偷运转。
                bool ruler = IA.IsRuler();

                // 旧档自愈：京官（三省/首辅/六部/侍郎/大学士）散居外地者补驻行在。
                // 每日只补无队伍者，不夺领兵在外者的兵权。
                if (ruler)
                {
                    Settlement cap = IAOfficials.Capital();
                    if (cap != null)
                        foreach (Hero h in Hero.AllAliveHeroes)
                        {
                            if (h == null || h.PartyBelongedTo != null) continue;
                            if (!IsCentralHolder(h)) continue;
                            try { if (h.StayingInSettlement != cap) h.StayingInSettlement = cap; } catch { }
                        }
                }

                // 爵俸
                if (ruler) IARanks.PayStipends();

                // 食邑岁入（每 30 日一次，按户数折算进国库）
                if (ruler) IARanks.PayFiefIncome();

                // 文武双轨考核：武官按军功且「爵不逾勋」自动晋爵；文官政绩达标只产生
                // 吏部奏请（meta qjue），须皇帝在「爵位奏请」菜单亲裁准驳，不再自动晋爵。
                IA.Safe("Inst.AutoExamine", () =>
                {
                    if (!ruler) return;
                    int n = 0;
                    foreach (Hero h in IARanks.NobleHolders(p))
                    {
                        IA.Safe("Inst.ExamineOne", () =>
                        {
                            int cur = IARanks.LevelOf(h);
                            if (cur >= 8) return;                     // 亲王封顶
                            if (IARanks.IsCivilOfficial(h))
                            {
                                // 文官路线：政绩达标 → 奏请待裁，不自动落爵
                                int target = IARanks.LevelForMerit(IA.GetInt(h, "gov"));
                                if (target > cur && !IA.HasFlag(h, "qjue"))
                                {
                                    IA.SetFlag(h, "qjue", true);
                                    IA.Notify("吏部奏请：" + IARanks.Name(h) + " 政绩已及" +
                                              IARanks.Names[target] + "之格，恭候陛下亲裁晋爵。");
                                    n++;
                                }
                            }
                            else if (IARanks.TryPromote(h, true)) n++;
                        });
                    }
                    if (n > 0) IA.Log("AutoExamine: petitions/promotions = " + n);
                });

                // 吏部自动铨叙：太师在任三日一察，否则七日一次（只补空缺，不更替现任）。
                if (IATick.Today % IASanGong.StaffInterval() == 0 && !string.IsNullOrEmpty(IA.GetMeta(p, "bu_libu")))
                    OneClickStaffing(true);

                // 全图命名清扫：会话中途出生/招揽的人物立即补汉名（含父姓谱系），
                // 不必等下次读档。cn 标志内的名字不受影响。
                IAHeroNames.Apply();

                // 技能管理器清扫：复活者/旧档亡者缺 HeroDeveloper，带队募兵会崩，每日补建。
                if (IAClan.HealHeroDevelopers() > 0)
                    IA.Notify("朝廷整理宗室名籍，补录数员将佐军籍。");

                // 存档护栏：任何来源把百科文本写超 24000 字节都会让存档写坏，先截断。
                IA.SanitizeLongEncyclopedia();

                // 中书每七日自动草诏一道（免费）
                if (IATick.Today % 7 == 0 && CurrentDecree() < 0 && PostHolder("zhongshu") != null)
                {
                    int d = MBRandom.RandomInt(DecreeCount);
                    IA.SetInt(p, "decree", d);
                    IA.SetInt(p, "decree_day", IATick.Today);
                    IA.Notify("中书进呈诏草：" + DecreeName[d] + "，恭候批红。");
                }

                // 郡守政绩：每七日按治理成效涨政绩（太常寺卿在任礼乐教化，政绩倍增）
                if (IATick.Today % 7 == 0 && ruler)
                {
                    int govGain = IASanGong.GovGain();
                    foreach (Settlement st in Commanderies())
                    {
                        Hero g = Governor(st);
                        if (g == null) continue;
                        IA.SetInt(g, "gov", IA.GetInt(g, "gov") + govGain);
                        if (st.Town != null) st.Town.Prosperity += 3f;
                    }
                }

                if (ruler)
                {
                    // 三公九卿每日政务（忠诚/民兵/宿卫/国库生息/宗亲怀柔）
                    IASanGong.OnDaily();

                    // 御令军团每日损耗：影响力养凝聚士气、金库购粮直拨诸军
                    IAArmy.OnDaily();

                    // 考成法：赴任履职、十五日一查、节度使兵备与俸禄
                    IAKaoCheng.OnDaily();

                    // 锦衣卫：缇骑月费结清
                    IAJinyiwei.OnDaily();

                    // 鸿胪寺：通商岁入与邦交漂移
                    IAForeign.OnDaily();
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
                    if (counts[i] > 0) s += IARanks.ShortNames[i] + counts[i] + " ";
                return s.Length == 0 ? "尚无封爵（军职计功，功到自封）" : "封爵 " + s.TrimEnd();
            }, "");
        }
    }
}
