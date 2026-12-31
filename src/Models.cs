using System;

namespace GPTResetWidget
{
    public enum WidgetStatusKind
    {
        Loading,
        Idle,
        Scheduled,
        ResetConfirmed,
        Offline
    }

    public enum SchedulePrecision
    {
        Exact,
        Approximate
    }

    public enum VerificationLevel
    {
        Rejected,
        Likely,
        ConfirmedCommitment
    }

    public sealed class VerificationResult
    {
        public VerificationLevel Level { get; set; }
        public string NormalizedText { get; set; }
        public string Reason { get; set; }
        public bool IsGlobalSuppression { get; set; }
        public string SuppressionReason { get; set; }
    }

    public sealed class ParsedSchedule
    {
        public DateTime TargetUtc { get; set; }
        public DateTime PostUtc { get; set; }
        public string SourceTimeZone { get; set; }
        public string MatchedRule { get; set; }
        public string SourceKind { get; set; }
        public SchedulePrecision Precision { get; set; }
        public VerificationLevel ConfidenceLevel { get; set; }
        public string VerificationReason { get; set; }
    }

    public sealed class ResetState
    {
        public WidgetStatusKind Status { get; set; }

        /// <summary>다음 예정된 리셋 시각(UTC). 현재 기준 미래~7일 이내만 유효.</summary>
        public DateTime? ScheduledResetUtc { get; set; }

        /// <summary>예정 공지가 올라온 원본 시각(UTC).</summary>
        public DateTime? ScheduledPostUtc { get; set; }

        /// <summary>원본 공지 시각 표기에 사용된 기준 시간대 (예: PST, PT, UTC).</summary>
        public string ScheduledSourceTz { get; set; }

        /// <summary>예정 공지 출처 유형 (공지 / 답변 / 리트윗·인용 / 수동).</summary>
        public string ScheduledSourceKind { get; set; }

        /// <summary>시각이 명시되지 않아 시간대 정규화로 추정된 일정인지 여부.</summary>
        public bool IsApproximateSchedule { get; set; }

        /// <summary>모호함이 남아 독자 검증에서 '가능성 높음(Likely)'으로 분류된 일정인지 여부.</summary>
        public bool IsLikelySchedule { get; set; }

        /// <summary>진위 판정 및 정규화 사유 요약.</summary>
        public string VerificationSummary { get; set; }

        /// <summary>최신 부인/휴식 공지로 이전 후보가 무효화된 경우 사유.</summary>
        public string SuppressionSummary { get; set; }

        /// <summary>가장 최근 확인된 글로벌 리셋 시각(UTC).</summary>
        public DateTime? LastResetUtc { get; set; }

        /// <summary>24시간 내 리셋 확률 (0~100). 미수신 시 null.</summary>
        public int? Prob24h { get; set; }

        /// <summary>48시간 내 리셋 확률 (0~100). 미수신 시 null.</summary>
        public int? Prob48h { get; set; }

        /// <summary>예측 신뢰도 (low / medium / high).</summary>
        public string Confidence { get; set; }

        /// <summary>공식 시그널 또는 최근 공지 한 줄 요약.</summary>
        public string Headline { get; set; }

        /// <summary>원본 X 공지 또는 참고 URL.</summary>
        public string SourceUrl { get; set; }

        /// <summary>수동으로 입력된 예정 시각 여부.</summary>
        public bool IsManualSchedule { get; set; }

        /// <summary>마지막 API 동기화 성공 시각(UTC).</summary>
        public DateTime? LastCheckedUtc { get; set; }

        /// <summary>다음 자동 확인 예정 시각(UTC).</summary>
        public DateTime NextCheckUtc { get; set; }

        /// <summary>이미 지난 공지를 걸러낸 개수.</summary>
        public int FilteredExpiredCount { get; set; }

        /// <summary>농담/질문/부정/타인 작성/전역 부인 등으로 진위 탈락된 건수.</summary>
        public int FilteredRejectedCount { get; set; }

        /// <summary>이번 주기에서 스캔한 공지·답변·리트윗 항목 수.</summary>
        public int ScannedPostsCount { get; set; }

        /// <summary>오류 메시지 (오프라인/파싱 실패 시).</summary>
        public string ErrorMessage { get; set; }

        public ResetState()
        {
            Status = WidgetStatusKind.Loading;
            Headline = "공지 확인 중...";
            SourceUrl = "https://codex-reset.com/";
            ScheduledSourceTz = "";
            ScheduledSourceKind = "공지";
            VerificationSummary = "";
            SuppressionSummary = "";
            Confidence = "";
            ErrorMessage = "";
            NextCheckUtc = DateTime.UtcNow.AddHours(1);
        }
    }

    public sealed class AppConfig
    {
        public int WindowX { get; set; }
        public int WindowY { get; set; }
        public bool HasSavedPosition { get; set; }
        public bool AlwaysOnTop { get; set; }
        public int PollIntervalSeconds { get; set; }
        public DateTime? ManualResetUtc { get; set; }

        public AppConfig()
        {
            WindowX = 0;
            WindowY = 0;
            HasSavedPosition = false;
            AlwaysOnTop = true;
            PollIntervalSeconds = 3600; // 1시간
            ManualResetUtc = null;
        }
    }
}
