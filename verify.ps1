$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$fails = @()
try {
  $cs = "$dir\ClipboardPinsPanel.cs"
  if (-not (Test-Path $cs)) { $fails += 'missing_cs' }
  else {
    $raw = Get-Content $cs -Raw
    if ($raw -match '(?m)(?<![@\\])\$"[^"\r\n]*\{') { $fails += 'csharp6_interp' }
    if ($raw -notmatch 'AutoScaleMode\.Dpi|SetProcessDpiAwareness') { $fails += 'dpi_code' }
    if ($raw -match 'explorer\.exe\s+/select') { $fails += 'explorer_select' }
  }
  if (-not (Test-Path "$dir\build.bat")) { $fails += 'missing_build_bat' }
  if (-not (Test-Path "$dir\ClipboardPinsPanel.exe")) { $fails += 'missing_exe' }
  if (-not (Test-Path "$dir\ClipboardPinsPanel.exe.manifest")) { $fails += 'missing_manifest' }
  elseif ((Get-Content "$dir\ClipboardPinsPanel.exe.manifest" -Raw) -notmatch 'dpiAware|PerMonitor') { $fails += 'dpi_manifest' }
} catch { $fails += $_.Exception.Message }
if ($fails.Count -eq 0) { Write-Host "[PASS] clipboard-pins-panel (C#5 + DPI + exe)"; exit 0 }
else { Write-Host "[FAIL] clipboard-pins-panel: $($fails -join ', ')"; exit 1 }
