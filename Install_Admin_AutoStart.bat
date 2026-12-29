@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
set "EXE=%~dp0ClipboardPinsPanel.exe"

if not exist "%EXE%" (
  echo [LOI] Khong tim thay ClipboardPinsPanel.exe trong thu muc nay!
  pause
  exit /b 1
)

:: Kiem tra quyen Administrator; neu chua co -> tu dong xin UAC 1 lan
net session >nul 2>&1
if errorlevel 1 (
  echo Dang yeu cau quyen Administrator cao nhat de cai dat 1-click...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -WorkingDirectory '%~dp0' -Verb RunAs"
  exit /b 0
)

echo ========================================================
echo  Clipboard Pins Panel v4.3.0 — Cai chay Admin cao nhat
echo ========================================================
echo [1/3] Tam tat phien ban cu (neu dang chay)...
taskkill /F /IM ClipboardPinsPanel.exe >nul 2>&1

echo [2/3] Dang ky Task chay Admin cao nhat (Highest, khong hoi UAC lai)...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$exe = '%EXE%'; " ^
  "$action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory '%~dp0'; " ^
  "$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME; " ^
  "$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew; " ^
  "$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest; " ^
  "Register-ScheduledTask -TaskName 'ClipboardPinsPanel_AutoStart' -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null; " ^
  "$runAction = New-ScheduledTaskAction -Execute $exe -WorkingDirectory '%~dp0'; " ^
  "Register-ScheduledTask -TaskName 'ClipboardPinsPanel_Run' -Action $runAction -Settings $settings -Principal $principal -Force | Out-Null; " ^
  "Write-Host 'OK: Da dang ky ClipboardPinsPanel_AutoStart + ClipboardPinsPanel_Run (Highest)'"
if errorlevel 1 (
  echo [LOI] Khong dang ky duoc Scheduled Task!
  pause
  exit /b 1
)

echo [3/3] Dang khoi dong Clipboard Pins Panel o quyen cao nhat...
schtasks /Run /TN "ClipboardPinsPanel_Run" >nul 2>&1
if errorlevel 1 (
  start "" "%EXE%"
)

echo.
echo [XONG] Clipboard Pins Panel v4.3.0 dang chay quyen Admin cao nhat!
echo  - Mo nhanh: Win + Shift + Z (co the doi phim tat trong menu khay he thong)
echo  - Hoac: Win + V roi nhan P | Click thanh tab mep man hinh | Click icon khay
echo.
timeout /t 4 >nul
exit /b 0
