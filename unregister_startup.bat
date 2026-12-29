@echo off
setlocal
chcp 65001 >nul

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$s = [Environment]::GetFolderPath('Startup');" ^
  "$lnk = Join-Path $s 'GPTResetWidget.lnk';" ^
  "if (Test-Path $lnk) { Remove-Item $lnk -Force; Write-Host '[OK] 시작 프로그램에서 해제됨:' $lnk } else { Write-Host '[INFO] 등록된 바로가기가 없습니다.' }"

pause
endlocal
