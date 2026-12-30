## Summary
<!-- Briefly describe what this PR changes and why. -->

## Related Issue
<!-- Example: Fixes #12 -->

## Checklist
- [ ] Keeps C# 5 compatibility (`csc.exe` x64 `/warn:4`, no C# 6+ syntax like `$"..."` or `?.`)
- [ ] Zero external dependencies / NuGet packages added
- [ ] Preserves Per-Monitor V2 DPI scaling & Dark/Light auto-theme
- [ ] Ran `.\verify.ps1` and confirmed `[PASS]`
- [ ] Tested locally with `ClipboardPinsPanel.exe --self-test`
