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
            @"本周[一二三四五六日天]|本星期[一二三四五六日天]|" +
            @"星期[一二三四五六日天]|周[一二三四五六日天]|\d{1,2}月\d{1,2}[日号]|\d{1,2}/\d{1,2})?" +
            @"\s*(?<period>凌晨|早上|上午|中午|下午|傍晚|晚上|夜里)?\s*" +
            @"(?<h>\d{1,2})\s*(?<mark>点|时|:|：)\s*(?<m>\d{1,2})?\s*(?<half>半)?\s*(?<fen>分)?",
            RegexOptions.Compiled);

        // 相对时间："两分钟后提交周报" / "半小时后开会" / "3天后交"。
        // 必须带"后/之后/以后"后缀，避免误伤"3天工期""5分钟"这类纯数量。
        private static readonly Regex RelativePattern = new Regex(
            @"(?<num>\d{1,3}|[一二两三四五六七八九十]{1,3}|半)\s*" +
            @"(?<unit>小时|分钟|秒钟|星期|周|天|分|秒)\s*(?<suffix>之后|以后|后)",
            RegexOptions.Compiled);

        /// <summary>识别文字里的时间；成功时输出正文与时刻。</summary>
        public static bool TryParse(string raw, out string cleanText, out DateTime due)
        {
            cleanText = raw ?? string.Empty;
            due = default(DateTime);
            if (string.IsNullOrEmpty(raw)) return false;

            // 相对时间优先："两分钟后"这类没有"点/时/:"，先单独处理。
            Match rel = RelativePattern.Match(raw);
            if (rel.Success)
            {
                double amount;
                double unitMinutes;
                switch (rel.Groups["unit"].Value)
                {
                    case "秒钟": case "秒": unitMinutes = 1.0 / 60.0; break;
                    case "分钟": case "分": unitMinutes = 1.0; break;
                    case "小时": unitMinutes = 60.0; break;
                    case "星期": case "周": unitMinutes = 7.0 * 24 * 60; break;
                    default: unitMinutes = 24.0 * 60; break; // 天
                }
                if (!TryNumber(rel.Groups["num"].Value, out amount)) return false;
                double totalMinutes = amount * unitMinutes;
                if (totalMinutes <= 0 || totalMinutes > 365.0 * 24 * 60) return false;
                due = DateTime.Now.AddMinutes(totalMinutes);

                string relCleaned = raw.Remove(rel.Index, rel.Length)
                    .Trim().TrimStart('，', ',', '、', '。').Trim();
                cleanText = relCleaned.Length == 0 ? raw : relCleaned;
                return true;
            }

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
            // v1.9.2：纯时间输入（如"下周六 9 点"）整句被剥离后不再丢弃，
            // 保留原文作为正文，同时把识别出的时刻写入 dueAt 并置顶显示。
            if (cleaned.Length == 0) cleaned = raw;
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
            if (weekEnd >= 0) return ResolveWeekday(day, now);
            weekEnd = day.IndexOf("周", StringComparison.Ordinal);
            if (weekEnd >= 0) return ResolveWeekday(day, now);
            return now.Date;
        }

        /// <summary>
        /// 解析「周三 / 下周三 / 下下周三」。中文习惯以**周一**为一周起点，
        /// 而 .NET 的 DayOfWeek 以周日为 0，两者相差一天，是"下周六算错一周"的根因。
        /// 这里统一换算成"距今天还有几天"：
        ///   - 本周X（无"下"）：下一次出现该星期几；恰好是今天则算今天。
        ///   - 下周X：下一个自然周的该星期几（至少 1 天以后）。
        ///   - 下下周X：再往后一周。
        /// </summary>
        private static DateTime ResolveWeekday(string day, DateTime now)
        {
            string weekChar = day.Substring(day.Length - 1);
            DayOfWeek target = ParseWeekday(weekChar);

            // 换成周一=0..周日=6 的中国习惯索引
            int todayIdx = ((int)now.DayOfWeek + 6) % 7;
            int targetIdx = ((int)target + 6) % 7;

            bool nextNext = day.StartsWith("下下", StringComparison.Ordinal);
            bool next = day.StartsWith("下", StringComparison.Ordinal) && !nextNext;

            int delta;
            if (next || nextNext)
            {
                // "下周X" = 本周X（以周一为起点） + 7，不受"今天是否正好是X"影响。
                // 今天周日、目标周六时：本周六已过，+7 正好是下一个周六（12/12）。
                delta = targetIdx - todayIdx + 7;
                if (nextNext) delta += 7;
            }
            else
            {
                // 裸"周X"：下一次出现该星期几；恰好是今天则算今天。
                delta = (targetIdx - todayIdx + 7) % 7;
            }
            return now.Date.AddDays(delta);
        }

        /// <summary>解析数量：阿拉伯数字、中文数字（一~十/两）、半。</summary>
        private static bool TryNumber(string token, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(token)) return false;
            if (double.TryParse(token, out value)) return true;

            int integerPart;
            switch (token)
            {
                case "半": value = 0.5; return true;
                case "两": case "二": value = 2; return true;
                case "一": value = 1; return true;
                case "三": value = 3; return true;
                case "四": value = 4; return true;
                case "五": value = 5; return true;
                case "六": value = 6; return true;
                case "七": value = 7; return true;
                case "八": value = 8; return true;
                case "九": value = 9; return true;
                case "十": value = 10; return true;
            }
            // 十一 ~ 十九
            if (token.Length == 2 && token[0] == '十' &&
                int.TryParse(token[1].ToString(), out integerPart))
            {
                value = 10 + integerPart;
                return true;
            }
            // 二十 / 二十一 ... 二十九
            if (token.Length >= 2 && token[0] == '二' && token[1] == '十')
            {
                int tens = 20;
                if (token.Length == 2) { value = tens; return true; }
                if (int.TryParse(token[2].ToString(), out integerPart))
                {
                    value = tens + integerPart;
                    return true;
                }
            }
            return false;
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
