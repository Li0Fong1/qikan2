using System;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;

namespace ImperialAutocracy
{
    /// <summary>
    /// 游戏规则覆写：把玩家家族的同伴上限提到 108。
    ///
    /// 原理（已用 Mono.Cecil 在 TaleWorlds.CampaignSystem.dll 上核实）：
    ///   Clan.CompanionLimit 是只读属性，getter 直接转调
    ///   Campaign.Current.Models.ClanTierModel.GetCompanionLimit(clan)，
    ///   GameModels 里该模型存在私有字段 &lt;ClanTierModel&gt;k__BackingField。
    /// 因此派生一个 DefaultClanTierModel 子类替换该字段即可，仅影响玩家家族，
    /// 不触碰其它家族、不改存档结构、不需要 Harmony。
    /// </summary>
    public class IAClanTierModel : DefaultClanTierModel
    {
        /// <summary>玩家家族同伴上限。2026-12-13 用户决策：放宽到 800，使规则真实生效
        /// （原 108 远低于批量科举措拔/臣子招募的存量 727，形同虚设）。</summary>
        public const int PlayerCompanionLimit = 800;

        public override int GetCompanionLimit(Clan clan)
        {
            try
            {
                if (clan != null && Clan.PlayerClan != null && clan == Clan.PlayerClan)
                    return PlayerCompanionLimit;
            }
            catch { }
            return base.GetCompanionLimit(clan);
        }
    }

    /// <summary>规则安装与查询。</summary>
    internal static class IAGameRules
    {
        internal static bool Installed { get; private set; }

        internal static void Install()
        {
            IA.Safe("Rules.Install", () =>
            {
                if (Campaign.Current == null) return;
                var models = Campaign.Current.Models;
                if (models == null) return;

                if (models.ClanTierModel is IAClanTierModel)
                {
                    Installed = true;
                    return;
                }

                FieldInfo field = null;
                foreach (var f in models.GetType().GetFields(BindingFlags.Instance |
                                                             BindingFlags.NonPublic |
                                                             BindingFlags.Public))
                {
                    if (f.Name.IndexOf("ClanTierModel", StringComparison.Ordinal) >= 0)
                    {
                        field = f;
                        break;
                    }
                }

                if (field == null)
                {
                    IA.Log("IAGameRules: ClanTierModel backing field not found, companion limit unchanged.");
                    return;
                }

                string oldName = models.ClanTierModel != null ? models.ClanTierModel.GetType().Name : "null";
                field.SetValue(models, new IAClanTierModel());
                Installed = true;
                IA.Log("IAGameRules installed: player clan companion limit = " +
                       IAClanTierModel.PlayerCompanionLimit + " (replaced " + oldName + ")");
            });
        }

        /// <summary>形如「108 上限 · 已有 12 人」。</summary>
        internal static string CompanionLimitText()
        {
            return IA.Safe("Rules.LimitText", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return "";
                int limit = p.Clan.CompanionLimit;
                int have = p.Clan.Companions != null ? p.Clan.Companions.Count : 0;
                return "同伴上限 " + limit + "（已有 " + have + "）";
            }, "");
        }
    }
}
