using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using WinRTClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;
using WinRTHistoryItem = Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem;
using WinRTHistoryItemsResult = Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResult;
using WinRTHistoryStatus = Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResultStatus;
using WinRTSetStatus = Windows.ApplicationModel.DataTransfer.SetHistoryItemAsContentStatus;
using WinRTStandardDataFormats = Windows.ApplicationModel.DataTransfer.StandardDataFormats;
using WinRTStorageItem = Windows.Storage.IStorageItem;
using WinRTRandomAccessStreamRef = Windows.Storage.Streams.RandomAccessStreamReference;
using WinRTRandomAccessStreamContent = Windows.Storage.Streams.IRandomAccessStreamWithContentType;
using DrawingPoint = System.Drawing.Point;
using DrawingSize = System.Drawing.Size;

[assembly: AssemblyTitle("Clipboard Pins Panel")]
[assembly: AssemblyDescription("Windows 11 Fluent Clipboard History & Pins panel (Win+Shift+Z / Win+V -> P)")]
[assembly: AssemblyProduct("Clipboard Pins Panel")]
[assembly: AssemblyVersion("4.3.1.0")]
[assembly: AssemblyFileVersion("4.3.1.0")]

namespace ClipboardPinsPanel
{
    static class AppInfo
    {
        public const string Version = "4.3.1";
        public const string DisplayName = "Clipboard Pins Panel";
        public const string MutexName = "Local\\ClipboardPinsPanel_SingleInstance_v4";
        public const string AutoStartTaskName = "ClipboardPinsPanel_AutoStart";
        public const string RunTaskName = "ClipboardPinsPanel_Run";
        public const string ToggleMessageName = "ClipboardPinsPanel_Toggle_v4";
    }

    static class Program
    {
        private static Mutex _mutex;
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        public static readonly uint WM_BROADCAST_TOGGLE = Native.RegisterWindowMessage(AppInfo.ToggleMessageName);

        [STAThread]
        static int Main(string[] args)
        {
            bool selfTest = args != null && args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase));
            bool dumpPreview = args != null && args.Any(a => string.Equals(a, "--dump-preview", StringComparison.OrdinalIgnoreCase));
            bool toggleArg = args != null && args.Any(a => string.Equals(a, "--toggle", StringComparison.OrdinalIgnoreCase));

            if (!selfTest && !dumpPreview)
            {
                bool createdNew;
                _mutex = new Mutex(true, AppInfo.MutexName, out createdNew);
                if (!createdNew)
                {
                    if (toggleArg && WM_BROADCAST_TOGGLE != 0)
                    {
                        IntPtr target = Native.FindWindow(null, AppInfo.DisplayName + " v" + AppInfo.Version);
                        if (target != IntPtr.Zero)
                        {
                            bool posted = Native.PostMessage(target, (int)WM_BROADCAST_TOGGLE, IntPtr.Zero, IntPtr.Zero);
                            Logger.Log("Sent toggle msg to HWND=0x" + target.ToInt64().ToString("X") + " ok=" + posted + " err=" + Marshal.GetLastWin32Error());
                        }
                        else
                        {
                            Native.PostMessage(Native.HWND_BROADCAST, (int)WM_BROADCAST_TOGGLE, IntPtr.Zero, IntPtr.Zero);
                            Logger.Log("Sent toggle broadcast (FindWindow returned 0) to v" + AppInfo.Version);
                        }
                    }
                    else
                    {
                        Logger.Log("Another v" + AppInfo.Version + " instance already running. Exiting.");
                    }
                    return 0;
                }
            }

            try
            {
                Native.SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Logger.Log("UI Exception: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Logger.Log("Domain Exception: " + e.ExceptionObject);

            if (selfTest || dumpPreview)
            {
                return SelfTestRunner.Run(dumpPreview);
            }

            Logger.Log("Starting " + AppInfo.DisplayName + " v" + AppInfo.Version + " PID=" + Process.GetCurrentProcess().Id);
            using (var app = new PinPanelApp(false, toggleArg))
            {
                Application.Run(app);
            }
            Logger.Log(AppInfo.DisplayName + " v" + AppInfo.Version + " exited cleanly.");
            return 0;
        }
    }

    static class Logger
    {
        private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "clipboard-pins-panel.log");
        private static readonly object LockObj = new object();

        public static void Log(string msg)
        {
            try
            {
                lock (LockObj)
                {
                    FileInfo fi = new FileInfo(LogPath);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        string[] tail = File.ReadAllLines(LogPath, Encoding.UTF8);
                        int start = Math.Max(0, tail.Length - 200);
                        File.WriteAllLines(LogPath, tail.Skip(start).ToArray(), Encoding.UTF8);
                    }
                    File.AppendAllText(LogPath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg + Environment.NewLine,
                        Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    enum TriggerMode
    {
        WinVThenP = 0,
        ParallelWithWinV = 1
    }

    enum MouseTriggerMode
    {
        Off = 0,
        EdgeTab = 1,
        HotCorner = 2
    }

    enum MouseTriggerAnchor
    {
        RightEdge = 0,
        LeftEdge = 1,
        TopRightCorner = 2,
        BottomRightCorner = 3
    }

    enum PanelTab
    {
        Pinned = 0,
        Recent = 1
    }

    sealed class AppSettings
    {
        public const int MOD_ALT = 1;
        public const int MOD_CTRL = 2;
        public const int MOD_SHIFT = 4;
        public const int MOD_WIN = 8;
        public const int DEFAULT_HOTKEY_MODS = MOD_WIN | MOD_SHIFT;
        public const int DEFAULT_HOTKEY_VK = 0x5A; // 'Z'

        public TriggerMode Mode = TriggerMode.WinVThenP;
        public bool KeepOpen = false;
        public bool HasCustomPos = false;
        public int CustomX = 0;
        public int CustomY = 0;
        public MouseTriggerMode MouseMode = MouseTriggerMode.EdgeTab;
        public MouseTriggerAnchor MouseAnchor = MouseTriggerAnchor.RightEdge;
        public bool EdgeTabHoverOpen = false;
        public bool HideInFullscreen = true;
        public PanelTab DefaultTab = PanelTab.Recent;
        public int MaxHistory = 300;
        public int HotkeyMods = DEFAULT_HOTKEY_MODS;
        public int HotkeyVk = DEFAULT_HOTKEY_VK;
        public bool AutoConvertHtmlImages = true;

        private static string SettingsPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ClipboardPinsPanel");
                return Path.Combine(dir, "settings.ini");
            }
        }

        public string FormatHotkey()
        {
            return FormatHotkey(HotkeyMods, HotkeyVk);
        }

        public static string FormatHotkey(int mods, int vk)
        {
            var parts = new List<string>();
            if ((mods & MOD_WIN) != 0) parts.Add("Win");
            if ((mods & MOD_CTRL) != 0) parts.Add("Ctrl");
            if ((mods & MOD_ALT) != 0) parts.Add("Alt");
            if ((mods & MOD_SHIFT) != 0) parts.Add("Shift");
            parts.Add(FormatVkName(vk));
            return string.Join("+", parts.ToArray());
        }

        public static string FormatVkName(int vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk == 0x20) return "Space";
            if (vk == 0xC0) return "`";
            if (vk == 0xBD) return "-";
            if (vk == 0xBB) return "=";
            if (vk == 0xDB) return "[";
            if (vk == 0xDD) return "]";
            if (vk == 0xBA) return ";";
            if (vk == 0xDE) return "'";
            if (vk == 0xBC) return ",";
            if (vk == 0xBE) return ".";
            if (vk == 0xBF) return "/";
            if (vk == 0x2D) return "Insert";
            if (vk == 0x24) return "Home";
            if (vk == 0x23) return "End";
            if (vk == 0x21) return "PgUp";
            if (vk == 0x22) return "PgDn";
            try { return ((Keys)vk).ToString(); } catch { return "0x" + vk.ToString("X"); }
        }

        public bool MatchesHotkey(int vk, bool winDown, bool ctrlDown, bool altDown, bool shiftDown)
        {
            if (HotkeyVk <= 0 || HotkeyMods <= 0) return false;
            if (vk != HotkeyVk) return false;
            bool needWin = (HotkeyMods & MOD_WIN) != 0;
            bool needCtrl = (HotkeyMods & MOD_CTRL) != 0;
            bool needAlt = (HotkeyMods & MOD_ALT) != 0;
            bool needShift = (HotkeyMods & MOD_SHIFT) != 0;
            return winDown == needWin && ctrlDown == needCtrl && altDown == needAlt && shiftDown == needShift;
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(SettingsPath)) return s;
                foreach (var raw in File.ReadAllLines(SettingsPath, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    int iv;
                    bool bv;
                    if (k == "mode" && int.TryParse(v, out iv) && (iv == 0 || iv == 1)) s.Mode = (TriggerMode)iv;
                    else if (k == "keep_open" && bool.TryParse(v, out bv)) s.KeepOpen = bv;
                    else if (k == "has_pos" && bool.TryParse(v, out bv)) s.HasCustomPos = bv;
                    else if (k == "pos_x" && int.TryParse(v, out iv)) s.CustomX = iv;
                    else if (k == "pos_y" && int.TryParse(v, out iv)) s.CustomY = iv;
                    else if (k == "mouse_mode" && int.TryParse(v, out iv) && iv >= 0 && iv <= 2) s.MouseMode = (MouseTriggerMode)iv;
                    else if (k == "mouse_anchor" && int.TryParse(v, out iv) && iv >= 0 && iv <= 3) s.MouseAnchor = (MouseTriggerAnchor)iv;
                    else if (k == "edge_hover_open" && bool.TryParse(v, out bv)) s.EdgeTabHoverOpen = bv;
                    else if (k == "hide_fullscreen" && bool.TryParse(v, out bv)) s.HideInFullscreen = bv;
                    else if (k == "default_tab" && int.TryParse(v, out iv) && (iv == 0 || iv == 1)) s.DefaultTab = (PanelTab)iv;
                    else if (k == "max_history" && int.TryParse(v, out iv)) s.MaxHistory = Math.Max(50, Math.Min(1000, iv));
                    else if (k == "hotkey_mods" && int.TryParse(v, out iv) && iv > 0 && iv <= 15) s.HotkeyMods = iv;
                    else if (k == "hotkey_vk" && int.TryParse(v, out iv) && iv > 0 && iv < 255) s.HotkeyVk = iv;
                    else if (k == "auto_html_img" && bool.TryParse(v, out bv)) s.AutoConvertHtmlImages = bv;
                }
            }
            catch (Exception ex) { Logger.Log("Settings Load error: " + ex.Message); }
            return s;
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("mode=" + (int)Mode);
                sb.AppendLine("keep_open=" + KeepOpen);
                sb.AppendLine("has_pos=" + HasCustomPos);
                sb.AppendLine("pos_x=" + CustomX);
                sb.AppendLine("pos_y=" + CustomY);
                sb.AppendLine("mouse_mode=" + (int)MouseMode);
                sb.AppendLine("mouse_anchor=" + (int)MouseAnchor);
                sb.AppendLine("edge_hover_open=" + EdgeTabHoverOpen);
                sb.AppendLine("hide_fullscreen=" + HideInFullscreen);
                sb.AppendLine("default_tab=" + (int)DefaultTab);
                sb.AppendLine("max_history=" + MaxHistory);
                sb.AppendLine("hotkey_mods=" + HotkeyMods);
                sb.AppendLine("hotkey_vk=" + HotkeyVk);
                sb.AppendLine("auto_html_img=" + AutoConvertHtmlImages);
                File.WriteAllText(SettingsPath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) { Logger.Log("Settings Save error: " + ex.Message); }
        }
    }

    sealed class PinOrderStore
    {
        private readonly object _lock = new object();
        private readonly string _path;
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, int> _indexMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public PinOrderStore() : this(Path.Combine(LocalPinStore.GetDefaultDir(), "pin_order.txt")) { }

        public PinOrderStore(string path)
        {
            _path = path;
            Load();
        }

        private void RebuildIndex()
        {
            _indexMap.Clear();
            for (int i = 0; i < _order.Count; i++)
                _indexMap[_order[i]] = i;
        }

        private void Load()
        {
            lock (_lock)
            {
                _order.Clear();
                _indexMap.Clear();
                try
                {
                    if (!File.Exists(_path)) return;
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var raw in File.ReadAllLines(_path, Encoding.UTF8))
                    {
                        var id = raw.Trim();
                        if (id.Length > 0 && seen.Add(id)) _order.Add(id);
                    }
                    RebuildIndex();
                }
                catch (Exception ex) { Logger.Log("PinOrder Load error: " + ex.Message); }
            }
        }

        private void SaveAsync()
        {
            string[] snapshot;
            lock (_lock) { snapshot = _order.ToArray(); }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    lock (_lock)
                    {
                        string dir = Path.GetDirectoryName(_path);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllLines(_path, snapshot, Encoding.UTF8);
                    }
                }
                catch (Exception ex) { Logger.Log("PinOrder Save error: " + ex.Message); }
            });
        }

        public void ApplySort(List<ClipEntry> pinned)
        {
            if (pinned == null || pinned.Count <= 1) return;
            lock (_lock)
            {
                pinned.Sort((a, b) =>
                {
                    int ia, ib;
                    bool ha = _indexMap.TryGetValue(a.Id ?? "", out ia);
                    bool hb = _indexMap.TryGetValue(b.Id ?? "", out ib);
                    if (ha && hb) return ia.CompareTo(ib);
                    if (ha) return -1;
                    if (hb) return 1;
                    return b.Timestamp.CompareTo(a.Timestamp);
                });
            }
        }

        public void MoveToTop(string id, List<ClipEntry> currentPinned)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (_lock)
            {
                var ids = currentPinned.Where(p => p != null && !string.IsNullOrEmpty(p.Id)).Select(p => p.Id).ToList();
                ids.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
                ids.Insert(0, id);
                _order.Clear();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in ids) { if (seen.Add(s)) _order.Add(s); }
                RebuildIndex();
            }
            ApplySort(currentPinned);
            SaveAsync();
        }

        public void MoveToBottom(string id, List<ClipEntry> currentPinned)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (_lock)
            {
                var ids = currentPinned.Where(p => p != null && !string.IsNullOrEmpty(p.Id)).Select(p => p.Id).ToList();
                ids.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
                ids.Add(id);
                _order.Clear();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in ids) { if (seen.Add(s)) _order.Add(s); }
                RebuildIndex();
            }
            ApplySort(currentPinned);
            SaveAsync();
        }

        public void Remove(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            bool changed;
            lock (_lock)
            {
                changed = _order.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)) > 0;
                if (changed) RebuildIndex();
            }
            if (changed) SaveAsync();
        }

        public static bool RunSelfTest(out string detail)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "cpp_pinorder_test_" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var store = new PinOrderStore(tmp);
                var t0 = DateTimeOffset.UtcNow;
                var list = new List<ClipEntry>
                {
                    new ClipEntry { Id = "A", Timestamp = t0.AddSeconds(3) },
                    new ClipEntry { Id = "B", Timestamp = t0.AddSeconds(2) },
                    new ClipEntry { Id = "C", Timestamp = t0.AddSeconds(1) }
                };
                store.MoveToTop("C", list);
                bool topOk = list[0].Id == "C" && list[1].Id == "A" && list[2].Id == "B";
                store.MoveToBottom("C", list);
                bool botOk = list[0].Id == "A" && list[1].Id == "B" && list[2].Id == "C";
                // Wait briefly for async save and verify reload
                Thread.Sleep(150);
                var reloaded = new PinOrderStore(tmp);
                var list2 = new List<ClipEntry>
                {
                    new ClipEntry { Id = "C", Timestamp = t0.AddSeconds(10) },
                    new ClipEntry { Id = "B", Timestamp = t0.AddSeconds(2) },
                    new ClipEntry { Id = "A", Timestamp = t0.AddSeconds(1) },
                    new ClipEntry { Id = "D", Timestamp = t0.AddSeconds(5) }
                };
                reloaded.ApplySort(list2);
                bool reloadOk = list2[0].Id == "A" && list2[1].Id == "B" && list2[2].Id == "C" && list2[3].Id == "D";
                detail = "top=" + topOk + ",bot=" + botOk + ",reload=" + reloadOk;
                return topOk && botOk && reloadOk;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    sealed class FluentTheme
    {
        public bool IsDark;
        public Color Surface;
        public Color HeaderBg;
        public Color Card;
        public Color CardHover;
        public Color CardPressed;
        public Color CardBorder;
        public Color CardBorderHover;
        public Color OuterBorder;
        public Color Accent;
        public Color AccentSoft;
        public Color TextPrimary;
        public Color TextMuted;
        public Color Divider;
        public Color SearchBg;
        public Color SearchBorder;
        public Color ChipBg;
        public Color ScrollThumb;
        public Color ScrollThumbHover;
        public Color Success;
        public Color DangerHover;

        public static FluentTheme ReadSystemTheme()
        {
            bool dark = true;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val is int) dark = ((int)val == 0);
                    }
                }
            }
            catch { }
            return dark ? Dark() : Light();
        }

        public static FluentTheme Dark()
        {
            var t = new FluentTheme();
            t.IsDark = true;
            t.Surface = Color.FromArgb(255, 32, 32, 32);
            t.HeaderBg = Color.FromArgb(255, 28, 28, 28);
            t.Card = Color.FromArgb(255, 43, 43, 43);
            t.CardHover = Color.FromArgb(255, 53, 53, 53);
            t.CardPressed = Color.FromArgb(255, 62, 62, 62);
            t.CardBorder = Color.FromArgb(255, 58, 58, 58);
            t.CardBorderHover = Color.FromArgb(255, 84, 84, 84);
            t.OuterBorder = Color.FromArgb(255, 66, 66, 66);
            t.Accent = Color.FromArgb(255, 96, 205, 255);
            t.AccentSoft = Color.FromArgb(255, 34, 58, 72);
            t.TextPrimary = Color.FromArgb(255, 244, 244, 244);
            t.TextMuted = Color.FromArgb(255, 162, 162, 162);
            t.Divider = Color.FromArgb(255, 49, 49, 49);
            t.SearchBg = Color.FromArgb(255, 45, 45, 45);
            t.SearchBorder = Color.FromArgb(255, 70, 70, 70);
            t.ChipBg = Color.FromArgb(255, 54, 54, 54);
            t.ScrollThumb = Color.FromArgb(200, 118, 118, 118);
            t.ScrollThumbHover = Color.FromArgb(240, 152, 152, 152);
            t.Success = Color.FromArgb(255, 108, 203, 95);
            t.DangerHover = Color.FromArgb(255, 196, 43, 28);
            return t;
        }

        public static FluentTheme Light()
        {
            var t = new FluentTheme();
            t.IsDark = false;
            t.Surface = Color.FromArgb(255, 243, 243, 243);
            t.HeaderBg = Color.FromArgb(255, 237, 237, 237);
            t.Card = Color.FromArgb(255, 255, 255, 255);
            t.CardHover = Color.FromArgb(255, 247, 247, 247);
            t.CardPressed = Color.FromArgb(255, 235, 235, 235);
            t.CardBorder = Color.FromArgb(255, 224, 224, 224);
            t.CardBorderHover = Color.FromArgb(255, 194, 194, 194);
            t.OuterBorder = Color.FromArgb(255, 204, 204, 204);
            t.Accent = Color.FromArgb(255, 0, 103, 192);
            t.AccentSoft = Color.FromArgb(255, 226, 240, 252);
            t.TextPrimary = Color.FromArgb(255, 26, 26, 26);
            t.TextMuted = Color.FromArgb(255, 97, 97, 97);
            t.Divider = Color.FromArgb(255, 222, 222, 222);
            t.SearchBg = Color.FromArgb(255, 255, 255, 255);
            t.SearchBorder = Color.FromArgb(255, 206, 206, 206);
            t.ChipBg = Color.FromArgb(255, 232, 232, 232);
            t.ScrollThumb = Color.FromArgb(170, 130, 130, 130);
            t.ScrollThumbHover = Color.FromArgb(220, 96, 96, 96);
            t.Success = Color.FromArgb(255, 15, 123, 15);
            t.DangerHover = Color.FromArgb(255, 196, 43, 28);
            return t;
        }
    }

    sealed class ClipEntry
    {
        public string Id;
        public string ContentHash;
        public bool IsPinned;
        public bool IsLocalPin;
        public bool FromLocalHistory;
        public DateTimeOffset Timestamp;
        public string Preview;
        public string FullText;
        public string SearchText;
        public string KindTag;
        public string ShortExtSummary;
        public string SourceApp;
        public string FirstUrl;
        public string[] FilePaths;
        public int ImageCount;
        public bool IsImageStack;
        public bool IsHtmlImage;
        public int HtmlFetchState; // 0=none, 1=loading, 2=ok, 3=auth_required, 4=error
        public string HtmlPath;
        public string FullImagePath;
        public string ThumbPath;
        public Bitmap Thumbnail;
        public WinRTHistoryItem RawItem;
    }

    static class UrlHelper
    {
        private static readonly Regex UrlRegex = new Regex(
            @"(?:https?://[^\s<>""'\]]+)|(?:\bwww\.[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)+(?:/[^\s<>""'\]]*)?)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string ExtractFirstUrl(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            MatchCollection matches = UrlRegex.Matches(text);
            for (int i = 0; i < matches.Count; i++)
            {
                string raw = matches[i].Value;
                string cleaned = TrimTrailingPunctuation(raw);
                if (cleaned.Length == 0) continue;
                if (cleaned.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                    cleaned = "https://" + cleaned;

                Uri uri;
                if (Uri.TryCreate(cleaned, UriKind.Absolute, out uri) && IsSafeHttpUri(uri))
                    return uri.AbsoluteUri;
            }
            return null;
        }

        public static bool IsPureUrl(string text, string extractedUrl)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(extractedUrl)) return false;
            string t = text.Trim();
            if (t.Length == 0) return false;
            for (int i = 0; i < t.Length; i++)
            {
                if (char.IsWhiteSpace(t[i])) return false;
            }
            if (t.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) t = "https://" + t;
            Uri uri;
            return Uri.TryCreate(t, UriKind.Absolute, out uri) && IsSafeHttpUri(uri);
        }

        public static bool IsSafeHttpUri(Uri uri)
        {
            if (uri == null) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.IsNullOrEmpty(uri.Host)) return false;
            return uri.Host.IndexOf('.') >= 0 || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        }

        private static string TrimTrailingPunctuation(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int end = s.Length;
            while (end > 0)
            {
                char c = s[end - 1];
                if (c == '.' || c == ',' || c == ';' || c == ':' || c == '!' || c == '?' || c == '"' || c == '\'' || c == ']')
                {
                    end--;
                    continue;
                }
                if (c == ')')
                {
                    int openCount = 0;
                    int closeCount = 0;
                    for (int i = 0; i < end; i++)
                    {
                        if (s[i] == '(') openCount++;
                        else if (s[i] == ')') closeCount++;
                    }
                    if (closeCount > openCount)
                    {
                        end--;
                        continue;
                    }
                }
                break;
            }
            return s.Substring(0, end);
        }

        public static string ShortenForTooltip(string url, int maxLen)
        {
            if (string.IsNullOrEmpty(url)) return "";
            if (url.Length <= maxLen) return url;
            return url.Substring(0, Math.Max(8, maxLen - 1)) + "…";
        }

        public static bool OpenUrl(string url, out string error)
        {
            error = null;
            Uri uri;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri) || !IsSafeHttpUri(uri))
            {
                error = "Liên kết không hợp lệ";
                return false;
            }
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool RunSelfTest(out string detail)
        {
            string u1 = ExtractFirstUrl("Xem tai https://example.com/a_(b).");
            string u2 = ExtractFirstUrl("Truy cap www.google.com/search?q=1, nhanh");
            string u3 = ExtractFirstUrl("javascript:alert(1)");
            string u4 = ExtractFirstUrl("file:///C:/Windows/System32/cmd.exe");
            string u5 = ExtractFirstUrl("(https://example.com/wrap)");
            bool pure1 = IsPureUrl("https://openai.com/index/", ExtractFirstUrl("https://openai.com/index/"));
            bool pure2 = IsPureUrl("Link: https://openai.com", ExtractFirstUrl("Link: https://openai.com"));
            bool ok = (u1 == "https://example.com/a_(b)")
                && (u2 == "https://www.google.com/search?q=1")
                && (u3 == null)
                && (u4 == null)
                && (u5 == "https://example.com/wrap")
                && pure1
                && !pure2;
            detail = "u1=" + (u1 ?? "null") + ",u2=" + (u2 ?? "null") + ",u5=" + (u5 ?? "null") + ",js=" + (u3 ?? "null") + ",file=" + (u4 ?? "null") + ",pure=" + pure1 + "/" + pure2;
            return ok;
        }
    }

    sealed class LocalPinRecord
    {
        public string Id;
        public DateTimeOffset Timestamp;
        public string KindTag;
        public string FullText;
        public string Preview;
    }

    sealed class LocalPinStore
    {
        private readonly object _lock = new object();
        private readonly string _dbPath;
        private readonly string _thumbDir;
        private readonly Dictionary<string, LocalPinRecord> _records = new Dictionary<string, LocalPinRecord>(StringComparer.OrdinalIgnoreCase);

        public LocalPinStore() : this(GetDefaultDir()) { }

        public LocalPinStore(string baseDir)
        {
            _dbPath = Path.Combine(baseDir, "local_pins.db");
            _thumbDir = Path.Combine(baseDir, "pin_thumbs");
        }

        public static string GetDefaultDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClipboardPinsPanel");
        }

        public int Count
        {
            get { lock (_lock) { return _records.Count; } }
        }

        public bool Contains(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            lock (_lock) { return _records.ContainsKey(id); }
        }

        public HashSet<string> GetIdSet()
        {
            lock (_lock) { return new HashSet<string>(_records.Keys, StringComparer.OrdinalIgnoreCase); }
        }

        public List<LocalPinRecord> GetSnapshot()
        {
            lock (_lock) { return _records.Values.ToList(); }
        }

        public void Load()
        {
            lock (_lock)
            {
                _records.Clear();
                try
                {
                    if (!File.Exists(_dbPath)) return;
                    string[] lines = File.ReadAllLines(_dbPath, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i];
                        if (string.IsNullOrEmpty(line)) continue;
                        string[] parts = line.Split('\t');
                        if (parts.Length < 5) continue;
                        string id = FromB64(parts[0]);
                        long ticks;
                        if (string.IsNullOrEmpty(id) || !long.TryParse(parts[1], out ticks)) continue;
                        string kind = FromB64(parts[2]);
                        string full = FromB64(parts[3]);
                        string prev = FromB64(parts[4]);
                        if (string.IsNullOrEmpty(kind)) kind = "TEXT";
                        DateTimeOffset ts;
                        try { ts = new DateTimeOffset(ticks, TimeSpan.Zero); }
                        catch { ts = DateTimeOffset.UtcNow; }
                        _records[id] = new LocalPinRecord
                        {
                            Id = id,
                            Timestamp = ts,
                            KindTag = kind,
                            FullText = full ?? "",
                            Preview = prev ?? ""
                        };
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log("LocalPinStore Load error: " + ex.Message);
                }
            }
        }

        public void Upsert(ClipEntry entry, byte[] thumbPngBytes)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id)) return;
            var rec = new LocalPinRecord
            {
                Id = entry.Id,
                Timestamp = entry.Timestamp,
                KindTag = entry.KindTag ?? "TEXT",
                FullText = entry.FullText ?? "",
                Preview = entry.Preview ?? ""
            };
            List<LocalPinRecord> snapshot;
            lock (_lock)
            {
                _records[rec.Id] = rec;
                snapshot = _records.Values.ToList();
            }
            string thumbPath = GetThumbPath(rec.Id);
            Task.Run(() =>
            {
                SaveSnapshot(snapshot);
                if (thumbPngBytes != null && thumbPngBytes.Length > 0)
                {
                    try
                    {
                        if (!Directory.Exists(_thumbDir)) Directory.CreateDirectory(_thumbDir);
                        File.WriteAllBytes(thumbPath, thumbPngBytes);
                    }
                    catch (Exception ex) { Logger.Log("LocalPinStore SaveThumb error: " + ex.Message); }
                }
            });
        }

        public void Remove(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            List<LocalPinRecord> snapshot;
            bool removed;
            lock (_lock)
            {
                removed = _records.Remove(id);
                snapshot = _records.Values.ToList();
            }
            if (!removed) return;
            string thumbPath = GetThumbPath(id);
            Task.Run(() =>
            {
                SaveSnapshot(snapshot);
                try { if (File.Exists(thumbPath)) File.Delete(thumbPath); }
                catch { }
            });
        }

        public bool SaveSyncForTest()
        {
            List<LocalPinRecord> snapshot;
            lock (_lock) { snapshot = _records.Values.ToList(); }
            return SaveSnapshot(snapshot);
        }

        public void UpsertInMemory(ClipEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id)) return;
            lock (_lock)
            {
                _records[entry.Id] = new LocalPinRecord
                {
                    Id = entry.Id,
                    Timestamp = entry.Timestamp,
                    KindTag = entry.KindTag ?? "TEXT",
                    FullText = entry.FullText ?? "",
                    Preview = entry.Preview ?? ""
                };
            }
        }

        public Bitmap LoadThumbnail(string id)
        {
            try
            {
                string path = GetThumbPath(id);
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                using (var img = Image.FromStream(ms))
                {
                    return new Bitmap(img);
                }
            }
            catch { return null; }
        }

        private string GetThumbPath(string id)
        {
            var sb = new StringBuilder(id.Length + 4);
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
            }
            if (sb.Length == 0) sb.Append("pin");
            return Path.Combine(_thumbDir, sb.ToString() + ".png");
        }

        private bool SaveSnapshot(List<LocalPinRecord> snapshot)
        {
            try
            {
                string dir = Path.GetDirectoryName(_dbPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    var r = snapshot[i];
                    sb.Append(ToB64(r.Id));
                    sb.Append('\t');
                    sb.Append(r.Timestamp.UtcTicks.ToString());
                    sb.Append('\t');
                    sb.Append(ToB64(r.KindTag));
                    sb.Append('\t');
                    sb.Append(ToB64(r.FullText));
                    sb.Append('\t');
                    sb.Append(ToB64(r.Preview));
                    sb.AppendLine();
                }
                string tmp = _dbPath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(_dbPath)) File.Delete(_dbPath);
                File.Move(tmp, _dbPath);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log("LocalPinStore Save error: " + ex.Message);
                return false;
            }
        }

        private static string ToB64(string s)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
        }

        private static string FromB64(string b64)
        {
            if (string.IsNullOrEmpty(b64)) return "";
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
            catch { return ""; }
        }

        public static bool RunSelfTest(out string detail)
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "cpp_pin_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var st = new LocalPinStore(tmpDir);
                var e = new ClipEntry
                {
                    Id = "{11111111-2222-3333-4444-555555555555}",
                    Timestamp = new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero),
                    KindTag = "LINK",
                    FullText = "https://example.com/viết?a=1\nDòng 2",
                    Preview = "https://example.com/viết?a=1"
                };
                st.UpsertInMemory(e);
                bool saved = st.SaveSyncForTest();

                var st2 = new LocalPinStore(tmpDir);
                st2.Load();
                var snap = st2.GetSnapshot();
                bool loadedOk = saved && snap.Count == 1 && snap[0].FullText == e.FullText && snap[0].KindTag == "LINK";
                detail = "saved=" + saved + ",count=" + snap.Count + ",match=" + loadedOk;
                return loadedOk;
            }
            catch (Exception ex)
            {
                detail = "err=" + ex.Message;
                return false;
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); }
                catch { }
            }
        }
    }

    static class ClipClassifier
    {
        private static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".jfif", ".ico"
        };
        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v"
        };
        private static readonly HashSet<string> AudioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".m4a", ".ogg", ".aac", ".wma"
        };
        private static readonly HashSet<string> ArchiveExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2"
        };
        private static readonly HashSet<string> CodeExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".js", ".ts", ".jsx", ".tsx", ".py", ".go", ".rs", ".java", ".kt", ".c", ".cpp", ".h",
            ".html", ".htm", ".css", ".scss", ".sql", ".ps1", ".bat", ".cmd", ".sh", ".xml", ".yaml", ".yml", ".ini", ".toml"
        };

        public static bool IsImageFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = "";
            try { ext = Path.GetExtension(path); } catch { return false; }
            return ImageExts.Contains(ext);
        }

        public static string GetSingleFileTag(string path)
        {
            string ext = "";
            try { ext = (Path.GetExtension(path) ?? "").ToLowerInvariant(); } catch { }
            if (ImageExts.Contains(ext)) return "IMG";
            if (ext == ".pdf") return "PDF";
            if (ext == ".docx") return "DOCX";
            if (ext == ".doc") return "DOC";
            if (ext == ".xlsx") return "XLSX";
            if (ext == ".xls") return "XLS";
            if (ext == ".csv") return "CSV";
            if (ext == ".pptx") return "PPTX";
            if (ext == ".ppt") return "PPT";
            if (ext == ".md" || ext == ".markdown") return "MD";
            if (ext == ".txt" || ext == ".log" || ext == ".rtf") return "TXT";
            if (ext == ".json") return "JSON";
            if (ArchiveExts.Contains(ext)) return ext.TrimStart('.').ToUpperInvariant();
            if (VideoExts.Contains(ext)) return "VID";
            if (AudioExts.Contains(ext)) return "AUD";
            if (CodeExts.Contains(ext)) return "CODE";
            return "FILES";
        }

        public static void ClassifyFileList(string[] paths, out string kindTag, out string shortSummary, out bool isImageStack, out int imageCount, out string firstImagePath)
        {
            kindTag = "FILES";
            shortSummary = "";
            isImageStack = false;
            imageCount = 0;
            firstImagePath = null;
            if (paths == null || paths.Length == 0) return;

            var tagCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var tagOrder = new List<string>();
            for (int i = 0; i < paths.Length; i++)
            {
                string p = paths[i];
                string t = GetSingleFileTag(p);
                if (t == "IMG")
                {
                    imageCount++;
                    if (firstImagePath == null) firstImagePath = p;
                }
                if (!tagCounts.ContainsKey(t))
                {
                    tagCounts[t] = 1;
                    tagOrder.Add(t);
                }
                else
                {
                    tagCounts[t] = tagCounts[t] + 1;
                }
            }

            if (imageCount > 0 && (imageCount == paths.Length || IsImageFile(paths[0]) || imageCount * 2 >= paths.Length))
            {
                isImageStack = true;
                kindTag = "IMG";
            }
            else if (tagOrder.Count > 0)
            {
                string bestTag = tagOrder[0];
                int bestCount = tagCounts[bestTag];
                for (int i = 1; i < tagOrder.Count; i++)
                {
                    string tk = tagOrder[i];
                    if (tagCounts[tk] > bestCount)
                    {
                        bestTag = tk;
                        bestCount = tagCounts[tk];
                    }
                }
                kindTag = bestTag;
            }

            if (tagOrder.Count > 1)
            {
                var topTags = tagOrder.Take(3).ToArray();
                shortSummary = string.Join(" · ", topTags) + (tagOrder.Count > 3 ? "…" : "");
            }
        }

        public static string ClassifyText(string text, bool hasHtml, out string firstUrl)
        {
            firstUrl = UrlHelper.ExtractFirstUrl(text);
            if (firstUrl != null && UrlHelper.IsPureUrl(text, firstUrl)) return "LINK";
            if (string.IsNullOrEmpty(text)) return hasHtml ? "HTML" : "TEXT";

            string t = text.Trim();
            if (t.Length >= 2)
            {
                char c0 = t[0];
                char c1 = t[t.Length - 1];
                if (((c0 == '{' && c1 == '}') || (c0 == '[' && c1 == ']')) && t.IndexOf(':') > 0 && t.IndexOf('"') >= 0)
                    return "JSON";
            }

            int mdScore = 0;
            if (Regex.IsMatch(t, @"(?m)^#{1,6}\s+\S")) mdScore += 2;
            if (t.IndexOf("```", StringComparison.Ordinal) >= 0) mdScore += 2;
            if (Regex.IsMatch(t, @"\[[^\]\r\n]{1,80}\]\(https?://[^\)\s]+\)")) mdScore += 2;
            if (Regex.IsMatch(t, @"(?m)^[-*+]\s+\[[ xX]\]\s+")) mdScore += 2;
            if (Regex.IsMatch(t, @"(?m)^\|.+\|\s*$\r?\n^\|[\s:|-]+\|", RegexOptions.Multiline)) mdScore += 2;
            if (Regex.IsMatch(t, @"\*\*[^*\r\n]{2,60}\*\*")) mdScore += 1;
            if (mdScore >= 2) return "MD";

            int codeScore = 0;
            if (Regex.IsMatch(t, @"(?m)^\s*(using |import |from .+ import |package |#include |namespace |public |private |function |def |class |const |let |var |SELECT |INSERT |UPDATE |DELETE )"))
                codeScore += 2;
            if (t.IndexOf("=>", StringComparison.Ordinal) >= 0 || t.IndexOf(";\n", StringComparison.Ordinal) >= 0 || t.IndexOf(";\r\n", StringComparison.Ordinal) >= 0)
                codeScore += 1;
            if (Regex.IsMatch(t, @"(?m)\{\s*\r?\n[\s\S]{1,400}\r?\n\s*\}")) codeScore += 1;
            if (codeScore >= 2) return "CODE";

            if (hasHtml) return "HTML";
            return "TEXT";
        }

        public static void GetBadgeColors(string kindTag, FluentTheme theme, out Color bg, out Color fg)
        {
            string k = (kindTag ?? "").ToUpperInvariant();
            bool dark = theme.IsDark;
            if (k == "LINK")
            {
                bg = theme.AccentSoft;
                fg = theme.Accent;
                return;
            }
            if (k == "PDF")
            {
                bg = dark ? Color.FromArgb(62, 239, 68, 68) : Color.FromArgb(254, 226, 226);
                fg = dark ? Color.FromArgb(255, 252, 165, 165) : Color.FromArgb(185, 28, 28);
                return;
            }
            if (k == "DOCX" || k == "DOC")
            {
                bg = dark ? Color.FromArgb(62, 59, 130, 246) : Color.FromArgb(219, 234, 254);
                fg = dark ? Color.FromArgb(255, 147, 197, 253) : Color.FromArgb(29, 78, 216);
                return;
            }
            if (k == "XLSX" || k == "XLS" || k == "CSV")
            {
                bg = dark ? Color.FromArgb(62, 34, 197, 94) : Color.FromArgb(220, 252, 231);
                fg = dark ? Color.FromArgb(255, 134, 239, 172) : Color.FromArgb(21, 128, 61);
                return;
            }
            if (k == "PPTX" || k == "PPT")
            {
                bg = dark ? Color.FromArgb(62, 249, 115, 22) : Color.FromArgb(255, 237, 213);
                fg = dark ? Color.FromArgb(255, 253, 186, 116) : Color.FromArgb(194, 65, 12);
                return;
            }
            if (k == "MD")
            {
                bg = dark ? Color.FromArgb(66, 168, 85, 247) : Color.FromArgb(243, 232, 255);
                fg = dark ? Color.FromArgb(255, 216, 180, 254) : Color.FromArgb(126, 34, 206);
                return;
            }
            if (k == "IMG")
            {
                bg = dark ? Color.FromArgb(62, 20, 184, 166) : Color.FromArgb(204, 251, 241);
                fg = dark ? Color.FromArgb(255, 94, 234, 212) : Color.FromArgb(15, 118, 110);
                return;
            }
            if (k == "JSON" || k == "ZIP" || k == "RAR" || k == "7Z")
            {
                bg = dark ? Color.FromArgb(62, 234, 179, 8) : Color.FromArgb(254, 249, 195);
                fg = dark ? Color.FromArgb(255, 253, 224, 71) : Color.FromArgb(161, 98, 7);
                return;
            }
            if (k == "CODE")
            {
                bg = dark ? Color.FromArgb(62, 99, 102, 241) : Color.FromArgb(224, 231, 255);
                fg = dark ? Color.FromArgb(255, 165, 180, 252) : Color.FromArgb(67, 56, 202);
                return;
            }
            if (k == "VID" || k == "AUD")
            {
                bg = dark ? Color.FromArgb(62, 236, 72, 153) : Color.FromArgb(252, 231, 243);
                fg = dark ? Color.FromArgb(255, 249, 168, 212) : Color.FromArgb(190, 24, 93);
                return;
            }
            bg = theme.ChipBg;
            fg = theme.TextMuted;
        }

        public static string GetFriendlyAppName(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            try
            {
                string proc = Native.GetWindowProcessName(hwnd) ?? "";
                string pl = proc.ToLowerInvariant();
                if (pl.EndsWith(".exe")) pl = pl.Substring(0, pl.Length - 4);
                string title = "";
                try
                {
                    int len = Native.GetWindowTextLength(hwnd);
                    if (len > 0 && len < 512)
                    {
                        var sb = new StringBuilder(len + 1);
                        Native.GetWindowText(hwnd, sb, sb.Capacity);
                        title = sb.ToString();
                    }
                }
                catch { }

                string app = proc;
                if (pl == "chrome") app = "Chrome";
                else if (pl == "browser") app = "Cốc Cốc";
                else if (pl == "msedge") app = "Edge";
                else if (pl == "firefox") app = "Firefox";
                else if (pl == "brave") app = "Brave";
                else if (pl == "opera") app = "Opera";
                else if (pl == "explorer") app = "Explorer";
                else if (pl == "winword") app = "Word";
                else if (pl == "excel") app = "Excel";
                else if (pl == "powerpnt") app = "PowerPoint";
                else if (pl == "code") app = "VS Code";
                else if (pl == "notepad" || pl == "notepad++") app = "Notepad";
                else if (pl == "telegram") app = "Telegram";
                else if (pl == "zalo") app = "Zalo";
                else if (pl == "discord") app = "Discord";
                else if (pl == "windowsterminal" || pl == "cmd" || pl == "powershell") app = "Terminal";
                else if (pl == "acrobat" || pl == "acrord32" || pl == "foxitpdfreader" || pl == "sumatrapdf") app = "PDF";
                else if (pl == "photoshop") app = "Photoshop";
                else if (pl == "figma") app = "Figma";
                else if (pl == "canva") app = "Canva";
                else if (pl == "notion") app = "Notion";
                else if (pl == "obsidian") app = "Obsidian";
                else if (pl == "snippingtool" || pl == "screenclippinghost") app = "Snip";
                else if (app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) app = app.Substring(0, app.Length - 4);

                bool isBrowser = (pl == "chrome" || pl == "browser" || pl == "msedge" || pl == "firefox" || pl == "brave" || pl == "opera");
                if (isBrowser && !string.IsNullOrEmpty(title))
                {
                    string tl = title.ToLowerInvariant();
                    if (tl.Contains("google docs") || tl.Contains("google tài liệu")) return app + " · Docs";
                    if (tl.Contains("google sheets") || tl.Contains("google trang tính")) return app + " · Sheets";
                    if (tl.Contains("google slides")) return app + " · Slides";
                    if (tl.Contains("canva")) return app + " · Canva";
                    if (tl.Contains("figma")) return app + " · Figma";
                    if (tl.Contains("notion")) return app + " · Notion";
                    if (tl.Contains("github")) return app + " · GitHub";
                    if (tl.Contains("chatgpt")) return app + " · ChatGPT";
                    if (tl.Contains("gemini")) return app + " · Gemini";
                }
                return app.Length > 22 ? app.Substring(0, 22) : app;
            }
            catch { return ""; }
        }

        public static bool RunSelfTest(out string detail)
        {
            string k, s, firstImg;
            bool isStack;
            int imgCount;
            var imgs = new string[23];
            for (int i = 0; i < 23; i++) imgs[i] = @"C:\pics\img_" + i + ".jpg";
            ClassifyFileList(imgs, out k, out s, out isStack, out imgCount, out firstImg);
            bool t1 = (k == "IMG" && isStack && imgCount == 23 && firstImg == imgs[0]);

            var mixed = new string[] { @"C:\a\doc.pdf", @"C:\a\note.docx", @"C:\a\readme.md", @"C:\a\x.txt" };
            ClassifyFileList(mixed, out k, out s, out isStack, out imgCount, out firstImg);
            bool t2 = (k == "PDF" && !isStack && s.Contains("PDF") && s.Contains("DOCX"));

            string u;
            bool t3 = (ClassifyText("# Heading\n\n- [x] done\n[link](https://a.com)", false, out u) == "MD");
            bool t4 = (ClassifyText("{\"a\":1,\"b\":\"ok\"}", false, out u) == "JSON");
            bool t5 = (ClassifyText("https://google.com/docs", false, out u) == "LINK");
            bool t6 = (ClassifyText("public class Foo {\n  return 1;\n}", false, out u) == "CODE");
            bool t7 = (GetSingleFileTag(@"C:\a\b.pdf") == "PDF" && GetSingleFileTag(@"C:\a\b.docx") == "DOCX" && GetSingleFileTag(@"C:\a\b.md") == "MD" && GetSingleFileTag(@"C:\a\b.txt") == "TXT");

            bool ok = t1 && t2 && t3 && t4 && t5 && t6 && t7;
            detail = "stack=" + t1 + ",mixed=" + t2 + ",md=" + t3 + ",json=" + t4 + ",link=" + t5 + ",code=" + t6 + ",exts=" + t7;
            return ok;
        }
    }

    static class HtmlImageExtractor
    {
        private static readonly Regex ImgSrcRegex = new Regex(
            @"<img\b[^>]*?\bsrc\s*=\s*(?:""([^""]+)""|'([^']+)'|([^\s>]+))[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex TagStripRegex = new Regex(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex StyleScriptRegex = new Regex(@"<(script|style)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TinyDimRegex = new Regex(@"\b(width|height)\s*=\s*[""']?\s*1\s*[""']?(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static HtmlImageExtractor()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | (SecurityProtocolType)768 | SecurityProtocolType.Tls; }
            catch { }
        }

        public static string ParseHtmlFragment(string cfHtml)
        {
            if (string.IsNullOrEmpty(cfHtml)) return "";
            try
            {
                int sf = ParseHeaderOffset(cfHtml, "StartFragment:");
                int ef = ParseHeaderOffset(cfHtml, "EndFragment:");
                if (sf >= 0 && ef > sf)
                {
                    byte[] rawBytes = Encoding.UTF8.GetBytes(cfHtml);
                    if (ef <= rawBytes.Length)
                        return Encoding.UTF8.GetString(rawBytes, sf, ef - sf);
                }
                int idx = cfHtml.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    idx += "<!--StartFragment-->".Length;
                    int end = cfHtml.IndexOf("<!--EndFragment-->", idx, StringComparison.OrdinalIgnoreCase);
                    if (end > idx) return cfHtml.Substring(idx, end - idx);
                }
            }
            catch { }
            return cfHtml;
        }

        private static int ParseHeaderOffset(string cfHtml, string key)
        {
            int pos = cfHtml.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (pos < 0 || pos > 512) return -1;
            int start = pos + key.Length;
            int end = start;
            while (end < cfHtml.Length && (cfHtml[end] == ' ' || cfHtml[end] == '\t')) end++;
            int numStart = end;
            while (end < cfHtml.Length && char.IsDigit(cfHtml[end])) end++;
            int val;
            if (end > numStart && int.TryParse(cfHtml.Substring(numStart, end - numStart), out val)) return val;
            return -1;
        }

        public static List<string> ExtractImageSources(string htmlFragment)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(htmlFragment)) return list;
            foreach (Match m in ImgSrcRegex.Matches(htmlFragment))
            {
                string tag = m.Value;
                if (TinyDimRegex.IsMatch(tag)) continue;
                string src = m.Groups[1].Success ? m.Groups[1].Value : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                if (string.IsNullOrWhiteSpace(src)) continue;
                src = DecodeHtmlEntities(src.Trim());
                if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                    || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || src.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    if (!list.Contains(src)) list.Add(src);
                }
            }
            return list;
        }

        public static bool IsPureImageHtml(string htmlFragment, string plainText)
        {
            if (string.IsNullOrEmpty(htmlFragment)) return false;
            var sources = ExtractImageSources(htmlFragment);
            if (sources.Count == 0) return false;
            string cleaned = StyleScriptRegex.Replace(htmlFragment, " ");
            cleaned = TagStripRegex.Replace(cleaned, " ");
            cleaned = DecodeHtmlEntities(cleaned).Replace('\u00A0', ' ').Trim();
            cleaned = Regex.Replace(cleaned, @"\s+", " ");
            string pt = (plainText ?? "").Trim();
            if (cleaned.Length <= 28 && pt.Length <= 28) return true;
            // Google Docs / Canva sometimes put a single image URL or alt text in plainText
            if (cleaned.Length <= 40 && (pt.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || pt.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                return true;
            if (htmlFragment.IndexOf("docs-internal-guid", StringComparison.OrdinalIgnoreCase) >= 0 && sources.Count == 1 && cleaned.Length <= 60)
                return true;
            return false;
        }

        public static byte[] TryDecodeDataUri(string dataUri)
        {
            if (string.IsNullOrEmpty(dataUri)) return null;
            int comma = dataUri.IndexOf(',');
            if (comma <= 0 || comma >= dataUri.Length - 1) return null;
            string meta = dataUri.Substring(0, comma);
            if (meta.IndexOf(";base64", StringComparison.OrdinalIgnoreCase) < 0) return null;
            string b64 = dataUri.Substring(comma + 1).Trim();
            try { return Convert.FromBase64String(b64); }
            catch { return null; }
        }

        public static byte[] DownloadImageBytes(string url, int timeoutMs, out int httpStatus, out string err)
        {
            httpStatus = 0;
            err = "";
            if (string.IsNullOrEmpty(url)) { err = "empty url"; return null; }
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = Math.Max(2000, timeoutMs);
                req.ReadWriteTimeout = Math.Max(2000, timeoutMs);
                req.AllowAutoRedirect = true;
                req.MaximumAutomaticRedirections = 5;
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
                req.Accept = "image/png,image/jpeg,image/gif,image/bmp,image/*;q=0.8,*/*;q=0.5";
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    httpStatus = (int)resp.StatusCode;
                    long cl = resp.ContentLength;
                    if (cl > 20L * 1024L * 1024L) { err = "image too large"; return null; }
                    using (var st = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        byte[] buf = new byte[16384];
                        int read;
                        while ((read = st.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, read);
                            if (ms.Length > 20L * 1024L * 1024L) { err = "image too large"; return null; }
                        }
                        return ms.ToArray();
                    }
                }
            }
            catch (WebException wex)
            {
                var hr = wex.Response as HttpWebResponse;
                if (hr != null)
                {
                    httpStatus = (int)hr.StatusCode;
                    err = "HTTP " + httpStatus;
                }
                else
                {
                    err = wex.Message;
                }
                return null;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return null;
            }
        }

        private static string DecodeHtmlEntities(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&amp;", "&")
                    .Replace("&lt;", "<")
                    .Replace("&gt;", ">")
                    .Replace("&quot;", "\"")
                    .Replace("&#39;", "'")
                    .Replace("&apos;", "'")
                    .Replace("&nbsp;", " ");
        }

        public static bool RunSelfTest(out string detail)
        {
            string b64Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
            string cf = "Version:0.9\r\n<!--StartFragment--><span id=\"docs-internal-guid-123\"><img src=\"data:image/png;base64," + b64Png + "\" /></span><!--EndFragment-->";
            string frag = ParseHtmlFragment(cf);
            var srcs = ExtractImageSources(frag);
            bool t1 = srcs.Count == 1 && srcs[0].StartsWith("data:image/png;base64,");
            bool t2 = IsPureImageHtml(frag, "");
            byte[] decoded = t1 ? TryDecodeDataUri(srcs[0]) : null;
            bool t3 = decoded != null && decoded.Length > 20;

            string article = "<p>This is a long article paragraph with enough characters to clearly NOT be a single copied image from docs.</p><img src=\"https://example.com/icon.png\" />";
            bool t4 = !IsPureImageHtml(article, "This is a long article paragraph with enough characters");

            string canva = "<!--StartFragment--><img src=\"https://media.canva.com/v2/image-resize/test.png?sig=abc&amp;exp=123\" width=\"600\" height=\"400\"><!--EndFragment-->";
            var cSrc = ExtractImageSources(ParseHtmlFragment(canva));
            bool t5 = cSrc.Count == 1 && cSrc[0].Contains("sig=abc&exp=123") && IsPureImageHtml(ParseHtmlFragment(canva), "");

            bool ok = t1 && t2 && t3 && t4 && t5;
            detail = "frag=" + t1 + ",pure=" + t2 + ",b64=" + t3 + ",reject_article=" + t4 + ",canva=" + t5;
            return ok;
        }
    }

    sealed class LocalHistoryRecord
    {
        public string Id;
        public string ContentHash;
        public DateTimeOffset Timestamp;
        public string KindTag;
        public string ShortExtSummary;
        public string SourceApp;
        public string Preview;
        public string FullText;
        public string FirstUrl;
        public string[] FilePaths;
        public int ImageCount;
        public bool IsImageStack;
        public bool IsHtmlImage;
        public int HtmlFetchState;
    }

    sealed class LocalHistoryStore
    {
        private readonly object _lock = new object();
        private readonly string _baseDir;
        private readonly string _dbPath;
        private readonly string _filesDir;
        private readonly List<LocalHistoryRecord> _records = new List<LocalHistoryRecord>();
        private int _maxItems = 300;
        private bool _savePending;

        public LocalHistoryStore() : this(GetDefaultDir()) { }

        public LocalHistoryStore(string baseDir)
        {
            _baseDir = baseDir;
            _dbPath = Path.Combine(baseDir, "history.db");
            _filesDir = Path.Combine(baseDir, "history_files");
        }

        public static string GetDefaultDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClipboardPinsPanel");
        }

        public int MaxItems
        {
            get { return _maxItems; }
            set { _maxItems = Math.Max(50, Math.Min(1000, value)); }
        }

        public string GetFullImagePath(string id) { return Path.Combine(_filesDir, SafeId(id) + ".png"); }
        public string GetThumbPath(string id) { return Path.Combine(_filesDir, SafeId(id) + "_t.png"); }
        public string GetHtmlPath(string id) { return Path.Combine(_filesDir, SafeId(id) + ".html"); }

        private static string SafeId(string id)
        {
            var sb = new StringBuilder(id.Length);
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : "item";
        }

        public static string ComputeHash(string input)
        {
            if (input == null) input = "";
            using (var sha = SHA1.Create())
            {
                byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                return BitConverter.ToString(b).Replace("-", "").Substring(0, 16);
            }
        }

        public static string ComputeHash(byte[] data)
        {
            if (data == null || data.Length == 0) return "EMPTY";
            using (var sha = SHA1.Create())
            {
                byte[] b = sha.ComputeHash(data);
                return BitConverter.ToString(b).Replace("-", "").Substring(0, 16);
            }
        }

        public void Load()
        {
            lock (_lock)
            {
                _records.Clear();
                if (!File.Exists(_dbPath)) return;
                try
                {
                    foreach (var line in File.ReadAllLines(_dbPath, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var p = line.Split('\t');
                        if (p.Length < 10) continue;
                        long ticks;
                        if (!long.TryParse(p[2], out ticks)) ticks = DateTimeOffset.UtcNow.UtcTicks;
                        var rec = new LocalHistoryRecord
                        {
                            Id = p[0],
                            ContentHash = p[1],
                            Timestamp = new DateTimeOffset(ticks, TimeSpan.Zero),
                            KindTag = FromB64(p[3]),
                            ShortExtSummary = FromB64(p[4]),
                            SourceApp = FromB64(p[5]),
                            Preview = FromB64(p[6]),
                            FullText = FromB64(p[7]),
                            FirstUrl = FromB64(p[8])
                        };
                        int ic = 0;
                        if (p.Length >= 11) int.TryParse(p[9], out ic);
                        rec.ImageCount = ic;
                        bool isStack = false;
                        if (p.Length >= 11) bool.TryParse(p[10], out isStack);
                        rec.IsImageStack = isStack;
                        bool isHtmlImg = false;
                        if (p.Length >= 12) bool.TryParse(p[11], out isHtmlImg);
                        rec.IsHtmlImage = isHtmlImg;
                        int fs = 0;
                        if (p.Length >= 13) int.TryParse(p[12], out fs);
                        rec.HtmlFetchState = fs;
                        if (p.Length >= 14 && !string.IsNullOrEmpty(p[13]))
                        {
                            string joined = FromB64(p[13]);
                            rec.FilePaths = string.IsNullOrEmpty(joined) ? null : joined.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        }
                        _records.Add(rec);
                    }
                    _records.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
                    TrimLocked();
                }
                catch (Exception ex) { Logger.Log("LocalHistoryStore Load error: " + ex.Message); }
            }
        }

        public List<LocalHistoryRecord> GetSnapshot()
        {
            lock (_lock)
            {
                return new List<LocalHistoryRecord>(_records);
            }
        }

        public LocalHistoryRecord Upsert(LocalHistoryRecord rec, byte[] fullPng, byte[] thumbPng, string htmlFragment, bool saveAsync)
        {
            if (rec == null || string.IsNullOrEmpty(rec.Id)) return null;
            if (rec.FullText != null && rec.FullText.Length > 131072) rec.FullText = rec.FullText.Substring(0, 131072);

            List<string> toDelete = new List<string>();
            LocalHistoryRecord result;
            lock (_lock)
            {
                int existingIdx = -1;
                if (!string.IsNullOrEmpty(rec.ContentHash))
                {
                    for (int i = 0; i < _records.Count; i++)
                    {
                        if (string.Equals(_records[i].ContentHash, rec.ContentHash, StringComparison.OrdinalIgnoreCase))
                        {
                            existingIdx = i;
                            break;
                        }
                    }
                }
                if (existingIdx >= 0)
                {
                    var old = _records[existingIdx];
                    rec.Id = old.Id; // Keep same asset files on disk!
                    if (string.IsNullOrEmpty(rec.SourceApp)) rec.SourceApp = old.SourceApp;
                    _records.RemoveAt(existingIdx);
                }
                _records.Insert(0, rec);
                result = rec;
                var trimmed = TrimLocked();
                for (int i = 0; i < trimmed.Count; i++) toDelete.Add(trimmed[i]);
            }

            if (fullPng != null || thumbPng != null || htmlFragment != null || toDelete.Count > 0)
            {
                string id = result.Id;
                Action writeFiles = () =>
                {
                    try
                    {
                        if (!Directory.Exists(_filesDir)) Directory.CreateDirectory(_filesDir);
                        if (fullPng != null && fullPng.Length > 0) File.WriteAllBytes(GetFullImagePath(id), fullPng);
                        if (thumbPng != null && thumbPng.Length > 0) File.WriteAllBytes(GetThumbPath(id), thumbPng);
                        if (htmlFragment != null) File.WriteAllText(GetHtmlPath(id), htmlFragment, Encoding.UTF8);
                        for (int i = 0; i < toDelete.Count; i++) DeleteAssets(toDelete[i]);
                    }
                    catch (Exception ex) { Logger.Log("History asset write error: " + ex.Message); }
                };
                if (saveAsync) Task.Run(writeFiles);
                else writeFiles();
            }

            if (saveAsync) ScheduleSave();
            else SaveNow();
            return result;
        }

        public void UpdateHtmlImageResult(string id, int state, byte[] fullPng, byte[] thumbPng, string previewText)
        {
            lock (_lock)
            {
                for (int i = 0; i < _records.Count; i++)
                {
                    if (string.Equals(_records[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        _records[i].HtmlFetchState = state;
                        if (!string.IsNullOrEmpty(previewText)) _records[i].Preview = previewText;
                        break;
                    }
                }
            }
            if (fullPng != null || thumbPng != null)
            {
                try
                {
                    if (!Directory.Exists(_filesDir)) Directory.CreateDirectory(_filesDir);
                    if (fullPng != null && fullPng.Length > 0) File.WriteAllBytes(GetFullImagePath(id), fullPng);
                    if (thumbPng != null && thumbPng.Length > 0) File.WriteAllBytes(GetThumbPath(id), thumbPng);
                }
                catch { }
            }
            ScheduleSave();
        }

        private List<string> TrimLocked()
        {
            var removed = new List<string>();
            while (_records.Count > _maxItems)
            {
                var last = _records[_records.Count - 1];
                _records.RemoveAt(_records.Count - 1);
                if (last != null && !string.IsNullOrEmpty(last.Id)) removed.Add(last.Id);
            }
            return removed;
        }

        private void DeleteAssets(string id)
        {
            try { string p = GetFullImagePath(id); if (File.Exists(p)) File.Delete(p); } catch { }
            try { string p = GetThumbPath(id); if (File.Exists(p)) File.Delete(p); } catch { }
            try { string p = GetHtmlPath(id); if (File.Exists(p)) File.Delete(p); } catch { }
        }

        private void ScheduleSave()
        {
            lock (_lock)
            {
                if (_savePending) return;
                _savePending = true;
            }
            Task.Run(() =>
            {
                Thread.Sleep(150);
                lock (_lock) { _savePending = false; }
                SaveNow();
            });
        }

        public void SaveNow()
        {
            List<LocalHistoryRecord> snap;
            lock (_lock) { snap = new List<LocalHistoryRecord>(_records); }
            string tmp = _dbPath + ".tmp";
            try
            {
                if (!Directory.Exists(_baseDir)) Directory.CreateDirectory(_baseDir);
                var sb = new StringBuilder(snap.Count * 128);
                for (int i = 0; i < snap.Count; i++)
                {
                    var r = snap[i];
                    string filesJoined = (r.FilePaths != null && r.FilePaths.Length > 0) ? string.Join("\n", r.FilePaths) : "";
                    sb.Append(r.Id).Append('\t')
                      .Append(r.ContentHash ?? "").Append('\t')
                      .Append(r.Timestamp.UtcTicks).Append('\t')
                      .Append(ToB64(r.KindTag)).Append('\t')
                      .Append(ToB64(r.ShortExtSummary)).Append('\t')
                      .Append(ToB64(r.SourceApp)).Append('\t')
                      .Append(ToB64(r.Preview)).Append('\t')
                      .Append(ToB64(r.FullText)).Append('\t')
                      .Append(ToB64(r.FirstUrl)).Append('\t')
                      .Append(r.ImageCount).Append('\t')
                      .Append(r.IsImageStack).Append('\t')
                      .Append(r.IsHtmlImage).Append('\t')
                      .Append(r.HtmlFetchState).Append('\t')
                      .Append(ToB64(filesJoined))
                      .AppendLine();
                }
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(_dbPath)) File.Delete(_dbPath);
                File.Move(tmp, _dbPath);
            }
            catch (Exception ex) { Logger.Log("LocalHistoryStore Save error: " + ex.Message); }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static string ToB64(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        }

        private static string FromB64(string b64)
        {
            if (string.IsNullOrEmpty(b64)) return "";
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
            catch { return ""; }
        }

        public static bool RunSelfTest(out string detail)
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "cpp_hist_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var st = new LocalHistoryStore(tmpDir) { MaxItems = 300 };
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 310; i++)
                {
                    st.Upsert(new LocalHistoryRecord
                    {
                        Id = "h" + i,
                        ContentHash = ComputeHash("text-" + i),
                        Timestamp = DateTimeOffset.UtcNow.AddSeconds(i),
                        KindTag = (i % 4 == 0) ? "PDF" : (i % 4 == 1) ? "MD" : "TEXT",
                        SourceApp = "Chrome",
                        Preview = "Item " + i,
                        FullText = "Full content " + i
                    }, null, null, null, false);
                }
                // Dedup test: re-upsert text-150
                st.Upsert(new LocalHistoryRecord
                {
                    Id = "hdup",
                    ContentHash = ComputeHash("text-150"),
                    Timestamp = DateTimeOffset.UtcNow.AddSeconds(999),
                    KindTag = "TEXT",
                    Preview = "Item 150 updated",
                    FullText = "Full content 150"
                }, null, null, null, false);
                sw.Stop();

                var st2 = new LocalHistoryStore(tmpDir) { MaxItems = 300 };
                st2.Load();
                var snap = st2.GetSnapshot();
                bool ok = snap.Count == 300 && snap[0].ContentHash == ComputeHash("text-150");
                detail = "count=" + snap.Count + ",topDedup=" + (snap.Count > 0 && snap[0].ContentHash == ComputeHash("text-150")) + ",ms=" + sw.ElapsedMilliseconds;
                return ok;
            }
            catch (Exception ex)
            {
                detail = "err=" + ex.Message;
                return false;
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }
        }
    }

    sealed class HotkeyDialog : Form
    {
        public int SelectedMods { get; private set; }
        public int SelectedVk { get; private set; }
        private readonly Label _lblCombo;
        private readonly Label _lblHint;
        private readonly Action<bool> _setCapturing;

        public HotkeyDialog(int currentMods, int currentVk, FluentTheme theme, Action<bool> setCapturing)
        {
            SelectedMods = currentMods;
            SelectedVk = currentVk;
            _setCapturing = setCapturing;

            Text = "Đổi phím tắt mở nhanh — Clipboard Pins Panel";
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            KeyPreview = true;
            BackColor = theme.Surface;
            ForeColor = theme.TextPrimary;
            ClientSize = new DrawingSize(400, 190);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 4,
                ColumnCount = 1,
                Padding = new Padding(16)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var lblTitle = new Label
            {
                Text = "Nhấn tổ hợp phím mới (có ít nhất Win / Ctrl / Alt / Shift + 1 phím):",
                AutoSize = true,
                ForeColor = theme.TextPrimary,
                Margin = new Padding(0, 0, 0, 10)
            };
            _lblCombo = new Label
            {
                Text = AppSettings.FormatHotkey(SelectedMods, SelectedVk),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                BackColor = theme.Card,
                ForeColor = theme.Accent,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 0, 0, 8)
            };
            _lblHint = new Label
            {
                Text = "Mẹo: Win+Shift+Z không trùng phím tắt mặc định Windows 11.",
                AutoSize = true,
                ForeColor = theme.TextMuted,
                Margin = new Padding(0, 0, 0, 10)
            };

            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true
            };
            var btnSave = new Button { Text = "Lưu", DialogResult = DialogResult.OK, AutoSize = true, BackColor = theme.Accent, ForeColor = theme.IsDark ? Color.Black : Color.White, FlatStyle = FlatStyle.Flat };
            btnSave.FlatAppearance.BorderSize = 0;
            var btnReset = new Button { Text = "Mặc định (Win+Shift+Z)", AutoSize = true, BackColor = theme.Card, ForeColor = theme.TextPrimary, FlatStyle = FlatStyle.Flat };
            btnReset.FlatAppearance.BorderColor = theme.CardBorder;
            btnReset.Click += (s, e) =>
            {
                SelectedMods = AppSettings.DEFAULT_HOTKEY_MODS;
                SelectedVk = AppSettings.DEFAULT_HOTKEY_VK;
                _lblCombo.Text = AppSettings.FormatHotkey(SelectedMods, SelectedVk);
            };
            var btnCancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, AutoSize = true, BackColor = theme.Card, ForeColor = theme.TextMuted, FlatStyle = FlatStyle.Flat };
            btnCancel.FlatAppearance.BorderColor = theme.CardBorder;

            bar.Controls.Add(btnSave);
            bar.Controls.Add(btnCancel);
            bar.Controls.Add(btnReset);

            root.Controls.Add(lblTitle, 0, 0);
            root.Controls.Add(_lblCombo, 0, 1);
            root.Controls.Add(_lblHint, 0, 2);
            root.Controls.Add(bar, 0, 3);
            Controls.Add(root);

            AcceptButton = btnSave;
            CancelButton = btnCancel;
        }

        public void ApplyCapturedKey(int mods, int vk)
        {
            if (mods <= 0 || vk <= 0) return;
            if (IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    SelectedMods = mods;
                    SelectedVk = vk;
                    _lblCombo.Text = AppSettings.FormatHotkey(mods, vk);
                }));
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_setCapturing != null) _setCapturing(true);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_setCapturing != null) _setCapturing(false);
            base.OnFormClosed(e);
        }
    }

    static class SelfTestRunner
    {
        public static int Run(bool dumpPreview)
        {
            var sb = new StringBuilder();
            bool allOk = true;
            try
            {
                using (var app = new PinPanelApp(true))
                {
                    var sw = Stopwatch.StartNew();
                    while (!app.InitialLoadComplete && sw.ElapsedMilliseconds < 8000)
                    {
                        Application.DoEvents();
                        Thread.Sleep(20);
                    }

                    uint dpi = Native.GetWindowDpi(app.Panel.Handle);
                    float scale = dpi / 96f;
                    int pinnedCount = app.PinnedCount;
                    int recentCount = app.RecentCount;
                    int diskPinned = app.CountPinnedFoldersOnDisk();
                    int imgCount = app.CountBitmapItems();

                    // Test 0: Verify default startup tab matches settings (Recent by default!)
                    PanelTab initialTab = app.Panel.ActiveTab;
                    bool defaultTabOk = (initialTab == app.Settings.DefaultTab) && (app.Settings.DefaultTab == PanelTab.Recent);

                    // Test 1: Show latency & visibility
                    var showSw = Stopwatch.StartNew();
                    app.ShowStandaloneForTest();
                    showSw.Stop();
                    Application.DoEvents();
                    bool panelVis = Native.IsWindowVisible(app.Panel.Handle);

                    // Capture recent preview image first (default tab!)
                    var imgSw = Stopwatch.StartNew();
                    while (imgSw.ElapsedMilliseconds < 400) { Application.DoEvents(); Thread.Sleep(20); }
                    string recentPng = Path.Combine(Path.GetTempPath(), "clipboard-pins-preview-recent.png");
                    bool pngRecentOk = SaveFormPreview(app.Panel, recentPng);

                    // Switch to Pinned for pinned preview + scroll/search/nav tests
                    app.Panel.SetTab(PanelTab.Pinned);
                    Application.DoEvents();
                    string pinnedPng = Path.Combine(Path.GetTempPath(), "clipboard-pins-preview-pinned.png");
                    bool pngPinnedOk = SaveFormPreview(app.Panel, pinnedPng);

                    // Test 2: Scroll test on pinned tab
                    int beforeScroll = app.Panel.ScrollOffset;
                    int maxScroll = app.Panel.MaxScroll;
                    app.Panel.ScrollByDelta(-120 * 3);
                    int afterScrollDown = app.Panel.ScrollOffset;
                    app.Panel.ScrollByDelta(120 * 20);
                    int afterScrollUp = app.Panel.ScrollOffset;
                    bool scrollOk = (maxScroll <= 0) || (beforeScroll == 0 && afterScrollDown > 0 && afterScrollUp == 0);

                    // Test 3: Tab switching (Pinned -> Recent -> Pinned)
                    app.Panel.SetTab(PanelTab.Recent);
                    Application.DoEvents();
                    int shownRecent = app.Panel.VisibleItemCount;
                    app.Panel.SetTab(PanelTab.Pinned);
                    Application.DoEvents();
                    int shownPinned = app.Panel.VisibleItemCount;
                    bool tabOk = (shownRecent == recentCount) && (shownPinned == pinnedCount);

                    // Test 4: Search filter
                    string sampleToken = app.FindSampleSearchToken();
                    int filteredCount = shownPinned;
                    int restoredCount = shownPinned;
                    bool searchOk = true;
                    if (!string.IsNullOrEmpty(sampleToken))
                    {
                        app.Panel.SetSearchQueryForTest(sampleToken);
                        Application.DoEvents();
                        filteredCount = app.Panel.VisibleItemCount;
                        app.Panel.SetSearchQueryForTest("");
                        Application.DoEvents();
                        restoredCount = app.Panel.VisibleItemCount;
                        searchOk = filteredCount >= 1 && restoredCount == shownPinned;
                    }

                    // Test 5: Keyboard navigation (down, down, up)
                    app.Panel.MoveSelection(1);
                    app.Panel.MoveSelection(1);
                    int selAfterDown = app.Panel.SelectedIndex;
                    app.Panel.MoveSelection(-1);
                    int selAfterUp = app.Panel.SelectedIndex;
                    bool navOk = (shownPinned <= 1) || (selAfterDown == 1 && selAfterUp == 0);

                    // Test 6: Win+V -> P state machine safety tests
                    app.HideAllForTest();
                    Application.DoEvents();
                    bool pBeforeArm = app.ShouldSwallowPForTest(false, false, false, false);
                    app.ArmWinVForTest();
                    bool pWithCtrl = app.ShouldSwallowPForTest(true, false, false, false);
                    bool pWithAlt = app.ShouldSwallowPForTest(false, true, false, false);
                    bool pWithShift = app.ShouldSwallowPForTest(false, false, true, false);
                    bool pWithWin = app.ShouldSwallowPForTest(false, false, false, true);
                    bool pPlainArmed = app.ShouldSwallowPForTest(false, false, false, false);
                    app.DisarmWinVForTest("self-test");
                    bool pAfterDisarm = app.ShouldSwallowPForTest(false, false, false, false);
                    bool pGateOk = !pBeforeArm && !pWithCtrl && !pWithAlt && !pWithShift && !pWithWin && pPlainArmed && !pAfterDisarm;

                    // Test 7: Dimensions & hook & hide & v4.3.0 modules
                    Native.RECT rc;
                    Native.GetWindowRect(app.Panel.Handle, out rc);
                    int pw = rc.Right - rc.Left;
                    int ph = rc.Bottom - rc.Top;
                    bool sizeOk = pw >= (int)(320 * scale) && pw <= (int)(420 * scale) && ph >= (int)(300 * scale);
                    bool dpiOk = dpi >= 96;
                    int nativePins = app.CountNativePinnedItems();
                    int localPins = app.CountLocalPins();
                    bool pinsOk = (nativePins == diskPinned) && (pinnedCount >= nativePins);
                    string urlTestDetail;
                    bool urlTestOk = UrlHelper.RunSelfTest(out urlTestDetail);
                    string localPinTestDetail;
                    bool localPinTestOk = LocalPinStore.RunSelfTest(out localPinTestDetail);
                    string pinOrderDetail;
                    bool pinOrderOk = PinOrderStore.RunSelfTest(out pinOrderDetail);
                    string classifierDetail;
                    bool classifierOk = ClipClassifier.RunSelfTest(out classifierDetail);
                    string htmlImgDetail;
                    bool htmlImgOk = HtmlImageExtractor.RunSelfTest(out htmlImgDetail);
                    string histStoreDetail;
                    bool histStoreOk = LocalHistoryStore.RunSelfTest(out histStoreDetail);
                    var testSettings = new AppSettings();
                    bool hotkeyOk = (testSettings.FormatHotkey() == "Win+Shift+Z")
                                    && testSettings.MatchesHotkey(0x5A, true, false, false, true)
                                    && !testSettings.MatchesHotkey(0x56, true, false, true, false);
                    string edgeTriggerDetail;
                    bool edgeTriggerOk = app.EdgeTrigger.RunSelfTest(out edgeTriggerDetail);
                    bool fsCheckOk = true;
                    bool fsVal = false;
                    try { fsVal = Native.IsForegroundFullscreen((uint)Process.GetCurrentProcess().Id); }
                    catch { fsCheckOk = false; }
                    string rectsTestDetail;
                    bool rectsTestOk = app.Panel.TestActionRectsNoOverlap(out rectsTestDetail);
                    string thumbLifeDetail;
                    bool thumbLifeOk = app.RunThumbnailLifecycleSelfTest(out thumbLifeDetail);
                    bool hookOk = app.KeyboardHookHandle != IntPtr.Zero;
                    bool winEventOk = app.WinEventHookHandle != IntPtr.Zero;

                    app.HideAllForTest();
                    Application.DoEvents();
                    bool hiddenFinal = !Native.IsWindowVisible(app.Panel.Handle);

                    allOk = defaultTabOk && dpiOk && pinsOk && scrollOk && tabOk && searchOk && navOk && pGateOk
                            && urlTestOk && localPinTestOk && pinOrderOk && classifierOk && htmlImgOk && histStoreOk && hotkeyOk
                            && edgeTriggerOk && fsCheckOk && rectsTestOk && thumbLifeOk
                            && sizeOk && hookOk && panelVis && hiddenFinal && pngPinnedOk && pngRecentOk;

                    sb.AppendLine("SELF_TEST_RESULT=" + (allOk ? "PASS" : "FAIL"));
                    sb.AppendLine("version=" + AppInfo.Version);
                    sb.AppendLine("default_tab=" + initialTab + " ok=" + defaultTabOk);
                    sb.AppendLine("hotkey_test=" + testSettings.FormatHotkey() + " ok=" + hotkeyOk);
                    sb.AppendLine("classifier_test=" + classifierDetail + " ok=" + classifierOk);
                    sb.AppendLine("html_img_test=" + htmlImgDetail + " ok=" + htmlImgOk);
                    sb.AppendLine("history_store_test=" + histStoreDetail + " ok=" + histStoreOk);
                    sb.AppendLine("thumb_lifecycle_test=" + thumbLifeDetail + " ok=" + thumbLifeOk);
                    sb.AppendLine("dpi=" + dpi + " scale=" + scale.ToString("0.00") + " ok=" + dpiOk);
                    sb.AppendLine("theme=" + (app.Panel.Theme.IsDark ? "Dark" : "Light"));
                    sb.AppendLine("panel_size=" + pw + "x" + ph + " ok=" + sizeOk);
                    sb.AppendLine("pins_loaded=" + pinnedCount + " (native=" + nativePins + "/" + diskPinned + ", local=" + localPins + ") ok=" + pinsOk);
                    sb.AppendLine("recent_loaded=" + recentCount + " bitmap_items=" + imgCount + " thumbs_loaded=" + app.CountLoadedThumbnails());
                    sb.AppendLine("url_test=" + urlTestDetail + " ok=" + urlTestOk);
                    sb.AppendLine("local_pin_store_test=" + localPinTestDetail + " ok=" + localPinTestOk);
                    sb.AppendLine("pin_order_test=" + pinOrderDetail + " ok=" + pinOrderOk);
                    sb.AppendLine("edge_trigger_test=" + edgeTriggerDetail + " ok=" + edgeTriggerOk);
                    sb.AppendLine("fullscreen_check=val=" + fsVal + " ok=" + fsCheckOk);
                    sb.AppendLine("action_rects_test=" + rectsTestDetail + " ok=" + rectsTestOk);
                    sb.AppendLine("show_ms=" + showSw.Elapsed.TotalMilliseconds.ToString("0.000"));
                    sb.AppendLine("scroll_test=before=" + beforeScroll + ",down=" + afterScrollDown + ",up=" + afterScrollUp + ",max=" + maxScroll + " ok=" + scrollOk);
                    sb.AppendLine("tab_test=recent=" + shownRecent + ",pinned=" + shownPinned + " ok=" + tabOk);
                    sb.AppendLine("search_test=token='" + sampleToken + "',filtered=" + filteredCount + ",restored=" + restoredCount + " ok=" + searchOk);
                    sb.AppendLine("nav_test=down=" + selAfterDown + ",up=" + selAfterUp + " ok=" + navOk);
                    sb.AppendLine("p_gate_test=before=" + pBeforeArm + ",ctrl=" + pWithCtrl + ",alt=" + pWithAlt + ",shift=" + pWithShift + ",win=" + pWithWin + ",armed=" + pPlainArmed + ",after=" + pAfterDisarm + " ok=" + pGateOk);
                    sb.AppendLine("kb_hook=" + app.KeyboardHookHandle + " ok=" + hookOk);
                    sb.AppendLine("winevent_hook=" + app.WinEventHookHandle + " ok=" + winEventOk);
                    sb.AppendLine("vis_cycle=shown=" + panelVis + ",hidden=" + hiddenFinal + " ok=" + (panelVis && hiddenFinal));
                    sb.AppendLine("preview_pinned=" + pinnedPng + " ok=" + pngPinnedOk);
                    sb.AppendLine("preview_recent=" + recentPng + " ok=" + pngRecentOk);
                    sb.AppendLine("mode=" + app.Settings.Mode + " keep_open=" + app.Settings.KeepOpen);
                }
            }
            catch (Exception ex)
            {
                allOk = false;
                sb.AppendLine("SELF_TEST_RESULT=FAIL");
                sb.AppendLine("exception=" + ex);
            }

            string reportPath = Path.Combine(Path.GetTempPath(), "clipboard-pins-selftest.txt");
            File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);
            Logger.Log("SelfTest:\n" + sb.ToString().TrimEnd());
            return allOk ? 0 : 1;
        }

        private static bool SaveFormPreview(ClipboardPanelForm form, string path)
        {
            try
            {
                using (var bmp = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppArgb))
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(path, ImageFormat.Png);
                }
                return File.Exists(path) && new FileInfo(path).Length > 1000;
            }
            catch (Exception ex)
            {
                Logger.Log("SaveFormPreview failed: " + ex.Message);
                return false;
            }
        }
    }

    sealed class PinPanelApp : ApplicationContext
    {
        private static readonly IntPtr INJECTED_TAG = new IntPtr(0x50494E56);

        private readonly bool _testMode;
        private readonly AppSettings _settings;
        private readonly ClipboardPanelForm _panel;
        private readonly NotifyIcon _tray;
        private readonly ToolStripMenuItem _miSummary;
        private readonly ToolStripMenuItem _miOpenNow;
        private readonly ToolStripMenuItem _miHotkey;
        private readonly ToolStripMenuItem _miDefaultRecent;
        private readonly ToolStripMenuItem _miDefaultPinned;
        private readonly ToolStripMenuItem _miAutoHtmlImg;
        private readonly ToolStripMenuItem _miInstallAdmin;
        private readonly ToolStripMenuItem _miModeP;
        private readonly ToolStripMenuItem _miModeParallel;
        private readonly ToolStripMenuItem _miKeepOpen;
        private readonly ToolStripMenuItem _miAutoStart;
        private readonly ToolStripMenuItem _miMouseOff;
        private readonly ToolStripMenuItem _miMouseEdgeTab;
        private readonly ToolStripMenuItem _miMouseHotCorner;
        private readonly ToolStripMenuItem _miMouseHoverOpen;
        private readonly ToolStripMenuItem _miMouseHideFs;
        private readonly ToolStripMenuItem _miAnchorRight;
        private readonly ToolStripMenuItem _miAnchorLeft;
        private readonly ToolStripMenuItem _miAnchorTopRight;
        private readonly ToolStripMenuItem _miAnchorBottomRight;
        private readonly ContextMenuStrip _trayMenu;

        private readonly string _pinnedRoot;
        private readonly LocalPinStore _localPins = new LocalPinStore();
        private readonly LocalHistoryStore _historyStore = new LocalHistoryStore();
        private readonly PinOrderStore _pinOrder = new PinOrderStore();
        private readonly EdgeTriggerForm _edgeTrigger;
        private FileSystemWatcher _pinWatcher;
        private readonly System.Windows.Forms.Timer _reloadDebounce;
        private readonly System.Windows.Forms.Timer _winVMonitorTimer;
        private readonly System.Windows.Forms.Timer _topMostTimer;
        private readonly System.Windows.Forms.Timer _fullscreenTimer;
        private int _topMostTicksLeft;
        private uint _lastHideTick;
        private bool _isFullscreenSuppressed;
        private bool _clipboardListenerAdded;
        private uint _ignoreClipboardUntilTick;
        private bool _isCapturingHotkey;
        private HotkeyDialog _activeHotkeyDialog;
        private sealed class RefBitmapComparer : IEqualityComparer<Bitmap>
        {
            public bool Equals(Bitmap x, Bitmap y) { return object.ReferenceEquals(x, y); }
            public int GetHashCode(Bitmap obj) { return RuntimeHelpers.GetHashCode(obj); }
        }

        private readonly object _thumbLock = new object();
        private readonly Dictionary<string, Bitmap> _thumbCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _thumbLru = new LinkedList<string>();
        private readonly List<Bitmap> _retiredThumbs = new List<Bitmap>();
        private const int MAX_RAM_THUMBS = 90;

        private bool _isLoading;
        private bool _reloadPending;
        private List<ClipEntry> _pinnedItems = new List<ClipEntry>();
        private List<ClipEntry> _recentItems = new List<ClipEntry>();

        private IntPtr _kbHook = IntPtr.Zero;
        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _winEventHook = IntPtr.Zero;
        private Native.LowLevelProc _kbProc;
        private Native.LowLevelProc _mouseProc;
        private Native.WinEventDelegate _winEventProc;

        private IntPtr _lastTargetHwnd = IntPtr.Zero;
        private IntPtr _winVTargetHwnd = IntPtr.Zero;
        private IntPtr _tihCoreHwnd = IntPtr.Zero;
        private bool _winVOpen;
        private bool _winVSawUncloaked;
        private long _winVArmedTs;
        private long _winVLastActivityTs;
        private uint _lastWinVTick;
        private uint _lastStandaloneTick;

        public bool InitialLoadComplete { get; private set; }
        public int PinnedCount { get { return _pinnedItems.Count; } }
        public int RecentCount { get { return _recentItems.Count; } }
        public ClipboardPanelForm Panel { get { return _panel; } }
        public EdgeTriggerForm EdgeTrigger { get { return _edgeTrigger; } }
        public AppSettings Settings { get { return _settings; } }
        public IntPtr KeyboardHookHandle { get { return _kbHook; } }
        public IntPtr WinEventHookHandle { get { return _winEventHook; } }

        public PinPanelApp(bool testMode) : this(testMode, false) { }

        public PinPanelApp(bool testMode, bool showInitially)
        {
            _testMode = testMode;
            _settings = AppSettings.Load();
            _pinnedRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Clipboard", "Pinned");
            _localPins.Load();
            _historyStore.MaxItems = _settings.MaxHistory;
            _historyStore.Load();

            _panel = new ClipboardPanelForm(_settings, OnItemAction, OnTogglePin, OnMovePinTop, OnMovePinBottom, OnOpenUrl, OnToggleMode, OnToggleKeepOpen, OnRefreshClick, OnResetPosition, () => HideAll("close button"));
            _panel.ResolveThumbnail = ResolveEntryThumbnail;
            var _ = _panel.Handle; // pre-create HWND for 0ms show
            _panel.ApplyThemeAndDpi();
            Native.ShowWindow(_panel.Handle, Native.SW_HIDE);

            if (Program.WM_BROADCAST_TOGGLE != 0)
            {
                try { Native.ChangeWindowMessageFilterEx(_panel.Handle, Program.WM_BROADCAST_TOGGLE, Native.MSGFLT_ALLOW, IntPtr.Zero); }
                catch { }
            }

            _panel.OpenFromWinVPSignal += OnOpenFromWinVP;
            _panel.OpenParallelSignal += OnOpenParallelFromWinV;
            _panel.ToggleStandaloneSignal += OnToggleStandalone;
            _panel.HideSignal += OnHideSignal;
            _panel.WheelScrollSignal += (delta) => _panel.ScrollByDelta(delta);
            _panel.NavKeySignal += OnPanelNavKey;
            _panel.ForegroundChangedSignal += OnForegroundChanged;
            _panel.PositionChanged += OnPanelPositionSaved;
            _panel.RequestPreviewSignal += OnShowFullPreview;
            _panel.RawHtmlActionSignal += (entry) => OnItemActionEx(entry, true, true);
            _panel.KeyWinVDisarmSignal += (reason) => DisarmWinV(reason);
            _panel.ClipboardUpdatedSignal += OnClipboardUpdated;

            _miSummary = new ToolStripMenuItem("Đang tải Clipboard...") { Enabled = false };
            _miOpenNow = new ToolStripMenuItem("Mở bảng ngay (" + _settings.FormatHotkey() + ")", null, (s, e) => OnToggleStandalone());
            _miHotkey = new ToolStripMenuItem("Đổi phím tắt mở nhanh (" + _settings.FormatHotkey() + ")...", null, (s, e) => OnChangeHotkey());
            _miDefaultRecent = new ToolStripMenuItem("Mở mặc định: Gần đây (Khuyên dùng)", null, (s, e) => SetDefaultTab(PanelTab.Recent));
            _miDefaultPinned = new ToolStripMenuItem("Mở mặc định: Đã ghim", null, (s, e) => SetDefaultTab(PanelTab.Pinned));
            _miAutoHtmlImg = new ToolStripMenuItem("Tự chuyển ảnh HTML (Docs/Canva) sang ảnh thật", null, (s, e) => OnToggleAutoHtmlImg());
            _miInstallAdmin = new ToolStripMenuItem("Cài chạy Admin cao nhất (1-click)", null, (s, e) => OnInstallAdminAutoStart());
            _miModeP = new ToolStripMenuItem("Chế độ: Win+V → nhấn P để mở Pin (Khuyên dùng)", null, (s, e) => SetTriggerMode(TriggerMode.WinVThenP));
            _miModeParallel = new ToolStripMenuItem("Chế độ: Mở song song cùng Win+V", null, (s, e) => SetTriggerMode(TriggerMode.ParallelWithWinV));
            _miKeepOpen = new ToolStripMenuItem("Giữ bảng mở sau khi dán", null, (s, e) => OnToggleKeepOpen());
            _miAutoStart = new ToolStripMenuItem("Tự chạy cùng Windows", null, (s, e) => OnToggleAutoStart());

            _miMouseOff = new ToolStripMenuItem("Tắt", null, (s, e) => SetMouseTriggerMode(MouseTriggerMode.Off));
            _miMouseEdgeTab = new ToolStripMenuItem("Thanh tab dính mép", null, (s, e) => SetMouseTriggerMode(MouseTriggerMode.EdgeTab));
            _miMouseHotCorner = new ToolStripMenuItem("Hot Corner vô hình", null, (s, e) => SetMouseTriggerMode(MouseTriggerMode.HotCorner));
            _miMouseHoverOpen = new ToolStripMenuItem("Rê là mở (cho Thanh tab)", null, (s, e) => OnToggleEdgeHoverOpen());
            _miMouseHideFs = new ToolStripMenuItem("Tự ẩn khi toàn màn hình", null, (s, e) => OnToggleHideFullscreen());
            _miAnchorRight = new ToolStripMenuItem("Vị trí: Mép phải", null, (s, e) => SetMouseAnchor(MouseTriggerAnchor.RightEdge));
            _miAnchorLeft = new ToolStripMenuItem("Vị trí: Mép trái", null, (s, e) => SetMouseAnchor(MouseTriggerAnchor.LeftEdge));
            _miAnchorTopRight = new ToolStripMenuItem("Vị trí: Góc trên phải", null, (s, e) => SetMouseAnchor(MouseTriggerAnchor.TopRightCorner));
            _miAnchorBottomRight = new ToolStripMenuItem("Vị trí: Góc dưới phải", null, (s, e) => SetMouseAnchor(MouseTriggerAnchor.BottomRightCorner));

            var mouseMenu = new ToolStripMenuItem("Mở bằng chuột");
            mouseMenu.DropDownItems.Add(_miMouseOff);
            mouseMenu.DropDownItems.Add(_miMouseEdgeTab);
            mouseMenu.DropDownItems.Add(_miMouseHotCorner);
            mouseMenu.DropDownItems.Add(new ToolStripSeparator());
            mouseMenu.DropDownItems.Add(_miMouseHoverOpen);
            mouseMenu.DropDownItems.Add(_miMouseHideFs);
            mouseMenu.DropDownItems.Add(new ToolStripSeparator());
            mouseMenu.DropDownItems.Add(_miAnchorRight);
            mouseMenu.DropDownItems.Add(_miAnchorLeft);
            mouseMenu.DropDownItems.Add(_miAnchorTopRight);
            mouseMenu.DropDownItems.Add(_miAnchorBottomRight);

            var menu = new ContextMenuStrip();
            _trayMenu = menu;
            menu.Opening += (s, e) => RefreshMenuChecks();
            menu.Items.Add(_miSummary);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miOpenNow);
            menu.Items.Add(_miHotkey);
            menu.Items.Add(mouseMenu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miDefaultRecent);
            menu.Items.Add(_miDefaultPinned);
            menu.Items.Add(_miAutoHtmlImg);
            menu.Items.Add(new ToolStripMenuItem("Tải lại ngay", null, (s, e) => ScheduleReload(10)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miModeP);
            menu.Items.Add(_miModeParallel);
            menu.Items.Add(_miKeepOpen);
            menu.Items.Add(new ToolStripMenuItem("Đưa về góc trên phải", null, (s, e) => OnResetPosition()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miAutoStart);
            menu.Items.Add(_miInstallAdmin);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Thoát " + AppInfo.DisplayName + " v" + AppInfo.Version, null, (s, e) => ExitApp()));

            _edgeTrigger = new EdgeTriggerForm(_settings, OnEdgeTriggerActivate, ShowTrayMenuAtCursor, () => _panel.Visible, () => unchecked((uint)Environment.TickCount - _lastHideTick));
            var __ = _edgeTrigger.Handle;
            _edgeTrigger.ApplySettings(false);

            _tray = new NotifyIcon
            {
                Icon = CreateTrayIcon(),
                Text = AppInfo.DisplayName + " v" + AppInfo.Version,
                ContextMenuStrip = menu,
                Visible = !_testMode
            };
            _tray.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) OnToggleStandalone();
            };

            _reloadDebounce = new System.Windows.Forms.Timer { Interval = 250 };
            _reloadDebounce.Tick += (s, e) => { _reloadDebounce.Stop(); BeginLoadItems(false); };

            _winVMonitorTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _winVMonitorTimer.Tick += OnWinVMonitorTick;

            _topMostTimer = new System.Windows.Forms.Timer { Interval = 80 };
            _topMostTimer.Tick += OnTopMostTimerTick;

            _fullscreenTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _fullscreenTimer.Tick += OnFullscreenTimerTick;

            RefreshMenuChecks();
            SetupHooks();
            SetupWatchers();
            BeginLoadItems(false);
            if (!_testMode)
            {
                _edgeTrigger.SyncVisibility(true);
                _fullscreenTimer.Start();
                if (showInitially)
                {
                    _panel.BeginInvoke((Action)(() => OnToggleStandalone()));
                }
            }
        }

        // --- Test helpers ---
        public void ShowStandaloneForTest()
        {
            _panel.RefreshThemeIfChanged();
            ShowPanelInternal("self-test", false);
        }
        public void HideAllForTest() { HideAll("self-test"); }
        public int CountPinnedFoldersOnDisk() { return ReadPinnedGuidSet().Count; }
        public int CountNativePinnedItems() { return _pinnedItems.Count(p => !p.IsLocalPin); }
        public int CountLocalPins() { return _localPins.Count; }
        public int CountBitmapItems()
        {
            return _pinnedItems.Count(p => p.KindTag == "IMG") + _recentItems.Count(r => r.KindTag == "IMG");
        }
        public int CountLoadedThumbnails()
        {
            lock (_thumbLock) { return _thumbCache.Count(kv => kv.Value != null); }
        }
        public bool RunThumbnailLifecycleSelfTest(out string detail)
        {
            var prevPinned = _pinnedItems;
            var prevRecent = _recentItems;
            PanelTab prevTab = _panel.ActiveTab;
            Dictionary<string, Bitmap> savedCache;
            List<string> savedLru;
            List<Bitmap> savedRetired;
            lock (_thumbLock)
            {
                savedCache = new Dictionary<string, Bitmap>(_thumbCache, StringComparer.OrdinalIgnoreCase);
                savedLru = new List<string>(_thumbLru);
                savedRetired = new List<Bitmap>(_retiredThumbs);
                _thumbCache.Clear();
                _thumbLru.Clear();
                _retiredThumbs.Clear();
            }

            const string testId = "__selftest_thumb_replace__";
            var extraIds = new List<string>();
            Bitmap bm1 = null;
            Bitmap bm2 = null;
            try
            {
                bm1 = new Bitmap(24, 16, PixelFormat.Format32bppArgb);
                bm2 = new Bitmap(32, 18, PixelFormat.Format32bppArgb);
                PutThumbInCache(testId, bm1);

                var entry = new ClipEntry
                {
                    Id = testId,
                    KindTag = "IMG",
                    Preview = "SelfTest Image",
                    SearchText = "selftest image",
                    Timestamp = DateTimeOffset.UtcNow,
                    Thumbnail = bm1
                };

                // Overwrite same id (dedup/bg-refresh) AND exceed MAX_RAM_THUMBS to trigger LRU eviction
                PutThumbInCache(testId, bm2);
                for (int i = 0; i < MAX_RAM_THUMBS + 6; i++)
                {
                    string eid = "__selftest_lru_" + i;
                    extraIds.Add(eid);
                    PutThumbInCache(eid, new Bitmap(8, 8, PixelFormat.Format32bppArgb));
                }

                int w1, h1;
                bool aliveAfterReplaceAndEvict = ClipboardPanelForm.TryGetImageSize(bm1, out w1, out h1) && w1 == 24 && h1 == 16;

                var testRecent = new List<ClipEntry> { entry };
                _recentItems = testRecent;
                _panel.SetTab(PanelTab.Recent);
                _panel.SetItems(prevPinned, testRecent);

                bool paintOk = false;
                using (var canvas = new Bitmap(Math.Max(1, _panel.Width), Math.Max(1, _panel.Height)))
                {
                    _panel.DrawToBitmap(canvas, new Rectangle(0, 0, canvas.Width, canvas.Height));
                    paintOk = true;
                }

                // Restore real lists & retire all temporary test bitmaps
                _pinnedItems = prevPinned;
                _recentItems = prevRecent;
                _panel.SetItems(prevPinned, prevRecent);
                _panel.SetTab(prevTab);

                lock (_thumbLock)
                {
                    foreach (var kv in _thumbCache)
                        if (kv.Value != null) RetireThumbLocked(kv.Value);
                    _thumbCache.Clear();
                    _thumbLru.Clear();
                }
                ReapRetiredThumbnails();

                int retiredLeft;
                lock (_thumbLock) { retiredLeft = _retiredThumbs.Count; }
                int wAfter, hAfter;
                bool disposedAfterReap = !ClipboardPanelForm.TryGetImageSize(bm1, out wAfter, out hAfter);

                detail = "alive=" + aliveAfterReplaceAndEvict + ",paint=" + paintOk + ",disposed_after_reap=" + disposedAfterReap + ",retired_left=" + retiredLeft;
                return aliveAfterReplaceAndEvict && paintOk && disposedAfterReap && retiredLeft == 0;
            }
            catch (Exception ex)
            {
                _pinnedItems = prevPinned;
                _recentItems = prevRecent;
                _panel.SetItems(prevPinned, prevRecent);
                _panel.SetTab(prevTab);
                detail = "ex=" + ex.GetType().Name + ":" + ex.Message;
                return false;
            }
            finally
            {
                lock (_thumbLock)
                {
                    foreach (var kv in _thumbCache)
                        if (kv.Value != null) { try { kv.Value.Dispose(); } catch { } }
                    for (int i = 0; i < _retiredThumbs.Count; i++)
                        if (_retiredThumbs[i] != null) { try { _retiredThumbs[i].Dispose(); } catch { } }
                    _thumbCache.Clear();
                    _thumbLru.Clear();
                    _retiredThumbs.Clear();
                    foreach (var kv in savedCache) _thumbCache[kv.Key] = kv.Value;
                    for (int i = 0; i < savedLru.Count; i++) _thumbLru.AddLast(savedLru[i]);
                    _retiredThumbs.AddRange(savedRetired);
                }
            }
        }
        public string FindSampleSearchToken()
        {
            foreach (var p in _pinnedItems)
            {
                if (string.IsNullOrEmpty(p.FullText)) continue;
                var parts = p.FullText.Split(new[] { ' ', '\r', '\n', '\t', '.', ',', ':', ';', '/', '-' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var w in parts)
                {
                    if (w.Length >= 3) return w.Substring(0, Math.Min(5, w.Length));
                }
            }
            return "";
        }
        public void ArmWinVForTest() { ArmWinV(IntPtr.Zero); }
        public void DisarmWinVForTest(string reason) { DisarmWinV(reason); }
        public bool ShouldSwallowPForTest(bool ctrl, bool alt, bool shift, bool win)
        {
            return _winVOpen && !ctrl && !alt && !shift && !win;
        }

        private void RefreshMenuChecks()
        {
            string hk = _settings.FormatHotkey();
            _miOpenNow.Text = "Mở bảng ngay (" + hk + ")";
            _miHotkey.Text = "Đổi phím tắt mở nhanh (" + hk + ")...";
            _miDefaultRecent.Checked = (_settings.DefaultTab == PanelTab.Recent);
            _miDefaultPinned.Checked = (_settings.DefaultTab == PanelTab.Pinned);
            _miAutoHtmlImg.Checked = _settings.AutoConvertHtmlImages;
            bool elevated = IsProcessElevated();
            _miInstallAdmin.Text = elevated ? "Đã chạy Admin cao nhất ✓ (cài tự chạy)" : "Cài chạy Admin cao nhất (1-click)";
            _miInstallAdmin.Checked = elevated && IsAutoStartEnabled();
            _miModeP.Checked = (_settings.Mode == TriggerMode.WinVThenP);
            _miModeParallel.Checked = (_settings.Mode == TriggerMode.ParallelWithWinV);
            _miKeepOpen.Checked = _settings.KeepOpen;
            _miAutoStart.Checked = IsAutoStartEnabled();

            _miMouseOff.Checked = (_settings.MouseMode == MouseTriggerMode.Off);
            _miMouseEdgeTab.Checked = (_settings.MouseMode == MouseTriggerMode.EdgeTab);
            _miMouseHotCorner.Checked = (_settings.MouseMode == MouseTriggerMode.HotCorner);
            _miMouseHoverOpen.Checked = _settings.EdgeTabHoverOpen;
            _miMouseHideFs.Checked = _settings.HideInFullscreen;
            _miAnchorRight.Checked = (_settings.MouseAnchor == MouseTriggerAnchor.RightEdge);
            _miAnchorLeft.Checked = (_settings.MouseAnchor == MouseTriggerAnchor.LeftEdge);
            _miAnchorTopRight.Checked = (_settings.MouseAnchor == MouseTriggerAnchor.TopRightCorner);
            _miAnchorBottomRight.Checked = (_settings.MouseAnchor == MouseTriggerAnchor.BottomRightCorner);
        }

        private void SetDefaultTab(PanelTab tab)
        {
            _settings.DefaultTab = tab;
            _settings.Save();
            _panel.SetTab(tab);
            RefreshMenuChecks();
            _panel.ShowToast("Mặc định mở: " + (tab == PanelTab.Recent ? "Gần đây" : "Đã ghim"), false);
        }

        private void OnToggleAutoHtmlImg()
        {
            _settings.AutoConvertHtmlImages = !_settings.AutoConvertHtmlImages;
            _settings.Save();
            RefreshMenuChecks();
            _panel.ShowToast(_settings.AutoConvertHtmlImages ? "Đã bật: Chuyển ảnh HTML sang ảnh thật" : "Đã tắt: Chuyển ảnh HTML", false);
        }

        private void OnChangeHotkey()
        {
            try
            {
                using (var dlg = new HotkeyDialog(_settings.HotkeyMods, _settings.HotkeyVk, _panel.Theme, (cap) => { _isCapturingHotkey = cap; }))
                {
                    _activeHotkeyDialog = dlg;
                    if (dlg.ShowDialog() == DialogResult.OK && dlg.SelectedMods > 0 && dlg.SelectedVk > 0)
                    {
                        _settings.HotkeyMods = dlg.SelectedMods;
                        _settings.HotkeyVk = dlg.SelectedVk;
                        _settings.Save();
                        RefreshMenuChecks();
                        _panel.ShowToast("✓ Phím tắt mới: " + _settings.FormatHotkey(), false);
                        Logger.Log("Hotkey updated -> " + _settings.FormatHotkey());
                    }
                    _activeHotkeyDialog = null;
                }
            }
            catch (Exception ex)
            {
                _isCapturingHotkey = false;
                _activeHotkeyDialog = null;
                Logger.Log("OnChangeHotkey error: " + ex.Message);
            }
        }

        public static bool IsProcessElevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    var p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private void OnInstallAdminAutoStart()
        {
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                string bat = Path.Combine(exeDir, "Install_Admin_AutoStart.bat");
                if (File.Exists(bat))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = bat,
                        WorkingDirectory = exeDir,
                        Verb = IsProcessElevated() ? "" : "runas",
                        UseShellExecute = true
                    };
                    Process.Start(psi);
                    _panel.ShowToast("Đang cài quyền Admin cao nhất...", false);
                    return;
                }
                OnToggleAutoStart();
            }
            catch (Exception ex)
            {
                Logger.Log("InstallAdminAutoStart error: " + ex.Message);
                _panel.ShowToast("Không mở được bộ cài Admin", true);
            }
        }

        private void SetMouseTriggerMode(MouseTriggerMode mode)
        {
            _settings.MouseMode = mode;
            _settings.Save();
            RefreshMenuChecks();
            _edgeTrigger.ApplySettings(!_testMode && !_isFullscreenSuppressed);
            string label = mode == MouseTriggerMode.Off ? "Đã tắt mở bằng chuột"
                : mode == MouseTriggerMode.EdgeTab ? "Chuột: Thanh tab dính mép"
                : "Chuột: Hot Corner vô hình";
            _panel.ShowToast(label, false);
            Logger.Log("MouseTriggerMode changed -> " + mode);
        }

        private void SetMouseAnchor(MouseTriggerAnchor anchor)
        {
            _settings.MouseAnchor = anchor;
            _settings.Save();
            RefreshMenuChecks();
            _edgeTrigger.ApplySettings(!_testMode && !_isFullscreenSuppressed);
            string label = anchor == MouseTriggerAnchor.RightEdge ? "Vị trí: Mép phải"
                : anchor == MouseTriggerAnchor.LeftEdge ? "Vị trí: Mép trái"
                : anchor == MouseTriggerAnchor.TopRightCorner ? "Vị trí: Góc trên phải"
                : "Vị trí: Góc dưới phải";
            _panel.ShowToast(label, false);
            Logger.Log("MouseTriggerAnchor changed -> " + anchor);
        }

        private void OnToggleEdgeHoverOpen()
        {
            _settings.EdgeTabHoverOpen = !_settings.EdgeTabHoverOpen;
            _settings.Save();
            RefreshMenuChecks();
            _panel.ShowToast(_settings.EdgeTabHoverOpen ? "Đã bật: Rê chuột là mở" : "Đã tắt: Click thanh tab để mở", false);
        }

        private void OnToggleHideFullscreen()
        {
            _settings.HideInFullscreen = !_settings.HideInFullscreen;
            _settings.Save();
            RefreshMenuChecks();
            if (!_settings.HideInFullscreen) _isFullscreenSuppressed = false;
            _edgeTrigger.SyncVisibility(!_testMode && !_isFullscreenSuppressed);
            _panel.ShowToast(_settings.HideInFullscreen ? "Đã bật: Tự ẩn khi toàn màn hình" : "Đã tắt: Hiện cả khi toàn màn hình", false);
        }

        private void OnFullscreenTimerTick(object sender, EventArgs e)
        {
            if (_testMode || _settings.MouseMode == MouseTriggerMode.Off || !_settings.HideInFullscreen)
            {
                if (_isFullscreenSuppressed)
                {
                    _isFullscreenSuppressed = false;
                    _edgeTrigger.SyncVisibility(!_testMode);
                }
                return;
            }
            bool fs = Native.IsForegroundFullscreen((uint)Process.GetCurrentProcess().Id);
            if (fs != _isFullscreenSuppressed)
            {
                _isFullscreenSuppressed = fs;
                _edgeTrigger.SyncVisibility(!fs);
                Logger.Log("Fullscreen suppress -> " + fs);
            }
        }

        private void OnEdgeTriggerActivate(bool fromHover)
        {
            if (fromHover && _panel.Visible) return;
            OnToggleStandalone();
        }

        private void ShowTrayMenuAtCursor()
        {
            try
            {
                RefreshMenuChecks();
                IntPtr menuHwnd = _trayMenu.Handle;
                if (menuHwnd != IntPtr.Zero)
                {
                    Native.SetForegroundWindow(menuHwnd);
                }
                _trayMenu.Show(Cursor.Position);
                if (menuHwnd != IntPtr.Zero)
                {
                    Native.SetForegroundWindow(menuHwnd);
                    Native.PostMessage(menuHwnd, 0, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch { }
        }

        private void SetTriggerMode(TriggerMode mode)
        {
            _settings.Mode = mode;
            _settings.Save();
            RefreshMenuChecks();
            _panel.UpdateSettingsVisuals();
            _panel.ShowToast(mode == TriggerMode.WinVThenP ? "Chế độ: Win+V → nhấn P" : "Chế độ: Song song Win+V", false);
            Logger.Log("TriggerMode changed -> " + mode);
        }

        private void OnToggleMode()
        {
            SetTriggerMode(_settings.Mode == TriggerMode.WinVThenP ? TriggerMode.ParallelWithWinV : TriggerMode.WinVThenP);
        }

        private void OnToggleKeepOpen()
        {
            _settings.KeepOpen = !_settings.KeepOpen;
            _settings.Save();
            RefreshMenuChecks();
            _panel.UpdateSettingsVisuals();
            _panel.ShowToast(_settings.KeepOpen ? "Đã bật: Giữ bảng mở" : "Đã tắt: Tự ẩn sau khi dán", false);
        }

        private void OnRefreshClick()
        {
            BeginLoadItems(true);
        }

        private void OnResetPosition()
        {
            _settings.HasCustomPos = false;
            _settings.Save();
            if (_panel.Visible)
            {
                var pt = ComputeDefaultTopRight();
                _panel.ShowNoActivateAt(pt.X, pt.Y);
            }
            _panel.ShowToast("Đã đưa về góc trên phải", false);
        }

        private void OnPanelPositionSaved(int x, int y)
        {
            _settings.HasCustomPos = true;
            _settings.CustomX = x;
            _settings.CustomY = y;
            _settings.Save();
        }

        private void OnToggleAutoStart()
        {
            try
            {
                if (IsAutoStartEnabled())
                {
                    RunSchtasks("/Delete /TN \"" + AppInfo.AutoStartTaskName + "\" /F");
                    Logger.Log("AutoStart disabled");
                }
                else
                {
                    string exe = Application.ExecutablePath;
                    string args = "/Create /TN \"" + AppInfo.AutoStartTaskName + "\" /TR \"\\\"" + exe + "\\\"\" /SC ONLOGON /RL HIGHEST /F";
                    int code = RunSchtasks(args);
                    Logger.Log("AutoStart enabled rc=" + code);
                }
            }
            catch (Exception ex) { Logger.Log("AutoStart toggle error: " + ex.Message); }
            RefreshMenuChecks();
        }

        private static bool IsAutoStartEnabled()
        {
            try { return RunSchtasks("/Query /TN \"" + AppInfo.AutoStartTaskName + "\"") == 0; }
            catch { return false; }
        }

        private static int RunSchtasks(string args)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                p.WaitForExit(5000);
                return p.ExitCode;
            }
        }

        // --- Hooks ---
        private void SetupHooks()
        {
            _kbProc = KeyboardHookCallback;
            _mouseProc = MouseHookCallback;
            _winEventProc = WinEventCallback;

            using (var curProc = Process.GetCurrentProcess())
            using (var curMod = curProc.MainModule)
            {
                _kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, Native.GetModuleHandle(curMod.ModuleName), 0);
            }
            _winEventHook = Native.SetWinEventHook(
                Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _winEventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);

            Logger.Log("Hooks installed: kb=" + _kbHook + " winEvent=" + _winEventHook);
        }

        private void EnsureMouseHook()
        {
            if (_mouseHook != IntPtr.Zero) return;
            using (var curProc = Process.GetCurrentProcess())
            using (var curMod = curProc.MainModule)
            {
                _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(curMod.ModuleName), 0);
            }
        }

        private void RemoveMouseHookIfIdle()
        {
            if (_panel.Visible || _winVOpen) return;
            if (_mouseHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
        }

        private void WinEventCallback(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (eventType == Native.EVENT_SYSTEM_FOREGROUND && hwnd != IntPtr.Zero && !_panel.IsDisposed)
            {
                try { Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_FG_CHANGED, hwnd, IntPtr.Zero); }
                catch { }
            }
        }

        private void OnForegroundChanged(IntPtr hwnd)
        {
            if (hwnd == _panel.Handle || _panel.IsPreviewWindow(hwnd)) return;

            if (_winVOpen)
            {
                string procName = Native.GetWindowProcessName(hwnd);
                bool isTih = string.Equals(procName, "TextInputHost", StringComparison.OrdinalIgnoreCase);
                if (!isTih && hwnd != _winVTargetHwnd)
                {
                    DisarmWinV("foreground changed to " + procName);
                }
            }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool keyDown = (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN);
                int vk = Marshal.ReadInt32(lParam, 0);
                IntPtr extra = Marshal.ReadIntPtr(lParam, 16);

                // Ignore our own synthetic keystrokes
                if (extra == INJECTED_TAG)
                {
                    return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
                }

                if (keyDown)
                {
                    bool winDown = IsKeyDown(Native.VK_LWIN) || IsKeyDown(Native.VK_RWIN);
                    bool ctrlDown = IsKeyDown(Native.VK_CONTROL);
                    bool altDown = IsKeyDown(Native.VK_MENU);
                    bool shiftDown = IsKeyDown(Native.VK_SHIFT);

                    // Hotkey capture dialog mode
                    if (_isCapturingHotkey && _activeHotkeyDialog != null)
                    {
                        bool isModOnly = (vk == Native.VK_LWIN || vk == Native.VK_RWIN || vk == Native.VK_CONTROL || vk == Native.VK_LCONTROL || vk == Native.VK_RCONTROL
                                          || vk == Native.VK_MENU || vk == Native.VK_LMENU || vk == Native.VK_RMENU
                                          || vk == Native.VK_SHIFT || vk == Native.VK_LSHIFT || vk == Native.VK_RSHIFT);
                        if (!isModOnly)
                        {
                            int mods = 0;
                            if (altDown) mods |= AppSettings.MOD_ALT;
                            if (ctrlDown) mods |= AppSettings.MOD_CTRL;
                            if (shiftDown) mods |= AppSettings.MOD_SHIFT;
                            if (winDown) mods |= AppSettings.MOD_WIN;
                            if (mods > 0)
                            {
                                _activeHotkeyDialog.ApplyCapturedKey(mods, vk);
                                return new IntPtr(1);
                            }
                        }
                        return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
                    }

                    // Standalone direct toggle: configurable macro (default Win + Shift + Z; never opens native Win+V!)
                    if (_settings.MatchesHotkey(vk, winDown, ctrlDown, altDown, shiftDown))
                    {
                        uint now = unchecked((uint)Environment.TickCount);
                        if (unchecked(now - _lastStandaloneTick) > 180)
                        {
                            _lastStandaloneTick = now;
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_TOGGLE_STANDALONE, IntPtr.Zero, IntPtr.Zero);
                        }
                        return new IntPtr(1);
                    }

                    // Native Win + V detected
                    if (vk == Native.VK_V && winDown && !altDown && !ctrlDown && !shiftDown)
                    {
                        uint now = unchecked((uint)Environment.TickCount);
                        if (unchecked(now - _lastWinVTick) > 180)
                        {
                            _lastWinVTick = now;
                            IntPtr fg = Native.GetForegroundWindow();
                            if (fg != IntPtr.Zero && fg != _panel.Handle && !_panel.IsPreviewWindow(fg))
                                _lastTargetHwnd = fg;

                            ArmWinV(fg);
                            if (_settings.Mode == TriggerMode.ParallelWithWinV)
                            {
                                Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_OPEN_PARALLEL, IntPtr.Zero, IntPtr.Zero);
                            }
                        }
                        return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
                    }

                    // User explicitly asked: "khi mở win v, nhấn chữ p để mở pin"
                    if (vk == Native.VK_P && _winVOpen && !ctrlDown && !altDown && !shiftDown && !winDown)
                    {
                        // Do NOT hijack if user is typing inside our own search box
                        if (!_panel.IsSearchFocused)
                        {
                            _winVOpen = false;
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_OPEN_FROM_WINV_P, IntPtr.Zero, IntPtr.Zero);
                            return new IntPtr(1); // Swallow 'p' completely!
                        }
                    }

                    // Disarm Win+V state on keys that dismiss/complete Win+V
                    if (_winVOpen)
                    {
                        if (vk == Native.VK_ESCAPE)
                        {
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_WINV_DISARM, new IntPtr(1), IntPtr.Zero);
                        }
                        else if (vk == Native.VK_RETURN)
                        {
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_WINV_DISARM, new IntPtr(2), IntPtr.Zero);
                        }
                        else if (winDown && vk != Native.VK_LWIN && vk != Native.VK_RWIN && vk != Native.VK_V)
                        {
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_WINV_DISARM, new IntPtr(3), IntPtr.Zero);
                        }
                        else if (ctrlDown && vk != Native.VK_CONTROL && vk != Native.VK_LCONTROL && vk != Native.VK_RCONTROL)
                        {
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_WINV_DISARM, new IntPtr(4), IntPtr.Zero);
                        }
                        else if (vk == Native.VK_UP || vk == Native.VK_DOWN || vk == Native.VK_LEFT || vk == Native.VK_RIGHT || vk == Native.VK_TAB)
                        {
                            _winVLastActivityTs = Stopwatch.GetTimestamp();
                        }
                    }

                    // Keyboard control when our panel is visible (and NOT typing in search box)
                    if (_panel.Visible && !_panel.IsSearchFocused)
                    {
                        if (vk == Native.VK_ESCAPE)
                        {
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_HIDE_SIGNAL, IntPtr.Zero, IntPtr.Zero);
                            return new IntPtr(1);
                        }
                        if (!ctrlDown && !altDown && !winDown)
                        {
                            if (vk == Native.VK_DOWN)
                            {
                                Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(1), IntPtr.Zero);
                                return new IntPtr(1);
                            }
                            if (vk == Native.VK_UP)
                            {
                                Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(2), IntPtr.Zero);
                                return new IntPtr(1);
                            }
                            if (vk == Native.VK_RETURN)
                            {
                                Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(3), IntPtr.Zero);
                                return new IntPtr(1);
                            }
                            if (vk == Native.VK_TAB)
                            {
                                Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(4), IntPtr.Zero);
                                return new IntPtr(1);
                            }
                            if (vk >= Native.VK_1 && vk <= Native.VK_9 && !shiftDown)
                            {
                                int digit = (vk - Native.VK_1) + 1;
                                Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(100 + digit), IntPtr.Zero);
                                return new IntPtr(1);
                            }
                            if (vk == Native.VK_OEM_2 && !shiftDown) // '/' focuses search
                            {
                                Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(5), IntPtr.Zero);
                                return new IntPtr(1);
                            }
                        }
                        if (ctrlDown && vk == Native.VK_F && !altDown && !winDown)
                        {
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(5), IntPtr.Zero);
                            return new IntPtr(1);
                        }
                    }
                    else if (_panel.Visible && _panel.IsSearchFocused && vk == Native.VK_ESCAPE)
                    {
                        Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_HIDE_SIGNAL, IntPtr.Zero, IntPtr.Zero);
                        return new IntPtr(1);
                    }
                }
            }
            return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                int x = Marshal.ReadInt32(lParam, 0);
                int y = Marshal.ReadInt32(lParam, 4);
                var pt = new DrawingPoint(x, y);

                if (msg == Native.WM_MOUSEWHEEL && _panel.Visible && _panel.Bounds.Contains(pt))
                {
                    int mouseData = Marshal.ReadInt32(lParam, 8);
                    short delta = (short)((mouseData >> 16) & 0xFFFF);
                    Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_WHEEL_SCROLL, new IntPtr(delta), IntPtr.Zero);
                    return new IntPtr(1); // Swallow wheel so background app never scrolls
                }

                if (msg == Native.WM_MOUSEWHEEL && _winVOpen)
                {
                    _winVLastActivityTs = Stopwatch.GetTimestamp();
                }

                if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN || msg == Native.WM_MBUTTONDOWN)
                {
                    bool inPanel = _panel.Visible && _panel.Bounds.Contains(pt);
                    bool inPreview = _panel.IsPointInPreview(pt);
                    bool inEdgeTrigger = _edgeTrigger != null && _edgeTrigger.Visible && _edgeTrigger.Bounds.Contains(pt);
                    if (_panel.Visible && !inPanel && !inPreview && !inEdgeTrigger && !_settings.KeepOpen)
                    {
                        Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_HIDE_SIGNAL, IntPtr.Zero, IntPtr.Zero);
                    }
                    else if (_panel.Visible && !inPanel && !inPreview && !inEdgeTrigger && _panel.IsSearchFocused)
                    {
                        Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_NAV_KEY, new IntPtr(6), IntPtr.Zero);
                    }

                    // If user clicks outside Win+V popup (Wait: after 350ms grace period from opening Win+V)
                    if (_winVOpen && !inPanel && !inPreview && !inEdgeTrigger)
                    {
                        double ageMs = (Stopwatch.GetTimestamp() - _winVArmedTs) * 1000.0 / Stopwatch.Frequency;
                        if (ageMs > 350)
                        {
                            // Wait briefly in monitor tick to check if Win+V stayed uncloaked or closed
                            _winVLastActivityTs = Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * 0.1);
                            Native.PostMessage(_panel.Handle, ClipboardPanelForm.WM_WINV_DISARM, new IntPtr(9), IntPtr.Zero);
                        }
                    }
                }
            }
            return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private static bool IsKeyDown(int vk)
        {
            return (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private void ArmWinV(IntPtr targetHwnd)
        {
            _winVOpen = true;
            _winVSawUncloaked = false;
            _winVTargetHwnd = targetHwnd;
            _winVArmedTs = Stopwatch.GetTimestamp();
            _winVLastActivityTs = _winVArmedTs;

            if (_tihCoreHwnd == IntPtr.Zero || !Native.IsWindow(_tihCoreHwnd))
            {
                _tihCoreHwnd = Native.FindTextInputHostCoreWindow();
            }

            if (!_testMode)
            {
                EnsureMouseHook();
                _winVMonitorTimer.Start();
            }
            Logger.Log("Win+V armed (mode=" + _settings.Mode + ", target=0x" + targetHwnd.ToInt64().ToString("X") + ", tih=0x" + _tihCoreHwnd.ToInt64().ToString("X") + ")");
        }

        private void DisarmWinV(string reason)
        {
            if (!_winVOpen && !_winVMonitorTimer.Enabled) return;
            _winVOpen = false;
            _winVSawUncloaked = false;
            _winVMonitorTimer.Stop();
            RemoveMouseHookIfIdle();
            if (!_testMode) Logger.Log("Win+V disarmed: " + reason);
        }

        private void OnWinVMonitorTick(object sender, EventArgs e)
        {
            if (!_winVOpen)
            {
                _winVMonitorTimer.Stop();
                return;
            }

            double ageMs = (Stopwatch.GetTimestamp() - _winVArmedTs) * 1000.0 / Stopwatch.Frequency;
            double idleMs = (Stopwatch.GetTimestamp() - _winVLastActivityTs) * 1000.0 / Stopwatch.Frequency;

            if (_tihCoreHwnd != IntPtr.Zero && Native.IsWindow(_tihCoreHwnd))
            {
                int cloaked = Native.GetWindowCloaked(_tihCoreHwnd);
                if (cloaked == 0)
                {
                    if (!_winVSawUncloaked)
                    {
                        _winVSawUncloaked = true;
                        Logger.Log("TextInputHost uncloaked at +" + ageMs.ToString("0") + "ms");
                    }
                }
                else if (_winVSawUncloaked && ageMs > 250)
                {
                    DisarmWinV("TextInputHost re-cloaked");
                    return;
                }
            }

            double maxIdle = _winVSawUncloaked ? 15000.0 : 8000.0;
            if (idleMs > maxIdle)
            {
                DisarmWinV("timeout (" + maxIdle.ToString("0") + "ms)");
            }
        }

        private void OnOpenFromWinVP()
        {
            Logger.Log("Win+V -> P pressed! Closing native Win+V and opening Pin panel (0ms)");
            DisarmWinV("switched to Pin panel via P");

            // Dismiss native Win+V cleanly (tagged so our hook ignores it)
            Native.SendKeyTap(Native.VK_ESCAPE, INJECTED_TAG);

            _panel.RefreshThemeIfChanged();
            _panel.SetTab(PanelTab.Pinned);
            ShowPanelInternal("Win+V -> P", true);
        }

        private void OnOpenParallelFromWinV()
        {
            Logger.Log("Win+V parallel mode -> opening Pin panel");
            if (_panel.Visible)
            {
                _panel.RaiseTopMost();
                StartTopMostReassert();
                return;
            }
            _panel.RefreshThemeIfChanged();
            ShowPanelInternal("Win+V parallel", true);
        }

        private void OnToggleStandalone()
        {
            if (_panel.Visible)
            {
                HideAll("standalone toggle");
                return;
            }
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _panel.Handle && !_panel.IsPreviewWindow(fg))
                _lastTargetHwnd = fg;

            _panel.RefreshThemeIfChanged();
            ShowPanelInternal("standalone", false);
        }

        private void OnHideSignal()
        {
            if (_panel.IsSearchFocused && !string.IsNullOrEmpty(_panel.SearchQuery))
            {
                _panel.ClearSearchAndBlur();
                return;
            }
            HideAll("hide signal");
        }

        private void OnPanelNavKey(int code)
        {
            if (code == 1) _panel.MoveSelection(1);
            else if (code == 2) _panel.MoveSelection(-1);
            else if (code == 3) _panel.ActivateSelected();
            else if (code == 4) _panel.ToggleTab();
            else if (code == 5) _panel.FocusSearch();
            else if (code == 6) _panel.BlurSearch();
            else if (code >= 101 && code <= 109) _panel.ActivateIndex(code - 101);
        }

        private void ShowPanelInternal(string source, bool reassertTopMost)
        {
            var pt = ComputePanelPosition();
            _panel.ResetForShow();
            _panel.ShowNoActivateAt(pt.X, pt.Y);
            EnsureMouseHook();

            if (reassertTopMost)
            {
                StartTopMostReassert();
            }

            if (!_testMode) Logger.Log("Panel shown (" + source + ") at (" + pt.X + "," + pt.Y + ") " + _panel.Width + "x" + _panel.Height);
        }

        private void StartTopMostReassert()
        {
            _topMostTicksLeft = 6; // ~480ms
            _topMostTimer.Stop();
            _topMostTimer.Start();
        }

        private void OnTopMostTimerTick(object sender, EventArgs e)
        {
            if (!_panel.Visible || _topMostTicksLeft-- <= 0)
            {
                _topMostTimer.Stop();
                return;
            }
            _panel.RaiseTopMost();
        }

        private DrawingPoint ComputeDefaultTopRight()
        {
            var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
            float scale = Native.GetWindowDpi(_panel.Handle) / 96f;
            int margin = Math.Max(10, (int)Math.Round(16 * scale));
            int x = scr.Right - _panel.Width - margin;
            int y = scr.Top + margin;
            return ClampToWorkingArea(scr, x, y);
        }

        private DrawingPoint ComputePanelPosition()
        {
            if (_settings.HasCustomPos)
            {
                var pt = new DrawingPoint(_settings.CustomX, _settings.CustomY);
                var scr = Screen.FromPoint(pt).WorkingArea;
                return ClampToWorkingArea(scr, pt.X, pt.Y);
            }
            return ComputeDefaultTopRight();
        }

        private DrawingPoint ClampToWorkingArea(Rectangle scr, int x, int y)
        {
            int maxX = scr.Right - _panel.Width;
            int maxY = scr.Bottom - _panel.Height;
            if (x > maxX) x = maxX;
            if (x < scr.Left) x = scr.Left;
            if (y > maxY) y = maxY;
            if (y < scr.Top) y = scr.Top;
            return new DrawingPoint(x, y);
        }

        private void HideAll(string reason)
        {
            _topMostTimer.Stop();
            bool wasVis = _panel.Visible;
            _panel.HideFast();
            if (wasVis) _lastHideTick = unchecked((uint)Environment.TickCount);
            RemoveMouseHookIfIdle();
            if (wasVis && !_testMode) Logger.Log("Hidden: " + reason);
        }

        // --- Data Loading ---
        private void SetupWatchers()
        {
            if (!_testMode)
            {
                try
                {
                    _clipboardListenerAdded = Native.AddClipboardFormatListener(_panel.Handle);
                    Logger.Log("AddClipboardFormatListener ok=" + _clipboardListenerAdded);
                }
                catch (Exception ex) { Logger.Log("AddClipboardFormatListener error: " + ex.Message); }
            }

            try
            {
                WinRTClipboard.HistoryChanged += (s, e) => ScheduleReload(300);
            }
            catch (Exception ex)
            {
                Logger.Log("HistoryChanged hook error: " + ex.Message);
            }

            try
            {
                if (Directory.Exists(_pinnedRoot))
                {
                    _pinWatcher = new FileSystemWatcher(_pinnedRoot)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    _pinWatcher.Created += (s, e) => ScheduleReload(200);
                    _pinWatcher.Deleted += (s, e) => ScheduleReload(200);
                    _pinWatcher.Changed += (s, e) => ScheduleReload(250);
                    _pinWatcher.Renamed += (s, e) => ScheduleReload(200);
                    Logger.Log("FileSystemWatcher active on " + _pinnedRoot);
                }
            }
            catch (Exception ex)
            {
                Logger.Log("FileSystemWatcher failed: " + ex.Message);
            }
        }

        private void ScheduleReload(int delayMs)
        {
            if (_panel.IsDisposed) return;
            try
            {
                _panel.BeginInvoke((Action)(() =>
                {
                    _reloadDebounce.Stop();
                    _reloadDebounce.Interval = Math.Max(60, delayMs);
                    _reloadDebounce.Start();
                }));
            }
            catch { }
        }

        private static readonly MethodInfo AsTaskGeneric =
            typeof(System.WindowsRuntimeSystemExtensions).GetMethods()
                .First(m => m.Name == "AsTask" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");

        private static Task<T> AwaitOp<T>(object op)
        {
            var mi = AsTaskGeneric.MakeGenericMethod(typeof(T));
            return (Task<T>)mi.Invoke(null, new[] { op });
        }

        private void OnClipboardUpdated()
        {
            if (_testMode) return;
            uint now = unchecked((uint)Environment.TickCount);
            if ((int)unchecked(_ignoreClipboardUntilTick - now) > 0) return;

            IntPtr fg = Native.GetForegroundWindow();
            if (fg == _panel.Handle || _panel.IsPreviewWindow(fg)) return;
            string sourceApp = ClipClassifier.GetFriendlyAppName(fg);

            try
            {
                IDataObject dataObj = Clipboard.GetDataObject();
                if (dataObj == null) return;

                // 1) File drop list (23 images stack, PDF, DOCX, MD, TXT...)
                if (dataObj.GetDataPresent(DataFormats.FileDrop))
                {
                    var filesObj = dataObj.GetData(DataFormats.FileDrop) as string[];
                    if (filesObj != null && filesObj.Length > 0)
                    {
                        string kindTag, shortSummary, firstImg;
                        bool isImgStack;
                        int imgCount;
                        ClipClassifier.ClassifyFileList(filesObj, out kindTag, out shortSummary, out isImgStack, out imgCount, out firstImg);
                        string joinedPaths = string.Join(Environment.NewLine, filesObj);
                        string id = "lh_" + DateTimeOffset.UtcNow.UtcTicks.ToString("X");
                        string hash = LocalHistoryStore.ComputeHash("FILES:" + joinedPaths);
                        string preview = isImgStack
                            ? (filesObj.Length == 1 ? Path.GetFileName(filesObj[0]) : Path.GetFileName(firstImg ?? filesObj[0]) + " (+" + (filesObj.Length - 1) + ")")
                            : (string.Join(", ", filesObj.Take(3).Select(p => Path.GetFileName(p)).ToArray()) + (filesObj.Length > 3 ? " (+" + (filesObj.Length - 3) + ")" : ""));

                        var rec = new LocalHistoryRecord
                        {
                            Id = id,
                            ContentHash = hash,
                            Timestamp = DateTimeOffset.UtcNow,
                            KindTag = kindTag,
                            ShortExtSummary = shortSummary,
                            SourceApp = sourceApp,
                            Preview = preview,
                            FullText = joinedPaths,
                            FilePaths = filesObj,
                            ImageCount = imgCount,
                            IsImageStack = isImgStack
                        };
                        var saved = _historyStore.Upsert(rec, null, null, null, true);
                        if (saved != null && isImgStack && !string.IsNullOrEmpty(firstImg))
                        {
                            string sid = saved.Id;
                            string imgPath = firstImg;
                            Task.Run(() => GenerateFileThumbAsync(sid, imgPath));
                        }
                        ScheduleReload(100);
                        return;
                    }
                }

                // 2) Direct bitmap image (screenshot, Copy Image, Paint...)
                if (dataObj.GetDataPresent(DataFormats.Bitmap) || Clipboard.ContainsImage())
                {
                    Image img = null;
                    try { img = Clipboard.GetImage(); } catch { }
                    if (img != null)
                    {
                        using (img)
                        {
                            byte[] fullPng = EncodePngBytes(img);
                            if (fullPng != null && fullPng.Length > 0 && fullPng.Length <= 20 * 1024 * 1024)
                            {
                                byte[] thumbPng = EncodeThumbPngBytes(img, 360, 140);
                                string hash = LocalHistoryStore.ComputeHash(fullPng);
                                string id = "lh_" + DateTimeOffset.UtcNow.UtcTicks.ToString("X");
                                var rec = new LocalHistoryRecord
                                {
                                    Id = id,
                                    ContentHash = hash,
                                    Timestamp = DateTimeOffset.UtcNow,
                                    KindTag = "IMG",
                                    SourceApp = sourceApp,
                                    Preview = img.Width + "×" + img.Height + " px"
                                };
                                var saved = _historyStore.Upsert(rec, fullPng, thumbPng, null, true);
                                if (saved != null && thumbPng != null)
                                {
                                    try
                                    {
                                        using (var ms = new MemoryStream(thumbPng))
                                        using (var tmp = Image.FromStream(ms))
                                        {
                                            var bm = new Bitmap(tmp);
                                            PutThumbInCache(saved.Id, bm);
                                        }
                                    }
                                    catch { }
                                }
                                ScheduleReload(80);
                                return;
                            }
                        }
                    }
                }

                // 3) Check HTML Format for Google Docs / Canva / web images ("no preview available" fix!)
                string cfHtml = null;
                if (dataObj.GetDataPresent(DataFormats.Html))
                {
                    try { cfHtml = dataObj.GetData(DataFormats.Html) as string; } catch { }
                }
                string plainText = "";
                if (dataObj.GetDataPresent(DataFormats.UnicodeText))
                {
                    try { plainText = dataObj.GetData(DataFormats.UnicodeText) as string ?? ""; } catch { }
                }
                else if (dataObj.GetDataPresent(DataFormats.Text))
                {
                    try { plainText = dataObj.GetData(DataFormats.Text) as string ?? ""; } catch { }
                }

                if (_settings.AutoConvertHtmlImages && !string.IsNullOrEmpty(cfHtml))
                {
                    string frag = HtmlImageExtractor.ParseHtmlFragment(cfHtml);
                    if (HtmlImageExtractor.IsPureImageHtml(frag, plainText))
                    {
                        var srcs = HtmlImageExtractor.ExtractImageSources(frag);
                        if (srcs.Count > 0)
                        {
                            string src = srcs[0];
                            string hash = LocalHistoryStore.ComputeHash("HTMLIMG:" + src);
                            string id = "lh_" + DateTimeOffset.UtcNow.UtcTicks.ToString("X");
                            bool isDataUri = src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase);

                            var rec = new LocalHistoryRecord
                            {
                                Id = id,
                                ContentHash = hash,
                                Timestamp = DateTimeOffset.UtcNow,
                                KindTag = "IMG",
                                ShortExtSummary = "HTML",
                                SourceApp = sourceApp,
                                Preview = isDataUri ? "Đang giải mã ảnh..." : "Đang tải ảnh từ " + (string.IsNullOrEmpty(sourceApp) ? "web" : sourceApp) + "...",
                                FullText = isDataUri ? "" : src,
                                FirstUrl = isDataUri ? null : src,
                                IsHtmlImage = true,
                                HtmlFetchState = 1
                            };
                            var saved = _historyStore.Upsert(rec, null, null, cfHtml, true);
                            if (saved != null)
                            {
                                string sid = saved.Id;
                                string sSrc = src;
                                Task.Run(() => ProcessHtmlImageAsync(sid, sSrc));
                            }
                            ScheduleReload(60);
                            return;
                        }
                    }
                }

                // 4) Plain / Rich text (LINK, JSON, MD, CODE, HTML, TEXT)
                if (!string.IsNullOrEmpty(plainText))
                {
                    string firstUrl;
                    string kind = ClipClassifier.ClassifyText(plainText, !string.IsNullOrEmpty(cfHtml), out firstUrl);
                    string hash = LocalHistoryStore.ComputeHash("TXT:" + plainText);
                    string id = "lh_" + DateTimeOffset.UtcNow.UtcTicks.ToString("X");
                    var rec = new LocalHistoryRecord
                    {
                        Id = id,
                        ContentHash = hash,
                        Timestamp = DateTimeOffset.UtcNow,
                        KindTag = kind,
                        SourceApp = sourceApp,
                        Preview = MakePreview(plainText),
                        FullText = plainText,
                        FirstUrl = firstUrl
                    };
                    _historyStore.Upsert(rec, null, null, !string.IsNullOrEmpty(cfHtml) ? cfHtml : null, true);
                    ScheduleReload(80);
                }
            }
            catch (Exception ex)
            {
                Logger.Log("OnClipboardUpdated error: " + ex.Message);
            }
        }

        private void GenerateFileThumbAsync(string id, string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return;
                byte[] bytes = File.ReadAllBytes(filePath);
                if (bytes.Length == 0 || bytes.Length > 25 * 1024 * 1024) return;
                using (var ms = new MemoryStream(bytes))
                using (var full = Image.FromStream(ms))
                {
                    byte[] thumbPng = EncodeThumbPngBytes(full, 360, 140);
                    if (thumbPng != null)
                    {
                        string tp = _historyStore.GetThumbPath(id);
                        string dir = Path.GetDirectoryName(tp);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllBytes(tp, thumbPng);
                        using (var tms = new MemoryStream(thumbPng))
                        using (var tmp = Image.FromStream(tms))
                        {
                            var bm = new Bitmap(tmp);
                            PutThumbInCache(id, bm);
                        }
                        ScheduleReload(60);
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GenerateFileThumbAsync failed: " + ex.Message); }
        }

        private void ProcessHtmlImageAsync(string id, string src)
        {
            try
            {
                byte[] rawBytes = null;
                int httpStatus = 0;
                string err = "";
                if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    rawBytes = HtmlImageExtractor.TryDecodeDataUri(src);
                    if (rawBytes == null) err = "decode base64 failed";
                }
                else
                {
                    rawBytes = HtmlImageExtractor.DownloadImageBytes(src, 8000, out httpStatus, out err);
                }

                if (rawBytes == null || rawBytes.Length == 0)
                {
                    bool auth = (httpStatus == 401 || httpStatus == 403);
                    _historyStore.UpdateHtmlImageResult(id, auth ? 3 : 4, null, null,
                        auth ? "Ảnh cần quyền đăng nhập trình duyệt (HTTP " + httpStatus + ")" : "Không tải được ảnh (" + err + ")");
                    Logger.Log("HTML image fetch failed id=" + id + " status=" + httpStatus + " err=" + err);
                    ScheduleReload(80);
                    return;
                }

                using (var ms = new MemoryStream(rawBytes))
                using (var full = Image.FromStream(ms))
                {
                    byte[] fullPng = EncodePngBytes(full);
                    byte[] thumbPng = EncodeThumbPngBytes(full, 360, 140);
                    _historyStore.UpdateHtmlImageResult(id, 2, fullPng, thumbPng, full.Width + "×" + full.Height + " px (đã chuyển ảnh thật)");
                    if (thumbPng != null)
                    {
                        using (var tms = new MemoryStream(thumbPng))
                        using (var tmp = Image.FromStream(tms))
                        {
                            var bm = new Bitmap(tmp);
                            PutThumbInCache(id, bm);
                        }
                    }
                    Logger.Log("HTML image converted OK id=" + id + " " + full.Width + "x" + full.Height);
                }
                ScheduleReload(60);
            }
            catch (Exception ex)
            {
                _historyStore.UpdateHtmlImageResult(id, 4, null, null, "Định dạng ảnh chưa hỗ trợ (" + ex.Message + ")");
                Logger.Log("ProcessHtmlImageAsync error: " + ex.Message);
                ScheduleReload(80);
            }
        }

        private static byte[] EncodePngBytes(Image img)
        {
            if (img == null) return null;
            try
            {
                using (var ms = new MemoryStream())
                {
                    img.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        private static byte[] EncodeThumbPngBytes(Image full, int maxW, int maxH)
        {
            if (full == null) return null;
            try
            {
                double ratio = Math.Min((double)maxW / Math.Max(1, full.Width), (double)maxH / Math.Max(1, full.Height));
                if (ratio > 1.0) ratio = 1.0;
                int tw = Math.Max(16, (int)Math.Round(full.Width * ratio));
                int th = Math.Max(16, (int)Math.Round(full.Height * ratio));
                using (var thumb = new Bitmap(tw, th, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(thumb))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(full, 0, 0, tw, th);
                    }
                    using (var ms = new MemoryStream())
                    {
                        thumb.Save(ms, ImageFormat.Png);
                        return ms.ToArray();
                    }
                }
            }
            catch { return null; }
        }

        private void RetireThumbLocked(Bitmap bm)
        {
            if (bm == null) return;
            for (int i = 0; i < _retiredThumbs.Count; i++)
            {
                if (object.ReferenceEquals(_retiredThumbs[i], bm)) return;
            }
            _retiredThumbs.Add(bm);
        }

        private void TouchThumbLruLocked(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _thumbLru.Remove(id);
            _thumbLru.AddLast(id);
        }

        private void PutThumbInCache(string id, Bitmap bm)
        {
            if (string.IsNullOrEmpty(id) || bm == null) return;
            lock (_thumbLock)
            {
                Bitmap prev;
                if (_thumbCache.TryGetValue(id, out prev))
                {
                    if (prev != null && !object.ReferenceEquals(prev, bm))
                        RetireThumbLocked(prev);
                    _thumbCache[id] = bm;
                }
                else
                {
                    _thumbCache[id] = bm;
                }
                TouchThumbLruLocked(id);
                while (_thumbLru.Count > MAX_RAM_THUMBS)
                {
                    string oldest = _thumbLru.First.Value;
                    _thumbLru.RemoveFirst();
                    Bitmap oldBm;
                    if (_thumbCache.TryGetValue(oldest, out oldBm))
                    {
                        if (oldBm != null) RetireThumbLocked(oldBm);
                        _thumbCache.Remove(oldest);
                    }
                }
            }
        }

        private void ReapRetiredThumbnails()
        {
            var active = new HashSet<Bitmap>(new RefBitmapComparer());
            if (_pinnedItems != null)
            {
                for (int i = 0; i < _pinnedItems.Count; i++)
                {
                    if (_pinnedItems[i] != null && _pinnedItems[i].Thumbnail != null)
                        active.Add(_pinnedItems[i].Thumbnail);
                }
            }
            if (_recentItems != null)
            {
                for (int i = 0; i < _recentItems.Count; i++)
                {
                    if (_recentItems[i] != null && _recentItems[i].Thumbnail != null)
                        active.Add(_recentItems[i].Thumbnail);
                }
            }
            if (_panel != null) _panel.CollectActiveThumbnails(active);

            List<Bitmap> toDispose = null;
            lock (_thumbLock)
            {
                if (_retiredThumbs.Count == 0) return;
                for (int i = _retiredThumbs.Count - 1; i >= 0; i--)
                {
                    Bitmap bm = _retiredThumbs[i];
                    if (bm == null)
                    {
                        _retiredThumbs.RemoveAt(i);
                        continue;
                    }
                    if (!active.Contains(bm))
                    {
                        if (toDispose == null) toDispose = new List<Bitmap>();
                        toDispose.Add(bm);
                        _retiredThumbs.RemoveAt(i);
                    }
                }
            }

            if (toDispose != null)
            {
                for (int i = 0; i < toDispose.Count; i++)
                {
                    try { toDispose[i].Dispose(); } catch { }
                }
            }
        }

        private Bitmap ResolveEntryThumbnail(ClipEntry entry)
        {
            if (entry == null) return null;
            int w, h;
            if (entry.Thumbnail != null)
            {
                if (ClipboardPanelForm.TryGetImageSize(entry.Thumbnail, out w, out h))
                    return entry.Thumbnail;
                entry.Thumbnail = null;
            }
            lock (_thumbLock)
            {
                Bitmap cached;
                if (_thumbCache.TryGetValue(entry.Id, out cached) && cached != null)
                {
                    if (ClipboardPanelForm.TryGetImageSize(cached, out w, out h))
                    {
                        TouchThumbLruLocked(entry.Id);
                        entry.Thumbnail = cached;
                        return cached;
                    }
                    _thumbCache.Remove(entry.Id);
                    _thumbLru.Remove(entry.Id);
                }
            }
            string tp = entry.ThumbPath;
            if (!string.IsNullOrEmpty(tp) && File.Exists(tp))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(tp);
                    using (var ms = new MemoryStream(bytes))
                    using (var tmp = Image.FromStream(ms))
                    {
                        var copy = new Bitmap(tmp);
                        PutThumbInCache(entry.Id, copy);
                        entry.Thumbnail = copy;
                        return copy;
                    }
                }
                catch { }
            }
            return null;
        }

        private async void BeginLoadItems(bool userTriggered)
        {
            if (_isLoading)
            {
                _reloadPending = true;
                return;
            }
            _isLoading = true;
            _reloadPending = false;

            bool success = false;
            var pinned = new List<ClipEntry>();
            var recent = new List<ClipEntry>();

            try
            {
                var pinnedIds = await Task.Run(() => ReadPinnedGuidSet());
                var localPinIds = _localPins.GetIdSet();
                var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var validIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // First include local persistent history (up to MaxHistory=300, instant!)
                var histSnap = _historyStore.GetSnapshot();
                var htmlImgTimestamps = new List<DateTimeOffset>();
                var localTimestamps = new List<DateTimeOffset>();
                for (int i = 0; i < histSnap.Count; i++)
                {
                    var hr = histSnap[i];
                    var he = BuildEntryFromHistoryRecord(hr);
                    if (he != null)
                    {
                        validIds.Add(he.Id);
                        if (!string.IsNullOrEmpty(he.ContentHash)) seenHashes.Add(he.ContentHash);
                        localTimestamps.Add(he.Timestamp);
                        if (he.IsHtmlImage) htmlImgTimestamps.Add(he.Timestamp);
                        // Pre-resolve thumbnails for top 24 items so card heights match exact aspect ratio (zero gap!)
                        if (i < 24 && he.KindTag == "IMG" && he.Thumbnail == null && !string.IsNullOrEmpty(he.ThumbPath))
                        {
                            ResolveEntryThumbnail(he);
                        }
                        if (localPinIds.Contains(he.Id))
                        {
                            he.IsPinned = true;
                            he.IsLocalPin = true;
                            pinned.Add(he);
                        }
                        else
                        {
                            recent.Add(he);
                        }
                    }
                }

                WinRTHistoryItemsResult res = await AwaitOp<WinRTHistoryItemsResult>(WinRTClipboard.GetHistoryItemsAsync());

                // Transient retry if Windows clipboard service was briefly busy
                if (res == null || res.Status != WinRTHistoryStatus.Success)
                {
                    await Task.Delay(250);
                    res = await AwaitOp<WinRTHistoryItemsResult>(WinRTClipboard.GetHistoryItemsAsync());
                }

                if (res != null && res.Status == WinRTHistoryStatus.Success && res.Items != null)
                {
                    success = true;
                    foreach (var item in res.Items)
                    {
                        validIds.Add(item.Id);
                        bool isNativePin = pinnedIds.Contains(item.Id);
                        bool isLocalPin = !isNativePin && localPinIds.Contains(item.Id);
                        var entry = await BuildEntryAsync(item, isNativePin || isLocalPin);
                        if (entry != null)
                        {
                            entry.IsLocalPin = isLocalPin;
                            if (isNativePin || isLocalPin)
                            {
                                pinned.Add(entry);
                            }
                            else
                            {
                                // Skip WinRT "Nội dung HTML" ghost duplicate when LocalHistoryStore already captured the HTML image (or exact timestamp item)
                                bool isHtmlGhost = (entry.KindTag == "HTML" && string.IsNullOrEmpty(entry.FullText));
                                if (isHtmlGhost)
                                {
                                    bool dupHtmlImg = false;
                                    for (int ti = 0; ti < htmlImgTimestamps.Count; ti++)
                                    {
                                        if (Math.Abs((entry.Timestamp - htmlImgTimestamps[ti]).TotalSeconds) <= 4.0)
                                        {
                                            dupHtmlImg = true;
                                            break;
                                        }
                                    }
                                    if (!dupHtmlImg)
                                    {
                                        for (int ti = 0; ti < localTimestamps.Count; ti++)
                                        {
                                            if (Math.Abs((entry.Timestamp - localTimestamps[ti]).TotalSeconds) <= 2.0)
                                            {
                                                dupHtmlImg = true;
                                                break;
                                            }
                                        }
                                    }
                                    if (dupHtmlImg) continue;
                                }

                                if (string.IsNullOrEmpty(entry.ContentHash) || !seenHashes.Contains(entry.ContentHash))
                                {
                                    if (!string.IsNullOrEmpty(entry.ContentHash)) seenHashes.Add(entry.ContentHash);
                                    recent.Add(entry);
                                }
                            }
                        }
                    }
                }
                else
                {
                    success = (histSnap.Count > 0);
                    Logger.Log("GetHistoryItemsAsync status=" + (res == null ? "null" : res.Status.ToString()));
                }

                // Restore any locally pinned items that rotated out of Windows' recent history
                var localRecords = _localPins.GetSnapshot();
                for (int i = 0; i < localRecords.Count; i++)
                {
                    var rec = localRecords[i];
                    if (validIds.Contains(rec.Id) || pinnedIds.Contains(rec.Id)) continue;
                    validIds.Add(rec.Id);
                    var restored = BuildEntryFromLocalRecord(rec);
                    if (restored != null) pinned.Add(restored);
                }

                // Cap recent list to MaxHistory
                recent.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
                if (recent.Count > _settings.MaxHistory)
                {
                    recent.RemoveRange(_settings.MaxHistory, recent.Count - _settings.MaxHistory);
                }
            }
            catch (Exception ex)
            {
                Logger.Log("LoadItems error: " + ex.Message);
            }

            if (success)
            {
                _pinOrder.ApplySort(pinned);
                recent.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));

                _pinnedItems = pinned;
                _recentItems = recent;
                _panel.SetItems(pinned, recent);
                ReapRetiredThumbnails();
                _miSummary.Text = "Gần đây: " + recent.Count + "/" + _settings.MaxHistory + " · Đã ghim: " + pinned.Count;
                _tray.Text = "Clipboard Pins (" + recent.Count + " gần đây · " + pinned.Count + " ghim) · v" + AppInfo.Version;
                if (userTriggered)
                {
                    _panel.ShowToast("✓ Đã làm mới (" + recent.Count + " gần đây, " + pinned.Count + " ghim)", false);
                }
                Logger.Log("Loaded items: pinned=" + pinned.Count + " recent=" + recent.Count);
            }
            else if (userTriggered)
            {
                _panel.ShowToast("Không đọc được Clipboard lúc này", true);
            }

            InitialLoadComplete = true;
            _isLoading = false;
            if (_reloadPending) ScheduleReload(120);
        }

        private ClipEntry BuildEntryFromHistoryRecord(LocalHistoryRecord rec)
        {
            if (rec == null || string.IsNullOrEmpty(rec.Id)) return null;
            string tp = _historyStore.GetThumbPath(rec.Id);
            string fp = _historyStore.GetFullImagePath(rec.Id);
            string hp = _historyStore.GetHtmlPath(rec.Id);
            Bitmap thumb = null;
            lock (_thumbLock)
            {
                Bitmap existing;
                if (_thumbCache.TryGetValue(rec.Id, out existing) && existing != null)
                {
                    int w, h;
                    if (ClipboardPanelForm.TryGetImageSize(existing, out w, out h))
                    {
                        TouchThumbLruLocked(rec.Id);
                        thumb = existing;
                    }
                    else
                    {
                        _thumbCache.Remove(rec.Id);
                        _thumbLru.Remove(rec.Id);
                    }
                }
            }
            string search = ((rec.FullText ?? "") + " " + (rec.Preview ?? "") + " " + (rec.KindTag ?? "") + " " + (rec.ShortExtSummary ?? "") + " " + (rec.SourceApp ?? "")).ToLowerInvariant();
            return new ClipEntry
            {
                Id = rec.Id,
                ContentHash = rec.ContentHash,
                IsPinned = false,
                FromLocalHistory = true,
                Timestamp = rec.Timestamp,
                KindTag = string.IsNullOrEmpty(rec.KindTag) ? "TEXT" : rec.KindTag,
                ShortExtSummary = rec.ShortExtSummary,
                SourceApp = rec.SourceApp,
                Preview = string.IsNullOrEmpty(rec.Preview) ? MakePreview(rec.FullText) : rec.Preview,
                FullText = rec.FullText ?? "",
                SearchText = search,
                FirstUrl = rec.FirstUrl,
                FilePaths = rec.FilePaths,
                ImageCount = rec.ImageCount,
                IsImageStack = rec.IsImageStack,
                IsHtmlImage = rec.IsHtmlImage,
                HtmlFetchState = rec.HtmlFetchState,
                ThumbPath = File.Exists(tp) ? tp : null,
                FullImagePath = File.Exists(fp) ? fp : null,
                HtmlPath = File.Exists(hp) ? hp : null,
                Thumbnail = thumb
            };
        }

        private HashSet<string> ReadPinnedGuidSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(_pinnedRoot)) return set;
            foreach (var userDir in Directory.GetDirectories(_pinnedRoot))
            {
                foreach (var itemDir in Directory.GetDirectories(userDir))
                {
                    var name = Path.GetFileName(itemDir);
                    if (!string.IsNullOrEmpty(name) && name.StartsWith("{") && name.EndsWith("}"))
                        set.Add(name);
                }
            }
            return set;
        }

        private async Task<ClipEntry> BuildEntryAsync(WinRTHistoryItem item, bool isPinned)
        {
            var entry = new ClipEntry
            {
                Id = item.Id,
                IsPinned = isPinned,
                Timestamp = item.Timestamp,
                RawItem = item,
                KindTag = "ITEM",
                Preview = "(mục clipboard)",
                FullText = "",
                SearchText = ""
            };

            try
            {
                var content = item.Content;
                if (content.Contains(WinRTStandardDataFormats.Text))
                {
                    string text = await AwaitOp<string>(content.GetTextAsync());
                    entry.FullText = text ?? "";
                    string firstUrl;
                    entry.KindTag = ClipClassifier.ClassifyText(entry.FullText, content.Contains(WinRTStandardDataFormats.Html), out firstUrl);
                    entry.FirstUrl = firstUrl;
                    entry.ContentHash = LocalHistoryStore.ComputeHash("TXT:" + entry.FullText);
                    entry.Preview = MakePreview(entry.FullText);
                    entry.SearchText = (entry.FullText + " " + entry.KindTag).ToLowerInvariant();
                }
                else if (content.Contains(WinRTStandardDataFormats.Bitmap))
                {
                    entry.KindTag = "IMG";
                    entry.Preview = "Hình ảnh";
                    entry.SearchText = "hình ảnh image anh bitmap img";
                    entry.Thumbnail = await GetOrLoadThumbnailAsync(item.Id, content);
                }
                else if (content.Contains(WinRTStandardDataFormats.StorageItems))
                {
                    var files = await AwaitOp<IReadOnlyList<WinRTStorageItem>>(content.GetStorageItemsAsync());
                    if (files != null && files.Count > 0)
                    {
                        var paths = files.Select(f => f.Path).ToArray();
                        string kindTag, shortSummary, firstImg;
                        bool isImgStack;
                        int imgCount;
                        ClipClassifier.ClassifyFileList(paths, out kindTag, out shortSummary, out isImgStack, out imgCount, out firstImg);
                        entry.KindTag = kindTag;
                        entry.ShortExtSummary = shortSummary;
                        entry.FilePaths = paths;
                        entry.ImageCount = imgCount;
                        entry.IsImageStack = isImgStack;
                        entry.FullText = string.Join(Environment.NewLine, paths);
                        entry.ContentHash = LocalHistoryStore.ComputeHash("FILES:" + entry.FullText);
                        entry.Preview = isImgStack
                            ? (paths.Length == 1 ? Path.GetFileName(paths[0]) : Path.GetFileName(firstImg ?? paths[0]) + " (+" + (paths.Length - 1) + ")")
                            : (string.Join(", ", files.Take(3).Select(f => f.Name).ToArray()) + (files.Count > 3 ? " (+" + (files.Count - 3) + ")" : ""));
                        entry.SearchText = (entry.FullText + " " + entry.KindTag + " " + (entry.ShortExtSummary ?? "")).ToLowerInvariant();
                        if (isImgStack && !string.IsNullOrEmpty(firstImg))
                        {
                            string eid = entry.Id;
                            string eImg = firstImg;
                            var bgThumbTask = Task.Run(() => GenerateFileThumbAsync(eid, eImg));
                            if (bgThumbTask == null) { }
                        }
                    }
                    else
                    {
                        entry.KindTag = "FILES";
                        entry.Preview = "Tệp đính kèm";
                        entry.SearchText = "file tep";
                    }
                }
                else if (content.Contains(WinRTStandardDataFormats.Html))
                {
                    entry.KindTag = "HTML";
                    entry.Preview = "Nội dung HTML";
                    entry.SearchText = "html";
                }
            }
            catch { }
            return entry;
        }

        private ClipEntry BuildEntryFromLocalRecord(LocalPinRecord rec)
        {
            if (rec == null || string.IsNullOrEmpty(rec.Id)) return null;
            string url = UrlHelper.ExtractFirstUrl(rec.FullText);
            string kind = rec.KindTag ?? "TEXT";
            if (kind != "IMG" && kind != "FILES" && url != null && UrlHelper.IsPureUrl(rec.FullText, url))
                kind = "LINK";

            Bitmap thumb = null;
            if (kind == "IMG")
            {
                bool needPut = false;
                lock (_thumbLock)
                {
                    if (_thumbCache.TryGetValue(rec.Id, out thumb) && thumb != null)
                    {
                        int w, h;
                        if (ClipboardPanelForm.TryGetImageSize(thumb, out w, out h))
                            TouchThumbLruLocked(rec.Id);
                        else
                        {
                            _thumbCache.Remove(rec.Id);
                            _thumbLru.Remove(rec.Id);
                            thumb = null;
                        }
                    }
                }
                if (thumb == null)
                {
                    thumb = _localPins.LoadThumbnail(rec.Id);
                    needPut = (thumb != null);
                }
                if (needPut) PutThumbInCache(rec.Id, thumb);
            }

            return new ClipEntry
            {
                Id = rec.Id,
                IsPinned = true,
                IsLocalPin = true,
                Timestamp = rec.Timestamp,
                KindTag = kind,
                FullText = rec.FullText ?? "",
                Preview = string.IsNullOrEmpty(rec.Preview) ? MakePreview(rec.FullText) : rec.Preview,
                SearchText = (rec.FullText ?? rec.Preview ?? "").ToLowerInvariant(),
                FirstUrl = url,
                Thumbnail = thumb,
                RawItem = null
            };
        }

        private async Task<Bitmap> GetOrLoadThumbnailAsync(string id, Windows.ApplicationModel.DataTransfer.DataPackageView content)
        {
            lock (_thumbLock)
            {
                Bitmap existing;
                if (_thumbCache.TryGetValue(id, out existing) && existing != null)
                {
                    int ew, eh;
                    if (ClipboardPanelForm.TryGetImageSize(existing, out ew, out eh))
                    {
                        TouchThumbLruLocked(id);
                        return existing;
                    }
                    _thumbCache.Remove(id);
                    _thumbLru.Remove(id);
                }
            }

            try
            {
                WinRTRandomAccessStreamRef bmpRef = await AwaitOp<WinRTRandomAccessStreamRef>(content.GetBitmapAsync());
                if (bmpRef == null) return null;
                WinRTRandomAccessStreamContent stream = await AwaitOp<WinRTRandomAccessStreamContent>(bmpRef.OpenReadAsync());
                if (stream == null) return null;

                ulong size = stream.Size;
                if (size == 0 || size > 20 * 1024 * 1024) return null;
                uint uSize = (uint)size;
                byte[] bytes = new byte[uSize];
                using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
                {
                    await AwaitOp<uint>(reader.LoadAsync(uSize));
                    reader.ReadBytes(bytes);
                }

                using (var netStream = new MemoryStream(bytes))
                using (var full = Image.FromStream(netStream))
                {
                    int maxW = 360;
                    int maxH = 140;
                    double ratio = Math.Min((double)maxW / Math.Max(1, full.Width), (double)maxH / Math.Max(1, full.Height));
                    if (ratio > 1.0) ratio = 1.0;
                    int tw = Math.Max(16, (int)Math.Round(full.Width * ratio));
                    int th = Math.Max(16, (int)Math.Round(full.Height * ratio));

                    var thumb = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(thumb))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(full, 0, 0, tw, th);
                    }

                    PutThumbInCache(id, thumb);
                    return thumb;
                }
            }
            catch (Exception ex)
            {
                Logger.Log("Thumbnail load failed: " + ex.Message);
                return null;
            }
        }

        private static string MakePreview(string text)
        {
            if (string.IsNullOrEmpty(text)) return "(trống)";
            var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = normalized.Split('\n');
            var clean = new List<string>();
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                while (line.Contains("  ")) line = line.Replace("  ", " ");
                clean.Add(line);
                if (clean.Count >= 4) break;
            }
            if (clean.Count == 0) return "(chỉ khoảng trắng)";
            string joined = string.Join("\n", clean.ToArray());
            if (joined.Length > 260) joined = joined.Substring(0, 260) + "…";
            return joined;
        }

        // --- Actions ---
        private void OnItemAction(ClipEntry entry, bool copyOnly)
        {
            OnItemActionEx(entry, copyOnly, false);
        }

        private void OnItemActionEx(ClipEntry entry, bool copyOnly, bool forceRawHtml)
        {
            if (entry == null) return;
            IntPtr targetHwnd = _lastTargetHwnd;
            bool wasWinVOpen = _winVOpen;
            if (wasWinVOpen) DisarmWinV("item activated");

            _ignoreClipboardUntilTick = unchecked((uint)Environment.TickCount) + 900;
            bool setOk = false;

            // 1) Optional raw HTML paste (for HTML-origin Google Docs/Canva images)
            if (forceRawHtml && !string.IsNullOrEmpty(entry.HtmlPath) && File.Exists(entry.HtmlPath))
            {
                try
                {
                    string html = File.ReadAllText(entry.HtmlPath, Encoding.UTF8);
                    var dobj = new DataObject();
                    dobj.SetData(DataFormats.Html, html);
                    if (!string.IsNullOrEmpty(entry.FullText)) dobj.SetText(entry.FullText);
                    Clipboard.SetDataObject(dobj, true);
                    setOk = true;
                }
                catch (Exception ex) { Logger.Log("Raw HTML paste error: " + ex.Message); }
            }

            // 2) Full real image (CF_DIB + PNG) so Google Docs / Canva / Screenshots paste ANYWHERE!
            if (!setOk && entry.KindTag == "IMG" && !entry.IsImageStack && !string.IsNullOrEmpty(entry.FullImagePath) && File.Exists(entry.FullImagePath))
            {
                try
                {
                    byte[] pngBytes = File.ReadAllBytes(entry.FullImagePath);
                    using (var ms = new MemoryStream(pngBytes))
                    using (var img = Image.FromStream(ms))
                    using (var bmp = new Bitmap(img))
                    {
                        var dobj = new DataObject();
                        dobj.SetImage(bmp);
                        dobj.SetData("PNG", false, new MemoryStream(pngBytes));
                        Clipboard.SetDataObject(dobj, true);
                        setOk = true;
                    }
                }
                catch (Exception ex) { Logger.Log("Full PNG+DIB paste error: " + ex.Message); }
            }

            // 3) File drop list (preserves all 23 images / mixed PDF+DOCX files!)
            if (!setOk && entry.FilePaths != null && entry.FilePaths.Length > 0)
            {
                try
                {
                    var sc = new StringCollection();
                    for (int i = 0; i < entry.FilePaths.Length; i++)
                    {
                        if (File.Exists(entry.FilePaths[i]) || Directory.Exists(entry.FilePaths[i]))
                            sc.Add(entry.FilePaths[i]);
                    }
                    if (sc.Count > 0)
                    {
                        Clipboard.SetFileDropList(sc);
                        setOk = true;
                    }
                }
                catch (Exception ex) { Logger.Log("SetFileDropList error: " + ex.Message); }
            }

            // 4) WinRT history item fallback
            if (!setOk && entry.RawItem != null)
            {
                try
                {
                    var st = WinRTClipboard.SetHistoryItemAsContent(entry.RawItem);
                    setOk = (st == WinRTSetStatus.Success);
                }
                catch (Exception ex) { Logger.Log("SetHistoryItemAsContent error: " + ex.Message); }
            }

            // 5) Plain text fallback
            if (!setOk && !string.IsNullOrEmpty(entry.FullText))
            {
                try { Clipboard.SetText(entry.FullText); setOk = true; }
                catch (Exception ex) { Logger.Log("Clipboard.SetText fallback error: " + ex.Message); }
            }

            if (copyOnly)
            {
                _panel.ShowToast(setOk ? (forceRawHtml ? "✓ Đã copy HTML gốc" : "✓ Đã copy (không dán)") : "Copy thất bại", !setOk);
                return;
            }

            if (_settings.KeepOpen)
            {
                _panel.ShowToast(setOk ? "✓ Đã dán" : "Dán thất bại", !setOk);
            }
            else
            {
                HideAll("item pasted");
            }

            Task.Run(() =>
            {
                try
                {
                    // ONLY send Esc if native Win+V was actually still open!
                    if (wasWinVOpen)
                    {
                        Native.SendKeyTap(Native.VK_ESCAPE, INJECTED_TAG);
                        Thread.Sleep(45);
                    }

                    // Brief wait for user to release modifiers (e.g. if pasted via quick shortcut)
                    int waitGuard = 0;
                    while (waitGuard++ < 15 && (IsKeyDown(Native.VK_LWIN) || IsKeyDown(Native.VK_RWIN) || IsKeyDown(Native.VK_MENU)))
                    {
                        Thread.Sleep(10);
                    }

                    if (targetHwnd != IntPtr.Zero && Native.IsWindow(targetHwnd) && Native.GetForegroundWindow() != targetHwnd)
                    {
                        Native.SetForegroundWindow(targetHwnd);
                        Thread.Sleep(35);
                    }

                    Native.SendCtrlV(INJECTED_TAG);
                }
                catch (Exception ex) { Logger.Log("Paste error: " + ex.Message); }
            });
        }

        private void OnMovePinTop(ClipEntry entry)
        {
            if (entry == null || !entry.IsPinned) return;
            int idx = _pinnedItems.IndexOf(entry);
            if (idx <= 0)
            {
                _panel.ShowToast("Mục này đang ở đầu danh sách", false);
                return;
            }
            _pinOrder.MoveToTop(entry.Id, _pinnedItems);
            _panel.SetItems(_pinnedItems, _recentItems);
            _panel.ShowToast("↑ Đã đưa lên đầu danh sách ghim", false);
            Logger.Log("Pin moved to top: " + entry.Id);
        }

        private void OnMovePinBottom(ClipEntry entry)
        {
            if (entry == null || !entry.IsPinned) return;
            int idx = _pinnedItems.IndexOf(entry);
            if (idx < 0 || idx >= _pinnedItems.Count - 1)
            {
                _panel.ShowToast("Mục này đang ở cuối danh sách", false);
                return;
            }
            _pinOrder.MoveToBottom(entry.Id, _pinnedItems);
            _panel.SetItems(_pinnedItems, _recentItems);
            _panel.ShowToast("↓ Đã đưa xuống cuối danh sách ghim", false);
            Logger.Log("Pin moved to bottom: " + entry.Id);
        }

        private void OnTogglePin(ClipEntry entry)
        {
            if (entry == null) return;

            if (entry.IsPinned && !entry.IsLocalPin)
            {
                OnMovePinTop(entry);
                return;
            }

            if (!entry.IsPinned)
            {
                byte[] thumbBytes = null;
                Bitmap pinThumb = (entry.KindTag == "IMG") ? (entry.Thumbnail ?? ResolveEntryThumbnail(entry)) : null;
                int ptw, pth;
                if (pinThumb != null && ClipboardPanelForm.TryGetImageSize(pinThumb, out ptw, out pth))
                {
                    try
                    {
                        using (var ms = new MemoryStream())
                        {
                            pinThumb.Save(ms, ImageFormat.Png);
                            thumbBytes = ms.ToArray();
                        }
                    }
                    catch { thumbBytes = null; }
                }

                entry.IsPinned = true;
                entry.IsLocalPin = true;
                _recentItems.Remove(entry);
                if (!_pinnedItems.Contains(entry)) _pinnedItems.Add(entry);
                _pinOrder.ApplySort(_pinnedItems);
                _localPins.Upsert(entry, thumbBytes);

                _panel.SetItems(_pinnedItems, _recentItems);
                _miSummary.Text = "Đã ghim: " + _pinnedItems.Count + " · Gần đây: " + _recentItems.Count;
                _tray.Text = "Clipboard Pins (" + _pinnedItems.Count + " ghim) · v" + AppInfo.Version;
                _panel.ShowToast("✓ Đã ghim vào bảng Pin", false);
                Logger.Log("Local pin added: " + entry.Id);
            }
            else
            {
                entry.IsPinned = false;
                entry.IsLocalPin = false;
                _pinnedItems.Remove(entry);
                _pinOrder.Remove(entry.Id);
                if (entry.RawItem != null && !_recentItems.Contains(entry))
                {
                    _recentItems.Add(entry);
                    _recentItems.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
                }
                _localPins.Remove(entry.Id);

                _panel.SetItems(_pinnedItems, _recentItems);
                _miSummary.Text = "Đã ghim: " + _pinnedItems.Count + " · Gần đây: " + _recentItems.Count;
                _tray.Text = "Clipboard Pins (" + _pinnedItems.Count + " ghim) · v" + AppInfo.Version;
                _panel.ShowToast("✓ Đã bỏ ghim", false);
                Logger.Log("Local pin removed: " + entry.Id);
            }
        }

        private void OnOpenUrl(ClipEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.FirstUrl)) return;
            string err;
            bool ok = UrlHelper.OpenUrl(entry.FirstUrl, out err);
            if (!ok)
            {
                Logger.Log("OpenUrl failed: " + (err ?? "unknown"));
                _panel.ShowToast("Không mở được liên kết: " + (err ?? "lỗi"), true);
                return;
            }
            Logger.Log("Opened URL: " + UrlHelper.ShortenForTooltip(entry.FirstUrl, 80));
            if (_settings.KeepOpen)
            {
                _panel.ShowToast("✓ Đã mở liên kết", false);
            }
            else
            {
                HideAll("url opened");
            }
        }

        private void OnShowFullPreview(ClipEntry entry)
        {
            if (entry == null) return;
            _panel.OpenFullPreview(
                entry,
                (copyOnly) => OnItemActionEx(entry, copyOnly, false),
                () => OnItemActionEx(entry, true, true),
                () => OnOpenUrl(entry),
                () => OnTogglePin(entry));
        }

        private void ExitApp()
        {
            HideAll("exit");
            Dispose(true);
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _winVMonitorTimer.Stop();
                _winVMonitorTimer.Dispose();
                _topMostTimer.Stop();
                _topMostTimer.Dispose();
                _fullscreenTimer.Stop();
                _fullscreenTimer.Dispose();
                _reloadDebounce.Stop();
                _reloadDebounce.Dispose();

                if (_pinWatcher != null)
                {
                    _pinWatcher.EnableRaisingEvents = false;
                    _pinWatcher.Dispose();
                    _pinWatcher = null;
                }
                if (_clipboardListenerAdded)
                {
                    try { Native.RemoveClipboardFormatListener(_panel.Handle); } catch { }
                    _clipboardListenerAdded = false;
                }
                if (_kbHook != IntPtr.Zero)
                {
                    Native.UnhookWindowsHookEx(_kbHook);
                    _kbHook = IntPtr.Zero;
                }
                if (_mouseHook != IntPtr.Zero)
                {
                    Native.UnhookWindowsHookEx(_mouseHook);
                    _mouseHook = IntPtr.Zero;
                }
                if (_winEventHook != IntPtr.Zero)
                {
                    Native.UnhookWinEvent(_winEventHook);
                    _winEventHook = IntPtr.Zero;
                }

                _tray.Visible = false;
                _tray.Dispose();
                _edgeTrigger.Dispose();
                _panel.Dispose();

                lock (_thumbLock)
                {
                    var disposed = new HashSet<Bitmap>(new RefBitmapComparer());
                    foreach (var kv in _thumbCache)
                    {
                        if (kv.Value != null && disposed.Add(kv.Value))
                        {
                            try { kv.Value.Dispose(); } catch { }
                        }
                    }
                    _thumbCache.Clear();
                    _thumbLru.Clear();
                    for (int i = 0; i < _retiredThumbs.Count; i++)
                    {
                        var rb = _retiredThumbs[i];
                        if (rb != null && disposed.Add(rb))
                        {
                            try { rb.Dispose(); } catch { }
                        }
                    }
                    _retiredThumbs.Clear();
                }
            }
            base.Dispose(disposing);
        }

        private static Icon CreateTrayIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var bg = new SolidBrush(Color.FromArgb(255, 0, 120, 212)))
                    g.FillEllipse(bg, 2, 2, 28, 28);
                using (var pen = new Pen(Color.White, 2.4f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawRectangle(pen, 10, 10, 12, 14);
                    g.DrawLine(pen, 13, 8, 19, 8);
                    g.DrawLine(pen, 13, 15, 19, 15);
                    g.DrawLine(pen, 13, 19, 17, 19);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    sealed class ClipboardPanelForm : Form
    {
        public const int WM_OPEN_FROM_WINV_P = 0x8000 + 201;
        public const int WM_OPEN_PARALLEL = 0x8000 + 202;
        public const int WM_TOGGLE_STANDALONE = 0x8000 + 203;
        public const int WM_HIDE_SIGNAL = 0x8000 + 204;
        public const int WM_WHEEL_SCROLL = 0x8000 + 205;
        public const int WM_NAV_KEY = 0x8000 + 206;
        public const int WM_FG_CHANGED = 0x8000 + 207;
        public const int WM_WINV_DISARM = 0x8000 + 208;
        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_SETTINGCHANGE = 0x001A;

        public event Action OpenFromWinVPSignal;
        public event Action OpenParallelSignal;
        public event Action ToggleStandaloneSignal;
        public event Action HideSignal;
        public event Action<int> WheelScrollSignal;
        public event Action<int> NavKeySignal;
        public event Action<IntPtr> ForegroundChangedSignal;
        public event Action<string> KeyWinVDisarmSignal;
        public event Action<int, int> PositionChanged;
        public event Action<ClipEntry> RequestPreviewSignal;
        public event Action ClipboardUpdatedSignal;
        public Func<ClipEntry, Bitmap> ResolveThumbnail;

        private readonly AppSettings _settings;
        private readonly Action<ClipEntry, bool> _onItemAction;
        private readonly Action<ClipEntry> _onTogglePin;
        private readonly Action<ClipEntry> _onMovePinTop;
        private readonly Action<ClipEntry> _onMovePinBottom;
        private readonly Action<ClipEntry> _onOpenUrl;
        private readonly Action _onToggleMode;
        private readonly Action _onToggleKeepOpen;
        private readonly Action _onRefresh;
        private readonly Action _onResetPos;
        private readonly Action _onClose;

        private FluentTheme _theme = FluentTheme.ReadSystemTheme();
        private float _scale = 1f;

        private List<ClipEntry> _pinnedItems = new List<ClipEntry>();
        private List<ClipEntry> _recentItems = new List<ClipEntry>();
        private List<CardLayout> _layouts = new List<CardLayout>();
        private PanelTab _activeTab = PanelTab.Recent;
        private string _searchQuery = "";
        private int _scrollOffset;
        private int _totalContentH;
        private int _hoverIndex = -1;
        private int _selectedIndex = -1;
        private string _hoverControl = ""; // mode, keep, refresh, close, tab_pin, tab_recent, search_clear, card_copy_i, card_more_i
        private bool _draggingThumb;
        private int _dragThumbStartY;
        private int _dragThumbStartScroll;
        private bool _draggingWindow;
        private DrawingPoint _dragWinOffset;
        private bool _hoverThumb;

        // Layout metrics (DIP-scaled)
        private int _headerH;
        private int _tabBarH;
        private int _searchBarH;
        private int _footerH;
        private Rectangle _rcModeBtn, _rcKeepBtn, _rcRefreshBtn, _rcCloseBtn;
        private Rectangle _rcTabPinned, _rcTabRecent;
        private Rectangle _rcSearchBox, _rcSearchClear;
        private int _viewportTop;
        private int _viewportBottom;

        // Search input (native TextBox for full Vietnamese IME support!)
        private readonly TextBox _searchBox;
        private bool _searchFocused;
        private bool _allowActivateOnce;

        // Toast
        private string _toastText = "";
        private bool _toastIsError;
        private readonly System.Windows.Forms.Timer _toastTimer;

        // Preview dialog
        private Form _previewForm;

        // Context menu
        private readonly ContextMenuStrip _cardMenu;
        private readonly ToolStripMenuItem _miMenuRawHtml;
        private readonly ToolStripMenuItem _miMenuOpenUrl;
        private readonly ToolStripMenuItem _miMenuMoveTop;
        private readonly ToolStripMenuItem _miMenuMoveBottom;
        private readonly ToolStripMenuItem _miMenuPin;
        private ClipEntry _menuEntry;

        // Tooltip for header icon buttons
        private readonly ToolTip _toolTip;
        private string _lastTipKey = "";

        // Fonts
        private Font _titleFont;
        private Font _pillFont;
        private Font _iconFont;
        private Font _tabFont;
        private Font _searchFont;
        private Font _textFont;
        private Font _metaFont;
        private Font _badgeFont;
        private Font _footerFont;
        private string _loadedFontFamily = "";
        private float _loadedFontScale;

        struct CardLayout
        {
            public Rectangle Rect; // relative to viewport content (y=0 at top of scroll content)
            public ClipEntry Entry;
        }

        public FluentTheme Theme { get { return _theme; } }
        public int ScrollOffset { get { return _scrollOffset; } }
        public int SelectedIndex { get { return _selectedIndex; } }
        public int VisibleItemCount { get { return _layouts.Count; } }
        public bool IsSearchFocused { get { return _searchFocused; } }
        public string SearchQuery { get { return _searchQuery; } }
        public int MaxScroll
        {
            get
            {
                int viewH = Math.Max(1, _viewportBottom - _viewportTop);
                return Math.Max(0, _totalContentH - viewH);
            }
        }

        protected override bool ShowWithoutActivation { get { return !_allowActivateOnce; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        public ClipboardPanelForm(
            AppSettings settings,
            Action<ClipEntry, bool> onItemAction,
            Action<ClipEntry> onTogglePin,
            Action<ClipEntry> onMovePinTop,
            Action<ClipEntry> onMovePinBottom,
            Action<ClipEntry> onOpenUrl,
            Action onToggleMode,
            Action onToggleKeepOpen,
            Action onRefresh,
            Action onResetPos,
            Action onClose)
        {
            _settings = settings;
            _activeTab = (settings != null) ? settings.DefaultTab : PanelTab.Recent;
            _onItemAction = onItemAction;
            _onTogglePin = onTogglePin;
            _onMovePinTop = onMovePinTop;
            _onMovePinBottom = onMovePinBottom;
            _onOpenUrl = onOpenUrl;
            _onToggleMode = onToggleMode;
            _onToggleKeepOpen = onToggleKeepOpen;
            _onRefresh = onRefresh;
            _onResetPos = onResetPos;
            _onClose = onClose;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Text = AppInfo.DisplayName + " v" + AppInfo.Version;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = _theme.Surface;

            _searchBox = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = _theme.SearchBg,
                ForeColor = _theme.TextPrimary,
                Visible = false
            };
            _searchBox.TextChanged += (s, e) =>
            {
                _searchQuery = _searchBox.Text ?? "";
                _scrollOffset = 0;
                _selectedIndex = -1;
                RebuildLayout();
                Invalidate();
            };
            _searchBox.GotFocus += (s, e) => { _searchFocused = true; Invalidate(); };
            _searchBox.LostFocus += (s, e) =>
            {
                _searchFocused = false;
                if (string.IsNullOrEmpty(_searchBox.Text)) _searchBox.Visible = false;
                Invalidate();
            };
            _searchBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Down) { e.SuppressKeyPress = true; MoveSelection(1); }
                else if (e.KeyCode == Keys.Up) { e.SuppressKeyPress = true; MoveSelection(-1); }
                else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ActivateSelected(); }
                else if (e.KeyCode == Keys.Tab) { e.SuppressKeyPress = true; ToggleTab(); }
            };
            Controls.Add(_searchBox);

            _cardMenu = new ContextMenuStrip();
            _miMenuRawHtml = new ToolStripMenuItem("Dán định dạng gốc (HTML)", null, (s, e) =>
            {
                if (_menuEntry != null)
                {
                    var h = RequestPreviewSignal;
                    // Copy raw HTML via OnOpenUrl? No - use a direct event fallback below
                    var ah = RawHtmlActionSignal;
                    if (ah != null) ah(_menuEntry);
                    else if (h != null) h(_menuEntry);
                }
            });
            _miMenuOpenUrl = new ToolStripMenuItem("Mở liên kết (URL)", null, (s, e) => { if (_menuEntry != null) _onOpenUrl(_menuEntry); });
            _miMenuMoveTop = new ToolStripMenuItem("↑ Đưa lên đầu danh sách ghim", null, (s, e) => { if (_menuEntry != null) _onMovePinTop(_menuEntry); });
            _miMenuMoveBottom = new ToolStripMenuItem("↓ Đưa xuống cuối danh sách ghim", null, (s, e) => { if (_menuEntry != null) _onMovePinBottom(_menuEntry); });
            _miMenuPin = new ToolStripMenuItem("Ghim mục này", null, (s, e) => { if (_menuEntry != null) _onTogglePin(_menuEntry); });
            _cardMenu.Items.Add(new ToolStripMenuItem("Dán ngay", null, (s, e) => { if (_menuEntry != null) _onItemAction(_menuEntry, false); }));
            _cardMenu.Items.Add(new ToolStripMenuItem("Chỉ copy (không dán)", null, (s, e) => { if (_menuEntry != null) _onItemAction(_menuEntry, true); }));
            _cardMenu.Items.Add(_miMenuRawHtml);
            _cardMenu.Items.Add(_miMenuOpenUrl);
            _cardMenu.Items.Add(_miMenuMoveTop);
            _cardMenu.Items.Add(_miMenuMoveBottom);
            _cardMenu.Items.Add(_miMenuPin);
            _cardMenu.Items.Add(new ToolStripMenuItem("Xem toàn bộ nội dung", null, (s, e) =>
            {
                if (_menuEntry != null)
                {
                    var h = RequestPreviewSignal;
                    if (h != null) h(_menuEntry);
                }
            }));
            _cardMenu.Opening += (s, e) =>
            {
                bool hasRawHtml = _menuEntry != null && !string.IsNullOrEmpty(_menuEntry.HtmlPath) && File.Exists(_menuEntry.HtmlPath);
                _miMenuRawHtml.Visible = hasRawHtml;
                bool hasUrl = _menuEntry != null && !string.IsNullOrEmpty(_menuEntry.FirstUrl);
                _miMenuOpenUrl.Visible = hasUrl;
                int pIdx = (_menuEntry != null && _menuEntry.IsPinned) ? _pinnedItems.IndexOf(_menuEntry) : -1;
                _miMenuMoveTop.Visible = pIdx > 0;
                _miMenuMoveBottom.Visible = pIdx >= 0 && pIdx < _pinnedItems.Count - 1;
                if (_menuEntry == null)
                {
                    _miMenuPin.Visible = false;
                }
                else if (!_menuEntry.IsPinned)
                {
                    _miMenuPin.Visible = true;
                    _miMenuPin.Enabled = true;
                    _miMenuPin.Text = "Ghim mục này";
                }
                else if (_menuEntry.IsLocalPin)
                {
                    _miMenuPin.Visible = true;
                    _miMenuPin.Enabled = true;
                    _miMenuPin.Text = "Bỏ ghim mục này";
                }
                else
                {
                    _miMenuPin.Visible = true;
                    _miMenuPin.Enabled = false;
                    _miMenuPin.Text = "Ghim từ Win+V gốc";
                }
            };

            _toastTimer = new System.Windows.Forms.Timer { Interval = 1800 };
            _toastTimer.Tick += (s, e) => { _toastTimer.Stop(); _toastText = ""; Invalidate(); };

            _toolTip = new ToolTip { InitialDelay = 350, ReshowDelay = 120, AutoPopDelay = 5000 };

            InitFonts();

            MouseMove += OnCanvasMouseMove;
            MouseLeave += OnCanvasMouseLeave;
            MouseDown += OnCanvasMouseDown;
            MouseUp += OnCanvasMouseUp;
        }

        private int S(double dip) { return (int)Math.Round(dip * _scale); }

        private void InitFonts()
        {
            string family = PickUiFont();
            if (_searchFont != null && string.Equals(_loadedFontFamily, family, StringComparison.OrdinalIgnoreCase) && Math.Abs(_loadedFontScale - _scale) < 0.001f)
            {
                return;
            }
            _loadedFontFamily = family;
            _loadedFontScale = _scale;

            Font newTitle = new Font(family, 12f, FontStyle.Bold);
            Font newPill = new Font(family, 7.5f, FontStyle.Bold);
            Font newIcon = new Font("Segoe UI Symbol", 10f, FontStyle.Regular);
            Font newTab = new Font(family, 9.5f, FontStyle.Bold);
            Font newSearch = new Font(family, 9.25f, FontStyle.Regular);
            Font newText = new Font(family, 9.5f, FontStyle.Regular);
            Font newMeta = new Font(family, 7.75f, FontStyle.Regular);
            Font newBadge = new Font(family, 8f, FontStyle.Bold);
            Font newFooter = new Font(family, 7.75f, FontStyle.Regular);

            Font oldTitle = _titleFont;
            Font oldPill = _pillFont;
            Font oldIcon = _iconFont;
            Font oldTab = _tabFont;
            Font oldSearch = _searchFont;
            Font oldText = _textFont;
            Font oldMeta = _metaFont;
            Font oldBadge = _badgeFont;
            Font oldFooter = _footerFont;

            _titleFont = newTitle;
            _pillFont = newPill;
            _iconFont = newIcon;
            _tabFont = newTab;
            _searchFont = newSearch;
            _textFont = newText;
            _metaFont = newMeta;
            _badgeFont = newBadge;
            _footerFont = newFooter;
            if (_searchBox != null && !_searchBox.IsDisposed)
            {
                _searchBox.Font = Control.DefaultFont;
                _searchBox.Font = _searchFont;
            }

            if (oldTitle != null) oldTitle.Dispose();
            if (oldPill != null) oldPill.Dispose();
            if (oldIcon != null) oldIcon.Dispose();
            if (oldTab != null) oldTab.Dispose();
            if (oldSearch != null) oldSearch.Dispose();
            if (oldText != null) oldText.Dispose();
            if (oldMeta != null) oldMeta.Dispose();
            if (oldBadge != null) oldBadge.Dispose();
            if (oldFooter != null) oldFooter.Dispose();
        }

        private static string PickUiFont()
        {
            try
            {
                using (var fc = new InstalledFontCollection())
                {
                    foreach (var f in fc.Families)
                    {
                        if (string.Equals(f.Name, "Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase))
                            return "Segoe UI Variable Text";
                    }
                }
            }
            catch { }
            return "Segoe UI";
        }

        private void DisposeFonts()
        {
            if (_titleFont != null) _titleFont.Dispose();
            if (_pillFont != null) _pillFont.Dispose();
            if (_iconFont != null) _iconFont.Dispose();
            if (_tabFont != null) _tabFont.Dispose();
            if (_searchFont != null) _searchFont.Dispose();
            if (_textFont != null) _textFont.Dispose();
            if (_metaFont != null) _metaFont.Dispose();
            if (_badgeFont != null) _badgeFont.Dispose();
            if (_footerFont != null) _footerFont.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyThemeAndDpi();
        }

        public void RefreshThemeIfChanged()
        {
            var fresh = FluentTheme.ReadSystemTheme();
            if (fresh.IsDark != _theme.IsDark)
            {
                _theme = fresh;
                ApplyThemeChrome();
                Invalidate();
            }
        }

        public void ApplyThemeAndDpi()
        {
            uint dpi = IsHandleCreated ? Native.GetWindowDpi(Handle) : 96u;
            _scale = Math.Max(1f, dpi / 96f);
            _theme = FluentTheme.ReadSystemTheme();
            InitFonts();

            int w = S(364);
            int h = S(492);
            var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
            if (h > scr.Height - S(36)) h = Math.Max(S(320), scr.Height - S(36));
            Size = new DrawingSize(w, h);

            ComputeChromeRects();
            ApplyThemeChrome();
            RebuildLayout();
            Invalidate();
        }

        private void ApplyThemeChrome()
        {
            BackColor = _theme.Surface;
            _searchBox.BackColor = _theme.SearchBg;
            _searchBox.ForeColor = _theme.TextPrimary;
            if (!IsHandleCreated) return;
            try
            {
                int pref = 2; // DWMWCP_ROUND
                Native.DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
                int dark = _theme.IsDark ? 1 : 0;
                Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
                int borderColor = (_theme.OuterBorder.B << 16) | (_theme.OuterBorder.G << 8) | _theme.OuterBorder.R;
                Native.DwmSetWindowAttribute(Handle, 34, ref borderColor, sizeof(int));
            }
            catch { }
        }

        private void ComputeChromeRects()
        {
            _headerH = S(44);
            _tabBarH = S(38);
            _searchBarH = S(40);
            _footerH = S(28);

            int btnSize = S(28);
            int btnGap = S(4);
            int rightX = Width - S(10);
            int btnY = (_headerH - btnSize) / 2;

            _rcCloseBtn = new Rectangle(rightX - btnSize, btnY, btnSize, btnSize);
            rightX = _rcCloseBtn.Left - btnGap;
            _rcRefreshBtn = new Rectangle(rightX - btnSize, btnY, btnSize, btnSize);
            rightX = _rcRefreshBtn.Left - btnGap;
            _rcKeepBtn = new Rectangle(rightX - btnSize, btnY, btnSize, btnSize);
            rightX = _rcKeepBtn.Left - btnGap;
            _rcModeBtn = new Rectangle(rightX - btnSize, btnY, btnSize, btnSize);

            int tabPad = S(12);
            int halfW = (Width - tabPad * 2) / 2;
            _rcTabPinned = new Rectangle(tabPad, _headerH, halfW, _tabBarH);
            _rcTabRecent = new Rectangle(_rcTabPinned.Right, _headerH, Width - tabPad - _rcTabPinned.Right, _tabBarH);

            int sy = _headerH + _tabBarH + S(6);
            int sh = S(28);
            _rcSearchBox = new Rectangle(S(12), sy, Width - S(24), sh);
            _rcSearchClear = new Rectangle(_rcSearchBox.Right - S(24), sy, S(24), sh);

            int tbX = _rcSearchBox.Left + S(28);
            int tbW = Math.Max(S(60), _rcSearchBox.Width - S(56));
            int tbH = Math.Max(S(16), _searchFont.Height);
            _searchBox.Location = new DrawingPoint(tbX, sy + (sh - tbH) / 2);
            _searchBox.Size = new DrawingSize(tbW, tbH);

            _viewportTop = _headerH + _tabBarH + _searchBarH;
            _viewportBottom = Height - _footerH - S(2);
        }

        public static bool TryGetImageSize(Image img, out int w, out int h)
        {
            w = 0;
            h = 0;
            if (img == null) return false;
            try
            {
                w = img.Width;
                h = img.Height;
                return w > 0 && h > 0;
            }
            catch
            {
                return false;
            }
        }

        public void CollectActiveThumbnails(HashSet<Bitmap> target)
        {
            if (target == null) return;
            for (int i = 0; i < _pinnedItems.Count; i++)
            {
                if (_pinnedItems[i] != null && _pinnedItems[i].Thumbnail != null)
                    target.Add(_pinnedItems[i].Thumbnail);
            }
            for (int i = 0; i < _recentItems.Count; i++)
            {
                if (_recentItems[i] != null && _recentItems[i].Thumbnail != null)
                    target.Add(_recentItems[i].Thumbnail);
            }
            for (int i = 0; i < _layouts.Count; i++)
            {
                if (_layouts[i].Entry != null && _layouts[i].Entry.Thumbnail != null)
                    target.Add(_layouts[i].Entry.Thumbnail);
            }
        }

        public void SetItems(List<ClipEntry> pinned, List<ClipEntry> recent)
        {
            int prevScroll = _scrollOffset;
            _pinnedItems = pinned ?? new List<ClipEntry>();
            _recentItems = recent ?? new List<ClipEntry>();
            RebuildLayout();
            _scrollOffset = prevScroll; // Preserve user's scroll position across background refreshes!
            ClampScroll();
            if (_selectedIndex >= _layouts.Count) _selectedIndex = _layouts.Count - 1;
            Invalidate();
        }

        public void SetTab(PanelTab tab)
        {
            if (_activeTab == tab) return;
            _activeTab = tab;
            _scrollOffset = 0;
            _hoverIndex = -1;
            _selectedIndex = -1;
            RebuildLayout();
            Invalidate();
        }

        public void ToggleTab()
        {
            SetTab(_activeTab == PanelTab.Pinned ? PanelTab.Recent : PanelTab.Pinned);
        }

        public void SetSearchQueryForTest(string query)
        {
            _searchQuery = query ?? "";
            _searchBox.Text = _searchQuery;
            _searchBox.Visible = !string.IsNullOrEmpty(_searchQuery);
            _scrollOffset = 0;
            _selectedIndex = -1;
            RebuildLayout();
            Invalidate();
        }

        public void ClearSearchAndBlur()
        {
            _searchQuery = "";
            _searchBox.Text = "";
            _searchBox.Visible = false;
            _searchFocused = false;
            RebuildLayout();
            Invalidate();
        }

        public void FocusSearch()
        {
            _allowActivateOnce = true;
            _searchBox.Visible = true;
            Native.SetForegroundWindow(Handle);
            _searchBox.Focus();
            _searchBox.SelectionStart = _searchBox.Text.Length;
            _searchFocused = true;
            _allowActivateOnce = false;
            Invalidate();
        }

        public void BlurSearch()
        {
            if (!_searchFocused) return;
            _searchFocused = false;
            if (string.IsNullOrEmpty(_searchBox.Text)) _searchBox.Visible = false;
            ActiveControl = null;
            Invalidate();
        }

        public void UpdateSettingsVisuals()
        {
            Invalidate();
        }

        public void ShowToast(string text, bool isError)
        {
            _toastText = text ?? "";
            _toastIsError = isError;
            _toastTimer.Stop();
            _toastTimer.Start();
            Invalidate();
        }

        public void ResetForShow()
        {
            _hoverIndex = -1;
            _hoverControl = "";
            _selectedIndex = -1;
            _draggingThumb = false;
            _draggingWindow = false;
        }

        public void ShowNoActivateAt(int x, int y)
        {
            Visible = true;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Invalidate();
        }

        public void RaiseTopMost()
        {
            if (!Visible) return;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        public void HideFast()
        {
            _draggingThumb = false;
            _draggingWindow = false;
            _hoverIndex = -1;
            _hoverControl = "";
            _searchFocused = false;
            if (_previewForm != null && !_previewForm.IsDisposed) _previewForm.Close();
            Native.ShowWindow(Handle, Native.SW_HIDE);
            Visible = false;
        }

        public bool IsPreviewWindow(IntPtr hwnd)
        {
            return _previewForm != null && !_previewForm.IsDisposed && _previewForm.Handle == hwnd;
        }

        public bool IsPointInPreview(DrawingPoint screenPt)
        {
            return _previewForm != null && !_previewForm.IsDisposed && _previewForm.Visible && _previewForm.Bounds.Contains(screenPt);
        }

        public event Action<ClipEntry> RawHtmlActionSignal;
        public PanelTab ActiveTab { get { return _activeTab; } }

        public void OpenFullPreview(ClipEntry entry, Action<bool> onAction, Action onCopyRawHtml, Action onOpenUrl, Action onTogglePin)
        {
            if (_previewForm != null && !_previewForm.IsDisposed) _previewForm.Close();

            bool isMultiFile = (entry.FilePaths != null && entry.FilePaths.Length > 1);
            string titleKind = isMultiFile
                ? (entry.IsImageStack ? (entry.FilePaths.Length + " ảnh") : (entry.FilePaths.Length + " tệp"))
                : (entry.IsPinned ? "đã ghim" : "gần đây");

            var f = new Form
            {
                Text = "Xem toàn bộ — " + titleKind + " (" + (entry.KindTag ?? "ITEM") + ")",
                StartPosition = FormStartPosition.Manual,
                FormBorderStyle = FormBorderStyle.SizableToolWindow,
                TopMost = true,
                BackColor = _theme.Surface,
                ForeColor = _theme.TextPrimary,
                AutoScaleMode = AutoScaleMode.Dpi,
                Size = new DrawingSize(S(480), S(410))
            };
            var scr = Screen.FromRectangle(Bounds).WorkingArea;
            int px = Left - f.Width - S(8);
            if (px < scr.Left) px = Right + S(8);
            if (px + f.Width > scr.Right) px = Math.Max(scr.Left, scr.Right - f.Width - S(16));
            int py = Math.Max(scr.Top + S(16), Math.Min(Top, scr.Bottom - f.Height - S(16)));
            f.Location = new DrawingPoint(px, py);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Padding = new Padding(S(10)) };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            Bitmap fullPreviewBmp = null;
            if (entry.KindTag == "IMG" && !entry.IsImageStack && !string.IsNullOrEmpty(entry.FullImagePath) && File.Exists(entry.FullImagePath))
            {
                try
                {
                    byte[] raw = File.ReadAllBytes(entry.FullImagePath);
                    using (var ms = new MemoryStream(raw))
                    using (var tmp = Image.FromStream(ms))
                        fullPreviewBmp = new Bitmap(tmp);
                }
                catch { fullPreviewBmp = null; }
            }
            Image previewImg = fullPreviewBmp;
            if (previewImg == null)
            {
                Image srcImg = entry.Thumbnail ?? (ResolveThumbnail != null ? ResolveThumbnail(entry) : null);
                int sw, sh;
                if (TryGetImageSize(srcImg, out sw, out sh))
                {
                    try
                    {
                        fullPreviewBmp = new Bitmap(srcImg);
                        previewImg = fullPreviewBmp;
                    }
                    catch { fullPreviewBmp = null; previewImg = null; }
                }
            }

            if (isMultiFile && entry.IsImageStack && previewImg != null)
            {
                var split = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
                split.RowStyles.Add(new RowStyle(SizeType.Percent, 58f));
                split.RowStyles.Add(new RowStyle(SizeType.Percent, 42f));
                var pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = previewImg, BackColor = _theme.Card };
                var listText = new StringBuilder();
                listText.AppendLine("Danh sách " + entry.FilePaths.Length + " tệp trong stack:");
                for (int i = 0; i < entry.FilePaths.Length; i++)
                    listText.AppendLine((i + 1) + ". " + entry.FilePaths[i]);
                var tb = new TextBox
                {
                    Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                    WordWrap = false, BorderStyle = BorderStyle.FixedSingle, BackColor = _theme.Card, ForeColor = _theme.TextPrimary,
                    Font = _metaFont, Text = listText.ToString()
                };
                split.Controls.Add(pic, 0, 0);
                split.Controls.Add(tb, 0, 1);
                layout.Controls.Add(split, 0, 0);
            }
            else if (entry.KindTag == "IMG" && previewImg != null)
            {
                var pic = new PictureBox
                {
                    Dock = DockStyle.Fill,
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Image = previewImg,
                    BackColor = _theme.Card
                };
                layout.Controls.Add(pic, 0, 0);
            }
            else
            {
                var tb = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    WordWrap = !isMultiFile,
                    BorderStyle = BorderStyle.FixedSingle,
                    BackColor = _theme.Card,
                    ForeColor = _theme.TextPrimary,
                    Font = _textFont,
                    Text = isMultiFile ? string.Join(Environment.NewLine, entry.FilePaths) : (entry.FullText ?? entry.Preview)
                };
                layout.Controls.Add(tb, 0, 0);
            }

            if (fullPreviewBmp != null)
            {
                Bitmap captured = fullPreviewBmp;
                f.FormClosed += (s, e) => { try { captured.Dispose(); } catch { } };
            }

            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Padding = new Padding(0, S(8), 0, 0)
            };
            var btnPaste = new Button { Text = "Dán ngay", AutoSize = true, BackColor = _theme.Accent, ForeColor = _theme.IsDark ? Color.Black : Color.White, FlatStyle = FlatStyle.Flat };
            btnPaste.FlatAppearance.BorderSize = 0;
            btnPaste.Click += (s, e) => { f.Close(); onAction(false); };
            var btnCopy = new Button { Text = "Chỉ copy", AutoSize = true, BackColor = _theme.Card, ForeColor = _theme.TextPrimary, FlatStyle = FlatStyle.Flat };
            btnCopy.FlatAppearance.BorderColor = _theme.CardBorder;
            btnCopy.Click += (s, e) => { onAction(true); f.Close(); };
            bar.Controls.Add(btnPaste);
            bar.Controls.Add(btnCopy);
            if (!string.IsNullOrEmpty(entry.HtmlPath) && File.Exists(entry.HtmlPath) && onCopyRawHtml != null)
            {
                var btnHtml = new Button { Text = "Copy HTML gốc", AutoSize = true, BackColor = _theme.Card, ForeColor = _theme.TextPrimary, FlatStyle = FlatStyle.Flat };
                btnHtml.FlatAppearance.BorderColor = _theme.CardBorder;
                btnHtml.Click += (s, e) => { onCopyRawHtml(); f.Close(); };
                bar.Controls.Add(btnHtml);
            }
            if (!string.IsNullOrEmpty(entry.FirstUrl) && onOpenUrl != null)
            {
                var btnUrl = new Button { Text = "Mở liên kết", AutoSize = true, BackColor = _theme.Card, ForeColor = _theme.Accent, FlatStyle = FlatStyle.Flat };
                btnUrl.FlatAppearance.BorderColor = _theme.Accent;
                btnUrl.Click += (s, e) => { f.Close(); onOpenUrl(); };
                bar.Controls.Add(btnUrl);
            }
            if ((!entry.IsPinned || entry.IsLocalPin) && onTogglePin != null)
            {
                var btnPin = new Button { Text = entry.IsPinned ? "Bỏ ghim" : "Ghim", AutoSize = true, BackColor = _theme.Card, ForeColor = _theme.TextPrimary, FlatStyle = FlatStyle.Flat };
                btnPin.FlatAppearance.BorderColor = _theme.CardBorder;
                btnPin.Click += (s, e) => { f.Close(); onTogglePin(); };
                bar.Controls.Add(btnPin);
            }
            var btnClose = new Button { Text = "Đóng", AutoSize = true, BackColor = _theme.Card, ForeColor = _theme.TextMuted, FlatStyle = FlatStyle.Flat };
            btnClose.FlatAppearance.BorderColor = _theme.CardBorder;
            btnClose.Click += (s, e) => f.Close();
            bar.Controls.Add(btnClose);
            layout.Controls.Add(bar, 0, 1);

            f.Controls.Add(layout);
            f.KeyPreview = true;
            f.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
            _previewForm = f;
            f.Show(this);
        }

        private List<ClipEntry> GetFilteredSource()
        {
            var src = (_activeTab == PanelTab.Pinned) ? _pinnedItems : _recentItems;
            if (string.IsNullOrWhiteSpace(_searchQuery)) return src;
            string q = _searchQuery.Trim().ToLowerInvariant();
            return src.Where(e =>
                (e.SearchText != null && e.SearchText.IndexOf(q, StringComparison.Ordinal) >= 0) ||
                (e.Preview != null && e.Preview.ToLowerInvariant().IndexOf(q, StringComparison.Ordinal) >= 0)
            ).ToList();
        }

        private void RebuildLayout()
        {
            var items = GetFilteredSource();
            var list = new List<CardLayout>(items.Count);

            int padX = S(12);
            int sbReserve = S(10);
            int cardW = Math.Max(S(180), Width - padX * 2 - sbReserve);
            int innerPadX = S(12);
            int innerPadY = S(9);
            int leftStripAndBadge = S(28);
            int textW = Math.Max(S(100), cardW - innerPadX * 2 - leftStripAndBadge);
            int y = S(6);

            using (var g = CreateGraphics())
            {
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                int maxTextH = (int)Math.Ceiling(_textFont.GetHeight(g) * 3.15);
                int metaH = Math.Max((int)Math.Ceiling(_metaFont.GetHeight(g)) + S(4), S(20));

                foreach (var entry in items)
                {
                    int bodyH;
                    bool hasImgVisual = (entry.KindTag == "IMG") && (entry.Thumbnail != null || !string.IsNullOrEmpty(entry.ThumbPath));
                    if (hasImgVisual)
                    {
                        int tw = 0, th = 0;
                        bool hasValidThumb = TryGetImageSize(entry.Thumbnail, out tw, out th);
                        if (!hasValidThumb && entry.Thumbnail != null)
                        {
                            entry.Thumbnail = null;
                            if (ResolveThumbnail != null)
                            {
                                var reloaded = ResolveThumbnail(entry);
                                hasValidThumb = TryGetImageSize(reloaded, out tw, out th);
                            }
                        }
                        if (hasValidThumb)
                        {
                            int maxImgH = S(92);
                            int maxImgW = textW;
                            double ratio = Math.Min((double)maxImgW / Math.Max(1, tw),
                                                    (double)maxImgH / Math.Max(1, th));
                            if (ratio > 1.0) ratio = 1.0;
                            bodyH = Math.Max(S(48), (int)Math.Round(th * ratio));
                        }
                        else
                        {
                            bodyH = S(82);
                        }
                        if (entry.IsImageStack && entry.FilePaths != null && entry.FilePaths.Length > 1)
                            bodyH += S(6);
                    }
                    else
                    {
                        var measured = TextRenderer.MeasureText(g, entry.Preview, _textFont,
                            new DrawingSize(textW, maxTextH),
                            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        bodyH = Math.Min(maxTextH, Math.Max((int)Math.Ceiling(_textFont.GetHeight(g)), measured.Height));
                    }

                    int cardH = innerPadY * 2 + bodyH + S(6) + metaH;
                    list.Add(new CardLayout
                    {
                        Rect = new Rectangle(padX, y, cardW, cardH),
                        Entry = entry
                    });
                    y += cardH + S(7);
                }
            }

            _layouts = list;
            _totalContentH = y + S(4);
            ClampScroll();
        }

        public void ScrollByDelta(int wheelDelta)
        {
            int step = Math.Max(S(28), (int)Math.Round(S(64) * (Math.Abs(wheelDelta) / 120.0)));
            int dir = wheelDelta > 0 ? -1 : 1;
            _scrollOffset += dir * step;
            ClampScroll();
            UpdateHoverFromCursor();
            Invalidate();
        }

        private void ClampScroll()
        {
            int max = MaxScroll;
            if (_scrollOffset < 0) _scrollOffset = 0;
            if (_scrollOffset > max) _scrollOffset = max;
        }

        public void MoveSelection(int delta)
        {
            if (_layouts.Count == 0) return;
            if (_selectedIndex < 0) _selectedIndex = (delta > 0) ? 0 : _layouts.Count - 1;
            else _selectedIndex = Math.Max(0, Math.Min(_layouts.Count - 1, _selectedIndex + delta));

            EnsureSelectedVisible();
            Invalidate();
        }

        private void EnsureSelectedVisible()
        {
            if (_selectedIndex < 0 || _selectedIndex >= _layouts.Count) return;
            var r = _layouts[_selectedIndex].Rect;
            int viewH = Math.Max(1, _viewportBottom - _viewportTop);
            if (r.Top < _scrollOffset) _scrollOffset = Math.Max(0, r.Top - S(4));
            else if (r.Bottom > _scrollOffset + viewH) _scrollOffset = r.Bottom - viewH + S(6);
            ClampScroll();
        }

        public void ActivateSelected()
        {
            int idx = _selectedIndex >= 0 ? _selectedIndex : (_layouts.Count > 0 ? 0 : -1);
            ActivateIndex(idx);
        }

        public void ActivateIndex(int idx)
        {
            if (idx >= 0 && idx < _layouts.Count)
            {
                _onItemAction(_layouts[idx].Entry, false);
            }
        }

        private Rectangle GetScrollbarThumbRect()
        {
            int max = MaxScroll;
            if (max <= 0) return Rectangle.Empty;
            int trackTop = _viewportTop + S(4);
            int viewH = Math.Max(1, _viewportBottom - _viewportTop);
            int trackH = Math.Max(S(36), viewH - S(8));
            int thumbH = Math.Max(S(28), (int)Math.Round((double)trackH * viewH / Math.Max(1, _totalContentH)));
            int thumbY = trackTop + (int)Math.Round((double)(trackH - thumbH) * _scrollOffset / max);
            int thumbW = _hoverThumb || _draggingThumb ? S(6) : S(4);
            return new Rectangle(Width - S(5) - thumbW, thumbY, thumbW, thumbH);
        }

        private void GetCardActionRects(Rectangle drawnCard, bool hasUrl, out Rectangle urlRc, out Rectangle pinRc, out Rectangle copyRc, out Rectangle moreRc)
        {
            int btnH = S(20);
            int iconW = S(22);
            int copyW = S(38);
            int gap = S(4);
            int y = drawnCard.Bottom - S(7) - btnH;
            pinRc = new Rectangle(drawnCard.Right - S(8) - iconW, y, iconW, btnH);
            urlRc = hasUrl ? new Rectangle(pinRc.Left - gap - iconW, y, iconW, btnH) : Rectangle.Empty;
            int leftAnchor = hasUrl ? urlRc.Left : pinRc.Left;
            moreRc = new Rectangle(leftAnchor - gap - iconW, y, iconW, btnH);
            copyRc = new Rectangle(moreRc.Left - gap - copyW, y, copyW, btnH);
        }

        public bool TestActionRectsNoOverlap(out string detail)
        {
            int cw = Math.Max(S(180), Width - S(12) * 2 - S(10));
            var sampleCard = new Rectangle(S(12), S(100), cw, S(64));
            Rectangle urlRc, pinRc, copyRc, moreRc;
            GetCardActionRects(sampleCard, true, out urlRc, out pinRc, out copyRc, out moreRc);
            bool inside = sampleCard.Contains(urlRc) && sampleCard.Contains(pinRc) && sampleCard.Contains(copyRc) && sampleCard.Contains(moreRc);
            bool nonOverlap = !urlRc.IntersectsWith(pinRc) && !urlRc.IntersectsWith(moreRc) && !urlRc.IntersectsWith(copyRc)
                && !pinRc.IntersectsWith(moreRc) && !pinRc.IntersectsWith(copyRc) && !moreRc.IntersectsWith(copyRc);
            // Ensure room left of copyRc for kind tag + timestamp (approx 110 DIP from textX=card.Left+40)
            int minLeft = sampleCard.Left + S(148);
            bool fitsWithMeta = copyRc.Left >= minLeft;
            detail = "cw=" + cw + ",copyL=" + copyRc.Left + ",minL=" + minLeft + ",inside=" + inside + ",noOv=" + nonOverlap;
            return inside && nonOverlap && fitsWithMeta;
        }

        private void UpdateHoverFromCursor()
        {
            if (!IsHandleCreated || !Visible) return;
            var pt = PointToClient(Cursor.Position);
            HitTestHover(pt);
        }

        private int HitTestCard(DrawingPoint pt)
        {
            if (pt.Y < _viewportTop || pt.Y > _viewportBottom) return -1;
            int cy = pt.Y - _viewportTop + _scrollOffset;
            for (int i = 0; i < _layouts.Count; i++)
            {
                var r = _layouts[i].Rect;
                if (pt.X >= r.Left && pt.X <= r.Right && cy >= r.Top && cy <= r.Bottom)
                    return i;
            }
            return -1;
        }

        private void HitTestHover(DrawingPoint pt)
        {
            string ctrl = "";
            int idx = -1;
            bool thumbHover = false;

            if (_rcCloseBtn.Contains(pt)) ctrl = "close";
            else if (_rcRefreshBtn.Contains(pt)) ctrl = "refresh";
            else if (_rcKeepBtn.Contains(pt)) ctrl = "keep";
            else if (_rcModeBtn.Contains(pt)) ctrl = "mode";
            else if (_rcTabPinned.Contains(pt)) ctrl = "tab_pin";
            else if (_rcTabRecent.Contains(pt)) ctrl = "tab_recent";
            else if (!string.IsNullOrEmpty(_searchQuery) && _rcSearchClear.Contains(pt)) ctrl = "search_clear";
            else if (_rcSearchBox.Contains(pt)) ctrl = "search_box";
            else
            {
                var thumb = GetScrollbarThumbRect();
                if (!thumb.IsEmpty && pt.X >= Width - S(14) && pt.Y >= _viewportTop && pt.Y <= _viewportBottom)
                {
                    thumbHover = true;
                }
                else
                {
                    idx = HitTestCard(pt);
                    if (idx >= 0)
                    {
                        var lay = _layouts[idx];
                        var r = lay.Rect;
                        var drawn = new Rectangle(r.Left, _viewportTop + r.Top - _scrollOffset, r.Width, r.Height);
                        bool hasUrl = !string.IsNullOrEmpty(lay.Entry.FirstUrl);
                        Rectangle urlRc, pinRc, copyRc, moreRc;
                        GetCardActionRects(drawn, hasUrl, out urlRc, out pinRc, out copyRc, out moreRc);
                        bool canMoveTop = (_activeTab == PanelTab.Pinned) && (_pinnedItems.IndexOf(lay.Entry) > 0);
                        bool showPin = (_activeTab == PanelTab.Recent) || canMoveTop || lay.Entry.IsLocalPin;
                        if (showPin && pinRc.Contains(pt)) ctrl = "card_pin_" + idx;
                        else if (hasUrl && urlRc.Contains(pt)) ctrl = "card_url_" + idx;
                        else if (moreRc.Contains(pt)) ctrl = "card_more_" + idx;
                        else if (copyRc.Contains(pt)) ctrl = "card_copy_" + idx;
                    }
                }
            }

            if (ctrl != _hoverControl || idx != _hoverIndex || thumbHover != _hoverThumb)
            {
                _hoverControl = ctrl;
                _hoverIndex = idx;
                _hoverThumb = thumbHover;
                if (ctrl == "search_box") Cursor = Cursors.IBeam;
                else if (ctrl.Length > 0 || idx >= 0) Cursor = Cursors.Hand;
                else Cursor = Cursors.Default;
                UpdateToolTip(ctrl);
                Invalidate();
            }
        }

        private void UpdateToolTip(string ctrl)
        {
            if (ctrl == _lastTipKey) return;
            _lastTipKey = ctrl;
            string tip = "";
            if (ctrl == "mode") tip = "Chuyển chế độ: Win+V → P / Song song";
            else if (ctrl == "keep") tip = _settings.KeepOpen ? "Đang giữ mở sau khi dán (bấm để tắt)" : "Tự ẩn sau khi dán (bấm để giữ mở)";
            else if (ctrl == "refresh") tip = "Làm mới danh sách Clipboard";
            else if (ctrl == "close") tip = "Đóng (Esc)";
            else if (ctrl == "search_clear") tip = "Xóa tìm kiếm";
            else if (ctrl.StartsWith("card_url_"))
            {
                int i;
                if (int.TryParse(ctrl.Substring(9), out i) && i >= 0 && i < _layouts.Count && !string.IsNullOrEmpty(_layouts[i].Entry.FirstUrl))
                    tip = "Mở liên kết: " + UrlHelper.ShortenForTooltip(_layouts[i].Entry.FirstUrl, 72);
            }
            else if (ctrl.StartsWith("card_pin_"))
            {
                int i;
                if (int.TryParse(ctrl.Substring(9), out i) && i >= 0 && i < _layouts.Count)
                {
                    var en = _layouts[i].Entry;
                    if (!en.IsPinned) tip = "Ghim mục này vào tab Đã ghim";
                    else if (_pinnedItems.IndexOf(en) > 0) tip = "Đưa lên đầu danh sách ghim (chuột phải để đổi chỗ / bỏ ghim)";
                    else if (en.IsLocalPin) tip = "Đang ở đầu · Bấm để bỏ ghim";
                    else tip = "Ghim từ Win+V gốc";
                }
            }
            else if (ctrl.StartsWith("card_copy_")) tip = "Chỉ copy (không dán)";
            else if (ctrl.StartsWith("card_more_")) tip = "Xem toàn bộ nội dung";
            if (tip.Length == 0) _toolTip.SetToolTip(this, null);
            else _toolTip.SetToolTip(this, tip);
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingWindow)
            {
                var screen = Cursor.Position;
                Location = new DrawingPoint(screen.X - _dragWinOffset.X, screen.Y - _dragWinOffset.Y);
                return;
            }
            if (_draggingThumb)
            {
                int max = MaxScroll;
                if (max > 0)
                {
                    int viewH = Math.Max(1, _viewportBottom - _viewportTop);
                    int trackH = Math.Max(S(36), viewH - S(8));
                    int thumbH = Math.Max(S(28), (int)Math.Round((double)trackH * viewH / Math.Max(1, _totalContentH)));
                    int dy = e.Y - _dragThumbStartY;
                    _scrollOffset = _dragThumbStartScroll + (int)Math.Round((double)dy * max / Math.Max(1, trackH - thumbH));
                    ClampScroll();
                    Invalidate();
                }
                return;
            }
            HitTestHover(e.Location);
        }

        private void OnCanvasMouseLeave(object sender, EventArgs e)
        {
            if (!_draggingThumb && !_draggingWindow && (_hoverIndex != -1 || _hoverControl.Length > 0 || _hoverThumb))
            {
                _hoverIndex = -1;
                _hoverControl = "";
                _hoverThumb = false;
                Invalidate();
            }
        }

        private void OnCanvasMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                int rIdx = HitTestCard(e.Location);
                if (rIdx >= 0 && rIdx < _layouts.Count)
                {
                    _menuEntry = _layouts[rIdx].Entry;
                    _cardMenu.Show(this, e.Location);
                }
                else if (e.Y < _headerH)
                {
                    _onResetPos();
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            if (_rcCloseBtn.Contains(e.Location)) { _onClose(); return; }
            if (_rcRefreshBtn.Contains(e.Location)) { _onRefresh(); return; }
            if (_rcKeepBtn.Contains(e.Location)) { _onToggleKeepOpen(); return; }
            if (_rcModeBtn.Contains(e.Location)) { _onToggleMode(); return; }
            if (_rcTabPinned.Contains(e.Location)) { SetTab(PanelTab.Pinned); return; }
            if (_rcTabRecent.Contains(e.Location)) { SetTab(PanelTab.Recent); return; }

            if (!string.IsNullOrEmpty(_searchQuery) && _rcSearchClear.Contains(e.Location))
            {
                ClearSearchAndBlur();
                return;
            }
            if (_rcSearchBox.Contains(e.Location))
            {
                FocusSearch();
                return;
            }

            // Clicking outside search blurs search cleanly
            if (_searchFocused) BlurSearch();

            // Drag header to reposition window
            if (e.Y < _headerH)
            {
                _draggingWindow = true;
                var screen = Cursor.Position;
                _dragWinOffset = new DrawingPoint(screen.X - Left, screen.Y - Top);
                return;
            }

            // Scrollbar thumb/track
            var thumb = GetScrollbarThumbRect();
            if (!thumb.IsEmpty && e.X >= Width - S(14) && e.Y >= _viewportTop && e.Y <= _viewportBottom)
            {
                if (e.Y >= thumb.Top && e.Y <= thumb.Bottom)
                {
                    _draggingThumb = true;
                    _dragThumbStartY = e.Y;
                    _dragThumbStartScroll = _scrollOffset;
                }
                else
                {
                    int viewH = Math.Max(1, _viewportBottom - _viewportTop);
                    double ratio = Math.Max(0, Math.Min(1, (double)(e.Y - _viewportTop) / viewH));
                    _scrollOffset = (int)Math.Round(ratio * MaxScroll);
                    ClampScroll();
                    Invalidate();
                }
                return;
            }

            // Card buttons / card click
            int idx = HitTestCard(e.Location);
            if (idx >= 0 && idx < _layouts.Count)
            {
                var lay = _layouts[idx];
                var r = lay.Rect;
                var drawn = new Rectangle(r.Left, _viewportTop + r.Top - _scrollOffset, r.Width, r.Height);
                bool hasUrl = !string.IsNullOrEmpty(lay.Entry.FirstUrl);
                Rectangle urlRc, pinRc, copyRc, moreRc;
                GetCardActionRects(drawn, hasUrl, out urlRc, out pinRc, out copyRc, out moreRc);
                bool canMoveTop = (_activeTab == PanelTab.Pinned) && (_pinnedItems.IndexOf(lay.Entry) > 0);
                bool showPin = (_activeTab == PanelTab.Recent) || canMoveTop || lay.Entry.IsLocalPin;
                if (showPin && pinRc.Contains(e.Location))
                {
                    if (canMoveTop) _onMovePinTop(lay.Entry);
                    else _onTogglePin(lay.Entry);
                    return;
                }
                if (hasUrl && urlRc.Contains(e.Location))
                {
                    _onOpenUrl(lay.Entry);
                    return;
                }
                if (moreRc.Contains(e.Location))
                {
                    var h = RequestPreviewSignal;
                    if (h != null) h(lay.Entry);
                    return;
                }
                if (copyRc.Contains(e.Location))
                {
                    _onItemAction(lay.Entry, true);
                    return;
                }
                _onItemAction(lay.Entry, false);
            }
        }

        private void OnCanvasMouseUp(object sender, MouseEventArgs e)
        {
            if (_draggingWindow)
            {
                _draggingWindow = false;
                var h = PositionChanged;
                if (h != null) h(Left, Top);
            }
            _draggingThumb = false;
        }

        // --- Rendering ---
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            g.Clear(_theme.Surface);

            // Header bar
            using (var hbr = new SolidBrush(_theme.HeaderBg))
                g.FillRectangle(hbr, 0, 0, Width, _headerH);

            int padX = S(14);
            var titleRc = new Rectangle(padX, 0, S(104), _headerH);
            TextRenderer.DrawText(g, "Clipboard", _titleFont, titleRc, _theme.TextPrimary,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);

            // Small mode badge pill right next to title
            string badgeText = _settings.FormatHotkey();
            var badgeSize = TextRenderer.MeasureText(g, badgeText, _pillFont);
            int pillW = badgeSize.Width + S(10);
            int pillH = S(18);
            int pillX = S(108);
            int pillY = (_headerH - pillH) / 2 + S(1);
            if (pillX + pillW < _rcModeBtn.Left - S(4))
            {
                var pillRc = new Rectangle(pillX, pillY, pillW, pillH);
                using (var pth = RoundedRect(pillRc, S(9)))
                using (var pbr = new SolidBrush(_theme.AccentSoft))
                    g.FillPath(pbr, pth);
                TextRenderer.DrawText(g, badgeText, _pillFont, pillRc, _theme.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            // Header buttons (crisp vector icons, zero font-fallback/tofu risk)
            DrawHeaderButton(g, _rcModeBtn, "mode", _hoverControl == "mode", _settings.Mode == TriggerMode.ParallelWithWinV, false);
            DrawHeaderButton(g, _rcKeepBtn, "keep", _hoverControl == "keep", _settings.KeepOpen, false);
            DrawHeaderButton(g, _rcRefreshBtn, "refresh", _hoverControl == "refresh", false, false);
            DrawHeaderButton(g, _rcCloseBtn, "close", _hoverControl == "close", false, true);

            // Tab bar
            DrawTab(g, _rcTabPinned, "📌 Đã ghim (" + _pinnedItems.Count + ")", _activeTab == PanelTab.Pinned, _hoverControl == "tab_pin");
            DrawTab(g, _rcTabRecent, "🕒 Gần đây (" + _recentItems.Count + ")", _activeTab == PanelTab.Recent, _hoverControl == "tab_recent");

            using (var div = new Pen(_theme.Divider, Math.Max(1f, _scale)))
                g.DrawLine(div, 0, _headerH + _tabBarH - 1, Width, _headerH + _tabBarH - 1);

            // Search box
            using (var spath = RoundedRect(_rcSearchBox, S(5)))
            using (var sbr = new SolidBrush(_theme.SearchBg))
            using (var spen = new Pen(_searchFocused ? _theme.Accent : _theme.SearchBorder, Math.Max(1f, _scale)))
            {
                g.FillPath(sbr, spath);
                g.DrawPath(spen, spath);
            }
            if (_searchFocused)
            {
                using (var apen = new Pen(_theme.Accent, Math.Max(2f, 2f * _scale)))
                    g.DrawLine(apen, _rcSearchBox.Left + S(4), _rcSearchBox.Bottom - 1, _rcSearchBox.Right - S(4), _rcSearchBox.Bottom - 1);
            }

            // Vector magnifying glass icon
            using (var sp = new Pen(_theme.TextMuted, Math.Max(1.3f, 1.3f * _scale)))
            {
                sp.StartCap = LineCap.Round;
                sp.EndCap = LineCap.Round;
                int gsz = S(9);
                int gx = _rcSearchBox.Left + S(10);
                int gy = _rcSearchBox.Top + (_rcSearchBox.Height - gsz) / 2 - S(1);
                g.DrawEllipse(sp, gx, gy, gsz, gsz);
                g.DrawLine(sp, gx + gsz - S(1), gy + gsz - S(1), gx + gsz + S(3), gy + gsz + S(3));
            }

            if (!_searchBox.Visible && string.IsNullOrEmpty(_searchQuery))
            {
                TextRenderer.DrawText(g, "Tìm nhanh... (gõ hoặc /)", _searchFont,
                    new Rectangle(_rcSearchBox.Left + S(28), _rcSearchBox.Top, _rcSearchBox.Width - S(48), _rcSearchBox.Height),
                    _theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            if (!string.IsNullOrEmpty(_searchQuery))
            {
                if (_hoverControl == "search_clear")
                {
                    using (var cp = RoundedRect(new Rectangle(_rcSearchClear.Left + S(2), _rcSearchClear.Top + S(4), _rcSearchClear.Width - S(4), _rcSearchClear.Height - S(8)), S(4)))
                    using (var cb = new SolidBrush(_theme.CardHover))
                        g.FillPath(cb, cp);
                }
                TextRenderer.DrawText(g, "✕", _metaFont, _rcSearchClear, _theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            // Cards viewport
            var clipRect = new Rectangle(0, _viewportTop, Width, Math.Max(1, _viewportBottom - _viewportTop));
            g.SetClip(clipRect);

            if (_layouts.Count == 0)
            {
                string emptyMsg = !string.IsNullOrWhiteSpace(_searchQuery)
                    ? "Không tìm thấy mục nào khớp \"" + _searchQuery + "\""
                    : (_activeTab == PanelTab.Pinned
                        ? "Chưa có mục ghim nào.\nMở Win + V rồi bấm biểu tượng Ghim để thêm."
                        : "Không có mục lịch sử gần đây nào.");
                TextRenderer.DrawText(g, emptyMsg, _textFont,
                    new Rectangle(S(24), _viewportTop + S(36), Width - S(48), S(100)),
                    _theme.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            else
            {
                int innerPadX = S(12);
                int innerPadY = S(9);
                int badgeW = S(22);
                int radius = S(8);

                for (int i = 0; i < _layouts.Count; i++)
                {
                    var lay = _layouts[i];
                    int drawY = _viewportTop + lay.Rect.Top - _scrollOffset;
                    int drawH = lay.Rect.Height;
                    if (drawY + drawH < _viewportTop) continue;
                    if (drawY > _viewportBottom) break;

                    var r = new Rectangle(lay.Rect.Left, drawY, lay.Rect.Width, drawH);
                    bool isHover = (i == _hoverIndex);
                    bool isSel = (i == _selectedIndex);
                    Color cardBg = isHover ? _theme.CardHover : _theme.Card;
                    Color borderCol = isSel ? _theme.Accent : (isHover ? _theme.CardBorderHover : _theme.CardBorder);

                    using (var path = RoundedRect(r, radius))
                    using (var br = new SolidBrush(cardBg))
                    using (var pen = new Pen(borderCol, isSel ? Math.Max(1.5f, 1.5f * _scale) : Math.Max(1f, _scale)))
                    {
                        g.FillPath(br, path);
                        g.DrawPath(pen, path);
                    }

                    // Subtle Win11 left accent pill for pinned cards
                    if (lay.Entry.IsPinned)
                    {
                        var stripRc = new Rectangle(r.Left + S(4), r.Top + S(10), Math.Max(2, S(3)), Math.Max(S(14), r.Height - S(20)));
                        using (var sp = RoundedRect(stripRc, S(2)))
                        using (var sbr = new SolidBrush(isSel || isHover ? _theme.Accent : Color.FromArgb(150, _theme.Accent.R, _theme.Accent.G, _theme.Accent.B)))
                            g.FillPath(sbr, sp);
                    }

                    // Index badge (1-9 highlighted for quick hotkey paste)
                    string idxLabel = (i + 1).ToString();
                    var badgeRc = new Rectangle(r.Left + innerPadX, r.Top + innerPadY, S(18), S(18));
                    if (i < 9)
                    {
                        using (var bp = RoundedRect(badgeRc, S(4)))
                        using (var bbr = new SolidBrush(isHover || isSel ? _theme.AccentSoft : _theme.ChipBg))
                            g.FillPath(bbr, bp);
                    }
                    TextRenderer.DrawText(g, idxLabel, _badgeFont, badgeRc,
                        i < 9 ? _theme.Accent : _theme.TextMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                    // Content area
                    int textX = r.Left + innerPadX + S(28);
                    int textW = r.Width - innerPadX * 2 - S(28);
                    int metaH = Math.Max((int)Math.Ceiling(_metaFont.GetHeight(g)) + S(4), S(20));
                    int bodyMaxH = Math.Max(S(18), r.Height - innerPadY * 2 - metaH - S(4));

                    Bitmap entryThumb = lay.Entry.Thumbnail;
                    int tw = 0, th = 0;
                    bool validThumb = TryGetImageSize(entryThumb, out tw, out th);
                    if (!validThumb)
                    {
                        if (entryThumb != null)
                        {
                            lay.Entry.Thumbnail = null;
                            entryThumb = null;
                        }
                        if (lay.Entry.KindTag == "IMG" && !string.IsNullOrEmpty(lay.Entry.ThumbPath) && ResolveThumbnail != null)
                        {
                            entryThumb = ResolveThumbnail(lay.Entry);
                            validThumb = TryGetImageSize(entryThumb, out tw, out th);
                        }
                    }

                    bool isMultiStack = (lay.Entry.FilePaths != null && lay.Entry.FilePaths.Length > 1);
                    bool drewImage = false;
                    if (lay.Entry.KindTag == "IMG" && validThumb)
                    {
                        int stackReserve = (isMultiStack && lay.Entry.IsImageStack) ? S(6) : 0;
                        int availW = Math.Max(S(24), textW - stackReserve);
                        int availH = Math.Max(S(24), bodyMaxH - stackReserve);
                        double ratio = Math.Min((double)availW / Math.Max(1, tw),
                                                (double)availH / Math.Max(1, th));
                        if (ratio > 1.0) ratio = 1.0;
                        int iw = Math.Max(S(24), (int)Math.Round(tw * ratio));
                        int ih = Math.Max(S(24), (int)Math.Round(th * ratio));
                        var imgRc = new Rectangle(textX, r.Top + innerPadY, iw, ih);

                        // Stacked paper edges for multi-image copy (e.g. 23 images in folder)
                        if (isMultiStack && lay.Entry.IsImageStack)
                        {
                            var back2 = new Rectangle(imgRc.X + S(6), imgRc.Y + S(6), imgRc.Width, imgRc.Height);
                            var back1 = new Rectangle(imgRc.X + S(3), imgRc.Y + S(3), imgRc.Width, imgRc.Height);
                            using (var b2 = new SolidBrush(_theme.ChipBg))
                            using (var bp = new Pen(_theme.CardBorder, 1f))
                            {
                                g.FillRectangle(b2, back2);
                                g.DrawRectangle(bp, back2);
                                g.FillRectangle(b2, back1);
                                g.DrawRectangle(bp, back1);
                            }
                        }

                        try
                        {
                            g.DrawImage(entryThumb, imgRc);
                            drewImage = true;
                            using (var ipen = new Pen(_theme.CardBorder, 1f))
                                g.DrawRectangle(ipen, imgRc);
                        }
                        catch (Exception dex)
                        {
                            lay.Entry.Thumbnail = null;
                            Logger.Log("DrawImage skipped id=" + lay.Entry.Id + ": " + dex.Message);
                        }

                        // Floating count badge on top-right of image stack
                        if (drewImage && isMultiStack && lay.Entry.IsImageStack)
                        {
                            string countLabel = (lay.Entry.ImageCount == lay.Entry.FilePaths.Length)
                                ? (lay.Entry.FilePaths.Length + " ảnh")
                                : (lay.Entry.FilePaths.Length + " tệp (" + lay.Entry.ImageCount + " ảnh)");
                            var cSize = TextRenderer.MeasureText(g, countLabel, _pillFont);
                            int cw = cSize.Width + S(10);
                            int ch = S(18);
                            var cRc = new Rectangle(Math.Max(imgRc.Left + S(2), imgRc.Right - cw - S(4)), imgRc.Top + S(4), cw, ch);
                            using (var cpth = RoundedRect(cRc, S(9)))
                            using (var cbg = new SolidBrush(Color.FromArgb(215, 20, 20, 24)))
                            using (var cbd = new Pen(Color.FromArgb(140, 255, 255, 255), 1f))
                            {
                                g.FillPath(cbg, cpth);
                                g.DrawPath(cbd, cpth);
                            }
                            TextRenderer.DrawText(g, countLabel, _pillFont, cRc, Color.White,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        }
                    }
                    if (!drewImage)
                    {
                        TextRenderer.DrawText(g, lay.Entry.Preview, _textFont,
                            new Rectangle(textX, r.Top + innerPadY, textW, bodyMaxH),
                            _theme.TextPrimary,
                            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }

                    // Bottom meta row (colored type badge + optional mixed/stack pill + time + source app)
                    int btnY = r.Bottom - S(7) - S(20);
                    int tagH = S(16);
                    int metaY = btnY + (S(20) - tagH) / 2;
                    Color tagBg, tagFg;
                    ClipClassifier.GetBadgeColors(lay.Entry.KindTag, _theme, out tagBg, out tagFg);
                    string badgeTextCard = string.IsNullOrEmpty(lay.Entry.KindTag) ? "ITEM" : lay.Entry.KindTag;
                    var tagSize = TextRenderer.MeasureText(g, badgeTextCard, _pillFont);
                    int tagW = tagSize.Width + S(8);
                    var tagRc = new Rectangle(textX, metaY, tagW, tagH);
                    using (var tp = RoundedRect(tagRc, S(4)))
                    using (var tbr = new SolidBrush(tagBg))
                        g.FillPath(tbr, tp);
                    TextRenderer.DrawText(g, badgeTextCard, _pillFont, tagRc, tagFg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                    int metaX = tagRc.Right + S(5);
                    if (!string.IsNullOrEmpty(lay.Entry.ShortExtSummary))
                    {
                        var exSize = TextRenderer.MeasureText(g, lay.Entry.ShortExtSummary, _pillFont);
                        int exW = Math.Min(S(98), exSize.Width + S(8));
                        var exRc = new Rectangle(metaX, metaY, exW, tagH);
                        using (var ep = RoundedRect(exRc, S(4)))
                        using (var ebr = new SolidBrush(_theme.ChipBg))
                            g.FillPath(ebr, ep);
                        TextRenderer.DrawText(g, lay.Entry.ShortExtSummary, _pillFont, exRc, _theme.TextMuted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        metaX = exRc.Right + S(5);
                    }
                    else if (isMultiStack && !lay.Entry.IsImageStack)
                    {
                        string ft = lay.Entry.FilePaths.Length + " tệp";
                        var ftSize = TextRenderer.MeasureText(g, ft, _pillFont);
                        var ftRc = new Rectangle(metaX, metaY, ftSize.Width + S(6), tagH);
                        using (var fp = RoundedRect(ftRc, S(4)))
                        using (var fbr = new SolidBrush(_theme.ChipBg))
                            g.FillPath(fbr, fp);
                        TextRenderer.DrawText(g, ft, _pillFont, ftRc, _theme.TextMuted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        metaX = ftRc.Right + S(5);
                    }

                    // Action buttons (fixed positions: [Copy] [⋯] [↗ URL] [Pin])
                    bool hasUrl = !string.IsNullOrEmpty(lay.Entry.FirstUrl);
                    Rectangle urlRc, pinRc, copyRc, moreRc;
                    GetCardActionRects(r, hasUrl, out urlRc, out pinRc, out copyRc, out moreRc);

                    int metaRightLimit = (isHover || isSel) ? (copyRc.Left - S(4)) : (hasUrl ? urlRc.Left - S(4) : pinRc.Left - S(4));
                    string metaStr = lay.Entry.Timestamp.ToLocalTime().ToString("HH:mm");
                    if (!string.IsNullOrEmpty(lay.Entry.SourceApp))
                        metaStr = metaStr + " · " + lay.Entry.SourceApp;
                    int metaAvailW = Math.Max(S(20), metaRightLimit - metaX);
                    TextRenderer.DrawText(g, metaStr, _metaFont,
                        new Rectangle(metaX, metaY, metaAvailW, tagH),
                        _theme.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    if (isHover || isSel)
                    {
                        bool chov = (_hoverControl == "card_copy_" + i);
                        bool mhov = (_hoverControl == "card_more_" + i);

                        using (var cp = RoundedRect(copyRc, S(4)))
                        using (var cbr = new SolidBrush(chov ? _theme.AccentSoft : _theme.ChipBg))
                            g.FillPath(cbr, cp);
                        TextRenderer.DrawText(g, "Copy", _pillFont, copyRc, chov ? _theme.Accent : _theme.TextPrimary,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                        using (var mp = RoundedRect(moreRc, S(4)))
                        using (var mbr = new SolidBrush(mhov ? _theme.AccentSoft : _theme.ChipBg))
                            g.FillPath(mbr, mp);
                        TextRenderer.DrawText(g, "⋯", _pillFont, moreRc, mhov ? _theme.Accent : _theme.TextPrimary,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    }

                    // Open URL button: always subtly visible on cards containing a URL
                    if (hasUrl)
                    {
                        bool uhov = (_hoverControl == "card_url_" + i);
                        using (var up = RoundedRect(urlRc, S(4)))
                        using (var ubr = new SolidBrush(uhov ? _theme.AccentSoft : _theme.ChipBg))
                            g.FillPath(ubr, up);
                        DrawOpenUrlIcon(g, urlRc, uhov ? _theme.Accent : (isHover || isSel ? _theme.TextPrimary : _theme.Accent));
                    }

                    // Pin / Move-to-Top button:
                    // - Recent tab: always visible pushpin to pin locally
                    // - Pinned tab: ↑ move-to-top (0ms instant reorder) for items below #1; filled pin on #1 local pin; hidden on #1 native pin
                    bool canMoveTop = (_activeTab == PanelTab.Pinned) && (_pinnedItems.IndexOf(lay.Entry) > 0);
                    bool showPin = (_activeTab == PanelTab.Recent) || canMoveTop || lay.Entry.IsLocalPin;
                    if (showPin)
                    {
                        bool phov = (_hoverControl == "card_pin_" + i);
                        bool pinFilled = lay.Entry.IsLocalPin && !canMoveTop;
                        Color pinBg = phov ? _theme.AccentSoft : _theme.ChipBg;
                        Color pinFg = phov ? _theme.Accent : (pinFilled ? _theme.Accent : (isHover || isSel ? _theme.TextPrimary : _theme.TextMuted));
                        using (var pp = RoundedRect(pinRc, S(4)))
                        using (var pbr = new SolidBrush(pinBg))
                            g.FillPath(pbr, pp);
                        if (canMoveTop) DrawMoveTopIcon(g, pinRc, pinFg);
                        else DrawPinIcon(g, pinRc, pinFg, pinFilled);
                    }
                }
            }

            g.ResetClip();

            // Thin Fluent scrollbar
            var thumb = GetScrollbarThumbRect();
            if (!thumb.IsEmpty)
            {
                using (var tp = RoundedRect(thumb, Math.Max(2, thumb.Width / 2)))
                using (var tbr = new SolidBrush(_hoverThumb || _draggingThumb ? _theme.ScrollThumbHover : _theme.ScrollThumb))
                    g.FillPath(tbr, tp);
            }

            // Footer bar (subtle tonal chrome matching header)
            using (var fbg = new SolidBrush(_theme.HeaderBg))
                g.FillRectangle(fbg, 0, Height - _footerH, Width, _footerH);
            using (var fdiv = new Pen(_theme.Divider, Math.Max(1f, _scale)))
                g.DrawLine(fdiv, 0, Height - _footerH, Width, Height - _footerH);

            string status = !string.IsNullOrEmpty(_toastText)
                ? _toastText
                : (_settings.KeepOpen
                    ? "Giữ mở · Click / 1-9: Dán · Tab: Đổi mục"
                    : "Click / 1-9: Dán · Tab: Đổi mục · Esc: Đóng");
            Color statusColor = !string.IsNullOrEmpty(_toastText)
                ? (_toastIsError ? Color.FromArgb(255, 255, 118, 118) : _theme.Success)
                : _theme.TextMuted;

            TextRenderer.DrawText(g, status, _footerFont,
                new Rectangle(S(12), Height - _footerH, Width - S(64), _footerH),
                statusColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(g, "v" + AppInfo.Version, _footerFont,
                new Rectangle(Width - S(56), Height - _footerH, S(44), _footerH),
                _theme.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            // Outer 1px Fluent border
            using (var pen = new Pen(_theme.OuterBorder, Math.Max(1f, _scale)))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void DrawHeaderButton(Graphics g, Rectangle rc, string kind, bool hover, bool active, bool danger)
        {
            if (hover || active)
            {
                Color bg = (danger && hover) ? _theme.DangerHover : (active ? _theme.AccentSoft : _theme.CardHover);
                using (var p = RoundedRect(rc, S(5)))
                using (var br = new SolidBrush(bg))
                    g.FillPath(br, p);
            }
            Color fg = (danger && hover) ? Color.White : (active ? _theme.Accent : _theme.TextPrimary);
            int cx = rc.Left + rc.Width / 2;
            int cy = rc.Top + rc.Height / 2;
            float pw = Math.Max(1.4f, 1.4f * _scale);

            if (kind == "mode")
            {
                if (_settings.Mode == TriggerMode.WinVThenP)
                {
                    TextRenderer.DrawText(g, "P", _tabFont, rc, fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                else
                {
                    // Parallel dual-pane vector icon
                    using (var pen = new Pen(fg, pw))
                    {
                        g.DrawRectangle(pen, cx - S(6), cy - S(5), S(5), S(10));
                        g.DrawRectangle(pen, cx + S(1), cy - S(5), S(5), S(10));
                    }
                }
            }
            else if (kind == "keep")
            {
                // Pushpin vector icon
                using (var pen = new Pen(fg, pw))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, cx - S(4), cy - S(5), cx + S(4), cy - S(5));
                    g.DrawLine(pen, cx - S(3), cy - S(5), cx - S(4), cy + S(1));
                    g.DrawLine(pen, cx + S(3), cy - S(5), cx + S(4), cy + S(1));
                    g.DrawLine(pen, cx - S(6), cy + S(1), cx + S(6), cy + S(1));
                    g.DrawLine(pen, cx, cy + S(1), cx, cy + S(6));
                }
            }
            else if (kind == "refresh")
            {
                // Circular arrow vector icon
                using (var pen = new Pen(fg, pw))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    int r = S(5);
                    g.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, -60, 290);
                    g.DrawLine(pen, cx + S(2), cy - S(5), cx + S(5), cy - S(4));
                    g.DrawLine(pen, cx + S(2), cy - S(5), cx + S(2), cy - S(1));
                }
            }
            else if (kind == "close")
            {
                // Crisp X vector icon
                using (var pen = new Pen(fg, pw))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    int d = S(4);
                    g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                    g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
                }
            }
        }

        private void DrawPinIcon(Graphics g, Rectangle rc, Color fg, bool filled)
        {
            int cx = rc.Left + rc.Width / 2;
            int cy = rc.Top + rc.Height / 2;
            float pw = Math.Max(1.2f, 1.25f * _scale);
            var headPts = new[]
            {
                new DrawingPoint(cx - S(3), cy - S(5)),
                new DrawingPoint(cx + S(3), cy - S(5)),
                new DrawingPoint(cx + S(4), cy + S(1)),
                new DrawingPoint(cx - S(4), cy + S(1))
            };
            if (filled)
            {
                using (var br = new SolidBrush(fg))
                    g.FillPolygon(br, headPts);
            }
            using (var pen = new Pen(fg, pw))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawPolygon(pen, headPts);
                g.DrawLine(pen, cx - S(5), cy + S(1), cx + S(5), cy + S(1));
                g.DrawLine(pen, cx, cy + S(1), cx, cy + S(6));
            }
        }

        private void DrawMoveTopIcon(Graphics g, Rectangle rc, Color fg)
        {
            int cx = rc.Left + rc.Width / 2;
            int cy = rc.Top + rc.Height / 2;
            float pw = Math.Max(1.3f, 1.35f * _scale);
            using (var pen = new Pen(fg, pw))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                // Top bar
                g.DrawLine(pen, cx - S(4), cy - S(5), cx + S(4), cy - S(5));
                // Up arrow shaft & head
                g.DrawLine(pen, cx, cy + S(5), cx, cy - S(2));
                g.DrawLine(pen, cx - S(4), cy + S(1), cx, cy - S(2));
                g.DrawLine(pen, cx + S(4), cy + S(1), cx, cy - S(2));
            }
        }

        private void DrawOpenUrlIcon(Graphics g, Rectangle rc, Color fg)
        {
            int cx = rc.Left + rc.Width / 2;
            int cy = rc.Top + rc.Height / 2;
            float pw = Math.Max(1.2f, 1.25f * _scale);
            using (var pen = new Pen(fg, pw))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                // Open box (bottom, left, top-left, right-bottom)
                int l = cx - S(5), t = cy - S(4), r = cx + S(4), b = cy + S(5);
                g.DrawLine(pen, cx, t, l, t);
                g.DrawLine(pen, l, t, l, b);
                g.DrawLine(pen, l, b, r, b);
                g.DrawLine(pen, r, b, r, cy);
                // Diagonal arrow pointing top-right
                g.DrawLine(pen, cx - S(1), cy + S(1), cx + S(5), cy - S(5));
                g.DrawLine(pen, cx + S(1), cy - S(5), cx + S(5), cy - S(5));
                g.DrawLine(pen, cx + S(5), cy - S(5), cx + S(5), cy - S(1));
            }
        }

        private void DrawTab(Graphics g, Rectangle rc, string label, bool active, bool hover)
        {
            if (hover && !active)
            {
                var hrc = new Rectangle(rc.Left + S(4), rc.Top + S(5), rc.Width - S(8), rc.Height - S(10));
                using (var hp = RoundedRect(hrc, S(5)))
                using (var hbr = new SolidBrush(_theme.CardHover))
                    g.FillPath(hbr, hp);
            }
            TextRenderer.DrawText(g, label, _tabFont, rc, active ? _theme.TextPrimary : _theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (active)
            {
                int indW = Math.Min(rc.Width - S(28), S(76));
                var indRc = new Rectangle(rc.Left + (rc.Width - indW) / 2, rc.Bottom - S(3), indW, S(3));
                using (var ip = RoundedRect(indRc, S(2)))
                using (var ibr = new SolidBrush(_theme.Accent))
                    g.FillPath(ibr, ip);
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            if (d <= 0 || bounds.Width < d || bounds.Height < d)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void WndProc(ref Message m)
        {
            if (Program.WM_BROADCAST_TOGGLE != 0 && m.Msg == (int)Program.WM_BROADCAST_TOGGLE)
            {
                var h = ToggleStandaloneSignal;
                if (h != null) h();
                return;
            }
            if (m.Msg == Native.WM_CLIPBOARDUPDATE)
            {
                var h = ClipboardUpdatedSignal;
                if (h != null) h();
                return;
            }
            if (m.Msg == WM_OPEN_FROM_WINV_P) { var h = OpenFromWinVPSignal; if (h != null) h(); return; }
            if (m.Msg == WM_OPEN_PARALLEL) { var h = OpenParallelSignal; if (h != null) h(); return; }
            if (m.Msg == WM_TOGGLE_STANDALONE) { var h = ToggleStandaloneSignal; if (h != null) h(); return; }
            if (m.Msg == WM_HIDE_SIGNAL) { var h = HideSignal; if (h != null) h(); return; }
            if (m.Msg == WM_WHEEL_SCROLL) { var h = WheelScrollSignal; if (h != null) h(m.WParam.ToInt32()); return; }
            if (m.Msg == WM_NAV_KEY) { var h = NavKeySignal; if (h != null) h(m.WParam.ToInt32()); return; }
            if (m.Msg == WM_FG_CHANGED) { var h = ForegroundChangedSignal; if (h != null) h(m.WParam); return; }
            if (m.Msg == WM_WINV_DISARM)
            {
                int r = m.WParam.ToInt32();
                string reason = r == 1 ? "Esc" : r == 2 ? "Enter" : r == 3 ? "Win+key" : r == 4 ? "Ctrl+key" : r == 9 ? "mouse click" : "signal";
                var h = KeyWinVDisarmSignal;
                if (h != null) h(reason);
                return;
            }
            if (m.Msg == WM_DPICHANGED)
            {
                ApplyThemeAndDpi();
                return;
            }
            if (m.Msg == WM_SETTINGCHANGE)
            {
                RefreshThemeIfChanged();
            }
            if (m.Msg == Native.WM_MOUSEACTIVATE && !_allowActivateOnce && !_searchFocused)
            {
                m.Result = new IntPtr(Native.MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toastTimer.Stop();
                _toastTimer.Dispose();
                _toolTip.Dispose();
                _cardMenu.Dispose();
                if (_previewForm != null && !_previewForm.IsDisposed) _previewForm.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) DisposeFonts();
        }
    }

    sealed class EdgeTriggerForm : Form
    {
        private readonly AppSettings _settings;
        private readonly Action<bool> _onActivate;
        private readonly Action _onRightClick;
        private readonly Func<bool> _isPanelVisible;
        private readonly Func<uint> _msSinceHide;
        private readonly System.Windows.Forms.Timer _hoverTimer;
        private readonly ToolTip _toolTip;
        private FluentTheme _theme = FluentTheme.ReadSystemTheme();
        private float _scale = 1f;
        private bool _hovering;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        public EdgeTriggerForm(AppSettings settings, Action<bool> onActivate, Action onRightClick, Func<bool> isPanelVisible, Func<uint> msSinceHide)
        {
            _settings = settings;
            _onActivate = onActivate;
            _onRightClick = onRightClick;
            _isPanelVisible = isPanelVisible;
            _msSinceHide = msSinceHide;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Text = "Clipboard Pins Trigger";
            Opacity = 0.55;
            Cursor = Cursors.Hand;

            _hoverTimer = new System.Windows.Forms.Timer { Interval = 150 };
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                if (!_hovering) return;
                if (_isPanelVisible()) return;
                if (_msSinceHide() < 450) return;
                _onActivate(true);
            };

            _toolTip = new ToolTip { InitialDelay = 400, ReshowDelay = 120, AutoPopDelay = 4000 };
            _toolTip.SetToolTip(this, "Clipboard Pins Panel (Click trái: mở/đóng · Click phải: tùy chỉnh)");

            MouseEnter += (s, e) =>
            {
                _hovering = true;
                ApplyOpacity();
                Invalidate();
                bool hoverEnabled = (_settings.MouseMode == MouseTriggerMode.HotCorner) || _settings.EdgeTabHoverOpen;
                if (hoverEnabled && !_isPanelVisible() && _msSinceHide() >= 450)
                {
                    _hoverTimer.Stop();
                    _hoverTimer.Start();
                }
            };
            MouseLeave += (s, e) =>
            {
                _hovering = false;
                _hoverTimer.Stop();
                ApplyOpacity();
                Invalidate();
            };
            MouseUp += (s, e) =>
            {
                _hoverTimer.Stop();
                if (e.Button == MouseButtons.Left) _onActivate(false);
                else if (e.Button == MouseButtons.Right) _onRightClick();
            };
        }

        private int S(int dip)
        {
            return Math.Max(1, (int)Math.Round(dip * _scale));
        }

        private void ApplyOpacity()
        {
            if (_settings.MouseMode == MouseTriggerMode.HotCorner)
            {
                Opacity = _hovering ? 0.55 : 0.01;
            }
            else
            {
                Opacity = _hovering ? 0.96 : 0.55;
            }
        }

        public Rectangle ComputeAnchorBounds(MouseTriggerAnchor anchor, MouseTriggerMode mode, Rectangle workArea, float scale)
        {
            int scLong = Math.Max(24, (int)Math.Round((mode == MouseTriggerMode.HotCorner ? 44 : 88) * scale));
            int scThin = Math.Max(5, (int)Math.Round((mode == MouseTriggerMode.HotCorner ? 10 : (_hovering ? 10 : 6)) * scale));
            int cornerSize = Math.Max(14, (int)Math.Round((mode == MouseTriggerMode.HotCorner ? 20 : 12) * scale));
            int cornerSpan = Math.Max(32, (int)Math.Round((mode == MouseTriggerMode.HotCorner ? 40 : 48) * scale));
            int margin = Math.Max(8, (int)Math.Round(12 * scale));

            if (anchor == MouseTriggerAnchor.LeftEdge)
            {
                int y = workArea.Top + Math.Max(0, (workArea.Height - scLong) / 2);
                return new Rectangle(workArea.Left, y, scThin, scLong);
            }
            if (anchor == MouseTriggerAnchor.TopRightCorner)
            {
                if (mode == MouseTriggerMode.HotCorner)
                    return new Rectangle(workArea.Right - cornerSize, workArea.Top, cornerSize, cornerSize);
                return new Rectangle(workArea.Right - cornerSpan - margin, workArea.Top, cornerSpan, scThin);
            }
            if (anchor == MouseTriggerAnchor.BottomRightCorner)
            {
                if (mode == MouseTriggerMode.HotCorner)
                    return new Rectangle(workArea.Right - cornerSize, workArea.Bottom - cornerSize, cornerSize, cornerSize);
                return new Rectangle(workArea.Right - cornerSpan - margin, workArea.Bottom - scThin, cornerSpan, scThin);
            }
            // RightEdge (default)
            int ry = workArea.Top + Math.Max(0, (workArea.Height - scLong) / 2);
            return new Rectangle(workArea.Right - scThin, ry, scThin, scLong);
        }

        public void ApplySettings(bool allowShow)
        {
            _theme = FluentTheme.ReadSystemTheme();
            _scale = IsHandleCreated ? (Native.GetWindowDpi(Handle) / 96f) : 1f;
            var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
            var rc = ComputeAnchorBounds(_settings.MouseAnchor, _settings.MouseMode, scr, _scale);
            SetBounds(rc.X, rc.Y, rc.Width, rc.Height);
            ApplyOpacity();
            Invalidate();
            SyncVisibility(allowShow);
        }

        public void SyncVisibility(bool allowShow)
        {
            bool shouldShow = allowShow && (_settings.MouseMode != MouseTriggerMode.Off);
            if (!shouldShow)
            {
                _hoverTimer.Stop();
                _hovering = false;
                if (IsHandleCreated) Native.ShowWindow(Handle, Native.SW_HIDE);
                Visible = false;
                return;
            }
            _theme = FluentTheme.ReadSystemTheme();
            _scale = IsHandleCreated ? (Native.GetWindowDpi(Handle) / 96f) : 1f;
            var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
            var rc = ComputeAnchorBounds(_settings.MouseAnchor, _settings.MouseMode, scr, _scale);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, rc.X, rc.Y, rc.Width, rc.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Visible = true;
            ApplyOpacity();
            Invalidate();
        }

        public bool RunSelfTest(out string detail)
        {
            var scr = Screen.PrimaryScreen.WorkingArea;
            bool ok = true;
            var parts = new List<string>();
            foreach (MouseTriggerAnchor a in Enum.GetValues(typeof(MouseTriggerAnchor)))
            {
                var rTab = ComputeAnchorBounds(a, MouseTriggerMode.EdgeTab, scr, _scale);
                var rHc = ComputeAnchorBounds(a, MouseTriggerMode.HotCorner, scr, _scale);
                bool aOk = rTab.Width > 0 && rTab.Height > 0 && scr.Contains(rTab)
                    && rHc.Width > 0 && rHc.Height > 0 && scr.Contains(rHc);
                if (!aOk) ok = false;
                parts.Add(a + "=" + aOk);
            }
            detail = string.Join(",", parts.ToArray());
            return ok;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(_hovering ? _theme.Accent : (_settings.MouseMode == MouseTriggerMode.HotCorner ? _theme.Accent : _theme.CardBorderHover));
            if (_settings.MouseMode == MouseTriggerMode.EdgeTab && Width >= S(4) && Height >= S(4))
            {
                Color fill = _hovering ? _theme.Accent : (_theme.IsDark ? Color.FromArgb(255, 160, 160, 175) : Color.FromArgb(255, 90, 90, 105));
                using (var br = new SolidBrush(fill))
                    g.FillRectangle(br, 0, 0, Width, Height);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(Native.MA_NOACTIVATE);
                return;
            }
            if (m.Msg == 0x02E0 || m.Msg == 0x001A) // WM_DPICHANGED / WM_SETTINGCHANGE
            {
                ApplySettings(Visible);
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hoverTimer.Stop();
                _hoverTimer.Dispose();
                _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    static class Native
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;
        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        public const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MOUSEWHEEL = 0x020A;
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int WM_CLIPBOARDUPDATE = 0x031D;
        public const int MA_NOACTIVATE = 3;

        public const int VK_TAB = 0x09;
        public const int VK_RETURN = 0x0D;
        public const int VK_SHIFT = 0x10;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12;
        public const int VK_ESCAPE = 0x1B;
        public const int VK_LEFT = 0x25;
        public const int VK_UP = 0x26;
        public const int VK_RIGHT = 0x27;
        public const int VK_DOWN = 0x28;
        public const int VK_1 = 0x31;
        public const int VK_9 = 0x39;
        public const int VK_F = 0x46;
        public const int VK_P = 0x50;
        public const int VK_V = 0x56;
        public const int VK_LWIN = 0x5B;
        public const int VK_RWIN = 0x5C;
        public const int VK_LSHIFT = 0xA0;
        public const int VK_RSHIFT = 0xA1;
        public const int VK_LCONTROL = 0xA2;
        public const int VK_RCONTROL = 0xA3;
        public const int VK_LMENU = 0xA4;
        public const int VK_RMENU = 0xA5;
        public const int VK_OEM_2 = 0xBF;

        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public const int SW_HIDE = 0;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        public const uint MSGFLT_ALLOW = 1;
        public const uint MONITOR_DEFAULTTONEAREST = 2;

        public delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        public delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern uint RegisterWindowMessage(string lpString);
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);
        [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int pquns);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] public static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        public static uint GetWindowDpi(IntPtr hwnd)
        {
            try
            {
                if (hwnd != IntPtr.Zero)
                {
                    uint d = GetDpiForWindow(hwnd);
                    if (d >= 72 && d <= 480) return d;
                }
            }
            catch { }
            return 96u;
        }

        public static int GetWindowCloaked(IntPtr hwnd)
        {
            int cloaked = -1;
            try { DwmGetWindowAttribute(hwnd, 14, out cloaked, sizeof(int)); }
            catch { }
            return cloaked;
        }

        public static bool IsForegroundFullscreen(uint selfPid)
        {
            try
            {
                int quns = 0;
                if (SHQueryUserNotificationState(out quns) == 0)
                {
                    // QUNS_BUSY=2, QUNS_RUNNING_D3D_FULL_SCREEN=3, QUNS_PRESENTATION_MODE=4
                    if (quns == 3 || quns == 4) return true;
                }

                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || !IsWindowVisible(fg)) return false;

                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                if (pid == 0 || pid == selfPid) return false;

                var cls = new StringBuilder(64);
                GetClassName(fg, cls, 64);
                string cname = cls.ToString();
                if (cname == "Progman" || cname == "WorkerW" || cname == "Shell_TrayWnd" || cname == "Shell_SecondaryTrayWnd")
                    return false;

                RECT wr;
                if (!GetWindowRect(fg, out wr)) return false;
                IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
                if (mon == IntPtr.Zero) return false;
                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (!GetMonitorInfo(mon, ref mi)) return false;

                return wr.Left <= mi.rcMonitor.Left
                    && wr.Top <= mi.rcMonitor.Top
                    && wr.Right >= mi.rcMonitor.Right
                    && wr.Bottom >= mi.rcMonitor.Bottom;
            }
            catch { return false; }
        }

        public static string GetWindowProcessName(IntPtr hwnd)
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return "";
                using (var p = Process.GetProcessById((int)pid))
                    return p.ProcessName ?? "";
            }
            catch { return ""; }
        }

        public static IntPtr FindTextInputHostCoreWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hWnd, lParam) =>
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0) return true;
                try
                {
                    using (var p = Process.GetProcessById((int)pid))
                    {
                        if (string.Equals(p.ProcessName, "TextInputHost", StringComparison.OrdinalIgnoreCase))
                        {
                            var cls = new StringBuilder(128);
                            GetClassName(hWnd, cls, 128);
                            if (cls.ToString().IndexOf("CoreWindow", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                found = hWnd;
                                return false;
                            }
                        }
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion U; }
        [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public MOUSEINPUT mi; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private static INPUT KeyInput(ushort vk, bool up, IntPtr tag)
        {
            return new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0, dwExtraInfo = tag } }
            };
        }

        public static void SendKeyTap(ushort vk, IntPtr tag)
        {
            var inputs = new[] { KeyInput(vk, false, tag), KeyInput(vk, true, tag) };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void SendCtrlV(IntPtr tag)
        {
            var inputs = new[]
            {
                KeyInput(VK_CONTROL, false, tag),
                KeyInput(VK_V, false, tag),
                KeyInput(VK_V, true, tag),
                KeyInput(VK_CONTROL, true, tag)
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }
}
