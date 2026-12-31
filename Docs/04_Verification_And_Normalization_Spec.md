# 공지·댓글 독자 검증 및 시간 정규화 명세서

> 이 문서는 Tibo(`@thsottiaux`)의 공지·답변·인용을 추적할 때 **레퍼런스 사이트의 분류나 타임스탬프를 100% 신뢰하지 않고 위젯이 독자적으로 진위를 판별**하기 위한 검증(Verification), 전역 부인 오버라이드(Global Suppression), 신뢰도 분류(`확정` vs `가능성 높음`), 시간 정규화(Normalization) 규칙을 정의합니다.

---

## 1. 실제 오탐 사례 분석 (2026-12-31 10:31 KST 오탐)

### 당시 실제 상황
- **2026-12-29 09:58 KST** (`Dec 28, 4:58 PM PST`): `@mgeorgi`에게 `"We will reset again tomorrow"` 답변 (PST 기준 12월 29일 리셋 예고).
- **2026-12-30 10:37 KST** (`Dec 29, 5:37 PM PST`): 실제 글로벌 리셋 실행 및 공지 — `"OK. We're going, will be propagated by 6pm PST. Last one for a bit..."` (당분간 마지막 리셋 명시).
- **2026-12-31 오전** (`Dec 30 오후 PST`): `@TimJayas`에게 `"Not today, not today"` 답변으로 당일 리셋 없음을 재확인.

### 오탐 발생 원인 (구버전 한계)
1. **API 타임스탬프 무검증 채택**: `TryInspectSignal`이 `official_signal`·`latest_alert`·`tease_signal`의 `target_at`/`eta`/`window_end`를 원문 검증 없이 바로 `Exact` 확정 일정으로 채택.
2. **`updated_at`/`fetched_at` 및 날짜 단독 문자열 폴백**: 원본 작성 시각이 비어 있거나 UTC 날짜 단독(`2026-12-30`)으로 기록된 경우 `"tomorrow"`가 하루 밀려 12월 31일로 계산되고, 기완료 필터(`+6h`)를 통과.
3. **최신 부인/휴식 선언의 전역 무효화 부재**: `"Last one for a bit"`, `"Not today, not today"`가 해당 글 1건만 제외할 뿐 이전 예고·외부 시그널을 취소하지 못함.
4. **단독 시간 표현 통과**: 실행 의지 표현(`Commitment`) 없이 시간 단어(`hasFutureCue`)만 있어도 확정으로 통과.
5. **신뢰도 계층 부재**: 확정 공지와 모호한 추정 신호를 구분하는 `(가능성 높음)` 상태가 없음.

---

## 2. 독자 검증 파이프라인 (`src\PostVerifier.cs`, `src\ApiClient.cs`)

모든 공지·답변·인용·API 시그널은 아래 단계를 거쳐 독자 판별합니다.

| 단계 | 검사 항목 | 통과/처리 규칙 | 차단·강등 예시 |
| --- | --- | --- | --- |
| **0. 전역 부인 감지** | `TryDetectGlobalSuppression` | `@thsottiaux`의 부인/중단 선언 시각(`LatestSuppressionUtc`) 기록 (리셋 키워드 생략 글 포함) | `"Not today, not today"`, `"Last one for a bit"`, `"No reset today"` → 이전/동시점 후보 전부 무효화 |
| **1. 작성자·시각 검증** | `IsTrustedAuthor`, `ParseStrictPostTimestamp` | `@thsottiaux`/`tibo`/`openai`만 허용, `updated_at`/`fetched_at` 및 날짜 단독(`YYYY-MM-DD`) 차단 | 제3자 댓글, UTC 날짜 단독 기록, 사이트 갱신 시각 폴백 |
| **2. 텍스트 정규화** | `NormalizeText` | 앞쪽 `Replying to @...`, `@멘션`, URL, 스마트 따옴표 제거 | 본문 6자 미만 |
| **3. 부정·농담 차단** | `GlobalSuppressionRegex`, `JokeOrQuestionRegex` | `?` 미포함, 부정/가정/질문/농담 패턴 미일치 | `"How about I reset every single day?"`, `"maybe tomorrow"` |
| **4. 의지·모호성 판별** | `StrongCommitmentRegex`, `HedgedCommitmentRegex` | 실행 의지 없는 단순 시간 언급 차단, 완화 표현·시각 미지정·티징·인용은 `Likely`로 강등 | `"aiming for tomorrow"`, `"We will reset again tomorrow"` → **`예정(가능성 높음)`** |
| **5. API 교차 검증** | `TryInspectSignal` | `window_end` 제외, API 타임스탬프도 원문 검증 통과 필수 (`tease_signal`/`eta`는 최대 `Likely`) | 원문 근거 없는 API 단독 `target_at`/`eta` 차단 |

---

## 3. 신뢰도 3단계 및 위젯 상태 표기 (`src\Models.cs`, `src\WidgetForm.cs`)

| 신뢰도 (`VerificationLevel`) | 판정 조건 | 위젯 배지 / 툴팁 표기 |
| --- | --- | --- |
| `Rejected` (차단) | 타인 글, 질문/농담, 실행 의지 없음, 원문 없는 API 시각, 최신 부인 이후 잔존 후보, 기완료/만료 | 표시 안 함 (`예정된 리셋 없음` + 툴팁에 차단 사유 표시) |
| `Likely` (가능성 높음) | 원문 의지는 확인되나 시각 미지정(`Approximate`), 완화 표현(`aiming for`/`probably`), `tease_signal`, `리트윗/인용`, `eta`/`expected_at` | 배지 **`예정(가능성 높음)`**, 툴팁·트레이·알림에 **`(가능성 높음)`** 병기 |
| `ConfirmedCommitment` (확정) | `@thsottiaux` 원문에서 명확한 실행 의지 + 구체적 시각(`Exact`) 확인 및 최신 부인 없음 | 배지 `예정 리셋` 또는 `답변 확정` |

---

## 4. 시간 정규화 및 기완료 판정 규칙 (`src\ScheduleParser.cs`, `src\ApiClient.cs`)

원본 포스트 작성 시각(`postUtc`)을 **미국 태평양 시간(PT: PST -08:00 / PDT -07:00)** 기준으로 환산한 뒤 UTC → KST로 변환합니다.

| 공지 표현 예시 | 정확도 | 신뢰도 | 정규화 기준 (PT → UTC → KST) |
| --- | --- | --- | --- |
| `"tomorrow by 4pm PST"` | `Exact` | `ConfirmedCommitment` | 작성일 PT + 1일 16:00 PST → KST |
| `"in 2 hours"` | `Exact` | `ConfirmedCommitment` | 작성 시각 + 2시간 → KST (작성 72h 초과 시 만료) |
| `"by midnight PST"` | `Exact` | `ConfirmedCommitment` | 작성일 PT 다음 날 00:00 PST → KST |
| `"We will reset again tomorrow"` | `Approximate` | **`Likely` (가능성 높음)** | 작성일 PT + 1일 **15:00 PT** → KST (작성 48h 초과 시 만료) |
| `"later today"` / `"tonight"` | `Approximate` | **`Likely` (가능성 높음)** | 작성일 PT **16:00 PT** / **21:00 PT** → KST (작성 24h 초과 시 만료) |

### 기완료 및 우선순위 규칙
- **기완료 필터 (`IsAlreadyFulfilled`)**: 공지 이후 실제 글로벌 리셋(`last_reset_at`)이 발생한 경우, `Exact` 후보는 완료 후 **6시간 이내**, `Approximate` 후보(`tomorrow` 등)는 **30시간 이내** 예정 시각이면 이미 이행된 공지로 제외합니다.
- **후보 우선순위**: `ConfirmedCommitment` > `Likely`, 같은 신뢰도·24시간 이내면 `Exact` > `Approximate`, 이후 가장 가까운 미래 시각 순으로 채택합니다.
