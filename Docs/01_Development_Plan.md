# GPT Reset Widget 개발 계획서

> 대상 독자: Windows 데스크탑 위젯 프로젝트를 처음 접하는 신입 개발자  
> 목표: OpenAI Codex 담당자 Tibo(`@thsottiaux`)의 X 공지를 1시간마다 확인해, 예정된 리셋까지 남은 시간을 미니멀한 플로팅 위젯으로 표시한다.

---

## 1. 요구사항 정리

| 구분 | 요구사항 | 구현 방향 |
| --- | --- | --- |
| 핵심 기능 | 1시간 단위 공지 확인 | `codex-reset.com` 공개 API를 3,600초 주기로 백그라운드 조회 |
| 정보 표시 | 예정 리셋까지 남은 시간 | `03:42:15` 또는 `1d 04h 20m` 형식의 실시간 카운트다운 |
| UI 형태 | 미니멀 플로팅 위젯 | 236 × 96 px, 테두리 없는 둥근 반투명 다크 카드, 드래그 이동 |
| 상주 방식 | 작업표시줄 방해 최소화 | `ShowInTaskbar = false`, `WS_EX_TOOLWINDOW`, 시스템 트레이 아이콘 |
| 효율성 | 낮은 CPU · 메모리 점유율 | 외부 프레임워크/패키지 제로, 변경 시에만 화면 다시 그리기 |
| 편의 기능 | 상태 유지 및 수동 보정 | 위치·항상 위 설정 저장(`config.ini`), 수동 예정 시각 입력 지원 |

---

## 2. 언어 및 기술 스택 선택 이유

효율과 메모리 점유율을 아끼기 위해 주요 선택지를 비교했습니다.

| 기술 스택 | 예상 메모리(RAM) | 실행 파일 크기 | 현재 PC 빌드 가능 여부 | 평가 |
| --- | --- | --- | --- | --- |
| **C / C++ (Win32 API)** | 약 2~4 MB | 약 60~100 KB | 미설치 (`cl`, `gcc` 없음) | 메모리 효율 최강, 단 컴파일러 별도 설치 필요 |
| **Rust (windows-rs)** | 약 3~8 MB | 약 1~3 MB | 미설치 (`rustc` 없음) | 안전성과 효율 우수, 빌드 도구 설치 필요 |
| **C# (.NET Framework 4.8 Win32/GDI+)** | **약 15~25 MB** | **약 25~35 KB** | **즉시 가능 (`csc.exe` 내장)** | OS 내장 런타임 사용, 추가 설치 0, 유지보수 용이 |
| Python + PyQt | 약 80~120 MB | 수십 MB(번들) | 가능 | 인터프리터·UI 런타임 부담 큼 |
| Electron | 약 150~300 MB | 약 100 MB+ | Node 설치됨 | 단순 위젯에는 과도하게 무거움 |

### 결론
현재 Windows PC에 **컴파일러 추가 설치 없이 바로 빌드·실행**할 수 있는 **C# (.NET Framework 4.8 + Win32 P/Invoke + GDI+)**를 초기 제품(v1) 스택으로 선택했습니다.

- **외부 NuGet 패키지 0개**: JSON 파서(`MiniJson.cs`)까지 직접 구현해 용량과 의존성을 최소화했습니다.
- **최적화된 렌더링**: 1초 타이머가 돌더라도 표시 문자열이 바뀔 때만 `Invalidate()`를 호출해 유휴 CPU 사용량을 거의 0%로 유지합니다.
- **향후 확장성**: 추후 Visual Studio Build Tools(MSVC) 또는 MinGW-w64를 설치하면 `ApiClient` + `ScheduleParser` + `WidgetForm` 구조를 그대로 순수 C/C++ Win32 또는 Rust로 이식하기 쉽게 모듈을 분리해 두었습니다.

---

## 3. 데이터 소스 선정 및 준수 사항

X(구 Twitter) 공식 API는 유료/인증 키가 필요하므로, Tibo(`@thsottiaux`)의 공지를 1분 단위로 미러링하는 무료·무인증 공개 API(`codex-reset.com`)를 사용합니다.

| 엔드포인트 | 용도 | 주요 필드 |
| --- | --- | --- |
| `GET /api/forecast?tz=Asia/Seoul` | 24h/48h 확률, 최근 리셋, 공식 시그널 | `probabilities.rounded_24h`, `last_reset_at`, `official_signal` |
| `GET /api/timeline?group=reset&limit=5&locale=ko` | 검증된 최근 리셋 이력 | `events[].announced_at`, `announcement_state`, `summary`, `url` |
| `GET /api/feed?locale=ko` | 최신 X 공지 원문/요약 | `headline`, `posts[]` (예정 시각 추출용) |

**운영 규칙 준수**
- 요청 헤더에 프로젝트 식별용 `User-Agent`를 명시합니다.
- 폴링 주기는 API 제한(최대 1분 1회)보다 훨씬 여유로운 **1시간(3,600초)**으로 설정했습니다.
- 위젯 하단 및 툴팁에 출처(`codex-reset.com`)를 표시합니다.

---

## 4. 프로젝트 폴더 구조

```text
GPT_Reset_Notificator\
├── src\
│   ├── Program.cs           # 진입점, 중복 실행 방지, TLS 1.2 설정
│   ├── Models.cs            # 위젯 상태/설정 데이터 모델
│   ├── MiniJson.cs          # 초경량 자체 JSON 파서
│   ├── ScheduleParser.cs    # 공지 텍스트에서 예정 리셋 시각(UTC) 추출
│   ├── ApiClient.cs         # codex-reset.com HTTP 조회 및 상태 병합
│   ├── ConfigStore.cs       # config.ini 저장/복원
│   ├── ManualTimeDialog.cs  # 수동 예정 시각 입력 다이얼로그
│   └── WidgetForm.cs        # 플로팅 카드 UI, 트레이 아이콘, 타이머
├── Docs\
│   ├── 01_Development_Plan.md
│   ├── 02_Development_Process.md
│   └── 03_Module_Reference.md
├── dist\
│   └── GPTResetWidget.exe   # 빌드 결과 실행 파일
├── build.bat                # 1초 빌드 스크립트
└── run.bat                  # 간편 실행 스크립트
```
