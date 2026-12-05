using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 御用天资：玩家一键满级 / 一键分配属性点与专精点。
    /// 全部走引擎自身的 HeroDeveloper 路径（AddAttribute / AddFocus / CheckLevel），
    /// 不直接改存档字段，不产生越界数据。
    /// </summary>
    internal static class IAPlayerPower
    {
        internal const int MaxLevelCap = 62;   // v1.5.7: SkillsRequiredForLevel(63) = int.MaxValue，CheckLevel 到此为止

        private static readonly MethodInfo _checkLevel = typeof(HeroDeveloper).GetMethod(
            "CheckLevel", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo _selectPerks = typeof(HeroDeveloper).GetMethod(
            "SelectPerks", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly CharacterAttribute[] _attrs =
        {
            DefaultCharacterAttributes.Vigor,
            DefaultCharacterAttributes.Control,
            DefaultCharacterAttributes.Endurance,
            DefaultCharacterAttributes.Cunning,
            DefaultCharacterAttributes.Social,
            DefaultCharacterAttributes.Intelligence
        };

        private static readonly SkillObject[] _skills =
        {
            DefaultSkills.OneHanded, DefaultSkills.TwoHanded, DefaultSkills.Polearm,
            DefaultSkills.Bow, DefaultSkills.Crossbow, DefaultSkills.Throwing,
            DefaultSkills.Riding, DefaultSkills.Athletics, DefaultSkills.Crafting,
            DefaultSkills.Tactics, DefaultSkills.Scouting, DefaultSkills.Roguery,
            DefaultSkills.Charm, DefaultSkills.Leadership, DefaultSkills.Trade,
            DefaultSkills.Steward, DefaultSkills.Medicine, DefaultSkills.Engineering
        };

        internal static string StatusText()
        {
            Hero p = IA.Player;
            if (p == null) return "朕尚未登场。";
            HeroDeveloper dev = p.HeroDeveloper;
            int lv = p.Level;
            int ap = dev == null ? 0 : dev.UnspentAttributePoints;
            int fp = dev == null ? 0 : dev.UnspentFocusPoints;
            string award = lv >= MaxLevelCap ? "（已至人臣之极）" : "（上限 " + MaxLevelCap + " 级）";
            return "朕：等级 " + lv + award + " ｜ 未分配属性点 " + ap + " ｜ 未分配专精点 " + fp;
        }

        /// <summary>一键满级：把总经验一次性抬到 62 级门槛，再逐次走引擎的 CheckLevel 派发升级奖励。</summary>
        internal static void MaxLevel()
        {
            IA.Safe("Power.MaxLevel", () =>
            {
                Hero p = IA.Player;
                if (p == null) { IA.Notify("朕尚未登场。"); return; }
                if (p.HeroDeveloper == null)
                {
                    IAClan.HealHeroDevelopers();   // 亡者/旧档缺技能管理器：先补齐再动等级
                }
                HeroDeveloper dev = p.HeroDeveloper;
                if (dev == null) { IA.Notify("技能管理器缺失且无法补建，暂不可升级。"); return; }

                int before = p.Level;
                if (before >= MaxLevelCap)
                {
                    IA.Notify("朕已是 " + before + " 级，无需再升。");
                    return;
                }

                // CheckLevel 非公开，反射调用；每级一次，引擎自会发属性点/专精点/升级事件。
                // 反射缺失时【不要】SetInitialLevel：旧版先抬 XP 再发现 CheckLevel 取不到，
                // 等级没升上去，TotalXp 却已超高，之后正常吃经验会一次跳几十级。
                if (_checkLevel == null) { IA.Notify("当前引擎版本不支持一键登顶（升级入口缺失），未改动经验。"); return; }
                // SetInitialLevel 是引擎公开方法：TotalXp = GetXpRequiredForLevel(n)+1。
                dev.SetInitialLevel(MaxLevelCap);
                for (int i = 0; i <= MaxLevelCap + 5; i++)
                {
                    int lv = p.Level;
                    if (lv >= MaxLevelCap) break;
                    try { _checkLevel.Invoke(dev, new object[] { true }); }
                    catch (Exception ex) { IA.LogException("Power.CheckLevel", ex); break; }
                    if (p.Level == lv) break;      // 到顶或引擎拒绝继续
                }
                int gained = p.Level - before;
                IA.Log("Power: 朕由 " + before + " 级升至 " + p.Level + " 级，得属性点 " +
                          dev.UnspentAttributePoints + "、专精点 " + dev.UnspentFocusPoints);
                IA.Notify("朕一举登顶：" + before + " → " + p.Level + " 级（+" + gained +
                          "），待分配属性 " + dev.UnspentAttributePoints + " / 专精 " + dev.UnspentFocusPoints + "。");
            });
        }

        /// <summary>一键分配：6 项属性轮流加满，18 项专精轮流铺开，直到点数用尽。</summary>
        internal static void AllocateAll()
        {
            IA.Safe("Power.AllocateAll", () =>
            {
                Hero p = IA.Player;
                if (p == null) { IA.Notify("朕尚未登场。"); return; }
                if (p.HeroDeveloper == null) IAClan.HealHeroDevelopers();
                HeroDeveloper dev = p.HeroDeveloper;
                if (dev == null) { IA.Notify("技能管理器缺失且无法补建，暂不可分配。"); return; }

                int ap0 = dev.UnspentAttributePoints;
                int fp0 = dev.UnspentFocusPoints;
                int apSpent = 0, fpSpent = 0;

                // 属性：每轮每项 +1，引擎按 MaxAttribute(10) 自动截断，超上限时换下一项。
                int ai = 0, idle = 0;
                while (dev.UnspentAttributePoints > 0 && idle < _attrs.Length * 2)
                {
                    CharacterAttribute a = _attrs[ai % _attrs.Length];
                    int before = p.GetAttributeValue(a);
                    dev.AddAttribute(a, 1, true);
                    if (p.GetAttributeValue(a) > before) { apSpent++; idle = 0; }
                    else idle++;
                    ai++;
                    if (apSpent > MaxLevelCap * 4 + 20) break;   // 硬闸，防引擎异常导致死循环
                }

                // 专精：每项最多 5 点，轮流铺开。
                // 注意：CanAddFocusToSkill 在旧档/超量点上可能恒 false，不能只看它；
                // 直接尝试 AddFocus 并以 GetFocus 实际增长为准，连续多轮全失败才停。
                int fi = 0; idle = 0;
                while (dev.UnspentFocusPoints > 0 && idle < _skills.Length * 20)
                {
                    SkillObject s = _skills[fi % _skills.Length];
                    int before = dev.GetFocus(s);
                    if (before >= 5) { idle++; fi++; continue; }   // 每项专精封顶 5：AddFocus 自身不封顶，旧版可超出注释承诺的上限
                    bool added = false;
                    try
                    {
                        dev.AddFocus(s, 1, true);
                        added = dev.GetFocus(s) > before;
                    }
                    catch (Exception ex) { IA.LogException("Power.AddFocus", ex); }
                    if (added) { fpSpent++; idle = 0; }
                    else idle++;
                    fi++;
                    if (fpSpent > MaxLevelCap * 4 + 40) break;   // 硬闸
                }

                //  perk 自动选取（引擎内部方法，失败不影响属性/专精结果）
                if (_selectPerks != null)
                {
                    try { _selectPerks.Invoke(dev, null); }
                    catch (Exception ex) { IA.LogException("Power.SelectPerks", ex); }
                }

                IA.Log("Power: 分配属性 " + apSpent + "/" + ap0 + "，专精 " + fpSpent + "/" + fp0 +
                          "；剩余属性 " + dev.UnspentAttributePoints + "、专精 " + dev.UnspentFocusPoints);
                IA.Notify("天赋已定：属性 +" + apSpent + "、专精 +" + fpSpent +
                          "（余 " + dev.UnspentAttributePoints + "/" + dev.UnspentFocusPoints + "）。");
            });
        }
    }
}
