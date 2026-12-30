<p align="center"> 
  # Clipboard Pins Panel
</p>
<p align="center">
  <strong>A fast, lightweight, Windows 11 Fluent-style Clipboard History &amp; Pins panel.</strong><br/>
  <strong>Free Forever · Open Source (MIT) · 100% Offline · Zero Telemetry</strong>
</p>

<p align="center">
  <a href="https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest">
    <img src="https://img.shields.io/github/v/release/HugoNguyenAn/ClipboardPinsPanel?style=flat-square&color=0078D4" alt="Latest Release"/>
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/license-MIT-green?style=flat-square" alt="MIT License"/>
  </a>
  <img src="https://img.shields.io/badge/platform-Windows%2011%20(x64)-0078D4?style=flat-square" alt="Windows 11 x64"/>
  <img src="https://img.shields.io/badge/price-Free%20Forever-brightgreen?style=flat-square" alt="Free Forever"/>
  <img src="https://img.shields.io/badge/privacy-100%25%20Offline-orange?style=flat-square" alt="100% Offline"/>
</p>

<p align="center">
  <a href="#english">English</a> · <a href="#tiếng-việt">Tiếng Việt</a> · <a href="https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest">Download Latest (v4.3.1)</a>
</p>

---

<a name="english"></a>

## Why Clipboard Pins Panel?

Windows 11's built-in `Win + V` clipboard is small, forgets items quickly, lacks search, and doesn't handle rich web/Google Docs/Canva images cleanly.

**Clipboard Pins Panel** replaces that friction with a single tiny native `.exe` (~172 KB) compiled directly from one auditable C# file — **no installer bloat, no Electron, no WebView2, no account, no cloud, no ads, and free forever.**

### Key Features

- **Recent-first history (up to 300 items locally):** Persisted in `%LOCALAPPDATA%\ClipboardPinsPanel\history.db` (configurable from `50` up to your preferred limit via `max_history` in `settings.ini`).
- **Instant Pins management:** Pin/unpin directly from the **Recent** tab and reorder pinned items instantly (`0ms` UI response).
- **Multiple ways to open:**
  - `Win + Shift + Z` (default quick-open hotkey — customizable from the tray menu)
  - `Win + V` → `P` (automatically closes the native Windows clipboard flyout to avoid overlap)
  - `Win + Alt + V` (standalone shortcut)
  - **Screen-edge tab** (`EdgeTab`, optional hover-to-open) or invisible **Hot Corner** (`HotCorner`)
  - **System tray icon** or a pinned taskbar shortcut using `--toggle`
- **Smart HTML-to-image conversion:** Automatically turns HTML-wrapped images copied from Google Docs, Canva, or web pages into real clipboard images (`CF_DIB` + `PNG`) so you can paste them anywhere. Need the original HTML? Right-click → *Paste original format (HTML)*.
- **Multi-image stack cards:** Copying multiple images at once shows a single clean stack with the item count badge while preserving every single file when pasting.
- **File-type badges & source app indicator:** Automatically recognizes `PDF`, `DOCX`, `XLSX`, `PPTX`, `MD`, `TXT`, `JSON`, `CODE`, `LINK`, `IMG`, `ZIP`, `VID`, `AUD` and labels the source app.
- **Quick link actions:** Open copied URLs directly from the right-click menu.
- **Live search with Vietnamese IME support:** Filter pins or history instantly as you type.
- **Native Windows 11 look & feel:** Automatic Dark / Light theme switching, Per-Monitor V2 DPI scaling (sharp on 100%–250% displays), crisp vector icons, image thumbnails, and full-size preview.
- **Fullscreen auto-hide:** Automatically hides the edge handle during fullscreen games, presentations, or videos.
- **100% Free Forever & Open Source:** Licensed under [MIT](LICENSE). No subscriptions, no pro tier, no tracking, no telemetry, ever.

---

### Quick Start (Download & Run)

1. Download **`ClipboardPinsPanel_v4.3.1_Win11.zip`** from the [Releases](https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest) page.
2. Extract the entire folder to a permanent location (for example, `C:\Tools\ClipboardPinsPanel`).
3. Choose how you want to run it:
   - **Recommended (1-click auto-start with full hotkey support):** Double-click `Install_Admin_AutoStart.bat` → click **Yes** on the UAC prompt once. It registers a Scheduled Task (`RunLevel Highest`) so global hotkeys work even inside elevated windows (Task Manager, Admin Terminal) and starts immediately with Windows — no UAC prompt on future sign-ins.
   - **Portable / temporary (no auto-start, standard user):** Double-click `start_panel.bat` or `ClipboardPinsPanel.exe`.

> **Tip:** To verify your download integrity, compare `Get-FileHash -Algorithm SHA256 .\ClipboardPinsPanel_v4.3.1_Win11.zip` against [SHA256SUMS.txt](SHA256SUMS.txt).

---

### Shortcuts & Triggers

| Trigger | Action |
|---|---|
| `Win + Shift + Z` | Open / toggle panel (**Recent** tab by default). Customizable via tray menu. |
| `Win + V` → `P` | Close native Windows `Win + V` flyout and open the **Pinned** panel. |
| `Win + Alt + V` | Direct standalone toggle. |
| Screen-edge tab / Hot corner | Open with mouse (configure anchor & hover-to-open from tray menu). |
| `ClipboardPinsPanel.exe --toggle` | Toggle the running instance (great for pinning to the Windows taskbar). |
| Right-click tray icon | Change hotkey, mouse trigger mode, fullscreen auto-hide, default tab, or exit. |

---

### Configuration (`settings.ini`)

Settings are saved locally at `%LOCALAPPDATA%\ClipboardPinsPanel\settings.ini`:

| Key | Description |
|---|---|
| `max_history` | Maximum local history entries kept (default: `300`, min: `50`). |
| `default_tab` | Tab shown on open (`0` / `1`). |
| `hotkey_mods` / `hotkey_vk` | Custom global hotkey modifiers & virtual key code. |
| `mouse_mode` | `0` = off, `1` = `EdgeTab`, `2` = `HotCorner`. |
| `edge_hover_open` | Open automatically when hovering over the edge tab (`True` / `False`). |
| `hide_fullscreen` | Auto-hide edge handle in fullscreen apps (`True` / `False`). |
| `auto_html_img` | Automatically convert HTML-wrapped images to `CF_DIB` + `PNG` (`True` / `False`). |
| `keep_open` | Keep panel open after pasting (`True` / `False`). |

---

### Privacy & Security

- **100% Offline:** Never connects to the internet.
- **Zero Telemetry:** No analytics, no crash uploads, no tracking identifiers.
- **Single Auditable Source File:** All application logic lives in [`ClipboardPinsPanel.cs`](ClipboardPinsPanel.cs) (~172 KB compiled binary).
- See [SECURITY.md](SECURITY.md) for details and hash verification.

---

### Build from Source

No Visual Studio, no .NET SDK, and no NuGet packages required! Windows 11 already includes `csc.exe` (.NET Framework 4.x).

```bat
git clone https://github.com/HugoNguyenAn/ClipboardPinsPanel.git
cd ClipboardPinsPanel
build.bat
```

Output: `ClipboardPinsPanel.exe` (x64, `/optimize+`, `/warn:4`, C# 5, `PerMonitorV2` manifest).

Optional verification & diagnostics:

```powershell
.\verify.ps1                                    # Checks C# 5 syntax, DPI manifest, and exe presence
.\ClipboardPinsPanel.exe --self-test            # Runs built-in lifecycle & DPI self-tests
.\ClipboardPinsPanel.exe --dump-preview         # Renders preview PNGs to %TEMP%
```

---

### What's New in v4.3.1

- Fixed the red-X crash (`ArgumentException: Parameter is not valid`) in `RebuildLayout()` / `OnPaint()` caused by prematurely disposed thumbnail bitmaps during cache replacement/LRU eviction.
- Introduced deferred bitmap disposal (`_retiredThumbs` + `ReapRetiredThumbnails()` on the UI thread), true LRU cache promotion, cloned bitmaps for full-size preview, and safe paint fallbacks.
- Fixed the `_searchBox` `Font.ToHfont()` disposal issue.
- Added `RunThumbnailLifecycleSelfTest` to `--self-test`.
- Full history: see [CHANGELOG.md](CHANGELOG.md).

---

<a name="tiếng-việt"></a>

## Tiếng Việt — Mô tả đầy đủ

**Clipboard Pins Panel** là công cụ quản lý lịch sử & mục đã ghim Clipboard phong cách **Windows 11 Fluent**, cực nhẹ (~172 KB), chạy tức thì, **miễn phí mãi mãi, mã nguồn mở (MIT), 100% offline và không thu thập bất kỳ dữ liệu nào**.

### Tính năng nổi bật

- **Lưu lịch sử cục bộ tới 300 mục:** Lưu hoàn toàn trên máy tại `%LOCALAPPDATA%\ClipboardPinsPanel\history.db` (có thể chỉnh `max_history` trong `settings.ini`).
- **Mặc định mở tab Gần đây + Ghim siêu nhanh:** Bấm ghim/bỏ ghim trực tiếp ở tab Gần đây, sắp xếp lại mục đã ghim mượt `0ms`.
- **Nhiều cách mở linh hoạt:**
  - `Win + Shift + Z` (phím tắt mặc định — đổi tùy ý qua chuột phải icon khay hệ thống).
  - `Win + V` → `P` (tự đóng bảng Win+V gốc của Windows để không bị đè cửa sổ).
  - `Win + Alt + V` (mở trực tiếp độc lập).
  - **Thanh tab mép màn hình** (tùy chọn rê chuột để mở) hoặc **Hot Corner vô hình**.
  - **Icon khay hệ thống** hoặc ghim shortcut có tham số `--toggle` lên Taskbar.
- **Tự chuyển ảnh HTML thành ảnh thật:** Copy ảnh từ Google Docs, Canva, hoặc trình duyệt web tự chuyển sang `CF_DIB` + `PNG` để dán được ở mọi app. Khi cần giữ định dạng gốc: chuột phải → *Dán định dạng gốc (HTML)*.
- **Gom nhóm nhiều ảnh (Stack):** Copy nhiều ảnh một lúc sẽ hiển thị 1 thẻ stack gọn gàng kèm số lượng ảnh, khi dán vẫn giữ đầy đủ tất cả file.
- **Nhận diện loại nội dung & app nguồn:** Tự gắn nhãn `PDF`, `DOCX`, `XLSX`, `PPTX`, `MD`, `TXT`, `JSON`, `CODE`, `LINK`, `IMG`, `ZIP`, `VID`, `AUD` kèm tên ứng dụng nguồn.
- **Mở link nhanh:** Chuột phải vào link đã copy để mở thẳng trình duyệt.
- **Tìm kiếm nhanh hỗ trợ gõ tiếng Việt (IME).**
- **Tự đổi giao diện Sáng / Tối (Dark / Light)** theo Windows 11, hỗ trợ chuẩn **Per-Monitor V2 DPI** sắc nét trên mọi màn hình scale cao.
- **Tự ẩn khi chạy toàn màn hình** (game, xem phim, trình chiếu).

### Cách cài đặt & sử dụng (1 click)

1. Tải file **`ClipboardPinsPanel_v4.3.1_Win11.zip`** tại mục [Releases](https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest).
2. Giải nén toàn bộ thư mục ra vị trí cố định (ví dụ: `C:\Tools\ClipboardPinsPanel`).
3. Chọn 1 trong 2 cách:
   - **Khuyên dùng (tự chạy cùng Windows, phím tắt hoạt động cả trên cửa sổ Admin):** Bấm đúp `Install_Admin_AutoStart.bat` → bấm **Yes** (chỉ hỏi UAC 1 lần duy nhất).
   - **Chạy tạm (không cài khởi động cùng máy):** Bấm đúp `start_panel.bat` hoặc `ClipboardPinsPanel.exe`.

> **Lưu ý về quyền Highest:** Chỉ nhằm giúp phím tắt toàn cục hoạt động ngay cả khi đang mở cửa sổ quyền Admin (Task Manager, Terminal Admin…). Phần mềm không gửi dữ liệu ra ngoài và không tự tắt/sửa phần mềm bên thứ ba.

### Điểm mới trên v4.3.1

- **Sửa dứt điểm lỗi ô trắng gạch chéo đỏ (red X)** do `Bitmap` bị hủy sớm khi cache đầy/thay thế ảnh và lỗi font ô tìm kiếm (`Font.ToHfont()`).
- Cơ chế hủy ảnh trì hoãn an toàn trên luồng UI (`_retiredThumbs` + `ReapRetiredThumbnails()`), LRU thực sự, clone ảnh riêng khi xem phóng to, fallback vẽ an toàn trong `OnPaint()`.
- Bổ sung kiểm tra tự động `RunThumbnailLifecycleSelfTest` vào `--self-test`.

---

## License

**Free Forever — Open Source under the [MIT License](LICENSE).**  
Copyright © 2026 [HugoNguyenAn](https://github.com/HugoNguyenAn).
