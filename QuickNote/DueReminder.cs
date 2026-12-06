using System;

namespace QuickNote
{
    /// <summary>
    /// 待办到期前的提醒判定与文案。独立于窗体，便于冒烟测试直接验证边界。
    /// </summary>
    internal static class DueReminder
    {
        /// <summary>默认提前提醒时长（分钟）。</summary>
        public const int AheadMinutes = 10;

        /// <summary>
        /// 截止时刻是否落在 (now, now + aheadMinutes] 区间内。
        /// 已过期（差值 &lt;= 0）和更远的时间都不提醒。
        /// </summary>
        public static bool IsDueSoon(string dueAt, DateTime now, int aheadMinutes)
        {
            if (string.IsNullOrEmpty(dueAt)) return false;
            DateTime due;
            if (!DateTime.TryParse(dueAt, out due)) return false;
            double minutes = (due - now).TotalMinutes;
            return minutes > 0 && minutes <= aheadMinutes;
        }

        /// <summary>气泡正文：过长正文截断，避免托盘气泡撑得过长。</summary>
        public static string MakeText(string noteText, int aheadMinutes)
        {
            string t = noteText ?? string.Empty;
            if (t.Length > 30) t = t.Substring(0, 30) + "…";
            return aheadMinutes + " 分钟后：" + t;
        }
    }
}
