# Contributing to Clipboard Pins Panel

Thank you for contributing! This project is **Free Forever** and **Open Source (MIT)**.

## Project Principles
- **Single auditable file:** All app code lives in [`ClipboardPinsPanel.cs`](ClipboardPinsPanel.cs).
- **Zero bloat:** No Electron, no WebView2, no NuGet dependencies, no telemetry.
- **C# 5 compatible:** Compiles directly with Windows' built-in `.NET Framework 4.x` `csc.exe` (`/warn:4`, x64). Avoid C# 6+ syntax (`$"..."`, `?.`, expression-bodied members).
- **DPI & Theme safe:** Respect Per-Monitor V2 DPI scaling and automatic Dark / Light theme switching.

## Development Workflow
1. Fork and clone the repository.
2. Make your changes in `ClipboardPinsPanel.cs`.
3. Build:
   ```bat
   build.bat
   ```
4. Verify:
   ```powershell
   .\verify.ps1
   .\ClipboardPinsPanel.exe --self-test
   ```
5. Open a Pull Request describing the change and how you tested it.

## Reporting Bugs & Ideas
Use the structured GitHub issue templates:
- [Bug Report](https://github.com/HugoNguyenAn/ClipboardPinsPanel/issues/new?template=bug_report.yml)
- [Feature Request](https://github.com/HugoNguyenAn/ClipboardPinsPanel/issues/new?template=feature_request.yml)
