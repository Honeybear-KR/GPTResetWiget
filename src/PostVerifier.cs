using System;
using System.Text.RegularExpressions;

namespace GPTResetWidget
{
    /// <summary>
    /// Tibo(@thsottiaux)의 글/답변/인용 문구를 레퍼런스 사이트 분류와 무관하게 독자 검증하고 정규화합니다.
    /// 1) 작성자 진위 확인 (@thsottiaux 본인 여부)
    /// 2) 멘션/URL/따옴표 정규화
    /// 3) 전역 부인·휴식 선언 감지 ("Not today", "Last one for a bit" 등 → 이전 예고 무효화)
    /// 4) 부정·질문·농담·조건부 표현 차단
    /// 5) 미래 리셋 확정 예고(ConfirmedCommitment) vs 모호/추정(Likely) 분리 판별
    /// </summary>
    public static class PostVerifier
    {
        private static readonly Regex UrlRegex = new Regex(
            @"https?://\S+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex LeadingMentionRegex = new Regex(
            @"^(?:Replying\s+to\s+@\w+\s*|(?:@\w+\s+)+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ResetKeywordRegex = new Regex(
            @"\b(reset|resets|resetting|refill|refills|propagat\w*)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 전역 부인 / 휴식 / 당분간 종료 선언 (리셋 단어가 없어도 @thsottiaux 본인의 최신 부인은 유효)
        private static readonly Regex GlobalSuppressionRegex = new Regex(
            @"\b(not\s+today|no\s+(?:more\s+)?resets?(?:\s+(?:today|for\s+a\s+bit|for\s+now|planned|scheduled))?|last\s+(?:one|reset)\s+for\s+(?:a\s+bit|now|a\s+while)|not\s+resetting|won't\s+reset|will\s+not\s+reset|don't\s+expect\s+(?:a\s+|another\s+)?reset|taking\s+a\s+break\s+from\s+resets?|done\s+with\s+resets?\s+for\s+(?:now|a\s+bit)|i\s+am\s+retired)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 질문 / 농담 / 가정 / 조건부 티징 필터 (즉시 차단)
        private static readonly Regex JokeOrQuestionRegex = new Regex(
            @"\b(how\s+about|what\s+if|should\s+i|would\s+you\s+like|just\s+kidding|april\s+fools?|maybe\s+(?:tomorrow|later|reset)|might\s+reset|could\s+reset|if\s+we\s+reach|please\s+reset|can\s+you\s+reset|when\s+reset|every\s+single\s+day)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 확정 미래 실행 의지 패턴 (예: "We will reset again tomorrow", "ship a reset by 4pm PST", "Lands by 4pm PST")
        private static readonly Regex StrongCommitmentRegex = new Regex(
            @"\b((?:we\s+|i\s+)?(?:will|'ll)\s+reset|resetting\b|ship(?:ping)?\s+a\s+reset|reset\s+(?:lands?|landing|coming|scheduled|again)|(?:second|third|next|another)\s+(?:reset|one)\s+(?:lands?|landing|coming|tomorrow|today|to\s+celebrate)|lands?\s+(?:by|before|at|in|within)\b|will\s+be\s+propagated\s+by\b|propagat(?:ing|es)\s+(?:in|by)\b|tomorrow\s+there\s+is\s+another\s+one)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 약한/완화된 의지·추정 표현 (단독 또는 보조로 등장 시 Confirmed가 아닌 Likely로 강등)
        private static readonly Regex HedgedCommitmentRegex = new Regex(
            @"\b(probably|hopefully|aiming\s+(?:for|to)|trying\s+to|should\s+land|expected\s+to|likely\s+to|plan(?:ning)?\s+to)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 명시적 미래 시간 표현
        private static readonly Regex ExplicitFutureCueRegex = new Regex(
            @"\b(tomorrow|tonight|later\s+today|later\s+in\s+the\s+day|in\s+(?:the\s+next\s+)?(?:\d+|an?|one|two|three|four|five|six)?\s*(?:hours?|mins?|minutes?)|(?:before|by|at|around)\s+\d{1,2}(?::\d{2})?\s*(?:am|pm)?\s*(?:PST|PDT|PT|EST|EDT|UTC|GMT|KST)|by\s+midnight\s+(?:PST|PDT|PT|UTC)|(?:on|this|next)\s+(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// 작성자 핸들이 확인된 경우 @thsottiaux 본인인지 검증합니다.
        /// (API 응답에 author 필드가 없는 공식 피드는 null/빈값 허용하되, 제3자 계정은 차단)
        /// </summary>
        public static bool IsTrustedAuthor(string authorHandle)
        {
            if (string.IsNullOrWhiteSpace(authorHandle))
                return true;

            string clean = authorHandle.Trim().TrimStart('@').ToLowerInvariant();
            return clean == "thsottiaux" || clean == "tibo" || clean == "openai";
        }

        public static bool IsDirectTiboAuthor(string authorHandle)
        {
            if (string.IsNullOrWhiteSpace(authorHandle))
                return false;

            string clean = authorHandle.Trim().TrimStart('@').ToLowerInvariant();
            return clean == "thsottiaux" || clean == "tibo";
        }

        public static string NormalizeText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";

            string s = raw
                .Replace('\u2018', '\'')
                .Replace('\u2019', '\'')
                .Replace('\u201C', '"')
                .Replace('\u201D', '"')
                .Replace('\r', ' ')
                .Replace('\n', ' ');

            s = UrlRegex.Replace(s, " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            s = LeadingMentionRegex.Replace(s, "").Trim();
            return s;
        }

        /// <summary>
        /// @thsottiaux의 부인/휴식 선언("Not today, not today", "Last one for a bit" 등)을 감지합니다.
        /// 리셋 키워드가 생략된 짧은 부인 답글도 잡아냅니다.
        /// </summary>
        public static bool TryDetectGlobalSuppression(string rawText, string authorHandle, out string reason)
        {
            reason = "";
            if (!IsTrustedAuthor(authorHandle))
                return false;

            string normalized = NormalizeText(rawText);
            if (normalized.Length < 6)
                return false;

            Match m = GlobalSuppressionRegex.Match(normalized);
            if (m.Success)
            {
                reason = "Tibo 최신 부인/중단 공지 감지 (\"" + m.Value + "\")";
                return true;
            }

            return false;
        }

        public static VerificationResult Verify(string rawText, string authorHandle)
        {
            var result = new VerificationResult
            {
                Level = VerificationLevel.Rejected,
                NormalizedText = "",
                Reason = "",
                IsGlobalSuppression = false,
                SuppressionReason = ""
            };

            if (!IsTrustedAuthor(authorHandle))
            {
                result.Reason = "비공식 작성자 제외 (" + authorHandle + ")";
                return result;
            }

            string normalized = NormalizeText(rawText);
            result.NormalizedText = normalized;

            if (normalized.Length < 6)
            {
                result.Reason = "본문 길이 부족";
                return result;
            }

            // 전역 부인/중단 선언 여부 우선 기록
            Match suppressMatch = GlobalSuppressionRegex.Match(normalized);
            if (suppressMatch.Success)
            {
                result.IsGlobalSuppression = true;
                result.SuppressionReason = "Tibo 부인/중단 선언 (\"" + suppressMatch.Value + "\")";
                result.Reason = "부정/중단 공지 제외 (\"" + suppressMatch.Value + "\")";
                return result;
            }

            if (!ResetKeywordRegex.IsMatch(normalized) &&
                normalized.IndexOf("another one", StringComparison.OrdinalIgnoreCase) < 0)
            {
                result.Reason = "리셋 무관 글";
                return result;
            }

            if (normalized.Contains("?") || JokeOrQuestionRegex.IsMatch(normalized))
            {
                result.Reason = "질문/농담/조건부 티징 제외";
                return result;
            }

            bool hasStrongCommitment = StrongCommitmentRegex.IsMatch(normalized);
            bool hasHedged = HedgedCommitmentRegex.IsMatch(normalized);
            bool hasFutureCue = ExplicitFutureCueRegex.IsMatch(normalized);

            // 핵심: 실행 의지(Commitment) 없이 단순 시간 표현만 있으면 오탐 방지를 위해 차단
            if (!hasStrongCommitment)
            {
                if (hasHedged && hasFutureCue)
                {
                    result.Level = VerificationLevel.Likely;
                    result.Reason = "완화된 예고 표현 (가능성 높음)";
                    return result;
                }

                result.Reason = "확정 실행 의지 없음 (단순 언급/완료 보고 제외)";
                return result;
            }

            if (hasStrongCommitment && hasFutureCue)
            {
                if (hasHedged)
                {
                    result.Level = VerificationLevel.Likely;
                    result.Reason = "@thsottiaux 예고 확인 (불확실 표현 포함 → 가능성 높음)";
                    return result;
                }

                result.Level = VerificationLevel.ConfirmedCommitment;
                result.Reason = "@thsottiaux 확정 예고 확인";
                return result;
            }

            result.Reason = "미래 예정 시점 없음 (완료 보고/일반 언급)";
            return result;
        }
    }
}
