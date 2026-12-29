@echo off
setlocal
chcp 65001 >nul

set "TARGET=%~dp0run.bat"
set "WORKDIR=%~dp0"
if "%WORKDIR:~-1%"=="\" set "WORKDIR=%WORKDIR:~0,-1%"

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$s = [Environment]::GetFolderPath('Startup');" ^
  "$lnk = Join-Path $s 'GPTResetWidget.lnk';" ^
  "$ws = New-Object -ComObject WScript.Shell;" ^
  "$sc = $ws.CreateShortcut($lnk);" ^
  "$sc.TargetPath = '%TARGET%';" ^
  "$sc.WorkingDirectory = '%WORKDIR%';" ^
  "$sc.WindowStyle = 7;" ^
  "$sc.Description = 'GPT Codex Reset Desktop Widget';" ^
  "$sc.Save();" ^
  "Write-Host '[OK] 시작 프로그램에 등록됨:' $lnk"

if errorlevel 1 (
    echo [FAILED] 시작 프로그램 등록에 실패했습니다.
    pause
    exit /b 1
)
pause
endlocal
