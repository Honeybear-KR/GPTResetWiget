# 공지·댓글 진위 검증 및 시간 정규화 명세서

> 이 문서는 Tibo(`@thsottiaux`)가 다른 사용자의 글에 남긴 짧은 답변(예: `"We will reset again tomorrow"`)까지 누락 없이 감지하되, 농담·질문·타인의 요청은 걸러내기 위한 **진위 검증(Verification)**과 **시간 정규화(Normalization)** 규칙을 정의합니다.

---

## 1. 기존 버전에서 누락된 이유

예시 댓글: `@mgeorgi`의 글에 `@thsottiaux`가 남긴 답변 — `"We will reset again tomorrow"`

1. **시각 미지정 표현 미지원**: 기존 파서는 `"4pm PST"`, `"in 2 hours"`처럼 **구체적 시각/시간**이 적힌 문장만 인식해 `"tomorrow"`만 있는 문장을 건너뛰었습니다.
2. **HTML 미러 타임스탬프 손실**: `tiboreset.com/X-posts` HTML에서 태그를 일괄 제거하는 과정에서 `<time datetime="...">` 속성과 `x.com/thsottiaux/status/...` 원문 링크가 사라질 수 있었습니다.
3. **진위 판별 계층 부재**: 댓글과 답변까지 범위를 넓히면 농담(`"How about I reset every day?"`), 부정(`"No reset today"`), 타인의 요청(`"please reset tomorrow?"`)이 섞일 수 있어 별도 검증 단계가 필요했습니다.

---

## 2. 4단계 진위 검증 파이프라인 (`src\PostVerifier.cs`)

모든 공지·답변·인용 텍스트는 시간 계산 전에 아래 4단계를 통과해야 합니다.

| 단계 | 검사 항목 | 통과 조건 | 차단 예시 |
| --- | --- | --- | --- |
| **1. 작성자 진위** | `IsTrustedAuthor` | `@thsottiaux` (또는 공식 피드) | `@mgeorgi` 등 제3자 댓글 |
| **2. 텍스트 정규화** | `NormalizeText` | 앞쪽 `Replying to @...`, `@멘션`, URL, 스마트 따옴표 제거 | 본문 6자 미만 |
| **3. 부정·농담 차단** | `DenialRegex`, `JokeOrQuestionRegex` | `?` 미포함, 부정/가정/질문 패턴 미일치 | `"How about I reset...?"`, `"No reset today"`, `"maybe tomorrow"` |
| **4. 확정 예고 확인** | `CommitmentRegex` + `ExplicitFutureCueRegex` | 미래 의지 표현 + 미래 시점 단서 동시 충족 | `"We have reset yesterday"` (과거 완료 보고) |

---

## 3. 댓글·미러 수집 정규화 (`src\ApiClient.cs`)

`tiboreset.com/X-posts` HTML을 파싱할 때 태그를 지우기 전에 핵심 메타데이터를 마커로 보존합니다.

1. `<time datetime="2026-12-29T05:21:00Z">` → `[[ISO:2026-12-29T05:21:00Z]]`로 치환해 원본 작성 시각(UTC)을 정확히 확보합니다.
2. `href="https://x.com/thsottiaux/status/..."` → `[[URL:...]]`로 치환해 위젯 더블클릭 시 해당 답변 원문으로 바로 이동할 수 있게 합니다.
3. `Today` / `Yesterday` / `YYYY-MM-DD` 날짜 헤더와 `HH:MM PST/UTC` 표기도 보조 기준 시각으로 함께 지원합니다.

---

## 4. 시간 정규화 규칙 (`src\ScheduleParser.cs`)

원본 포스트 작성 시각(`postUtc`)을 Tibo의 활동 기준 시간대인 **미국 태평양 시간(PT: 겨울 PST -08:00 / 여름 PDT -07:00)**으로 환산한 뒤, 표현 유형에 따라 **정확(Exact)** 또는 **추정(Approximate)**으로 정규화합니다.

| 공지 표현 예시 | 정확도 | 정규화 기준 (PT → UTC → KST) | 위젯 표시 예시 |
| --- | --- | --- | --- |
| `"tomorrow by 4pm PST"` | `Exact` | 작성일 PT + 1일 16:00 PST → KST | `18:20:00` · `예정 리셋` |
| `"in 2 hours"` | `Exact` | 작성 시각 + 2시간 → KST | `01:59:59` · `예정 리셋` |
| `"We will reset again tomorrow"` | `Approximate` | 작성일 PT + 1일 **15:00 PT** (역대 리셋 집중 시간대) → KST | `~18:20:00` · `답변 예고` |
| `"tomorrow morning"` | `Approximate` | 작성일 PT + 1일 **09:00 PT** → KST | `~12:20:00` · `예정(추정)` |
| `"tomorrow evening / night"` | `Approximate` | 작성일 PT + 1일 **20:00 PT** → KST | `~23:20:00` · `예정(추정)` |
| `"later today"` / `"tonight"` | `Approximate` | 작성일 PT **16:00 PT** / **21:00 PT** → KST | `~04:10:00` · `예정(추정)` |
| `"on Friday"` | `Approximate` | 작성일 이후 다음 금요일 **15:00 PT** → KST | `~2d 05h` · `예정(추정)` |

### 우선순위 규칙
- 같은 날짜권(24시간 이내)에 **정확(`Exact`)** 공지와 **추정(`Approximate`)** 공지가 함께 있으면 **정확 공지를 우선** 채택합니다.
- 모든 후보는 여전히 **현재 시각 이후(`> nowUtc`)**, **7일 이내(`<= nowUtc + 7일`)**, **기완료 리셋(`last_reset_at`) 미해당** 조건을 통과해야 표시됩니다.
