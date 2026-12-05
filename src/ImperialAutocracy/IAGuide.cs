using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 御前指引：把「这套帝制玩法从哪儿下手」摊开写一遍。
    ///
    /// 为什么需要：全 Mod 近八十个菜单，玩家读完百科仍不知道第一步该点哪；
    /// 论坛反馈里「不知道要干什么」比「功能不够」更多。这里按开国 → 用人 →
    /// 决策 → 军务 → 监察 → 外交 → 民生 的顺序给一条最短路径，只读、不写状态。
    /// </summary>
    internal static class IAGuide
    {
        internal const string MenuId = "ia_guide";

        internal static void Register(CampaignGameStarter starter)
        {
            IA.Safe("Guide.Register", () =>
            {
                starter.AddGameMenu(MenuId, "御前指引 · 从何入手",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                Row(starter, "ia_gd_1", 0, () => "一、开国：国祚社稷 定年号与国都；未定国都则百官无处朝会。");
                Row(starter, "ia_gd_2", 1, () => "二、用人：朝廷制度 → 一键铨叙 补三省六部；考成法 派郡守县令。");
                Row(starter, "ia_gd_3", 2, () => "三、决策：朝会御览 批奏折、行圣裁；内阁六部 看票拟与部务实效。");
                Row(starter, "ia_gd_4", 3, () => "四、军务：军府 定兵权与参赞；调兵遣将 点兵结军；军功爵位 授勋赐装。");
                Row(starter, "ia_gd_5", 4, () => "五、监察：锦衣卫 缉贪密查；诏狱 五等审拟（诏释/罚金/夺官/流放/处斩）。");
                Row(starter, "ia_gd_6", 5, () => "六、外交：鸿胪寺 议和、宣战、索贡、和亲、通商，成败按国力与邦交。");
                Row(starter, "ia_gd_7", 6, () => "七、民生：民心低于三十则税率折、灾害加倍；高于八十加税、忠诚日增。");
                Row(starter, "ia_gd_8", 7, () => "八、存档：状态随档保存，另有磁盘快照自愈；键版本 v2。");
                Row(starter, "ia_gd_9", 8, () => "※ 各处只读行只作展示，具体操作在下一行的入口里。");

                starter.AddGameMenuOption(MenuId, "ia_gd_back", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Guide.back", () => IAMenu.Open(IAEmpire.MenuId)),
                    true, 99, false, null);
            });
        }

        private static void Row(CampaignGameStarter starter, string optId, int order, Func<string> text)
        {
            IAMenu.Text(optId, text);
            starter.AddGameMenuOption(MenuId, optId, " ",
                IAMenu.Cond(() => IA.Player != null && !string.IsNullOrEmpty(text())),
                IAMenu.Act("Guide.noop." + optId, () => { }), false, order, false, null);
        }
    }
}
