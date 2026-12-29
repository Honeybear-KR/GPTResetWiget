# GPT Reset Widget 개발 과정 기록

이 문서는 프로젝트를 처음부터 빌드 가능한 실행 파일(`dist\GPTResetWidget.exe`)까지 완성한 실제 개발 단계를 순서대로 정리한 가이드입니다.

---

## 1단계: 개발 환경 점검

가장 먼저 PC에 어떤 컴파일러와 SDK가 설치되어 있는지 확인했습니다.

- 확인 결과:
  - `cl`, `gcc`, `g++`, `clang`, `cmake`, `rustc`, `cargo` → 미설치
  - `.NET SDK 9.0.302 / 10.0.405` → 설치됨
  - `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` → Windows 기본 내장 확인
- 의사결정:
  - Native C++ / Rust 컴파일러가 없으므로, 추가 설치 없이 **즉시 빌드 가능하면서도 가벼운** 내장 `csc.exe` (.NET Framework 4.8)로 초기 버전을 구현하기로 결정했습니다.

---

## 2단계: 데이터 소스 검증

`@thsottiaux`(Tibo)의 실제 공지 예시와 공개 트래커 API 문서를 조사해 파싱 규칙을 설계했습니다.

- 실제 공지 문구 패턴 예시:
  - `"Second reset landing tomorrow by 4pm PST."`
  - `"Reset lands before 1pm PST today."`
  - `"Propagating in the next hour."`
- 설계 반영 사항:
  - 상대 시간(`in 2 hours`, `in 30 mins`, `in the next hour`)과 절대 시간(`4pm PST`, `16:00 UTC` + `today`/`tomorrow`)을 모두 UTC로 변환합니다.
  - 위젯 화면에는 사용자 OS 로컬 시간대(한국: KST)로 변환해 표시합니다.

---

## 3단계: 핵심 모듈 구현

신입 개발자가 읽기 쉽도록 **하나의 파일 = 하나의 책임(단일 책임 원칙)**으로 분리해 작성했습니다.

1. **`Models.cs`**: 상태(`ResetState`)와 설정(`AppConfig`) 구조 정의
2. **`MiniJson.cs`**: 외부 라이브러리 없이 문자열·숫자·객체·배열·ISO 날짜를 파싱
3. **`ScheduleParser.cs`**: 정규표현식으로 공지 텍스트에서 미래 예정 시각 추출
4. **`ApiClient.cs`**: `/api/forecast` → `/api/timeline` → `/api/feed` 순으로 조회 후 결과 병합
5. **`ConfigStore.cs`**: `%APPDATA%\GPTResetWidget\config.ini`에 위치·항상 위·수동 시간 저장
6. **`ManualTimeDialog.cs`**: 자동 파싱이 안 되는 비정형 공지 대응용 수동 입력창
7. **`WidgetForm.cs`**: GDI+ 더블버퍼 렌더링, 드래그 이동, 1초 틱, 트레이 아이콘·알림
8. **`Program.cs`**: `Mutex`로 중복 실행 방지, TLS 1.2 활성화 후 앱 시작

---

## 4단계: 빌드 스크립트 및 실행 파일 생성

`build.bat`을 실행하면 Windows 기본 `csc.exe`가 `/optimize+ /target:winexe` 옵션으로 콘솔 창 없는 GUI 실행 파일을 `dist\GPTResetWidget.exe`에 생성합니다.

```bat
build.bat
run.bat
```

---

## 5단계: 직접 테스트해 볼 체크리스트

위젯을 실행한 뒤 아래 항목을 확인해 보세요.

1. **초기 실행**: 화면 우측 하단에 236×96 다크 플로팅 카드가 나타나고, 작업표시줄에는 버튼이 생기지 않고 **시스템 트레이 아이콘**만 생기는지 확인
2. **드래그 및 위치 기억**: 위젯을 원하는 위치로 드래그 → 종료 → 재실행 시 같은 위치에 뜨는지 확인
3. **우클릭 메뉴**:
   - `지금 새로고침`: 우측 상단 `↻`가 잠시 `⋯`로 바뀌며 갱신되는지 확인
   - `예정 시각 수동 설정...`: 현재 시각 + 2시간 후를 입력하면 큰 카운트다운(`01:59:xx`)으로 바뀌는지 확인
   - `항상 위 표시`: 다른 창 위로 유지/해제 토글 확인
   - `원본 공지 / 사이트 열기`: 기본 브라우저가 열리는지 확인
4. **중복 실행 방지**: `run.bat`을 두 번 실행해도 위젯이 1개만 유지되는지 확인

---

## 6단계: 향후 개선 로드맵 (추천 과제)

신입 개발자가 다음 단계로 확장해 보기 좋은 과제들입니다.

- **순수 C++ Win32 / Rust 포팅**: MSVC 또는 MinGW-w64 설치 후 `WinHTTP` + `Direct2D`로 포팅하면 메모리를 **2~4 MB 수준**까지 줄일 수 있습니다.
- **단위 테스트 추가**: `ScheduleParser.TryParseScheduledUtc()`에 다양한 공지 문장 케이스를 자동 검증하는 테스트 프로젝트 추가
- **윈도우 시작 시 자동 실행**: 우클릭 메뉴에 `Windows 시작 시 자동 실행`(레지스트리 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) 토글 추가
- **배경 투명도 조절**: 우클릭 메뉴에 투명도 프리셋(100% / 90% / 75%) 추가
