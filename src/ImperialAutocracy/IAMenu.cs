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

        private static void SetOptionText(GameMenuOption opt, string s)
        {
            try
            {
                if (opt == null || string.IsNullOrEmpty(s)) return;
                TextObject t = new TextObject(s);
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
                IA.Safe(where, action);
                RefreshCurrent();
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
                    if (!Providers.TryGetValue(opt.IdString, out f) || f == null) continue;
                    string s = null;
                    try { s = f(); }
                    catch (Exception ex) { IA.LogException("IAMenu.provider:" + opt.IdString, ex); }
                    if (!string.IsNullOrEmpty(s)) SetOptionText(opt, s);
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
                Reopen(menuId);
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
