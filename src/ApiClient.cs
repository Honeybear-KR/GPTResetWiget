using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GPTResetWidget
{
    /// <summary>
    /// codex-reset.com 공개 API + tiboreset.com/X-posts 텍스트 미러를 통합 조회합니다.
    /// 레퍼런스 사이트의 분류나 타임스탬프를 100% 신뢰하지 않고,
    /// 1) 원본 작성 시각 검증 (updated_at/날짜단독 폴백 차단)
    /// 2) PostVerifier 독자 진위 판별 + 최신 부인/휴식 선언 전역 수집
    /// 3) ScheduleParser 시간 정규화 + 기완료/만료/전역 부인 무효화
    /// 4) 확정(ConfirmedCommitment) vs 모호(Likely / 가능성 높음) 분리 채택
    /// 파이프라인으로 최종 상태를 산출합니다.
    /// </summary>
    public static class ApiClient
    {
        private const string BaseUrl = "https://codex-reset.com";
        private const string XPostsMirrorUrl = "https://tiboreset.com/X-posts";
        private const string UserAgent = "GPTResetWidget/1.5 (+local Windows desktop widget)";
        private const int TimeoutMs = 12000;

        private sealed class CandidateEntry
        {
            public ParsedSchedule Schedule;
            public string Headline;
            public string Url;
        }

        private sealed class ScanContext
        {
            public DateTime? LastResetUtc;
            public DateTime NowUtc;
            public List<CandidateEntry> Candidates = new List<CandidateEntry>();
            public DateTime? LatestSuppressionUtc;
            public string LatestSuppressionReason = "";
            public int ExpiredCount;
            public int RejectedCount;
            public int ScannedCount;

            public void RecordSuppression(DateTime postUtc, string reason)
            {
                if (!LatestSuppressionUtc.HasValue || postUtc > LatestSuppressionUtc.Value)
                {
                    LatestSuppressionUtc = postUtc;
                    LatestSuppressionReason = reason ?? "";
                }
            }
        }

        private static readonly Regex HtmlScriptStyleRegex = new Regex(
            @"<(script|style)[^>]*>.*?</\1>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex TimeTagDatetimeRegex = new Regex(
            @"<time[^>]*datetime\s*=\s*[""']([^""']+)[""'][^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex StatusHrefRegex = new Regex(
            @"href\s*=\s*[""'](https?://(?:x\.com|twitter\.com)/thsottiaux/status/\d+[^""']*)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HtmlTagRegex = new Regex(
            @"<[^>]+>",
            RegexOptions.Compiled);

        private static readonly Regex IsoMarkerRegex = new Regex(
            @"\[\[ISO:([^\]]+)\]\]",
            RegexOptions.Compiled);

        private static readonly Regex UrlMarkerRegex = new Regex(
            @"\[\[URL:([^\]]+)\]\]",
            RegexOptions.Compiled);

        private static readonly Regex MirrorDateHeaderRegex = new Regex(
            @"\b(20\d{2}-\d{2}-\d{2}|(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+\d{1,2},?\s+20\d{2})\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MirrorTimeTzRegex = new Regex(
            @"\b(\d{1,2}):(\d{2})\s*(PST|PDT|PT|EST|EDT|UTC|GMT|KST|JST)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DateOnlyIsoRegex = new Regex(
            @"^\d{4}-\d{2}-\d{2}$",
            RegexOptions.Compiled);

        public static ResetState FetchLatest(DateTime? manualResetUtc, int pollIntervalSeconds)
        {
            DateTime nowUtc = DateTime.UtcNow;
            var state = new ResetState
            {
                NextCheckUtc = nowUtc.AddSeconds(Math.Max(60, pollIntervalSeconds))
            };

            // 1) codex-reset.com 공개 API + tiboreset.com/X-posts 미러 조회
            Dictionary<string, object> forecast = GetJsonObject("/api/forecast?tz=Asia%2FSeoul");
            Dictionary<string, object> timeline = GetJsonObject("/api/timeline?group=reset&limit=15&locale=ko");
            Dictionary<string, object> feed = GetJsonObject("/api/feed?locale=ko");
            string mirrorHtml = GetText(XPostsMirrorUrl);

            if (forecast == null && timeline == null && feed == null && string.IsNullOrEmpty(mirrorHtml))
            {
                state.Status = WidgetStatusKind.Offline;
                state.ErrorMessage = "네트워크 또는 API 응답 없음";
                state.Headline = "연결 확인 필요";
                ApplyManualOverride(state, manualResetUtc, nowUtc);
                return state;
            }

            state.LastCheckedUtc = nowUtc;

            // 2) 최근 확정 리셋 시각(last_reset_at) 확보
            if (forecast != null)
            {
                Dictionary<string, object> probs = MiniJson.AsDict(GetValue(forecast, "probabilities"));
                if (probs != null)
                {
                    state.Prob24h = MiniJson.GetInt(probs, "rounded_24h");
                    state.Prob48h = MiniJson.GetInt(probs, "rounded_48h");
                }

                state.Confidence = MiniJson.GetString(forecast, "confidence") ?? "";
                DateTime? fLastReset = ParseStrictPostTimestamp(MiniJson.GetString(forecast, "last_reset_at"));
                if (fLastReset.HasValue)
                    state.LastResetUtc = fLastReset.Value;
            }

            if (timeline != null)
            {
                List<object> eventsList = MiniJson.AsList(GetValue(timeline, "events"));
                if (eventsList != null)
                {
                    foreach (object item in eventsList)
                    {
                        Dictionary<string, object> ev = MiniJson.AsDict(item);
                        if (ev == null) continue;

                        string announcementState = MiniJson.GetString(ev, "announcement_state") ?? "";
                        DateTime? announcedAt = ParseStrictPostTimestamp(MiniJson.GetString(ev, "announced_at"));
                        string url = MiniJson.GetString(ev, "url");

                        if (announcementState.Equals("announced", StringComparison.OrdinalIgnoreCase) && announcedAt.HasValue)
                        {
                            if (!state.LastResetUtc.HasValue || announcedAt.Value > state.LastResetUtc.Value)
                                state.LastResetUtc = announcedAt.Value;

                            if (!string.IsNullOrEmpty(url) && state.SourceUrl == "https://codex-reset.com/")
                                state.SourceUrl = url;
                        }
                    }
                }
            }

            // 3) 1차 패스: 모든 소스에서 후보 일정 + 최신 부인/중단 선언 수집
            var ctx = new ScanContext
            {
                LastResetUtc = state.LastResetUtc,
                NowUtc = nowUtc
            };

            if (forecast != null)
            {
                TryInspectSignal(GetValue(forecast, "official_signal"), "공지", false, ctx);
                TryInspectSignal(GetValue(forecast, "latest_alert"), "공지", false, ctx);
                TryInspectSignal(GetValue(forecast, "tease_signal"), "티징", true, ctx);
            }

            if (timeline != null)
            {
                List<object> eventsList = MiniJson.AsList(GetValue(timeline, "events"));
                if (eventsList != null)
                {
                    foreach (object item in eventsList)
                    {
                        Dictionary<string, object> ev = MiniJson.AsDict(item);
                        if (ev == null) continue;
                        InspectPostDictionary(ev, "공지", ctx);
                    }
                }
            }

            if (feed != null)
            {
                // 주의: feed 최상위 headline은 updated_at/fetched_at을 원본 작성 시각으로 폴백하지 않음
                string[] listKeys = { "posts", "items", "entries", "feed", "replies", "reposts", "retweets", "quotes", "recent" };
                foreach (string key in listKeys)
                {
                    List<object> posts = MiniJson.AsList(GetValue(feed, key));
                    if (posts == null) continue;

                    string defaultKind = key == "replies" ? "답변"
                        : (key == "reposts" || key == "retweets" || key == "quotes") ? "리트윗/인용"
                        : "공지";

                    int scannedInList = 0;
                    foreach (object pObj in posts)
                    {
                        if (scannedInList++ >= 35) break;
                        Dictionary<string, object> post = MiniJson.AsDict(pObj);
                        if (post == null) continue;

                        InspectPostDictionary(post, defaultKind, ctx);
                    }
                }
            }

            // 4) tiboreset.com/X-posts 미러 파싱 (<time datetime> 및 상태 링크 보존)
            if (!string.IsNullOrEmpty(mirrorHtml))
            {
                InspectXPostsMirrorHtml(mirrorHtml, ctx);
            }

            // 5) 2차 패스: 최신 전역 부인/휴식 선언으로 무효화된 후보 제거 후 최적 후보 선택
            string suppressionNote;
            CandidateEntry best = SelectBestCandidate(ctx, out suppressionNote);

            state.FilteredExpiredCount = ctx.ExpiredCount;
            state.FilteredRejectedCount = ctx.RejectedCount;
            state.ScannedPostsCount = ctx.ScannedCount;
            state.SuppressionSummary = suppressionNote;

            if (best != null && best.Schedule != null)
            {
                state.ScheduledResetUtc = best.Schedule.TargetUtc;
                state.ScheduledPostUtc = best.Schedule.PostUtc;
                state.ScheduledSourceTz = best.Schedule.SourceTimeZone;
                state.ScheduledSourceKind = string.IsNullOrEmpty(best.Schedule.SourceKind) ? "공지" : best.Schedule.SourceKind;
                state.IsApproximateSchedule = best.Schedule.Precision == SchedulePrecision.Approximate;
                state.IsLikelySchedule = best.Schedule.ConfidenceLevel == VerificationLevel.Likely;
                state.VerificationSummary = best.Schedule.VerificationReason ?? "";
                state.Status = WidgetStatusKind.Scheduled;
                state.Headline = !string.IsNullOrEmpty(best.Headline) ? TrimLine(best.Headline, 64) : "예정된 리셋 공지";
                if (!string.IsNullOrEmpty(best.Url)) state.SourceUrl = best.Url;
            }
            else
            {
                state.ScheduledResetUtc = null;
                state.ScheduledSourceKind = "";
                state.IsApproximateSchedule = false;
                state.IsLikelySchedule = false;
                state.VerificationSummary = "";
                state.Status = WidgetStatusKind.Idle;
                state.Headline = "예정된 리셋 없음";
            }

            ApplyManualOverride(state, manualResetUtc, nowUtc);
            return state;
        }

        private static CandidateEntry SelectBestCandidate(ScanContext ctx, out string suppressionNote)
        {
            suppressionNote = "";
            CandidateEntry best = null;

            foreach (CandidateEntry entry in ctx.Candidates)
            {
                if (entry == null || entry.Schedule == null) continue;

                // 최신 부인/중단 선언("Not today", "Last one for a bit" 등)보다 이전 또는 동시점의 후보는 무효화
                if (ctx.LatestSuppressionUtc.HasValue &&
                    entry.Schedule.PostUtc <= ctx.LatestSuppressionUtc.Value.AddMinutes(2))
                {
                    ctx.RejectedCount++;
                    suppressionNote = ctx.LatestSuppressionReason;
                    continue;
                }

                if (IsBetterCandidate(entry.Schedule, best == null ? null : best.Schedule))
                {
                    best = entry;
                }
            }

            return best;
        }

        private static bool IsBetterCandidate(ParsedSchedule candidate, ParsedSchedule current)
        {
            if (current == null) return true;

            // 1순위: 확정(ConfirmedCommitment) > 가능성 높음(Likely)
            if (candidate.ConfidenceLevel != current.ConfidenceLevel)
                return candidate.ConfidenceLevel == VerificationLevel.ConfirmedCommitment;

            // 2순위: 같은 날짜권(24시간 이내)이라면 Approximate보다 Exact 우선
            if (Math.Abs((candidate.TargetUtc - current.TargetUtc).TotalHours) <= 24)
            {
                if (candidate.Precision == SchedulePrecision.Exact && current.Precision == SchedulePrecision.Approximate)
                    return true;
                if (candidate.Precision == SchedulePrecision.Approximate && current.Precision == SchedulePrecision.Exact)
                    return false;
            }

            // 3순위: 더 가까운 예정 시각, 동률이면 더 최신 공지
            return candidate.TargetUtc < current.TargetUtc ||
                   (candidate.TargetUtc == current.TargetUtc && candidate.PostUtc > current.PostUtc);
        }

        /// <summary>
        /// 원본 포스트 작성 시각만 엄격하게 파싱합니다.
        /// 날짜 단독("2026-12-30")이나 null은 UTC/PST 날짜 밀림을 유발하므로 거부합니다.
        /// </summary>
        public static DateTime? ParseStrictPostTimestamp(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            string trimmed = raw.Trim();
            if (DateOnlyIsoRegex.IsMatch(trimmed))
                return null;

            return MiniJson.ParseIsoUtc(trimmed, true);
        }

        private static void InspectPostDictionary(
            Dictionary<string, object> post,
            string fallbackKind,
            ScanContext ctx)
        {
            string author = MiniJson.GetString(post, "author")
                ?? MiniJson.GetString(post, "username")
                ?? MiniJson.GetString(post, "handle")
                ?? MiniJson.GetString(post, "screen_name");

            // updated_at / fetched_at은 원본 작성 시각이 아니므로 절대 폴백하지 않음
            DateTime? createdAt = ParseStrictPostTimestamp(
                MiniJson.GetString(post, "created_at")
                ?? MiniJson.GetString(post, "posted_at")
                ?? MiniJson.GetString(post, "published_at")
                ?? MiniJson.GetString(post, "announced_at"));

            string postUrl = MiniJson.GetString(post, "url") ?? MiniJson.GetString(post, "source_url");
            string mainText = MiniJson.GetString(post, "text")
                ?? MiniJson.GetString(post, "summary")
                ?? MiniJson.GetString(post, "body")
                ?? MiniJson.GetString(post, "content")
                ?? MiniJson.GetString(post, "message")
                ?? MiniJson.GetString(post, "title");

            string detectedKind = DetectSourceKind(mainText, post, fallbackKind);
            if (!string.IsNullOrWhiteSpace(mainText))
            {
                TryInspectText(mainText, author, createdAt, postUrl, detectedKind, false, ctx);
            }

            // 답변/인용 텍스트 필드 추가 검사
            string[] extraTextKeys = { "reply_text", "quoted_text", "retweeted_text" };
            foreach (string key in extraTextKeys)
            {
                string extra = MiniJson.GetString(post, key);
                if (string.IsNullOrWhiteSpace(extra)) continue;
                string kind = key.Contains("reply") ? "답변" : "리트윗/인용";
                TryInspectText(extra, author, createdAt, postUrl, kind, false, ctx);
            }

            // 중첩된 quoted_status / retweeted_status / quote 객체 검사 (1단계)
            string[] nestedKeys = { "quoted_status", "retweeted_status", "quote" };
            foreach (string key in nestedKeys)
            {
                Dictionary<string, object> nested = MiniJson.AsDict(GetValue(post, key));
                if (nested == null) continue;

                string nestedText = MiniJson.GetString(nested, "text")
                    ?? MiniJson.GetString(nested, "summary")
                    ?? MiniJson.GetString(nested, "body");
                DateTime? nestedAt = ParseStrictPostTimestamp(
                    MiniJson.GetString(nested, "created_at")
                    ?? MiniJson.GetString(nested, "posted_at")
                    ?? MiniJson.GetString(nested, "announced_at")) ?? createdAt;
                string nestedUrl = MiniJson.GetString(nested, "url") ?? postUrl;

                TryInspectText(nestedText, author, nestedAt, nestedUrl, "리트윗/인용", true, ctx);
            }
        }

        /// <summary>
        /// tiboreset.com/X-posts 미러에서 <time datetime="...">, x.com/thsottiaux/status 링크,
        /// 날짜 헤더(Today/Yesterday/YYYY-MM-DD), "HH:MM PST/UTC"를 모두 보존해 파싱합니다.
        /// </summary>
        private static void InspectXPostsMirrorHtml(string html, ScanContext ctx)
        {
            try
            {
                string work = HtmlScriptStyleRegex.Replace(html, " ");
                work = TimeTagDatetimeRegex.Replace(work, "\n[[ISO:$1]] ");
                work = StatusHrefRegex.Replace(work, " [[URL:$1]] ");
                work = Regex.Replace(work, @"</?(?:p|div|li|article|section|h[1-6]|br|tr)[^>]*>", "\n", RegexOptions.IgnoreCase);
                work = HtmlTagRegex.Replace(work, " ");
                work = WebUtility.HtmlDecode(work);

                string[] rawLines = work.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                TimeSpan ptOffset = ScheduleParser.GetTimeZoneOffset("PT", ctx.NowUtc);
                DateTime todayPt = (ctx.NowUtc + ptOffset).Date;

                DateTime? currentDay = todayPt;
                DateTime? activePostUtc = null;
                string activeKind = "공지";
                string activeUrl = XPostsMirrorUrl;
                StringBuilder activeText = new StringBuilder();
                int parsedEntries = 0;

                for (int i = 0; i < rawLines.Length; i++)
                {
                    string line = Regex.Replace(rawLines[i], @"\s+", " ").Trim();
                    if (line.Length == 0) continue;

                    Match um = UrlMarkerRegex.Match(line);
                    string lineUrl = null;
                    if (um.Success)
                    {
                        lineUrl = um.Groups[1].Value;
                        line = UrlMarkerRegex.Replace(line, " ").Trim();
                    }

                    Match im = IsoMarkerRegex.Match(line);
                    if (im.Success)
                    {
                        DateTime? isoUtc = ParseStrictPostTimestamp(im.Groups[1].Value);
                        line = IsoMarkerRegex.Replace(line, " ").Trim();

                        if (isoUtc.HasValue)
                        {
                            FlushMirrorEntry(ref activePostUtc, activeText, activeKind, activeUrl, ref parsedEntries, ctx);

                            activePostUtc = isoUtc.Value;
                            activeKind = "공지";
                            activeUrl = !string.IsNullOrEmpty(lineUrl) ? lineUrl : XPostsMirrorUrl;
                            if (!string.IsNullOrEmpty(line))
                            {
                                activeKind = DetectSourceKind(line, null, activeKind);
                                activeText.Append(line).Append(' ');
                            }
                            continue;
                        }
                    }

                    if (line.Equals("Today", StringComparison.OrdinalIgnoreCase))
                    {
                        currentDay = todayPt;
                        continue;
                    }
                    if (line.Equals("Yesterday", StringComparison.OrdinalIgnoreCase))
                    {
                        currentDay = todayPt.AddDays(-1);
                        continue;
                    }
                    Match dm = MirrorDateHeaderRegex.Match(line);
                    if (dm.Success && line.Length <= 40)
                    {
                        DateTime d;
                        if (DateTime.TryParse(dm.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                        {
                            currentDay = d.Date;
                            continue;
                        }
                    }

                    Match tm = MirrorTimeTzRegex.Match(line);
                    bool startsWithPostHeader = tm.Success && (
                        line.IndexOf("@thsottiaux", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        line.StartsWith("Tibo", StringComparison.OrdinalIgnoreCase) ||
                        tm.Index == 0);

                    if (startsWithPostHeader)
                    {
                        FlushMirrorEntry(ref activePostUtc, activeText, activeKind, activeUrl, ref parsedEntries, ctx);

                        activeKind = "공지";
                        activeUrl = !string.IsNullOrEmpty(lineUrl) ? lineUrl : XPostsMirrorUrl;

                        if (currentDay.HasValue)
                        {
                            int hh, mm;
                            if (int.TryParse(tm.Groups[1].Value, out hh) && int.TryParse(tm.Groups[2].Value, out mm))
                            {
                                string tz = tm.Groups[3].Value.ToUpperInvariant();
                                DateTime localPost = new DateTime(currentDay.Value.Year, currentDay.Value.Month, currentDay.Value.Day, hh, mm, 0, DateTimeKind.Unspecified);
                                TimeSpan offset = ScheduleParser.GetTimeZoneOffset(tz, DateTime.SpecifyKind(localPost, DateTimeKind.Utc));
                                activePostUtc = DateTime.SpecifyKind(localPost - offset, DateTimeKind.Utc);
                            }
                        }

                        string remainder = line.Substring(tm.Index + tm.Length).Trim();
                        if (!string.IsNullOrEmpty(remainder))
                        {
                            activeKind = DetectSourceKind(remainder, null, activeKind);
                            activeText.Append(remainder).Append(' ');
                        }
                        continue;
                    }

                    if (activePostUtc.HasValue)
                    {
                        if (!string.IsNullOrEmpty(lineUrl))
                            activeUrl = lineUrl;

                        if (line.IndexOf("Replying to", StringComparison.OrdinalIgnoreCase) >= 0)
                            activeKind = "답변";
                        else if (line.IndexOf("Reposted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 line.IndexOf("Retweeted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 line.IndexOf("RT @", StringComparison.OrdinalIgnoreCase) >= 0)
                            activeKind = "리트윗/인용";

                        if (line.Equals("View on X", StringComparison.OrdinalIgnoreCase) ||
                            line.StartsWith("View on X ", StringComparison.OrdinalIgnoreCase))
                        {
                            FlushMirrorEntry(ref activePostUtc, activeText, activeKind, activeUrl, ref parsedEntries, ctx);
                            continue;
                        }

                        if (activeText.Length < 600)
                            activeText.Append(line).Append(' ');
                    }
                }

                FlushMirrorEntry(ref activePostUtc, activeText, activeKind, activeUrl, ref parsedEntries, ctx);
            }
            catch
            {
                // 미러 HTML 파싱 실패 시 메인 API 결과만 안전하게 사용
            }
        }

        private static void FlushMirrorEntry(
            ref DateTime? activePostUtc,
            StringBuilder activeText,
            string activeKind,
            string activeUrl,
            ref int parsedEntries,
            ScanContext ctx)
        {
            if (activePostUtc.HasValue && activeText.Length > 0 && parsedEntries < 35)
            {
                parsedEntries++;
                TryInspectText(activeText.ToString(), "thsottiaux", activePostUtc, activeUrl, activeKind, false, ctx);
            }
            activePostUtc = null;
            activeText.Clear();
        }

        private static string DetectSourceKind(string text, Dictionary<string, object> dict, string fallbackKind)
        {
            if (dict != null)
            {
                string type = (MiniJson.GetString(dict, "type") ?? MiniJson.GetString(dict, "kind") ?? "").ToLowerInvariant();
                if (type.Contains("reply")) return "답변";
                if (type.Contains("repost") || type.Contains("retweet") || type.Contains("quote")) return "리트윗/인용";

                if (!string.IsNullOrEmpty(MiniJson.GetString(dict, "in_reply_to")) ||
                    !string.IsNullOrEmpty(MiniJson.GetString(dict, "reply_to")) ||
                    IsTrue(GetValue(dict, "is_reply")))
                    return "답변";

                if (IsTrue(GetValue(dict, "is_retweet")) ||
                    IsTrue(GetValue(dict, "is_repost")) ||
                    IsTrue(GetValue(dict, "is_quote")))
                    return "리트윗/인용";
            }

            if (!string.IsNullOrEmpty(text))
            {
                if (text.IndexOf("Replying to", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "답변";
                if (text.StartsWith("RT @", StringComparison.OrdinalIgnoreCase) ||
                    text.IndexOf("Reposted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    text.IndexOf("Retweeted", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "리트윗/인용";
            }

            return string.IsNullOrEmpty(fallbackKind) ? "공지" : fallbackKind;
        }

        private static bool IsTrue(object raw)
        {
            if (raw is bool) return (bool)raw;
            if (raw is string) return string.Equals((string)raw, "true", StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private static void ApplyManualOverride(ResetState state, DateTime? manualResetUtc, DateTime nowUtc)
        {
            if (manualResetUtc.HasValue && manualResetUtc.Value > nowUtc && manualResetUtc.Value <= nowUtc.AddDays(30))
            {
                state.ScheduledResetUtc = manualResetUtc.Value;
                state.ScheduledSourceTz = "KST";
                state.ScheduledSourceKind = "수동";
                state.IsApproximateSchedule = false;
                state.IsLikelySchedule = false;
                state.VerificationSummary = "사용자 수동 지정";
                state.IsManualSchedule = true;
                state.Status = WidgetStatusKind.Scheduled;
                state.Headline = "수동 지정 예정 시각";
            }
        }

        private static void TryInspectSignal(
            object raw,
            string fallbackKind,
            bool isTeaseSignal,
            ScanContext ctx)
        {
            Dictionary<string, object> dict = MiniJson.AsDict(raw);
            if (dict == null) return;

            string author = MiniJson.GetString(dict, "author") ?? MiniJson.GetString(dict, "username");
            // updated_at은 원본 공지 시각이 아니므로 폴백하지 않음
            DateTime? postUtc = ParseStrictPostTimestamp(
                MiniJson.GetString(dict, "announced_at")
                ?? MiniJson.GetString(dict, "created_at")
                ?? MiniJson.GetString(dict, "posted_at"));

            string url = MiniJson.GetString(dict, "url") ?? MiniJson.GetString(dict, "source_url");
            string text = MiniJson.GetString(dict, "summary")
                ?? MiniJson.GetString(dict, "message")
                ?? MiniJson.GetString(dict, "text")
                ?? MiniJson.GetString(dict, "label")
                ?? MiniJson.GetString(dict, "headline");

            string kind = DetectSourceKind(text, dict, fallbackKind);

            // 원문 부인/중단 선언 감지
            string suppressReason;
            if (postUtc.HasValue && !string.IsNullOrWhiteSpace(text) &&
                PostVerifier.TryDetectGlobalSuppression(text, author, out suppressReason))
            {
                ctx.RecordSuppression(postUtc.Value, suppressReason);
            }

            // 독자 검증 원칙: API가 제공한 타임스탬프라도 원문 텍스트 검증을 반드시 통과해야 채택
            // (window_end는 예측 구간 종료 시각이므로 예정 리셋 시각에서 제외)
            VerificationResult vr = !string.IsNullOrWhiteSpace(text)
                ? PostVerifier.Verify(text, author)
                : null;

            string[] timeKeys = { "target_at", "scheduled_at", "reset_at", "eta", "expected_at" };
            foreach (string key in timeKeys)
            {
                DateTime? explicitUtc = ParseStrictPostTimestamp(MiniJson.GetString(dict, key));
                if (!explicitUtc.HasValue) continue;

                ctx.ScannedCount++;
                if (explicitUtc.Value <= ctx.NowUtc)
                {
                    ctx.ExpiredCount++;
                    continue;
                }
                if (explicitUtc.Value > ctx.NowUtc.AddDays(7))
                    continue;

                // 원문이 없거나 진위 검증에서 탈락한 API 타임스탬프는 레퍼런스 사이트 오탐 방지를 위해 차단
                if (vr == null || vr.Level == VerificationLevel.Rejected)
                {
                    ctx.RejectedCount++;
                    continue;
                }

                if (postUtc.HasValue && IsAlreadyFulfilled(postUtc, explicitUtc.Value, SchedulePrecision.Exact, ctx.LastResetUtc))
                {
                    ctx.ExpiredCount++;
                    continue;
                }

                // tease_signal, eta/expected_at, 또는 원문이 Likely 수준이면 '가능성 높음'으로 강등
                bool isWeakKey = key == "eta" || key == "expected_at";
                VerificationLevel level = (isTeaseSignal || isWeakKey || vr.Level == VerificationLevel.Likely)
                    ? VerificationLevel.Likely
                    : VerificationLevel.ConfirmedCommitment;

                var explicitSchedule = new ParsedSchedule
                {
                    TargetUtc = explicitUtc.Value,
                    PostUtc = postUtc ?? ctx.NowUtc,
                    SourceTimeZone = "UTC",
                    MatchedRule = "api-" + key,
                    SourceKind = kind,
                    Precision = isWeakKey ? SchedulePrecision.Approximate : SchedulePrecision.Exact,
                    ConfidenceLevel = level,
                    VerificationReason = level == VerificationLevel.ConfirmedCommitment
                        ? "원문 확정 + API 시각 교차 확인"
                        : "원문·API 교차 확인 (모호함 잔존 → 가능성 높음)"
                };

                ctx.Candidates.Add(new CandidateEntry
                {
                    Schedule = explicitSchedule,
                    Headline = vr.NormalizedText,
                    Url = url
                });
            }

            TryInspectText(text, author, postUtc, url, kind, isTeaseSignal, ctx);
        }

        private static void TryInspectText(
            string text,
            string authorHandle,
            DateTime? postUtc,
            string url,
            string sourceKind,
            bool forceLikely,
            ScanContext ctx)
        {
            if (string.IsNullOrWhiteSpace(text) || !postUtc.HasValue)
                return;

            ctx.ScannedCount++;

            // 0단계: @thsottiaux의 최신 부인/중단 선언 기록 ("Not today", "Last one for a bit" 등)
            string suppressReason;
            if (PostVerifier.TryDetectGlobalSuppression(text, authorHandle, out suppressReason))
            {
                ctx.RecordSuppression(postUtc.Value, suppressReason);
            }

            // 1단계: 작성자·문구 독자 진위 검증 및 텍스트 정규화
            VerificationResult vr = PostVerifier.Verify(text, authorHandle);
            if (vr.Level == VerificationLevel.Rejected)
            {
                ctx.RejectedCount++;
                return;
            }

            // 2단계: 원본 작성 시각 기준 시간 추출 및 정규화
            bool wasExpired;
            ParsedSchedule parsed = ScheduleParser.TryParseScheduled(vr.NormalizedText, postUtc.Value, ctx.NowUtc, out wasExpired);
            if (parsed == null)
            {
                if (wasExpired) ctx.ExpiredCount++;
                return;
            }

            parsed.SourceKind = sourceKind;

            // 최종 신뢰도 판정:
            // - 시각 미지정(Approximate), 티징/인용(forceLikely), 또는 완화된 표현(Likely)은 모두 Likely(가능성 높음)
            bool hasAmbiguity = forceLikely
                || vr.Level == VerificationLevel.Likely
                || parsed.Precision == SchedulePrecision.Approximate
                || sourceKind == "리트윗/인용";

            parsed.ConfidenceLevel = hasAmbiguity
                ? VerificationLevel.Likely
                : VerificationLevel.ConfirmedCommitment;

            parsed.VerificationReason = hasAmbiguity
                ? (vr.Reason + " · 시각/맥락 모호 → 가능성 높음")
                : vr.Reason;

            // 3단계: 공지 이후 이미 완료된 리셋인지 확인
            if (IsAlreadyFulfilled(parsed.PostUtc, parsed.TargetUtc, parsed.Precision, ctx.LastResetUtc))
            {
                ctx.ExpiredCount++;
                return;
            }

            ctx.Candidates.Add(new CandidateEntry
            {
                Schedule = parsed,
                Headline = vr.NormalizedText,
                Url = url
            });
        }

        public static bool IsAlreadyFulfilled(DateTime? postUtc, DateTime targetUtc, SchedulePrecision precision, DateTime? lastResetUtc)
        {
            if (!lastResetUtc.HasValue || !postUtc.HasValue)
                return false;

            if (lastResetUtc.Value < postUtc.Value.AddMinutes(-5))
                return false;

            // Exact 시각은 완료 리셋 후 6시간 이내, Approximate("tomorrow" 등)는 30시간 이내면 기완료로 판정
            double toleranceHours = precision == SchedulePrecision.Approximate ? 30.0 : 6.0;
            return targetUtc <= lastResetUtc.Value.AddHours(toleranceHours);
        }

        private static Dictionary<string, object> GetJsonObject(string relativePath)
        {
            string json = GetText(BaseUrl + relativePath);
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                return MiniJson.AsDict(MiniJson.Parse(json));
            }
            catch
            {
                return null;
            }
        }

        private static string GetText(string url)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = UserAgent;
                req.Accept = "application/json, text/html, */*";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream stream = resp.GetResponseStream())
                {
                    if (stream == null) return null;
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        return reader.ReadToEnd();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static object GetValue(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val))
                return val;
            return null;
        }

        private static string TrimLine(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string clean = text.Replace("\r", " ").Replace("\n", " ").Trim();
            while (clean.Contains("  "))
                clean = clean.Replace("  ", " ");
            if (clean.Length <= maxLen) return clean;
            return clean.Substring(0, maxLen - 1) + "…";
        }
    }
}
