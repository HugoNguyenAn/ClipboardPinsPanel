# Changelog

All notable changes to **Clipboard Pins Panel** are documented here.

## [4.3.1] — 2026-12-29
### Fixed
- **Fixed red-X crash on cards** (`ArgumentException: Parameter is not valid` in `Image.get_Width()` during `RebuildLayout()` / `OnPaint()`). Root cause: `PutThumbInCache()` and `GetOrLoadThumbnailAsync()` disposed cached `Bitmap` instances immediately while active cards still referenced them.
- **Deferred thumbnail disposal**: Introduced `_retiredThumbs` queue and `ReapRetiredThumbnails()` executed safely on the UI thread after `SetItems()` swaps references, plus true LRU promotion on cache reads.
- **Safe full-image preview**: `OpenFullPreview()` now clones its own bitmap copy instead of sharing the cached thumbnail reference.
- **Defensive painting**: Added `TryGetImageSize()` and safe fallback rendering inside `OnPaint()`.
- **Fixed search box font disposal bug** (`Font.ToHfont()` crash) by stopping `InitFonts()` from disposing the active `_searchFont` while WinForms still holds it.
- **Stream hygiene**: Wrapped `Image.FromStream` usages in `using` blocks.
- **Self-test coverage**: Added `RunThumbnailLifecycleSelfTest` to `--self-test` verifying lifecycle safety before disposal.

## [4.3.0] — 2026-12-29
### Added
- **Recent-first default view**: Opens to the **Recent** tab by default so newly copied items are immediately accessible.
- **300-item local clipboard history**: Persisted locally in `%LOCALAPPDATA%\ClipboardPinsPanel\history.db` (configurable via `max_history` in `settings.ini`).
- **Custom global hotkey**: Default `Win + Shift + Z`, customizable from the system tray menu (*Change quick-open hotkey*).
- **Automatic HTML-to-image conversion**: Detects HTML-wrapped images copied from Google Docs, Canva, or web pages and converts them into real clipboard images (`CF_DIB` + `PNG`) so they paste everywhere. Right-click → *Paste original format (HTML)* keeps the original HTML when needed.
- **Multi-image stack view**: Copying multiple images at once displays a single stacked card with a badge count while preserving every file on paste.
- **File-type badges & source app indicator**: Recognizes `PDF`, `DOCX`, `XLSX`, `PPTX`, `MD`, `TXT`, `JSON`, `CODE`, `LINK`, `IMG`, `ZIP`, `VID`, `AUD` and displays the source app name.

## [4.2.1] — 2026-12-26
### Fixed
- Right-click context menu now dismisses cleanly when clicking outside the panel.

## [4.2.0] — 2026-12-26
### Added
- **Mouse triggers**: Choose between `EdgeTab` (docked screen-edge handle, optional hover-to-open) and `HotCorner` (invisible corner trigger).
- **`--toggle` CLI flag**: Enables pinning a taskbar shortcut that toggles the running panel instantly.
- **Fullscreen auto-hide**: Automatically hides the edge handle during fullscreen apps/games/videos.
- **Instant pin reordering**: 0ms UI reorder for pinned items.

## [4.1.0] — 2026-12-26
### Added
- **Open URL action** directly from the context menu for copied links.
- **Pin / Unpin button** directly on items in the **Recent** tab.

## [4.0.1] — 2026-12-26
### Added
- Initial Windows 11 Fluent-style UI release.
- `Win + V → P` trigger (closes native `TextInputHost.exe` flyout to prevent z-order overlap) and standalone `Win + Alt + V` trigger.
- Image thumbnail previews, live search with Vietnamese IME support, crisp vector icons, Dark/Light auto-theme, and Per-Monitor V2 DPI awareness.
