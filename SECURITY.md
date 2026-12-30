# Security & Privacy Policy

## 100% Local & Offline-First
**Clipboard Pins Panel** is designed to be completely private and trustworthy:
- **Zero telemetry, zero analytics, zero tracking.**
- **No cloud sync and no background servers.**
- **All data stays strictly on your PC** inside `%LOCALAPPDATA%\ClipboardPinsPanel\` (`settings.ini`, `history.db`, and your pinned items).
- **No external runtime dependencies or third-party NuGet packages.** The binary is compiled directly from a single auditable C# source file (`ClipboardPinsPanel.cs`) using the built-in Windows .NET Framework compiler (`csc.exe`).

## About Administrator (Highest) Auto-Start
- Running `ClipboardPinsPanel.exe` directly works as a standard user (`asInvoker`).
- `Install_Admin_AutoStart.bat` is **100% optional** and only creates a Scheduled Task with `RunLevel Highest` so global hotkeys (`Win + Shift + Z`, `Win + V → P`) continue to work even when an elevated window (Task Manager, Admin Terminal, Registry Editor) has focus.
- The app does not modify or disable any third-party tools.

## Verifying Downloads
Every release includes `SHA256SUMS.txt`. You can verify the downloaded archive in PowerShell:

```powershell
Get-FileHash -Algorithm SHA256 .\ClipboardPinsPanel_v4.3.1_Win11.zip
```

Compare the output hash with the corresponding entry in `SHA256SUMS.txt`.

## Reporting a Vulnerability
If you find a security or privacy issue, please open a GitHub issue on this repository (or use GitHub's private vulnerability reporting feature if enabled). Please include reproduction steps, Windows version, and app version.
