@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
set "EXE=%~dp0ClipboardPinsPanel.exe"

if not exist "%EXE%" (
  echo [LOI] Khong tim thay ClipboardPinsPanel.exe
  pause
  exit /b 1
)

schtasks /Query /TN "ClipboardPinsPanel_Run" >nul 2>&1
if errorlevel 1 (
  schtasks /Create /TN "ClipboardPinsPanel_Run" /TR "\"%EXE%\"" /SC ONCE /ST 00:00 /RL HIGHEST /F >nul 2>&1
)
schtasks /Run /TN "ClipboardPinsPanel_Run" >nul 2>&1
if errorlevel 1 (
  start "" "%EXE%"
)
echo Da khoi dong Clipboard Pins Panel v4.3.1.
echo Click icon Taskbar/Khay he thong, thanh tab mep man hinh, Win+Shift+Z (co the doi), hoac Win+V roi P.
timeout /t 2 >nul
exit /b 0
