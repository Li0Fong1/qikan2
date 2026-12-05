using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 每日结算闸门与通知节流。
    ///
    /// 背景（实测 mod.log 已证实）：CampaignEvents.DailyTickEvent 在「城镇等待 / 快进时间」
    /// 期间，同一个游戏日会被触发多次。旧代码没有闸门，于是
    ///   - 收税、封地贡赋、六部实效 会在一天内重复入账；
    ///   - 婚配、生育、任命 会在一天内反复执行并刷屏；
    ///   - 日志里出现 10:29:09~10:29:35 连续 20 余次「奉旨完婚」。
    /// 这里统一用「游戏日」作为幂等键，保证一天只结算一次。
    /// </summary>
    internal static class IATick
    {
        private static readonly Dictionary<string, int> LastDay = new Dictionary<string, int>();
        private static readonly Dictionary<string, float> LastNotifyAt = new Dictionary<string, float>();

        // 单调时钟：Environment.TickCount 是 int，约 24.85 天回绕一次变负数，
        // 回绕当天所有节流都会误判成「刚触发过」，提示会整片消失。用 Stopwatch 不受影响。
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        internal static float NowSeconds { get { return (float)Clock.Elapsed.TotalSeconds; } }

        internal static int Today
        {
            get
            {
                try { return (int)CampaignTime.Now.ToDays; }
                catch { return -1; }
            }
        }

        /// <summary>读档/开新档时清空，避免旧档日期挡住新档结算。</summary>
        internal static void ResetAll()
        {
            LastDay.Clear();
            LastNotifyAt.Clear();
        }

        /// <summary>同一游戏日只放行一次；返回 false 表示今天已经结算过。</summary>
        internal static bool OncePerDay(string key)
        {
            if (string.IsNullOrEmpty(key)) return true;
            int day = Today;
            if (day < 0) return true;
            int last;
            if (LastDay.TryGetValue(key, out last) && last == day) return false;
            LastDay[key] = day;
            return true;
        }

        /// <summary>
        /// 通知节流（按真实时间秒）。
        /// 用于「此地不在你手中」这类会被连点触发的失败提示，避免同一句话刷满屏幕。
        /// </summary>
        internal static bool Throttle(string key, float seconds)
        {
            if (string.IsNullOrEmpty(key)) return true;
            float now = NowSeconds;
            float last;
            if (LastNotifyAt.TryGetValue(key, out last) && now - last < seconds) return false;
            LastNotifyAt[key] = now;
            return true;
        }
    }
}
