@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set FX=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set WM=C:\Windows\System32\WinMetadata

if not exist "%CSC%" (
  echo [LOI] Khong tim thay csc.exe tai %CSC%
  exit /b 1
)

"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 ^
  /win32manifest:"%~dp0ClipboardPinsPanel.exe.manifest" ^
  /out:"%~dp0ClipboardPinsPanel.exe" ^
  /r:"%FX%\System.dll" ^
  /r:"%FX%\System.Core.dll" ^
  /r:"%FX%\System.Drawing.dll" ^
  /r:"%FX%\System.Windows.Forms.dll" ^
  /r:"%FX%\System.Runtime.dll" ^
  /r:"%FX%\System.Threading.Tasks.dll" ^
  /r:"%FX%\System.Runtime.WindowsRuntime.dll" ^
  /r:"%FX%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"%FX%\WPF\UIAutomationClient.dll" ^
  /r:"%FX%\WPF\UIAutomationTypes.dll" ^
  /r:"%FX%\WPF\WindowsBase.dll" ^
  /r:"%WM%\Windows.ApplicationModel.winmd" ^
  /r:"%WM%\Windows.Foundation.winmd" ^
  /r:"%WM%\Windows.Storage.winmd" ^
  /r:"%WM%\Windows.System.winmd" ^
  "%~dp0ClipboardPinsPanel.cs"

if errorlevel 1 (
  echo BUILD FAILED
  exit /b 1
)
echo BUILD OK v4.1.0: "%~dp0ClipboardPinsPanel.exe"
exit /b 0
