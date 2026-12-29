@echo off
setlocal
chcp 65001 >nul

set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] csc.exe not found: %CSC%
    exit /b 1
)

if not exist "dist" mkdir "dist"

echo Building GPTResetWidget.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu /utf8output ^
    /out:"dist\GPTResetWidget.exe" ^
    /r:System.dll ^
    /r:System.Core.dll ^
    /r:System.Drawing.dll ^
    /r:System.Windows.Forms.dll ^
    src\Program.cs ^
    src\Models.cs ^
    src\MiniJson.cs ^
    src\PostVerifier.cs ^
    src\ScheduleParser.cs ^
    src\ApiClient.cs ^
    src\ConfigStore.cs ^
    src\GitUpdater.cs ^
    src\ManualTimeDialog.cs ^
    src\WidgetForm.cs

if errorlevel 1 (
    echo [FAILED] Build failed.
    exit /b 1
)

echo [OK] Build succeeded: dist\GPTResetWidget.exe
endlocal
