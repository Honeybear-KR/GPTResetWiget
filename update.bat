@echo off
setlocal EnableExtensions
chcp 65001 >nul

cd /d "%~dp0"

git rev-parse --is-inside-work-tree >nul 2>&1
if errorlevel 1 (
    echo [SKIP] Git 저장소가 아닙니다.
    exit /b 0
)

git remote get-url origin >nul 2>&1
if errorlevel 1 (
    echo [SKIP] origin 원격 저장소가 연결되지 않았습니다.
    exit /b 0
)

echo [INFO] 원격 저장소 업데이트 확인 중...
git fetch origin --quiet
if errorlevel 1 (
    echo [WARN] 원격 저장소 연결 실패 (오프라인 또는 인증 필요). 기존 버전으로 계속합니다.
    exit /b 2
)

for /f "delims=" %%A in ('git rev-parse HEAD 2^>nul') do set "LOCAL_REV=%%A"
for /f "delims=" %%B in ('git rev-parse "@{u}" 2^>nul') do set "REMOTE_REV=%%B"

if "%REMOTE_REV%"=="" (
    echo [INFO] 추적 중인 원격 브랜치가 아직 없습니다.
    exit /b 0
)

if "%LOCAL_REV%"=="%REMOTE_REV%" (
    echo [OK] 이미 최신 버전입니다.
    exit /b 0
)

echo [UPDATE] 새 커밋 감지됨 (%LOCAL_REV:~0,7% -^> %REMOTE_REV:~0,7%). 업데이트를 적용합니다...

:: 실행 중인 위젯 안전 종료
powershell -NoProfile -Command "Get-Process -Name 'GPTResetWidget' -ErrorAction SilentlyContinue | Stop-Process -Force" >nul 2>&1
timeout /t 1 /nobreak >nul

git pull --ff-only
if errorlevel 1 (
    echo [ERROR] git pull 실패 (로컬 수정 사항 충돌 가능). 기존 버전을 유지합니다.
    exit /b 1
)

call build.bat
if errorlevel 1 (
    echo [ERROR] 자동 업데이트 후 빌드 실패.
    exit /b 1
)

echo [OK] 최신 버전으로 업데이트 및 빌드 완료!
start "" "dist\GPTResetWidget.exe"
exit /b 10
endlocal
