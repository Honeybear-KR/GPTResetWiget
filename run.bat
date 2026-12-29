@echo off
setlocal
cd /d "%~dp0"

:: 시작 시 Git 원격 저장소 자동 업데이트 확인 (오프라인이면 무시하고 기존 실행)
call update.bat
if "%ERRORLEVEL%"=="10" (
    :: update.bat에서 이미 새 버전을 실행함
    exit /b 0
)

if not exist "dist\GPTResetWidget.exe" (
    call build.bat || exit /b 1
)
start "" "dist\GPTResetWidget.exe"
endlocal
