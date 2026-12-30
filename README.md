<div align="center">

<img src="assets/banner.svg" alt="Clipboard Pins Panel Banner" width="100%"/>

<br/>

<img src="assets/icon.png" alt="Clipboard Pins Panel App Icon" width="112" height="112"/>

# Clipboard Pins Panel

**A fast, ultra-lightweight, Windows 11 Fluent-style Clipboard History & Pins panel.**  
**Free Forever · Open Source (MIT) · 100% Offline · Zero Telemetry**

<p>
  <a href="https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest">
    <img src="https://img.shields.io/github/v/release/HugoNguyenAn/ClipboardPinsPanel?style=for-the-badge&logo=github&color=0078D4&label=RELEASE" alt="Latest Release"/>
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/LICENSE-MIT%20(FREE%20FOREVER)-10B981?style=for-the-badge" alt="MIT License"/>
  </a>
  <a href="https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases">
    <img src="https://img.shields.io/github/downloads/HugoNguyenAn/ClipboardPinsPanel/total?style=for-the-badge&color=0EA5E9&label=DOWNLOADS" alt="Downloads"/>
  </a>
  <a href="https://github.com/HugoNguyenAn/ClipboardPinsPanel/stargazers">
    <img src="https://img.shields.io/github/stars/HugoNguyenAn/ClipboardPinsPanel?style=for-the-badge&color=F59E0B&label=STARS" alt="Stars"/>
  </a>
</p>

<p>
  <img src="https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D4?style=flat-square&logo=windows11&logoColor=white" alt="Windows 11 x64"/>
  <img src="https://img.shields.io/badge/Privacy-100%25%20Offline-10B981?style=flat-square&logo=shield&logoColor=white" alt="100% Offline"/>
  <img src="https://img.shields.io/badge/Telemetry-Zero-059669?style=flat-square" alt="Zero Telemetry"/>
  <img src="https://img.shields.io/badge/Binary-~172%20KB%20Native-6366F1?style=flat-square" alt="~172 KB Native"/>
  <img src="https://img.shields.io/badge/Language-C%23%205%20(WinForms%20%2B%20WinRT)-2563EB?style=flat-square&logo=csharp&logoColor=white" alt="C# 5"/>
  <img src="https://img.shields.io/badge/DPI-Per--Monitor%20V2-9333EA?style=flat-square" alt="Per-Monitor V2 DPI"/>
  <img src="https://img.shields.io/badge/Theme-Dark%20%2F%20Light%20Auto-334155?style=flat-square" alt="Dark and Light Theme"/>
  <img src="https://img.shields.io/badge/PRs-Welcome-16A34A?style=flat-square" alt="PRs Welcome"/>
</p>

<p>
  <a href="https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest"><strong>⬇ Download v4.3.1 (ZIP)</strong></a>
  &nbsp;·&nbsp;
  <a href="#english"><strong>English Guide</strong></a>
  &nbsp;·&nbsp;
  <a href="#tiếng-việt"><strong>Hướng dẫn Tiếng Việt</strong></a>
  &nbsp;·&nbsp;
  <a href="CHANGELOG.md"><strong>Changelog</strong></a>
  &nbsp;·&nbsp;
  <a href="SECURITY.md"><strong>Security</strong></a>
</p>

</div>

---

<a name="english"></a>

## Why Clipboard Pins Panel vs. Built-in `Win + V`?

Windows 11's native clipboard is tiny, loses items fast, has no search, and breaks when you copy images from Google Docs, Canva, or web pages. **Clipboard Pins Panel** fixes all of that in a single native `~172 KB` executable — **no Electron, no WebView2, no account, no cloud, no ads, and free forever.**

| Feature | Windows `Win + V` | Clipboard Pins Panel |
|---|:---:|:---:|
| Local history limit | ~25 items (short-lived) | **300 items** (persisted locally, configurable) |
| Instant search (with Vietnamese IME) | No | **Yes** |
| Instant Pin / Unpin & `0ms` reorder | Basic | **Yes** |
| Auto-convert HTML images (Docs / Canva / Web) | Often pastes broken | **Yes (`CF_DIB` + `PNG`)** |
| Multi-image stack cards | Cluttered | **Clean stack + count badge** |
| File-type badges & source app name | No | **13 types (`PDF`, `DOCX`, `CODE`, `LINK`…)** |
| Mouse edge tab / Hot corner trigger | No | **Yes (with fullscreen auto-hide)** |
| Custom global hotkey | Fixed | **Customizable (default `Win + Shift + Z`)** |
| Price & privacy | Tied to Microsoft account | **Free Forever · 100% Offline · MIT** |

---

## Quick Start (Step-by-Step)

### Option A — Recommended (1-Click Auto-Start + Admin Hotkeys)
1. Download **`ClipboardPinsPanel_v4.3.1_Win11.zip`** from [**Releases**](https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest).
2. Extract the **entire folder** to a permanent location (e.g., `C:\Tools\ClipboardPinsPanel`).
3. Double-click **`Install_Admin_AutoStart.bat`** → click **Yes** on the UAC prompt **once**.
4. Done! The app starts immediately and runs automatically at Windows sign-in with **Highest** privilege (no UAC prompt again), so global hotkeys work even inside elevated apps like Task Manager or Admin Terminal.

### Option B — Portable (No Auto-Start)
1. Extract **`ClipboardPinsPanel_v4.3.1_Win11.zip`** anywhere.
2. Double-click **`start_panel.bat`** or **`ClipboardPinsPanel.exe`**.

> **Verify download integrity (optional):**
> ```powershell
> Get-FileHash -Algorithm SHA256 .\ClipboardPinsPanel_v4.3.1_Win11.zip
> ```
> Compare the result with [`SHA256SUMS.txt`](SHA256SUMS.txt).

---

## Shortcuts, Mouse Triggers & Actions

| Trigger | What It Does |
|---|---|
| `Win + Shift + Z` | Open / toggle panel (**Recent** tab by default). Customizable from tray menu. |
| `Win + V` → `P` | Closes native Windows `Win + V` flyout and opens **Pinned** panel cleanly. |
| `Win + Alt + V` | Direct standalone toggle shortcut. |
| **Edge Tab** (screen edge) | Click (or optionally hover) the sleek handle docked to the edge of your screen. |
| **Hot Corner** | Invisible corner trigger for ultra-minimal desktops. |
| `ClipboardPinsPanel.exe --toggle` | Toggle the running instance (pin a shortcut to your Taskbar for 1-click access!). |
| **Right-click a card** | Pin/Unpin, Open URL (for links), *Paste original format (HTML)*, or delete. |
| **Right-click tray icon** | Change hotkey, mouse trigger mode, anchor edge, fullscreen auto-hide, default tab, or exit. |

### Recognized Content Badges
`PDF` · `DOCX` · `XLSX` · `PPTX` · `MD` · `TXT` · `JSON` · `CODE` · `LINK` · `IMG` · `ZIP` · `VID` · `AUD` — plus the **source app name** where you copied the item.

---

<details>
<summary><strong>Advanced Configuration (<code>settings.ini</code>)</strong></summary>

<br/>

Settings are stored locally at `%LOCALAPPDATA%\ClipboardPinsPanel\settings.ini` (history is in `history.db` in the same folder):

| Key | Default | Description |
|---|---|---|
| `max_history` | `300` | Maximum local history entries kept (min `50`). |
| `default_tab` | Recent | Which tab opens first (`0` / `1`). |
| `hotkey_mods` / `hotkey_vk` | `Win+Shift+Z` | Custom global hotkey modifier flags & virtual key code. |
| `mouse_mode` | `1` (`EdgeTab`) | `0` = Off, `1` = `EdgeTab`, `2` = `HotCorner`. |
| `mouse_anchor` | Edge index | Anchor position (`0`–`3`). |
| `edge_hover_open` | `False` | Open automatically on hover over the edge handle. |
| `hide_fullscreen` | `True` | Hide edge handle during fullscreen games, videos, or slides. |
| `auto_html_img` | `True` | Convert HTML-wrapped images (Google Docs/Canva/Web) to real `CF_DIB` + `PNG`. |
| `keep_open` | `False` | Keep the panel open after pasting an item. |

</details>

<details>
<summary><strong>Troubleshooting & FAQ</strong></summary>

<br/>

- **Hotkey doesn't work in Task Manager / Admin Terminal?**  
  Run `Install_Admin_AutoStart.bat` once so the Scheduled Task starts with `RunLevel Highest`.
- **Want to paste original HTML formatting instead of a converted image?**  
  Right-click the card → select *Paste original format (HTML)*.
- **Windows Defender / SmartScreen shows a warning?**  
  The app is unsigned open-source freeware compiled from a single readable file ([`ClipboardPinsPanel.cs`](ClipboardPinsPanel.cs)). You can verify the SHA-256 hash in [`SHA256SUMS.txt`](SHA256SUMS.txt) or build it yourself in 2 seconds with `build.bat`.
- **Where are my logs?**  
  `%TEMP%\clipboard-pins-panel.log`

</details>

<details>
<summary><strong>Build from Source & Run Self-Tests</strong></summary>

<br/>

No Visual Studio, no .NET SDK, and no NuGet packages needed! Windows 11 includes `csc.exe` (.NET Framework 4.x).

```bat
git clone https://github.com/HugoNguyenAn/ClipboardPinsPanel.git
cd ClipboardPinsPanel
build.bat
```

Verify & diagnose:

```powershell
.\verify.ps1                                 # Checks C# 5 syntax, DPI manifest & exe
.\ClipboardPinsPanel.exe --self-test         # Runs built-in lifecycle & DPI self-tests
.\ClipboardPinsPanel.exe --dump-preview      # Generates preview PNGs in %TEMP%
```

</details>

---

## Privacy, Security & Open-Source Guarantee

- **100% Offline:** Zero network connections, ever.
- **Zero Telemetry:** No analytics, no tracking IDs, no crash uploads.
- **Single Auditable Source File:** Everything lives in [`ClipboardPinsPanel.cs`](ClipboardPinsPanel.cs).
- **Free Forever:** No pro plan, no trial, no ads — licensed under [MIT](LICENSE).
- Read more in [SECURITY.md](SECURITY.md).

---

<a name="tiếng-việt"></a>

## Tiếng Việt — Hướng dẫn chi tiết, dễ hiểu

**Clipboard Pins Panel** là ứng dụng quản lý lịch sử & mục đã ghim Clipboard phong cách **Windows 11 Fluent**, siêu nhẹ (`~172 KB`), mở tức thì — **miễn phí mãi mãi, mã nguồn mở (MIT), 100% offline, không theo dõi người dùng**.

### Tại sao nên dùng thay cho `Win + V` gốc?
- Lưu **tới 300 mục lịch sử cục bộ** (tự lưu trong `%LOCALAPPDATA%\ClipboardPinsPanel\history.db`, chỉnh `max_history` trong `settings.ini`).
- **Tìm kiếm nhanh** hỗ trợ gõ **tiếng Việt (IME)**.
- **Mặc định mở tab Gần đây**, ghim/bỏ ghim nhanh & kéo sắp xếp tức thì (`0ms`).
- **Tự chuyển ảnh HTML (Google Docs, Canva, Web) thành ảnh thật** (`CF_DIB` + `PNG`) để dán mọi nơi. Khi cần giữ HTML gốc: chuột phải → *Dán định dạng gốc (HTML)*.
- **Gom nhóm nhiều ảnh (Stack):** Copy 23 ảnh một lúc chỉ hiện 1 thẻ gọn gàng kèm số lượng ảnh, khi dán vẫn giữ nguyên đủ 23 file.
- **Tự nhận diện loại file & app nguồn:** `PDF`, `DOCX`, `XLSX`, `PPTX`, `MD`, `TXT`, `JSON`, `CODE`, `LINK`, `IMG`, `ZIP`, `VID`, `AUD`.
- **Tự đổi giao diện Sáng / Tối** theo Windows 11, chuẩn **Per-Monitor V2 DPI** sắc nét trên mọi màn hình scale cao.
- **Tự ẩn khi chơi game / xem phim toàn màn hình.**

### Cài đặt trong 3 bước (1 click)
1. Bấm tải [**`ClipboardPinsPanel_v4.3.1_Win11.zip`**](https://github.com/HugoNguyenAn/ClipboardPinsPanel/releases/latest).
2. Giải nén toàn bộ vào thư mục cố định (ví dụ: `C:\Tools\ClipboardPinsPanel`).
3. Chọn 1 trong 2:
   - **Khuyên dùng:** Bấm đúp **`Install_Admin_AutoStart.bat`** → bấm **Yes** (chỉ hỏi UAC 1 lần duy nhất). App tự chạy cùng Windows và phím tắt hoạt động cả trên cửa sổ Admin.
   - **Chạy tạm không cài khởi động cùng máy:** Bấm đúp **`start_panel.bat`** hoặc **`ClipboardPinsPanel.exe`**.

### Bảng phím tắt & cách mở nhanh
| Cách mở | Chức năng |
|---|---|
| `Win + Shift + Z` | Mở/đóng bảng (mặc định tab Gần đây) — đổi phím tắt tùy ý ở icon khay hệ thống |
| `Win + V` → `P` | Tự đóng `Win + V` gốc và mở bảng **Đã ghim** |
| `Win + Alt + V` | Mở trực tiếp độc lập |
| **Thanh tab mép màn hình / Hot Corner** | Mở nhanh bằng chuột (có thể bật rê chuột để mở) |
| **`ClipboardPinsPanel.exe --toggle`** | Ghim shortcut lên Taskbar để bấm mở/đóng 1 click |
| **Chuột phải thẻ link** | Mở thẳng đường dẫn trên trình duyệt |

### Điểm mới nổi bật trên `v4.3.1`
- **Sửa dứt điểm lỗi ô trắng gạch chéo đỏ (red X)** do hủy `Bitmap` sớm và lỗi font ô tìm kiếm (`Font.ToHfont()`).
- Cơ chế hủy ảnh trì hoãn an toàn trên luồng UI (`_retiredThumbs` + `ReapRetiredThumbnails()`), LRU thực sự, clone ảnh riêng khi xem phóng to, fallback vẽ an toàn trong `OnPaint()`.
- Bổ sung kiểm tra tự động `RunThumbnailLifecycleSelfTest` vào `--self-test`.
- Xem toàn bộ lịch sử phiên bản tại [CHANGELOG.md](CHANGELOG.md).

---

## Contributing & Community

Found a bug or have a great idea? Contributions are welcome!
- Read [CONTRIBUTING.md](CONTRIBUTING.md)
- Open a [Bug Report](https://github.com/HugoNguyenAn/ClipboardPinsPanel/issues/new?template=bug_report.yml) or [Feature Request](https://github.com/HugoNguyenAn/ClipboardPinsPanel/issues/new?template=feature_request.yml)

<div align="center">

<br/>

<img src="assets/logo.svg" alt="Logo" width="42" height="42"/>

**Free Forever — Open Source under the [MIT License](LICENSE)**  
Made with care by [HugoNguyenAn](https://github.com/HugoNguyenAn) · © 2026

</div>
