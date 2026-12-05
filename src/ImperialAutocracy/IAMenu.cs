using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 菜单文字框架。
    ///
    /// 背景（已用 IL 反编译确认，游戏 build 125802）：
    ///   GameMenuOption.GetConditionsHold() 只会把 MenuCallbackArgs 里的
    ///   IsEnabled / Tooltip / OptionQuestData / optionLeaveType 回写到选项上，
    ///   **从不回写 Text**。所以老写法 `args.Text = new TextObject("...")` 全部失效，
    ///   选项文字永远是注册时的空字符串，界面就成了一片空白。
    ///
    /// 正确做法：直接改写 GameMenuOption.Text —— 界面每帧读取的就是它。
    /// 这里用「文字提供者」注册表 + 定时刷新，统一解决所有动态选项。
    /// </summary>
    internal static class IAMenu
    {
        private static readonly Dictionary<string, Func<string>> Providers = new Dictionary<string, Func<string>>();
        private static readonly HashSet<string> Tracked = new HashSet<string>();
        private static float _timer;
        private static string _lastMenuId = "";
        private static FieldInfo _textField;
        private static bool _textFieldResolved;

        /// <summary>
        /// GameMenuOption.Text 的公开 setter 在 125802 是 internal/private，
        /// 但它是自动属性，直接写 &lt;Text&gt;k__BackingField 即可（只解析一次，结果缓存）。
        /// </summary>
        private static FieldInfo TextField
        {
            get
            {
                if (_textFieldResolved) return _textField;
                _textFieldResolved = true;
                try
                {
                    _textField = typeof(GameMenuOption).GetField("<Text>k__BackingField",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (_textField == null)
                    {
                        PropertyInfo pi = typeof(GameMenuOption).GetProperty("Text");
                        if (pi != null && pi.CanWrite) _textField = null;
                    }
                }
                catch (Exception ex) { IA.LogException("IAMenu.TextField", ex); }
                return _textField;
            }
        }

        /// <summary>
        /// 界面文字统一样式：全角括号一律改为「 · 」分隔，界面不再出现括号解释。
        /// 所有选项文字（动态提供者与静态标签）都经过这里，单点收口，
        /// 不必逐条去改几十个文件里的字符串。
        /// </summary>
        private static string StyleText(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('（') < 0) return s;
            var sb = new System.Text.StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                if (c == '（') sb.Append(" · ");
                else if (c == '）') { }
                else sb.Append(c);
            }
            string r = sb.ToString();
            while (r.Contains(" ·  · ")) r = r.Replace(" ·  · ", " · ");
            r = r.Replace("  · ", " · ").Replace(" ·  ", " · ");
            r = r.TrimEnd(' ', '·');
            return r;
        }

        private static void SetOptionText(GameMenuOption opt, string s)
        {
            try
            {
                if (opt == null) return;
                // 允许写入空串：菜单行是否显示由条件决定，文字必须跟着状态清空。
                // 旧版遇到空串直接 return，于是「此人已卸任」之后那一行仍挂着旧文字，
                // 成了点不动的幽灵条目。
                TextObject t = new TextObject(StyleText(s) ?? "");
                FieldInfo fi = TextField;
                if (fi != null)
                {
                    fi.SetValue(opt, t);
                    return;
                }
                PropertyInfo pi = typeof(GameMenuOption).GetProperty("Text");
                if (pi != null && pi.CanWrite) pi.SetValue(opt, t, null);
            }
            catch (Exception ex) { IA.LogException("IAMenu.SetOptionText", ex); }
        }

        internal static void Track(string menuId)
        {
            if (!string.IsNullOrEmpty(menuId)) Tracked.Add(menuId);
        }

        /// <summary>登记某个选项的动态文字（替代失效的 args.Text）。</summary>
        internal static void Text(string optionId, Func<string> provider)
        {
            if (string.IsNullOrEmpty(optionId)) return;
            Providers[optionId] = provider;
        }

        /// <summary>安全条件委托：内部异常一律视为「不可用」，绝不让异常冒到引擎。</summary>
        internal static GameMenuOption.OnConditionDelegate Cond(Func<bool> f)
        {
            return a =>
            {
                try { return f != null && f(); }
                catch
                {
                    try { a.IsEnabled = false; } catch { }
                    return false;
                }
            };
        }

        /// <summary>安全后果委托：执行完顺手刷新当前菜单文字。</summary>
        internal static GameMenuOption.OnConsequenceDelegate Act(string where, Action action)
        {
            return a =>
            {
                // 旧版 IA.Safe 把异常吞得无声无息，玩家只看到「点了没反应」。
                // 现在记日志并在界面上给出一次可见反馈（同一操作 5 秒内只提示一次）。
                try
                {
                    if (action != null) action();
                }
                catch (Exception ex)
                {
                    IA.LogException("MenuAct." + where, ex);
                    if (IATick.Throttle("menuerr." + where, 5f))
                        IA.Notify("此操作未能完成（" + where + "）：" + ex.GetType().Name + "。详见 mod.log。");
                }
                // 刷新也可能抛（菜单已关闭、上下文已换），必须一并隔离，
                // 否则玩家点一次菜单就把异常冒到引擎的 consequence 派发里。
                try { RefreshCurrent(); }
                catch (Exception ex) { IA.LogException("MenuAct.Refresh." + where, ex); }
            };
        }

        internal static string CurrentMenuId
        {
            get
            {
                try
                {
                    Campaign c = Campaign.Current;
                    if (c == null) return "";
                    MenuContext mc = c.CurrentMenuContext;
                    if (mc == null || mc.GameMenu == null) return "";
                    return mc.GameMenu.StringId ?? "";
                }
                catch { return ""; }
            }
        }

        internal static GameMenu GetMenu(string menuId)
        {
            try
            {
                Campaign c = Campaign.Current;
                if (c == null || c.GameMenuManager == null) return null;
                return c.GameMenuManager.GetGameMenu(menuId);
            }
            catch (Exception ex) { IA.LogException("IAMenu.GetMenu:" + menuId, ex); return null; }
        }

        /// <summary>按 menuId 刷新一整套选项文字。</summary>
        internal static void RefreshMenu(string menuId)
        {
            RefreshMenu(GetMenu(menuId));
        }

        internal static void RefreshMenu(GameMenu menu)
        {
            if (menu == null) return;
            try
            {
                Track(menu.StringId);
                if (menu.MenuOptions == null) return;
                foreach (GameMenuOption opt in menu.MenuOptions)
                {
                    if (opt == null || opt.IdString == null) continue;
                    Func<string> f;
                    if (!Providers.TryGetValue(opt.IdString, out f) || f == null)
                    {
                        // 静态标签（注册时写死的文字）也统一去掉括号解释：
                        // 它们没有文字提供者，只能在这里就地清洗一次。
                        try
                        {
                            string raw = opt.Text != null ? opt.Text.ToString() : null;
                            if (!string.IsNullOrEmpty(raw))
                            {
                                string clean = StyleText(raw);
                                if (clean != raw) SetOptionText(opt, clean);
                            }
                        }
                        catch { }
                        continue;
                    }
                    string s = null;
                    try { s = f(); }
                    catch (Exception ex) { IA.LogException("IAMenu.provider:" + opt.IdString, ex); }
                    SetOptionText(opt, s ?? "");
                }
            }
            catch (Exception ex) { IA.LogException("IAMenu.RefreshMenu", ex); }
        }

        internal static void RefreshCurrent()
        {
            try
            {
                Campaign c = Campaign.Current;
                if (c == null) return;
                MenuContext mc = c.CurrentMenuContext;
                if (mc == null || mc.GameMenu == null) return;
                if (!Tracked.Contains(mc.GameMenu.StringId)) return;
                RefreshMenu(mc.GameMenu);
            }
            catch (Exception ex) { IA.LogException("IAMenu.RefreshCurrent", ex); }
        }

        /// <summary>
        /// 重开当前菜单。
        ///
        /// 为什么需要：菜单的行（GameMenuOptionVM）是在「进入菜单」时按当时的
        /// GameMenuOption.Text / IsEnabled 快照建出来的；事后只改 Text 并不会重排行、
        /// 也不会重新求条件，于是「下一页」点了页面状态变了、界面却纹丝不动。
        /// 我们自己的选项文字靠定时改写 Text 是显示得出来的，但行的数量与可点状态
        /// 必须靠重进菜单才会重建。翻页 / 换范围这类「原地改状态」的操作一律走这里。
        /// </summary>
        internal static void Reopen(string menuId)
        {
            if (string.IsNullOrEmpty(menuId)) return;
            IA.Safe("IAMenu.Reopen:" + menuId, () =>
            {
                Track(menuId);
                RefreshMenu(menuId);
                GameMenu.SwitchToMenu(menuId);
            });
        }

        /// <summary>翻页 / 切范围专用：执行完动作后重进该菜单，界面才会按新状态重建。</summary>
        internal static GameMenuOption.OnConsequenceDelegate ActPage(string menuId, string where, Action action)
        {
            return a =>
            {
                IA.Safe(where, action);
                try { Reopen(menuId); }
                catch (Exception ex) { IA.LogException("MenuActPage." + where, ex); }
            };
        }

        /// <summary>先把目标菜单的文字算好，再切换过去（避免出现空白首帧）。</summary>
        internal static void Open(string menuId)
        {
            IA.Safe("IAMenu.Open:" + menuId, () =>
            {
                Track(menuId);
                RefreshMenu(menuId);
                GameMenu.SwitchToMenu(menuId);
            });
        }

        /// <summary>
        /// 子菜单「返回」专用：切回来源据点的菜单（town / castle / village）。
        ///
        /// 绝不能用 GameMenu.ExitToLast——其引擎语义（125802 IL 反编译确认）是
        /// MapState.ExitMenuMode()：销毁整个菜单上下文、回大地图，但不结束 PlayerEncounter。
        /// 在村庄里后果是部队被冻在村口、点哪儿都被拉回村庄菜单，等于卡死出不来。
        /// 切回据点菜单后，原版「离开城镇/村庄」按钮照常可用、走正规 LeaveSettlement 流程。
        /// </summary>
        internal static void SettlementBack()
        {
            IA.Safe("IAMenu.SettlementBack", () =>
            {
                string id = null;
                try
                {
                    TaleWorlds.CampaignSystem.Settlements.Settlement st =
                        TaleWorlds.CampaignSystem.Settlements.Settlement.CurrentSettlement;
                    if (st != null)
                    {
                        if (st.IsTown) id = "town";
                        else if (st.IsCastle) id = "castle";
                        else if (st.IsVillage) id = "village";
                    }
                }
                catch { }
                GameMenu target = id != null ? GetMenu(id) : null;
                if (target == null)
                {
                    // 兜底：不在据点里或找不到菜单（理论不可达，四个入口都在据点菜单里）。
                    GameMenu.ExitToLast();
                    return;
                }
                Track(id);
                RefreshMenu(target);
                GameMenu.SwitchToMenu(id);
            });
        }

        /// <summary>每帧调用：进入菜单、以及驻留菜单时都保证文字是最新的。</summary>
        internal static void OnTick(float dt)
        {
            try
            {
                string cur = CurrentMenuId;
                if (cur != _lastMenuId)
                {
                    _lastMenuId = cur;
                    _timer = 0f;
                    if (cur.Length > 0) RefreshCurrent();
                    return;
                }
                if (cur.Length == 0 || !Tracked.Contains(cur)) return;
                _timer += dt;
                if (_timer < 0.3f) return;
                _timer = 0f;
                RefreshCurrent();
            }
            catch (Exception ex) { IA.LogException("IAMenu.OnTick", ex); }
        }
    }
}
