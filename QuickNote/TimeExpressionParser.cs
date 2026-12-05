using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace QuickNote
{
    /// <summary>
    /// 口语化时间识别：从便签文字里提取「今天下午3点」「明天9:30」「下周三下午2点」
    /// 等表达，返回规范化时刻与去掉时间短语后的正文。纯本地、无依赖。
    /// 无法识别时返回 false，原文保持不变，不影响老的输入习惯。
    /// </summary>
    internal static class TimeExpressionParser
    {
        // 单个表达式整体匹配：日期前缀 + 时段词 + 时刻。日期/时段可省略，
        // 但必须带时刻（点/时/冒号），且至少还有一个额外线索，避免误伤「3 个点」。
        private static readonly Regex Pattern = new Regex(
            @"(?<!\d)(?<day>今天|今日|今晚|明天|明日|明晚|后天|大后天|" +
            @"下下周[一二三四五六日天]|下周[一二三四五六日天]|下星期[一二三四五六日天]|" +
            @"星期[一二三四五六日天]|周[一二三四五六日天]|\d{1,2}月\d{1,2}[日号]|\d{1,2}/\d{1,2})?" +
            @"\s*(?<period>凌晨|早上|上午|中午|下午|傍晚|晚上|夜里)?\s*" +
            @"(?<h>\d{1,2})\s*(?<mark>点|时|:|：)\s*(?<m>\d{1,2})?\s*(?<half>半)?\s*(?<fen>分)?",
            RegexOptions.Compiled);

        /// <summary>识别文字里的时间；成功时输出正文与时刻。</summary>
        public static bool TryParse(string raw, out string cleanText, out DateTime due)
        {
            cleanText = raw ?? string.Empty;
            due = default(DateTime);
            if (string.IsNullOrEmpty(raw)) return false;

            Match match = Pattern.Match(raw);
            if (!match.Success) return false;

            string day = match.Groups["day"].Value;
            string period = match.Groups["period"].Value;
            string mark = match.Groups["mark"].Value;
            string minute = match.Groups["m"].Value;
            bool half = match.Groups["half"].Success;

            // 只有「数字 + 点」且没有任何其它线索时不当作时间（例：「三个点」）。
            bool colon = mark == ":" || mark == "：";
            if (day.Length == 0 && period.Length == 0 && !colon &&
                string.IsNullOrEmpty(minute) && !half) return false;

            int hour;
            if (!int.TryParse(match.Groups["h"].Value, out hour)) return false;
            if (hour > 23) return false;

            int min = 0;
            if (!string.IsNullOrEmpty(minute))
            {
                if (!int.TryParse(minute, out min) || min > 59) return false;
            }
            else if (half) min = 30;

            DateTime now = DateTime.Now;
            DateTime date = ResolveDay(day, now, ref period);

            if (period == "下午" || period == "傍晚" || period == "晚上" || period == "夜里" || period == "今晚")
            {
                if (hour < 12) hour += 12;
            }
            else if (period == "中午")
            {
                if (hour < 11) hour += 12;
            }
            else if (period == "凌晨" && hour == 12) hour = 0;
            else if ((period == "上午" || period == "早上") && hour == 12) hour = 0;
            else if (period.Length == 0 && !colon && hour <= 7) hour += 12;

            if (hour > 23) hour -= 24;
            DateTime candidate = new DateTime(date.Year, date.Month, date.Day, hour, min, 0);
            // 未写日期 && 算出来已过去 -> 顺延到明天；明确写了日期的保持原样。
            if (day.Length == 0 && candidate <= now) candidate = candidate.AddDays(1);
            due = candidate;

            string cleaned = raw.Remove(match.Index, match.Length)
                .Trim().TrimStart('，', ',', '、', '。').Trim();
            if (cleaned.Length == 0) return false; // 整句都是时间，保留原文
            cleanText = cleaned;
            return true;
        }

        /// <summary>把持久化字符串格式化为「今天 15:00」这类短标签。</summary>
        public static string FormatDue(string dueAt)
        {
            DateTime due;
            if (!TryParseStored(dueAt, out due)) return string.Empty;
            string day;
            DateTime today = DateTime.Today;
            if (due.Date == today) day = "今天";
            else if (due.Date == today.AddDays(1)) day = "明天";
            else if (due.Date == today.AddDays(2)) day = "后天";
            else day = due.Month + "月" + due.Day + "日";
            return day + " " + due.ToString("HH:mm");
        }

        /// <summary>解析持久化字符串，供排序 / 到期判断使用。</summary>
        public static bool TryParseStored(string dueAt, out DateTime due)
        {
            return DateTime.TryParseExact(dueAt, "yyyy-MM-ddTHH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out due);
        }

        /// <summary>规范化为可排序、可显示的 ISO 字符串。</summary>
        public static string ToStored(DateTime due)
        {
            return due.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static DateTime ResolveDay(string day, DateTime now, ref string period)
        {
            if (day == "今晚") { period = "晚上"; return now.Date; }
            if (day == "明晚") { period = "晚上"; return now.Date.AddDays(1); }
            if (day == "今天" || day == "今日") return now.Date;
            if (day == "明天" || day == "明日") return now.Date.AddDays(1);
            if (day == "后天") return now.Date.AddDays(2);
            if (day == "大后天") return now.Date.AddDays(3);

            int slash = day.IndexOf('/');
            if (slash > 0)
            {
                int m, d;
                if (int.TryParse(day.Substring(0, slash), out m) &&
                    int.TryParse(day.Substring(slash + 1), out d) &&
                    m >= 1 && m <= 12 && d >= 1 && d <= 31)
                {
                    DateTime dt = new DateTime(now.Year, m, d);
                    if (dt < now.Date) dt = dt.AddYears(1);
                    return dt;
                }
            }
            int yue = day.IndexOf('月');
            if (yue > 0)
            {
                int m, d;
                string tail = day.Substring(yue + 1);
                tail = tail.TrimEnd('日', '号');
                if (int.TryParse(day.Substring(0, yue), out m) &&
                    int.TryParse(tail, out d) &&
                    m >= 1 && m <= 12 && d >= 1 && d <= 31)
                {
                    DateTime dt = new DateTime(now.Year, m, d);
                    if (dt < now.Date) dt = dt.AddYears(1);
                    return dt;
                }
            }

            int weekEnd = day.IndexOf("星期", StringComparison.Ordinal);
            if (weekEnd >= 0)
            {
                string weekChar = day.Substring(day.Length - 1);
                DayOfWeek target = ParseWeekday(weekChar);
                bool nextWeek = day.StartsWith("下", StringComparison.Ordinal) &&
                                !day.StartsWith("下下", StringComparison.Ordinal);
                bool nextNextWeek = day.StartsWith("下下", StringComparison.Ordinal);
                int delta = ((int)target - (int)now.DayOfWeek + 7) % 7;
                if (nextWeek) delta += 7;
                if (nextNextWeek) delta += 14;
                return now.Date.AddDays(delta);
            }
            weekEnd = day.IndexOf("周", StringComparison.Ordinal);
            if (weekEnd >= 0)
            {
                string weekChar = day.Substring(day.Length - 1);
                DayOfWeek target = ParseWeekday(weekChar);
                bool nextWeek = day.StartsWith("下", StringComparison.Ordinal) &&
                                !day.StartsWith("下下", StringComparison.Ordinal);
                bool nextNextWeek = day.StartsWith("下下", StringComparison.Ordinal);
                int delta = ((int)target - (int)now.DayOfWeek + 7) % 7;
                if (nextWeek) delta += 7;
                if (nextNextWeek) delta += 14;
                return now.Date.AddDays(delta);
            }
            return now.Date;
        }

        private static DayOfWeek ParseWeekday(string c)
        {
            switch (c)
            {
                case "一": return DayOfWeek.Monday;
                case "二": return DayOfWeek.Tuesday;
                case "三": return DayOfWeek.Wednesday;
                case "四": return DayOfWeek.Thursday;
                case "五": return DayOfWeek.Friday;
                case "六": return DayOfWeek.Saturday;
                default: return DayOfWeek.Sunday; // 日 / 天
            }
        }
    }
}
