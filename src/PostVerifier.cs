using System;
using System.Text.RegularExpressions;

namespace GPTResetWidget
{
    /// <summary>
    /// Tibo(@thsottiaux)의 글/답변/인용 문구의 진위 여부를 판별하고 텍스트를 정규화합니다.
    /// 1) 작성자 진위 확인 (@thsottiaux 본인 여부)
    /// 2) 멘션/URL/따옴표 정규화
    /// 3) 부정·질문·농담·조건부 표현 차단
    /// 4) 미래 리셋 확정 예고(Commitment) 판별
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

        // 부정 / 취소 / 은퇴 농담 필터
        private static readonly Regex DenialRegex = new Regex(
            @"\b(no\s+(?:more\s+)?resets?|not\s+resetting|won't\s+reset|will\s+not\s+reset|don't\s+expect|no\s+reset\s+today|not\s+today|i\s+am\s+retired)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 질문 / 농담 / 가정 / 조건부 티징 필터
        private static readonly Regex JokeOrQuestionRegex = new Regex(
            @"\b(how\s+about|what\s+if|should\s+i|would\s+you\s+like|just\s+kidding|april\s+fools?|maybe\s+(?:tomorrow|later|reset)|might\s+reset|could\s+reset|if\s+we\s+reach|please\s+reset|can\s+you\s+reset|when\s+reset)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 확정 미래 예고 패턴 (예: "We will reset again tomorrow", "Resetting tomorrow morning")
        private static readonly Regex CommitmentRegex = new Regex(
            @"\b((?:we\s+|i\s+)?(?:will|'ll)\s+reset|resetting\b|reset\s+(?:lands?|landing|coming|scheduled|again)|(?:second|third|next|another)\s+(?:reset|one)\b|propagat(?:ing|es)\s+in\b|will\s+come\s+later)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 명시적 미래 시간 표현 (확정 예고 보조 신호)
        private static readonly Regex ExplicitFutureCueRegex = new Regex(
            @"\b(tomorrow|tonight|later\s+today|later\s+in\s+the\s+day|in\s+(?:the\s+next\s+)?(?:\d+|an?|one|two|three|four|five|six)?\s*(?:hours?|mins?|minutes?)|(?:before|by|at)\s+\d{1,2}(?::\d{2})?\s*(?:am|pm)?\s*(?:PST|PDT|PT|EST|EDT|UTC|GMT|KST))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// 작성자 핸들이 확인된 경우 @thsottiaux인지 검증합니다.
        /// (API 응답에 author 필드가 없는 공식 피드는 null/빈값 허용)
        /// </summary>
        public static bool IsTrustedAuthor(string authorHandle)
        {
            if (string.IsNullOrWhiteSpace(authorHandle))
                return true;

            string clean = authorHandle.Trim().TrimStart('@').ToLowerInvariant();
            return clean == "thsottiaux" || clean == "tibo" || clean == "codex-reset" || clean == "openai";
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

        public static VerificationResult Verify(string rawText, string authorHandle)
        {
            var result = new VerificationResult
            {
                Level = VerificationLevel.Rejected,
                NormalizedText = "",
                Reason = ""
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

            if (!ResetKeywordRegex.IsMatch(normalized))
            {
                result.Reason = "리셋 무관 글";
                return result;
            }

            if (DenialRegex.IsMatch(normalized))
            {
                result.Reason = "부정/미진행 공지 제외";
                return result;
            }

            if (normalized.Contains("?") || JokeOrQuestionRegex.IsMatch(normalized))
            {
                result.Reason = "질문/농담/조건부 티징 제외";
                return result;
            }

            bool hasCommitment = CommitmentRegex.IsMatch(normalized);
            bool hasFutureCue = ExplicitFutureCueRegex.IsMatch(normalized);

            if (hasCommitment && hasFutureCue)
            {
                result.Level = VerificationLevel.ConfirmedCommitment;
                result.Reason = "@thsottiaux 확정 예고 확인";
                return result;
            }

            if (hasFutureCue)
            {
                result.Level = VerificationLevel.ConfirmedCommitment;
                result.Reason = "미래 리셋 시각 표현 확인";
                return result;
            }

            result.Reason = "미래 예정 시점 없음 (완료 보고/일반 언급)";
            return result;
        }
    }
}
