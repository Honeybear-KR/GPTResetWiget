using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GPTResetWidget
{
    /// <summary>
    /// Tibo(@thsottiaux)의 X 공지/답변 텍스트에서 예정된 리셋 시각을
    /// '원본 포스트 작성 시각(postUtc)'과 '기준 시간대'로 재계산하고 KST로 환산합니다.
    /// - 정확한 시각 명시: Exact (예: "tomorrow by 4pm PST", "in 2 hours")
    /// - 날짜/시간대만 명시: Approximate (예: "We will reset again tomorrow" → PT 오후 15:00 정규화, 가능성 높음)
    /// </summary>
    public static class ScheduleParser
    {
        private static readonly TimeZoneInfo KstZone = ResolveKstZone();

        private static readonly Regex RelativeHoursRegex = new Regex(
            @"\b(?:in|within)\s+(?:the\s+next\s+)?(\d+|an?|one|two|three|four|five|six)?\s*hours?\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RelativeMinutesRegex = new Regex(
            @"\b(?:in|within)\s+(?:the\s+next\s+)?(\d+)\s*(?:min|mins|minutes?)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ClockTimeRegex = new Regex(
            @"\b(\d{1,2})(?::(\d{2}))?\s*(am|pm)?\s*(PST|PDT|PT|EST|EDT|CST|CDT|UTC|GMT|KST|JST)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MidnightTzRegex = new Regex(
            @"\b(?:by|before|at)\s+midnight\s*(PST|PDT|PT|EST|EDT|UTC|GMT|KST)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex TomorrowRegex = new Regex(
            @"\btomorrow(?:\s+(morning|afternoon|evening|night))?\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex LaterTodayRegex = new Regex(
            @"\b(later\s+today|later\s+in\s+the\s+day|tonight)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SoonRegex = new Regex(
            @"\b(shortly|in\s+a\s+bit|very\s+soon)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex WeekdayRegex = new Regex(
            @"\b(?:on|this|next)\s+(monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>UTC 시각을 KST(한국 표준시, UTC+9)로 변환합니다.</summary>
        public static DateTime ToKst(DateTime utc)
        {
            DateTime asUtc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            if (KstZone != null)
                return TimeZoneInfo.ConvertTimeFromUtc(asUtc, KstZone);
            return asUtc.AddHours(9);
        }

        /// <summary>
        /// 진위 검증을 통과한 정규화 텍스트에서 예정 시각을 추출합니다.
        /// </summary>
        public static ParsedSchedule TryParseScheduled(string normalizedText, DateTime? postUtc, DateTime nowUtc, out bool wasExpired)
        {
            wasExpired = false;

            if (string.IsNullOrWhiteSpace(normalizedText) || !postUtc.HasValue)
                return null;

            DateTime anchorUtc = DateTime.SpecifyKind(postUtc.Value, DateTimeKind.Utc);
            double postAgeHours = (nowUtc - anchorUtc).TotalHours;

            // 1) [Exact] "in X minutes" / "within 30 mins"
            Match minMatch = RelativeMinutesRegex.Match(normalizedText);
            if (minMatch.Success)
            {
                if (postAgeHours > 24) { wasExpired = true; return null; }
                int mins;
                if (int.TryParse(minMatch.Groups[1].Value, out mins) && mins > 0 && mins <= 720)
                {
                    DateTime candidateUtc = anchorUtc.AddMinutes(mins);
                    return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, "UTC", "relative-min", SchedulePrecision.Exact, out wasExpired);
                }
            }

            // 2) [Exact] "in the next hour" / "in 2 hours"
            Match hrMatch = RelativeHoursRegex.Match(normalizedText);
            if (hrMatch.Success)
            {
                if (postAgeHours > 72) { wasExpired = true; return null; }
                int hours = ParseWordOrInt(hrMatch.Groups[1].Value, 1);
                if (hours > 0 && hours <= 72)
                {
                    DateTime candidateUtc = anchorUtc.AddHours(hours);
                    return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, "UTC", "relative-hour", SchedulePrecision.Exact, out wasExpired);
                }
            }

            // 3) [Exact] "tomorrow by 4pm PST" / "before 1pm PST today" / "at 16:00 UTC"
            Match clockMatch = ClockTimeRegex.Match(normalizedText);
            if (clockMatch.Success)
            {
                int hour;
                if (!int.TryParse(clockMatch.Groups[1].Value, out hour))
                    return null;

                int minute = 0;
                if (clockMatch.Groups[2].Success && !string.IsNullOrEmpty(clockMatch.Groups[2].Value))
                    int.TryParse(clockMatch.Groups[2].Value, out minute);

                string ampm = clockMatch.Groups[3].Value.ToLowerInvariant();
                if (ampm == "pm" && hour < 12) hour += 12;
                if (ampm == "am" && hour == 12) hour = 0;
                if (hour < 0 || hour > 23 || minute < 0 || minute > 59)
                    return null;

                string tzToken = clockMatch.Groups[4].Value.ToUpperInvariant();
                TimeSpan offset = GetTimeZoneOffset(tzToken, anchorUtc);

                DateTime anchorLocal = anchorUtc + offset;
                DateTime targetLocal = new DateTime(
                    anchorLocal.Year, anchorLocal.Month, anchorLocal.Day,
                    hour, minute, 0, DateTimeKind.Unspecified);

                string lower = normalizedText.ToLowerInvariant();
                if (lower.Contains("tomorrow"))
                {
                    targetLocal = targetLocal.AddDays(1);
                }
                else if (lower.Contains("today") || lower.Contains("tonight"))
                {
                    // 원본 포스트 작성일 기준 오늘
                }
                else if (targetLocal < anchorLocal)
                {
                    targetLocal = targetLocal.AddDays(1);
                }

                DateTime candidateUtc = DateTime.SpecifyKind(targetLocal - offset, DateTimeKind.Utc);
                return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, tzToken, "clock-time", SchedulePrecision.Exact, out wasExpired);
            }

            // 3-b) [Exact] "by midnight PST"
            Match midMatch = MidnightTzRegex.Match(normalizedText);
            if (midMatch.Success)
            {
                string tzToken = midMatch.Groups[1].Value.ToUpperInvariant();
                TimeSpan offset = GetTimeZoneOffset(tzToken, anchorUtc);
                DateTime anchorLocal = anchorUtc + offset;
                DateTime targetLocal = anchorLocal.Date.AddDays(1); // 자정 = 다음 날 00:00
                DateTime candidateUtc = DateTime.SpecifyKind(targetLocal - offset, DateTimeKind.Utc);
                return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, tzToken, "clock-midnight", SchedulePrecision.Exact, out wasExpired);
            }

            // 4) [Approximate] 날짜만 명시된 확정 예고 (예: "We will reset again tomorrow")
            //    Tibo(OpenAI 샌프란시스코)의 활동 시간대인 미국 태평양 시간(PT) 기준으로 정규화
            TimeSpan ptOffset = GetTimeZoneOffset("PT", anchorUtc);
            DateTime anchorPt = anchorUtc + ptOffset;

            Match tomMatch = TomorrowRegex.Match(normalizedText);
            if (tomMatch.Success)
            {
                // 48시간 이상 지난 "tomorrow" 글은 이미 기한 경과로 간주
                if (postAgeHours > 48) { wasExpired = true; return null; }

                string part = tomMatch.Groups[1].Value.ToLowerInvariant();
                int targetHourPt = 15; // 기본값: 역대 글로벌 리셋 집중 시간대(US 오후 3시 PT)
                if (part == "morning") targetHourPt = 9;
                else if (part == "evening" || part == "night") targetHourPt = 20;

                DateTime nextDayPt = anchorPt.Date.AddDays(1).AddHours(targetHourPt);
                DateTime candidateUtc = DateTime.SpecifyKind(nextDayPt - ptOffset, DateTimeKind.Utc);
                return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, "PT", "approx-tomorrow-" + (part == "" ? "afternoon" : part), SchedulePrecision.Approximate, out wasExpired);
            }

            Match laterMatch = LaterTodayRegex.Match(normalizedText);
            if (laterMatch.Success)
            {
                if (postAgeHours > 24) { wasExpired = true; return null; }

                string expr = laterMatch.Groups[1].Value.ToLowerInvariant();
                int targetHourPt = expr == "tonight" ? 21 : 16;
                DateTime targetPt = anchorPt.Date.AddHours(targetHourPt);
                DateTime candidateUtc = DateTime.SpecifyKind(targetPt - ptOffset, DateTimeKind.Utc);
                if (candidateUtc <= anchorUtc.AddMinutes(30))
                    candidateUtc = anchorUtc.AddHours(3);

                return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, "PT", "approx-later-today", SchedulePrecision.Approximate, out wasExpired);
            }

            Match weekMatch = WeekdayRegex.Match(normalizedText);
            if (weekMatch.Success)
            {
                if (postAgeHours > 168) { wasExpired = true; return null; }

                DayOfWeek targetDow;
                if (TryParseDayOfWeek(weekMatch.Groups[1].Value, out targetDow))
                {
                    int delta = ((int)targetDow - (int)anchorPt.DayOfWeek + 7) % 7;
                    if (delta == 0) delta = 7;
                    DateTime targetPt = anchorPt.Date.AddDays(delta).AddHours(15);
                    DateTime candidateUtc = DateTime.SpecifyKind(targetPt - ptOffset, DateTimeKind.Utc);
                    return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, "PT", "approx-weekday", SchedulePrecision.Approximate, out wasExpired);
                }
            }

            if (SoonRegex.IsMatch(normalizedText))
            {
                if (postAgeHours > 12) { wasExpired = true; return null; }

                DateTime candidateUtc = anchorUtc.AddHours(1);
                return ValidateCandidate(candidateUtc, anchorUtc, nowUtc, "UTC", "approx-soon", SchedulePrecision.Approximate, out wasExpired);
            }

            return null;
        }

        private static ParsedSchedule ValidateCandidate(
            DateTime candidateUtc,
            DateTime postUtc,
            DateTime nowUtc,
            string sourceTz,
            string rule,
            SchedulePrecision precision,
            out bool wasExpired)
        {
            wasExpired = false;

            if (candidateUtc <= nowUtc)
            {
                wasExpired = true;
                return null;
            }

            // 최근 1주일(7일) 이내 예정만 유효
            if (candidateUtc > nowUtc.AddDays(7))
                return null;

            return new ParsedSchedule
            {
                TargetUtc = candidateUtc,
                PostUtc = postUtc,
                SourceTimeZone = sourceTz,
                MatchedRule = rule,
                Precision = precision,
                ConfidenceLevel = precision == SchedulePrecision.Exact
                    ? VerificationLevel.ConfirmedCommitment
                    : VerificationLevel.Likely
            };
        }

        public static TimeSpan GetTimeZoneOffset(string tz, DateTime refUtc)
        {
            switch (tz)
            {
                case "PST": return TimeSpan.FromHours(-8);
                case "PDT": return TimeSpan.FromHours(-7);
                case "PT":
                    return IsUsZoneDst("Pacific Standard Time", refUtc) ? TimeSpan.FromHours(-7) : TimeSpan.FromHours(-8);
                case "EST": return TimeSpan.FromHours(-5);
                case "EDT": return TimeSpan.FromHours(-4);
                case "CST": return TimeSpan.FromHours(-6);
                case "CDT": return TimeSpan.FromHours(-5);
                case "KST":
                case "JST":
                    return TimeSpan.FromHours(9);
                case "UTC":
                case "GMT":
                default:
                    return TimeSpan.Zero;
            }
        }

        private static bool IsUsZoneDst(string windowsId, DateTime utc)
        {
            try
            {
                TimeZoneInfo tzi = TimeZoneInfo.FindSystemTimeZoneById(windowsId);
                return tzi.IsDaylightSavingTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
            }
            catch
            {
                return utc.Month >= 4 && utc.Month <= 10;
            }
        }

        private static TimeZoneInfo ResolveKstZone()
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("Korea Standard Time");
            }
            catch
            {
                return null;
            }
        }

        private static bool TryParseDayOfWeek(string name, out DayOfWeek dow)
        {
            switch (name.Trim().ToLowerInvariant())
            {
                case "sunday": dow = DayOfWeek.Sunday; return true;
                case "monday": dow = DayOfWeek.Monday; return true;
                case "tuesday": dow = DayOfWeek.Tuesday; return true;
                case "wednesday": dow = DayOfWeek.Wednesday; return true;
                case "thursday": dow = DayOfWeek.Thursday; return true;
                case "friday": dow = DayOfWeek.Friday; return true;
                case "saturday": dow = DayOfWeek.Saturday; return true;
                default: dow = DayOfWeek.Sunday; return false;
            }
        }

        private static int ParseWordOrInt(string token, int defaultValue)
        {
            if (string.IsNullOrWhiteSpace(token)) return defaultValue;
            string t = token.Trim().ToLowerInvariant();
            int n;
            if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                return n;

            switch (t)
            {
                case "a":
                case "an":
                case "one": return 1;
                case "two": return 2;
                case "three": return 3;
                case "four": return 4;
                case "five": return 5;
                case "six": return 6;
                default: return defaultValue;
            }
        }
    }
}
