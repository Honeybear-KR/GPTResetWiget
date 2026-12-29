# 주요 모듈 소개 및 데이터 흐름 가이드

이 문서는 `src\` 폴더에 있는 각 모듈이 어떤 역할을 하며, 서로 어떻게 연결되어 동작하는지 설명합니다.

---

## 전체 데이터 흐름

```text
[1시간 타이머 / 새로고침 클릭]
            │
            ▼
       ApiClient.cs ──(HTTP GET)──▶ codex-reset.com (/api/forecast, /timeline, /feed)
            │
            ├─▶ MiniJson.cs       (JSON 문자열 → Dictionary / List)
            └─▶ ScheduleParser.cs (공지 텍스트 → 예정 리셋 UTC 시각)
            │
            ▼
       ResetState (Models.cs)
            │
            ▼
       WidgetForm.cs ──(1초 타이머, 변경 시에만 다시 그림)──▶ 데스크탑 플로팅 카드 & 트레이
            │
            └─▶ ConfigStore.cs (%APPDATA%\GPTResetWidget\config.ini 저장/복원)
```

---

## 모듈별 상세 설명

### 1. `Program.cs` — 프로그램 진입점
- **역할**: 앱이 처음 시작될 때 실행되는 출발점입니다.
- **핵심 코드**:
  - `Mutex("Local\\GPTResetWidget_SingleInstance")`: 같은 위젯이 두 번 실행되지 않도록 막습니다.
  - `ServicePointManager.SecurityProtocol = Tls12 | ...`: 최신 HTTPS API 서버와 안전하게 통신하도록 TLS 1.2를 활성화합니다.
  - `ConfigStore.Load()`로 이전 위치·설정을 불러온 뒤 `WidgetForm`을 띄웁니다.

### 2. `Models.cs` — 데이터 모델
- **역할**: 모듈 간에 주고받는 상태 객체와 설정 객체를 정의합니다.
- **주요 타입**:
  - `WidgetStatusKind`: `Loading`, `Idle`, `Scheduled`, `ResetConfirmed`, `Offline`
  - `ResetState`: 예정 리셋 UTC 시각, 최근 리셋 UTC 시각, 24h/48h 확률, 요약 문구, 원본 URL 등 화면 표시에 필요한 모든 정보
  - `AppConfig`: 창 좌표(`WindowX`, `WindowY`), `AlwaysOnTop`, 폴링 주기(`PollIntervalSeconds`), 수동 지정 시각(`ManualResetUtc`)

### 3. `MiniJson.cs` — 초경량 JSON 파서
- **역할**: `Newtonsoft.Json` 같은 무거운 외부 패키지 없이 API 응답을 파싱합니다.
- **장점**: 실행 파일 용량 증가가 거의 없고, 추가 DLL 배포가 필요 없습니다.
- **주요 메서드**: `Parse(json)`, `AsDict`, `AsList`, `GetString`, `GetInt`, `ParseIsoUtc`

### 4. `ScheduleParser.cs` — 원본 작성 시각 기준 예정 시각 추출 & KST 환산기
- **역할**: Tibo(`@thsottiaux`)가 X에 올린 공지 문장에서 미래의 예정 리셋 시각을 **원본 포스트 작성 시각(`postUtc`) 기준**으로 재계산하고, 한국 표준시(**KST, UTC+9**)로 환산해 표시합니다.
- **이미 지난 리셋이 표시되는 것을 막는 4중 보정 규칙**:
  1. **작성 시각 필수**: `postUtc`가 없는 공지는 현재 시각으로 임의 추정하지 않고 건너뜁니다. (어제 올린 `"today"` 공지가 오늘로 밀리는 현상 방지)
  2. **작성일 기준 날짜 해석**: `"tomorrow"`, `"today"`, 날짜 미명시 시각은 **현재 시각**이 아닌 **원본 포스트의 기준 시간대 날짜**와 비교해 계산합니다.
  3. **엄격한 미래 & 1주일(7일) 필터**: 계산된 시각이 `nowUtc` 이하(이미 지남)이거나 `nowUtc + 7일` 초과이면 제외합니다.
  4. **기완료 리셋 제외 (`ApiClient.IsAlreadyFulfilled`)**: 공지 이후에 이미 확정 리셋(`last_reset_at`)이 실행되었다면 해당 예정 공지는 완료된 것으로 간주해 제외합니다.
- **지원 타임존**: `PST`(-8), `PDT`(-7), `PT`(서머타임 자동 보정), `EST`(-5), `EDT`(-4), `CST`(-6), `CDT`(-5), `UTC`/`GMT`(0), `KST`/`JST`(+9)
- **KST 변환 헬퍼**: `ScheduleParser.ToKst(utc)` — Windows `"Korea Standard Time"` 시간대를 사용해 모든 화면·툴팁·알림 시각을 KST로 통일합니다.

### 5. `ApiClient.cs` — 공개 API 통신 모듈
- **역할**: `codex-reset.com`의 3개 엔드포인트를 순서대로 조회해 하나의 `ResetState`로 합칩니다.
- **조회 순서**:
  1. `/api/forecast?tz=Asia%2FSeoul` — 확률, 최근 리셋 시각, 공식 시그널 확인
  2. `/api/timeline?group=reset&limit=5&locale=ko` — 확정된 최신 리셋 이력 확인
  3. `/api/feed?locale=ko` — 아직 `ScheduledResetUtc`를 못 찾았을 때만 최신 공지 스캔
- **수동 우선 원칙**: 사용자가 `ManualTimeDialog`로 미래 시각을 직접 지정해 둔 경우 해당 시각을 우선 표시합니다.

### 6. `ConfigStore.cs` — 설정 저장소
- **역할**: 위젯을 종료했다가 다시 켜도 위치와 옵션이 유지되도록 합니다.
- **저장 경로**: `%APPDATA%\GPTResetWidget\config.ini`
- **예외 처리**: 파일이 손상되었거나 권한 문제가 있어도 앱이 죽지 않고 기본값으로 안전하게 시작합니다.

### 7. `ManualTimeDialog.cs` — 수동 시간 입력 창
- **역할**: 공지 문구가 비정형적이어서 자동 파싱이 안 될 때 사용자가 직접 예정 시각을 넣을 수 있는 미니 다이얼로그입니다.
- **버튼**: `초기화`(수동 설정 해제) / `적용` / `취소`

### 8. `WidgetForm.cs` — 플로팅 위젯 UI
- **역할**: 화면에 보이는 둥근 다크 카드, 마우스 드래그, 우클릭 메뉴, 시스템 트레이 아이콘, 풍선 알림을 모두 관리합니다.
- **효율 최적화 포인트**:
  - `OptimizedDoubleBuffer`: 화면 깜빡임 제거
  - `BuildRenderKey()`: 직전 프레임과 텍스트·상태가 같으면 다시 그리지 않음
  - `Task.Run(...)`: HTTP 요청을 백그라운드 스레드에서 실행해 UI 멈춤(프리징) 방지
  - `WS_EX_TOOLWINDOW`: Alt+Tab 목록에서 위젯 숨김
- **상태 색상 의미**:
  - 🟡 **앰버(주황)**: 예정된 리셋 시각 카운트다운 중
  - 🟢 **에메랄드(초록)**: 최근 12시간 이내 리셋 완료 확인됨
  - 🔵 **블루**: 정상 대기 중 (예정 없음)
  - 🔴 **코랄(빨강)**: 오프라인 또는 API 응답 없음
  - ⚪ **회색**: 초기 로딩 중
