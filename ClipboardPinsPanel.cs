using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using WinRTClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;
using WinRTHistoryItem = Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem;
using WinRTHistoryItemsResult = Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResult;
using WinRTHistoryStatus = Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResultStatus;
using WinRTSetStatus = Windows.ApplicationModel.DataTransfer.SetHistoryItemAsContentStatus;
using WinRTStandardDataFormats = Windows.ApplicationModel.DataTransfer.StandardDataFormats;
using DrawingPoint = System.Drawing.Point;
using DrawingSize = System.Drawing.Size;

namespace ClipboardPinsPanel
{
    static class Program
    {
        private static Mutex _mutex;
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [STAThread]
        static int Main(string[] args)
        {
            bool selfTest = args != null && args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase));

            if (!selfTest)
            {
                bool createdNew;
                _mutex = new Mutex(true, "Local\\ClipboardPinsPanel_SingleInstance_v3", out createdNew);
                if (!createdNew)
                {
                    Logger.Log("Another instance is already running. Exiting.");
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

            if (selfTest)
            {
                return SelfTestRunner.Run();
            }

            Logger.Log("Starting ClipboardPinsPanel v3 PID=" + Process.GetCurrentProcess().Id);
            using (var app = new PinPanelApp())
            {
                Application.Run(app);
            }
            Logger.Log("ClipboardPinsPanel v3 exited cleanly.");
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
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    static class SelfTestRunner
    {
        public static int Run()
        {
            var sb = new StringBuilder();
            bool allOk = true;
            try
            {
                using (var app = new PinPanelApp(true))
                {
                    var sw = Stopwatch.StartNew();
                    while (!app.InitialLoadComplete && sw.ElapsedMilliseconds < 5000)
                    {
                        Application.DoEvents();
                        Thread.Sleep(20);
                    }

                    uint dpi = Native.GetWindowDpi(app.Chip.Handle);
                    float scale = dpi / 96f;
                    int pinCount = app.CachedPinCount;
                    int expectedPinFiles = app.CountPinnedFoldersOnDisk();

                    // Measure chip show latency
                    var chipSw = Stopwatch.StartNew();
                    app.ShowChipForTest();
                    chipSw.Stop();
                    bool chipVis = Native.IsWindowVisible(app.Chip.Handle);

                    // Expand drawer & verify scrolling works programmatically
                    var drawerSw = Stopwatch.StartNew();
                    app.ToggleDrawerForTest();
                    drawerSw.Stop();
                    Application.DoEvents();
                    bool drawerVis = Native.IsWindowVisible(app.Drawer.Handle);

                    int beforeScroll = app.Drawer.ScrollOffset;
                    int maxScroll = app.Drawer.MaxScroll;
                    app.Drawer.ScrollByDelta(-120 * 2); // scroll down 2 wheel notches
                    int afterScrollDown = app.Drawer.ScrollOffset;
                    app.Drawer.ScrollByDelta(120 * 10); // clamp back to top
                    int afterScrollUp = app.Drawer.ScrollOffset;

                    app.HideAllForTest();
                    Application.DoEvents();
                    bool hiddenFinal = !Native.IsWindowVisible(app.Chip.Handle) && !Native.IsWindowVisible(app.Drawer.Handle);

                    Native.RECT chipRc, drawerRc;
                    Native.GetWindowRect(app.Chip.Handle, out chipRc);
                    Native.GetWindowRect(app.Drawer.Handle, out drawerRc);

                    bool dpiOk = dpi >= 96;
                    bool pinsOk = pinCount == expectedPinFiles;
                    bool scrollOk = (maxScroll <= 0) || (beforeScroll == 0 && afterScrollDown > 0 && afterScrollUp == 0);
                    bool chipSizeOk = (chipRc.Right - chipRc.Left) >= (int)(64 * scale) && (chipRc.Right - chipRc.Left) <= (int)(160 * scale);
                    bool drawerSizeOk = (drawerRc.Right - drawerRc.Left) >= (int)(280 * scale);
                    bool visCycleOk = chipVis && drawerVis && hiddenFinal;
                    bool hookOk = app.KeyboardHookHandle != IntPtr.Zero;

                    allOk = dpiOk && pinsOk && scrollOk && chipSizeOk && drawerSizeOk && visCycleOk && hookOk;

                    sb.AppendLine("SELF_TEST_RESULT=" + (allOk ? "PASS" : "FAIL"));
                    sb.AppendLine("dpi=" + dpi + " scale=" + scale.ToString("0.00") + " ok=" + dpiOk);
                    sb.AppendLine("chip_size=" + (chipRc.Right - chipRc.Left) + "x" + (chipRc.Bottom - chipRc.Top) + " ok=" + chipSizeOk);
                    sb.AppendLine("drawer_size=" + (drawerRc.Right - drawerRc.Left) + "x" + (drawerRc.Bottom - drawerRc.Top) + " ok=" + drawerSizeOk);
                    sb.AppendLine("pins_loaded=" + pinCount + "/" + expectedPinFiles + " ok=" + pinsOk);
                    sb.AppendLine("chip_show_ms=" + chipSw.Elapsed.TotalMilliseconds.ToString("0.000"));
                    sb.AppendLine("drawer_show_ms=" + drawerSw.Elapsed.TotalMilliseconds.ToString("0.000"));
                    sb.AppendLine("scroll_test=before=" + beforeScroll + ",down=" + afterScrollDown + ",up=" + afterScrollUp + ",max=" + maxScroll + " ok=" + scrollOk);
                    sb.AppendLine("kb_hook=" + app.KeyboardHookHandle + " ok=" + hookOk);
                    sb.AppendLine("vis_cycle=chip=" + chipVis + ",drawer=" + drawerVis + ",hidden=" + hiddenFinal + " ok=" + visCycleOk);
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
    }

    sealed class PinEntry
    {
        public string Id;
        public DateTimeOffset Timestamp;
        public string Preview;
        public string FullText;
        public string KindTag;
        public WinRTHistoryItem RawItem;
    }

    enum DockPreference
    {
        Auto = 0,
        Right = 1,
        Left = 2
    }

    sealed class PinPanelApp : ApplicationContext
    {
        private readonly bool _testMode;
        private readonly PinChipForm _chip;
        private readonly PinDrawerForm _drawer;
        private readonly NotifyIcon _tray;
        private readonly ToolStripMenuItem _miCount;
        private readonly ToolStripMenuItem _miDockAuto;
        private readonly ToolStripMenuItem _miDockRight;
        private readonly ToolStripMenuItem _miDockLeft;

        private readonly string _pinnedRoot;
        private FileSystemWatcher _pinWatcher;
        private readonly System.Windows.Forms.Timer _reloadDebounce;
        private readonly System.Windows.Forms.Timer _snapTimer;
        private int _snapTicksLeft;
        private bool _snapInFlight;
        private bool _isLoading;
        private bool _reloadPending;
        private List<PinEntry> _cachedPins = new List<PinEntry>();
        private DockPreference _dockPref = DockPreference.Auto;

        private IntPtr _kbHook = IntPtr.Zero;
        private IntPtr _mouseHook = IntPtr.Zero;
        private Native.LowLevelProc _kbProc;
        private Native.LowLevelProc _mouseProc;
        private bool _lWinDown;
        private bool _rWinDown;
        private IntPtr _lastTargetHwnd = IntPtr.Zero;
        private Rect? _lastNativePopupRect;
        private long _lastWinVTick;

        public bool InitialLoadComplete { get; private set; }
        public int CachedPinCount { get { return _cachedPins.Count; } }
        public PinChipForm Chip { get { return _chip; } }
        public PinDrawerForm Drawer { get { return _drawer; } }
        public IntPtr KeyboardHookHandle { get { return _kbHook; } }

        public PinPanelApp(bool testMode = false)
        {
            _testMode = testMode;
            _pinnedRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Clipboard", "Pinned");

            _chip = new PinChipForm(OnChipClicked);
            _drawer = new PinDrawerForm(OnPinClicked, () => HideAll("drawer close"));

            // Pre-create handles in RAM so first Win+V is instant (0ms)
            var _c = _chip.Handle;
            var _d = _drawer.Handle;
            _chip.ApplyDpiLayout();
            _drawer.ApplyDpiLayout();
            Native.ShowWindow(_chip.Handle, Native.SW_HIDE);
            Native.ShowWindow(_drawer.Handle, Native.SW_HIDE);

            _chip.WinVSignal += OnWinVSignal;
            _chip.HideSignal += () => HideAll("hide signal");
            _drawer.WheelScrollSignal += (delta) => _drawer.ScrollByDelta(delta);

            _miCount = new ToolStripMenuItem("Đã ghim: đang tải...") { Enabled = false };
            _miDockAuto = new ToolStripMenuItem("Vị trí: Tự động", null, (s, e) => SetDock(DockPreference.Auto)) { Checked = true };
            _miDockRight = new ToolStripMenuItem("Vị trí: Bên phải Win+V", null, (s, e) => SetDock(DockPreference.Right));
            _miDockLeft = new ToolStripMenuItem("Vị trí: Bên trái Win+V", null, (s, e) => SetDock(DockPreference.Left));

            var menu = new ContextMenuStrip();
            menu.Items.Add(_miCount);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Mở danh sách Pin ngay", null, (s, e) => { ShowChipNear(Cursor.Position, false); OpenDrawerBesideChip(); }));
            menu.Items.Add(new ToolStripMenuItem("Tải lại Pin", null, (s, e) => ScheduleReload(10)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miDockAuto);
            menu.Items.Add(_miDockRight);
            menu.Items.Add(_miDockLeft);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Thoát", null, (s, e) => ExitApp()));

            _tray = new NotifyIcon
            {
                Icon = CreateTrayIcon(),
                Text = "Clipboard Pins Pill (0ms Win+V)",
                ContextMenuStrip = menu,
                Visible = !_testMode
            };
            _tray.DoubleClick += (s, e) => { ShowChipNear(Cursor.Position, false); OpenDrawerBesideChip(); };

            _reloadDebounce = new System.Windows.Forms.Timer { Interval = 250 };
            _reloadDebounce.Tick += (s, e) => { _reloadDebounce.Stop(); BeginLoadPins(); };

            _snapTimer = new System.Windows.Forms.Timer { Interval = 40 };
            _snapTimer.Tick += OnSnapTimerTick;

            SetupHooks();
            SetupWatchers();
            BeginLoadPins();
        }

        public void ShowChipForTest() { ShowChipNear(Cursor.Position, false); }
        public void ToggleDrawerForTest() { OnChipClicked(); }
        public void HideAllForTest() { HideAll("self-test"); }
        public int CountPinnedFoldersOnDisk() { return ReadPinnedGuidSet().Count; }

        private void SetDock(DockPreference pref)
        {
            _dockPref = pref;
            _miDockAuto.Checked = pref == DockPreference.Auto;
            _miDockRight.Checked = pref == DockPreference.Right;
            _miDockLeft.Checked = pref == DockPreference.Left;
        }

        private void SetupHooks()
        {
            _kbProc = KeyboardHookCallback;
            _mouseProc = MouseHookCallback;
            using (var curProc = Process.GetCurrentProcess())
            using (var curMod = curProc.MainModule)
            {
                _kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, Native.GetModuleHandle(curMod.ModuleName), 0);
            }
            Logger.Log("WH_KEYBOARD_LL installed: handle=" + _kbHook);
        }

        private void InstallMouseHook()
        {
            if (_mouseHook != IntPtr.Zero) return;
            using (var curProc = Process.GetCurrentProcess())
            using (var curMod = curProc.MainModule)
            {
                _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(curMod.ModuleName), 0);
            }
        }

        private void RemoveMouseHook()
        {
            if (_mouseHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                int vk = Marshal.ReadInt32(lParam);
                bool keyDown = (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN);
                bool keyUp = (msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP);

                if (vk == Native.VK_LWIN)
                {
                    if (keyDown) _lWinDown = true;
                    else if (keyUp) _lWinDown = false;
                }
                else if (vk == Native.VK_RWIN)
                {
                    if (keyDown) _rWinDown = true;
                    else if (keyUp) _rWinDown = false;
                }
                else if (vk == Native.VK_V && keyDown && (_lWinDown || _rWinDown))
                {
                    bool winActuallyDown = (Native.GetAsyncKeyState(Native.VK_LWIN) & 0x8000) != 0
                                        || (Native.GetAsyncKeyState(Native.VK_RWIN) & 0x8000) != 0;
                    bool otherModDown = (Native.GetAsyncKeyState(Native.VK_CONTROL) & 0x8000) != 0
                                     || (Native.GetAsyncKeyState(Native.VK_MENU) & 0x8000) != 0
                                     || (Native.GetAsyncKeyState(Native.VK_SHIFT) & 0x8000) != 0;
                    if (!winActuallyDown)
                    {
                        _lWinDown = false;
                        _rWinDown = false;
                    }
                    else if (!otherModDown)
                    {
                        Native.PostMessage(_chip.Handle, PinChipForm.WM_WINV_SIGNAL, IntPtr.Zero, IntPtr.Zero);
                    }
                }
                else if (vk == Native.VK_ESCAPE && keyDown && (_chip.Visible || _drawer.Visible))
                {
                    Native.PostMessage(_chip.Handle, PinChipForm.WM_HIDE_SIGNAL, IntPtr.Zero, IntPtr.Zero);
                }
            }
            return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (_chip.Visible || _drawer.Visible))
            {
                int msg = wParam.ToInt32();
                int x = Marshal.ReadInt32(lParam, 0);
                int y = Marshal.ReadInt32(lParam, 4);
                var pt = new DrawingPoint(x, y);

                if (msg == Native.WM_MOUSEWHEEL && _drawer.Visible && _drawer.Bounds.Contains(pt))
                {
                    int mouseData = Marshal.ReadInt32(lParam, 8);
                    short delta = (short)((mouseData >> 16) & 0xFFFF);
                    Native.PostMessage(_drawer.Handle, PinDrawerForm.WM_WHEEL_SCROLL, new IntPtr(delta), IntPtr.Zero);
                    // Swallow wheel so the editor behind doesn't scroll!
                    return new IntPtr(1);
                }

                if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN || msg == Native.WM_MBUTTONDOWN)
                {
                    bool inChip = _chip.Visible && _chip.Bounds.Contains(pt);
                    bool inDrawer = _drawer.Visible && _drawer.Bounds.Contains(pt);
                    bool inNative = _lastNativePopupRect.HasValue && _lastNativePopupRect.Value.Contains(pt);
                    if (!inChip && !inDrawer && !inNative)
                    {
                        Native.PostMessage(_chip.Handle, PinChipForm.WM_HIDE_SIGNAL, IntPtr.Zero, IntPtr.Zero);
                    }
                }
            }
            return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void SetupWatchers()
        {
            try
            {
                WinRTClipboard.HistoryChanged += (s, e) => ScheduleReload(300);
            }
            catch (Exception ex)
            {
                Logger.Log("WinRTClipboard.HistoryChanged failed: " + ex.Message);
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
            if (_chip.IsDisposed) return;
            try
            {
                _chip.BeginInvoke((Action)(() =>
                {
                    _reloadDebounce.Stop();
                    _reloadDebounce.Interval = Math.Max(50, delayMs);
                    _reloadDebounce.Start();
                }));
            }
            catch { }
        }

        private static readonly System.Reflection.MethodInfo AsTaskGeneric =
            typeof(System.WindowsRuntimeSystemExtensions).GetMethods()
                .First(m => m.Name == "AsTask" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");

        private static Task<T> AwaitOp<T>(object op)
        {
            var mi = AsTaskGeneric.MakeGenericMethod(typeof(T));
            return (Task<T>)mi.Invoke(null, new[] { op });
        }

        private async void BeginLoadPins()
        {
            if (_isLoading)
            {
                _reloadPending = true;
                return;
            }
            _isLoading = true;
            _reloadPending = false;

            var list = new List<PinEntry>();
            try
            {
                var pinnedIds = await Task.Run(() => ReadPinnedGuidSet());
                var res = await AwaitOp<WinRTHistoryItemsResult>(WinRTClipboard.GetHistoryItemsAsync());
                if (res != null && res.Status == WinRTHistoryStatus.Success && res.Items != null)
                {
                    foreach (var item in res.Items)
                    {
                        if (!pinnedIds.Contains(item.Id)) continue;
                        var entry = await BuildPinEntryAsync(item);
                        if (entry != null) list.Add(entry);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log("LoadPins error: " + ex.Message);
            }

            list.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));

            try
            {
                _cachedPins = list;
                _chip.SetCount(list.Count);
                _drawer.SetPins(list);
                _miCount.Text = "Đã ghim: " + list.Count + " mục";
                _tray.Text = "Clipboard Pins (" + list.Count + " mục) — Win+V";
                Logger.Log("Loaded pins into RAM: count=" + list.Count);
            }
            catch (Exception ex)
            {
                Logger.Log("UpdatePins error: " + ex.Message);
            }
            finally
            {
                InitialLoadComplete = true;
                _isLoading = false;
                if (_reloadPending) ScheduleReload(120);
            }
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
                    {
                        set.Add(name);
                    }
                }
            }
            return set;
        }

        private async Task<PinEntry> BuildPinEntryAsync(WinRTHistoryItem item)
        {
            var entry = new PinEntry
            {
                Id = item.Id,
                Timestamp = item.Timestamp,
                RawItem = item,
                KindTag = "ITEM",
                Preview = "(mục đã ghim)",
                FullText = ""
            };

            try
            {
                var content = item.Content;
                if (content.Contains(WinRTStandardDataFormats.Text))
                {
                    string text = await AwaitOp<string>(content.GetTextAsync());
                    entry.FullText = text ?? "";
                    entry.KindTag = content.Contains(WinRTStandardDataFormats.Html) ? "HTML" : "TEXT";
                    entry.Preview = MakePreview(entry.FullText);
                }
                else if (content.Contains(WinRTStandardDataFormats.Bitmap))
                {
                    entry.KindTag = "IMG";
                    entry.Preview = "Hình ảnh đã ghim";
                }
                else if (content.Contains(WinRTStandardDataFormats.Html))
                {
                    entry.KindTag = "HTML";
                    entry.Preview = "Nội dung HTML đã ghim";
                }
            }
            catch { }
            return entry;
        }

        private static string MakePreview(string text)
        {
            if (string.IsNullOrEmpty(text)) return "(trống)";
            var s = text.Replace("\r\n", " ↵ ").Replace("\n", " ↵ ").Replace("\r", " ↵ ").Replace("\t", " ");
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            s = s.Trim();
            if (s.Length > 120) s = s.Substring(0, 120) + "…";
            return s;
        }

        private void OnWinVSignal()
        {
            long now = Environment.TickCount;
            if (unchecked(now - _lastWinVTick) < 180) return;
            _lastWinVTick = now;

            if (_chip.Visible || _drawer.Visible)
            {
                HideAll("Win+V toggle");
                return;
            }

            _lastTargetHwnd = Native.GetForegroundWindow();
            _lastNativePopupRect = null;
            DrawingPoint anchor;
            if (!TryGetCaretScreenPoint(_lastTargetHwnd, out anchor))
                anchor = Cursor.Position;

            Logger.Log("Win+V signal -> show pin drawer at fixed top-right");
            ShowFixedTopRight();
        }

        private void ShowFixedTopRight()
        {
            var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
            float scale = Native.GetWindowDpi(_drawer.Handle) / 96f;
            int margin = Math.Max(12, (int)Math.Round(16 * scale));
            int gap = Math.Max(6, (int)Math.Round(6 * scale));

            int chipX = scr.Right - _chip.Width - margin;
            int chipY = scr.Top + margin;

            _snapTimer.Stop();
            _chip.SetExpanded(true);
            _chip.ShowNoActivateAt(chipX, chipY);
            InstallMouseHook();

            int drawerX = scr.Right - _drawer.Width - margin;
            int drawerY = chipY + _chip.Height + gap;
            if (drawerY + _drawer.Height > scr.Bottom - margin)
                drawerY = Math.Max(scr.Top + margin, scr.Bottom - _drawer.Height - margin);

            _drawer.ShowNoActivateAt(drawerX, drawerY);
        }

        private void ShowChipNear(DrawingPoint pt, bool snapToNative)
        {
            var scr = Screen.FromPoint(pt).WorkingArea;
            float scale = Native.GetWindowDpi(_chip.Handle) / 96f;
            int gap = Math.Max(6, (int)Math.Round(6 * scale));
            int estNativeW = (int)Math.Round(360 * scale);
            int x = (_dockPref == DockPreference.Left)
                ? pt.X - gap - _chip.Width
                : pt.X + estNativeW + gap;
            if (x + _chip.Width > scr.Right) x = pt.X - gap - _chip.Width;
            if (x < scr.Left) x = scr.Right - _chip.Width - gap;
            int y = pt.Y;
            if (y + _chip.Height > scr.Bottom) y = scr.Bottom - _chip.Height - gap;
            if (y < scr.Top) y = scr.Top + gap;

            _chip.SetExpanded(false);
            _chip.ShowNoActivateAt(x, y);
            InstallMouseHook();

            if (snapToNative)
            {
                _snapTicksLeft = 20; // ~800ms
                _snapTimer.Stop();
                _snapTimer.Start();
            }
        }

        private void OnChipClicked()
        {
            if (_drawer.Visible)
            {
                _drawer.HideFast();
                _chip.SetExpanded(false);
            }
            else
            {
                OpenDrawerBesideChip();
            }
        }

        private void OpenDrawerBesideChip()
        {
            _chip.SetExpanded(true);
            var chipRc = _chip.Bounds;
            var scr = Screen.FromRectangle(chipRc).WorkingArea;
            float scale = Native.GetWindowDpi(_drawer.Handle) / 96f;
            int gap = Math.Max(6, (int)Math.Round(6 * scale));
            int dw = _drawer.Width;
            int dh = _drawer.Height;

            int x = chipRc.Left;
            if (x + dw > scr.Right) x = chipRc.Right - dw;
            if (x < scr.Left) x = scr.Left + gap;

            int y = chipRc.Bottom + gap;
            if (y + dh > scr.Bottom)
            {
                y = chipRc.Top - gap - dh;
                if (y < scr.Top) y = scr.Bottom - dh - gap;
            }

            _drawer.ShowNoActivateAt(x, y);
        }

        private void OnSnapTimerTick(object sender, EventArgs e)
        {
            if (!_chip.Visible || _snapTicksLeft-- <= 0)
            {
                _snapTimer.Stop();
                return;
            }
            if (_snapInFlight) return;
            _snapInFlight = true;

            Task.Run(() =>
            {
                Rect? found = null;
                try
                {
                    found = TryFindWinVPopupRect();
                }
                catch (Exception ex)
                {
                    Logger.Log("Snap error: " + ex.Message);
                }

                try
                {
                    _chip.BeginInvoke((Action)(() =>
                    {
                        _snapInFlight = false;
                        if (!_chip.Visible || !found.HasValue) return;
                        _lastNativePopupRect = found.Value;
                        PositionChipBesideNative(found.Value);
                        _snapTimer.Stop();
                        Logger.Log("Snapped pill beside Win+V: (" + found.Value.Left + "," + found.Value.Top + ")-(" + found.Value.Right + "," + found.Value.Bottom + ")");
                    }));
                }
                catch { _snapInFlight = false; }
            });
        }

        private void PositionChipBesideNative(Rect anchor)
        {
            var scr = Screen.FromPoint(new DrawingPoint(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2)).WorkingArea;
            float scale = Native.GetWindowDpi(_chip.Handle) / 96f;
            int gap = Math.Max(6, (int)Math.Round(6 * scale));

            int x;
            bool goRight = (_dockPref == DockPreference.Right) || (_dockPref == DockPreference.Auto && anchor.Right + gap + _chip.Width <= scr.Right);
            if (_dockPref == DockPreference.Left)
            {
                x = anchor.Left - gap - _chip.Width;
                if (x < scr.Left) x = anchor.Right + gap;
            }
            else if (goRight && anchor.Right + gap + _chip.Width <= scr.Right)
            {
                x = anchor.Right + gap;
            }
            else
            {
                x = anchor.Left - gap - _chip.Width;
                if (x < scr.Left) x = scr.Right - _chip.Width - gap;
            }

            int y = anchor.Top;
            if (y + _chip.Height > scr.Bottom) y = scr.Bottom - _chip.Height - gap;
            if (y < scr.Top) y = scr.Top + gap;

            Native.SetWindowPos(_chip.Handle, Native.HWND_TOPMOST, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

            if (_drawer.Visible)
            {
                OpenDrawerBesideChip();
            }
        }

        private static Rect? TryFindWinVPopupRect()
        {
            // Strategy 1: Search RootElement direct children for "Emoji and more" / "Clipboard"
            var walker = TreeWalker.ControlViewWalker;
            var rootChild = walker.GetFirstChild(AutomationElement.RootElement);
            int guard = 0;
            while (rootChild != null && guard++ < 80)
            {
                try
                {
                    string name = rootChild.Current.Name ?? "";
                    if (name.IndexOf("Emoji", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Clipboard", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var r = rootChild.Current.BoundingRectangle;
                        if (!r.IsEmpty && r.Width >= 220 && r.Width <= 750 && r.Height >= 220 && r.Height <= 1050)
                        {
                            return new Rect((int)Math.Round(r.Left), (int)Math.Round(r.Top),
                                            (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
                        }
                    }
                    rootChild = walker.GetNextSibling(rootChild);
                }
                catch { break; }
            }

            // Strategy 2: Inspect TextInputHost CoreWindow children regardless of cloak state
            var hosts = Native.FindAllTextInputHostWindows();
            foreach (var h in hosts)
            {
                try
                {
                    var el = AutomationElement.FromHandle(h);
                    if (el == null) continue;
                    var q = new Queue<Tuple<AutomationElement, int>>();
                    q.Enqueue(Tuple.Create(el, 0));
                    while (q.Count > 0)
                    {
                        var cur = q.Dequeue();
                        if (cur.Item2 > 4) continue;
                        var ch = walker.GetFirstChild(cur.Item1);
                        int cg = 0;
                        while (ch != null && cg++ < 30)
                        {
                            try
                            {
                                var r = ch.Current.BoundingRectangle;
                                if (!r.IsEmpty && !double.IsInfinity(r.Width) && !double.IsInfinity(r.Height))
                                {
                                    if (r.Width >= 260 && r.Width <= 720 && r.Height >= 260 && r.Height <= 1020)
                                    {
                                        return new Rect((int)Math.Round(r.Left), (int)Math.Round(r.Top),
                                                        (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
                                    }
                                    if (r.Width > 720 || r.Height > 1020)
                                        q.Enqueue(Tuple.Create(ch, cur.Item2 + 1));
                                }
                                ch = walker.GetNextSibling(ch);
                            }
                            catch { break; }
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        private bool TryGetCaretScreenPoint(IntPtr hwnd, out DrawingPoint pt)
        {
            pt = DrawingPoint.Empty;
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                uint pid;
                uint tid = Native.GetWindowThreadProcessId(hwnd, out pid);
                var info = new Native.GUITHREADINFO();
                info.cbSize = Marshal.SizeOf(info);
                if (Native.GetGUIThreadInfo(tid, ref info) && info.hwndCaret != IntPtr.Zero)
                {
                    var p = new Native.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Bottom };
                    if (Native.ClientToScreen(info.hwndCaret, ref p) && (p.X != 0 || p.Y != 0))
                    {
                        pt = new DrawingPoint(p.X, p.Y);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void HideAll(string reason)
        {
            _snapTimer.Stop();
            _lastNativePopupRect = null;
            RemoveMouseHook();
            bool any = _chip.Visible || _drawer.Visible;
            if (_drawer.Visible) _drawer.HideFast();
            if (_chip.Visible) _chip.HideFast();
            _chip.SetExpanded(false);
            if (any && !_testMode) Logger.Log("Hidden: " + reason);
        }

        private void OnPinClicked(PinEntry entry)
        {
            IntPtr targetHwnd = _lastTargetHwnd;
            HideAll("pin clicked");

            bool setOk = false;
            try
            {
                if (entry.RawItem != null)
                {
                    var st = WinRTClipboard.SetHistoryItemAsContent(entry.RawItem);
                    setOk = (st == WinRTSetStatus.Success);
                }
            }
            catch (Exception ex) { Logger.Log("SetHistoryItemAsContent error: " + ex.Message); }

            if (!setOk && !string.IsNullOrEmpty(entry.FullText))
            {
                try { Clipboard.SetText(entry.FullText); }
                catch (Exception ex) { Logger.Log("Clipboard.SetText fallback error: " + ex.Message); }
            }

            Task.Run(() =>
            {
                try
                {
                    Native.SendKeyTap(Native.VK_ESCAPE);
                    Thread.Sleep(55);
                    if (targetHwnd != IntPtr.Zero && Native.GetForegroundWindow() != targetHwnd)
                    {
                        Native.SetForegroundWindow(targetHwnd);
                        Thread.Sleep(25);
                    }
                    Native.SendCtrlV();
                }
                catch (Exception ex) { Logger.Log("Paste error: " + ex.Message); }
            });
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
                if (_pinWatcher != null)
                {
                    _pinWatcher.EnableRaisingEvents = false;
                    _pinWatcher.Dispose();
                    _pinWatcher = null;
                }
                if (_kbHook != IntPtr.Zero)
                {
                    Native.UnhookWindowsHookEx(_kbHook);
                    _kbHook = IntPtr.Zero;
                }
                RemoveMouseHook();
                _reloadDebounce.Dispose();
                _snapTimer.Dispose();
                _tray.Visible = false;
                _tray.Dispose();
                _drawer.Dispose();
                _chip.Dispose();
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
                using (var bg = new SolidBrush(Color.FromArgb(255, 37, 99, 235)))
                    g.FillEllipse(bg, 2, 2, 28, 28);
                using (var pen = new Pen(Color.White, 2.5f))
                {
                    g.DrawLine(pen, 16, 8, 16, 20);
                    g.DrawLine(pen, 11, 13, 21, 13);
                    g.DrawLine(pen, 16, 20, 16, 24);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    struct Rect
    {
        public int Left, Top, Right, Bottom;
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
        public Rect(int l, int t, int r, int b) { Left = l; Top = t; Right = r; Bottom = b; }
        public bool Contains(DrawingPoint p) { return p.X >= Left && p.X <= Right && p.Y >= Top && p.Y <= Bottom; }
    }

    sealed class PinChipForm : Form
    {
        public const int WM_WINV_SIGNAL = 0x8000 + 100;
        public const int WM_HIDE_SIGNAL = 0x8000 + 101;

        public event Action WinVSignal;
        public event Action HideSignal;

        private readonly Action _onClick;
        private int _count;
        private bool _hover;
        private bool _expanded;
        private float _scale = 1f;
        private Font _font;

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

        public PinChipForm(Action onClick)
        {
            _onClick = onClick;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(255, 32, 32, 38);
            _font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);

            MouseEnter += (s, e) => { _hover = true; Invalidate(); };
            MouseLeave += (s, e) => { _hover = false; Invalidate(); };
            MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) _onClick(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDwmStyle();
            ApplyDpiLayout();
        }

        private void ApplyDwmStyle()
        {
            try
            {
                int pref = 2; // DWMWCP_ROUND
                Native.DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
                int dark = 1;
                Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            }
            catch { }
        }

        public void ApplyDpiLayout()
        {
            uint dpi = IsHandleCreated ? Native.GetWindowDpi(Handle) : 96u;
            _scale = Math.Max(1f, dpi / 96f);
            if (_font != null) _font.Dispose();
            _font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
            Size = new DrawingSize((int)Math.Round(78 * _scale), (int)Math.Round(36 * _scale));
            Invalidate();
        }

        public void SetCount(int count)
        {
            _count = count;
            Invalidate();
        }

        public void SetExpanded(bool expanded)
        {
            _expanded = expanded;
            Invalidate();
        }

        public void ShowNoActivateAt(int x, int y)
        {
            Visible = true;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Invalidate();
        }

        public void HideFast()
        {
            Native.ShowWindow(Handle, Native.SW_HIDE);
            Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg = _expanded ? Color.FromArgb(255, 37, 99, 235)
                     : _hover    ? Color.FromArgb(255, 52, 54, 64)
                                 : Color.FromArgb(255, 32, 32, 38);
            Color border = _expanded ? Color.FromArgb(255, 96, 165, 250)
                                     : Color.FromArgb(255, 78, 82, 96);

            using (var br = new SolidBrush(bg))
                g.FillRectangle(br, ClientRectangle);
            using (var pen = new Pen(border, Math.Max(1f, _scale)))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

            string text = "📌 " + _count;
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var fg = new SolidBrush(Color.White))
                g.DrawString(text, _font, fg, new RectangleF(0, 0, Width, Height), sf);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_WINV_SIGNAL)
            {
                var h = WinVSignal;
                if (h != null) h();
                return;
            }
            if (m.Msg == WM_HIDE_SIGNAL)
            {
                var h = HideSignal;
                if (h != null) h();
                return;
            }
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(Native.MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }
    }

    sealed class PinDrawerForm : Form
    {
        public const int WM_WHEEL_SCROLL = 0x8000 + 102;
        public event Action<int> WheelScrollSignal;

        private readonly Action<PinEntry> _onPinClicked;
        private readonly Action _onCloseRequested;

        private List<PinEntry> _pins = new List<PinEntry>();
        private List<CardLayout> _layouts = new List<CardLayout>();
        private float _scale = 1f;
        private int _headerH;
        private int _totalContentH;
        private int _scrollOffset;
        private int _hoverIndex = -1;
        private bool _draggingThumb;
        private int _dragStartY;
        private int _dragStartScroll;

        private Font _titleFont;
        private Font _countFont;
        private Font _textFont;
        private Font _metaFont;
        private Font _badgeFont;

        private readonly Color _bg = Color.FromArgb(255, 28, 28, 32);
        private readonly Color _card = Color.FromArgb(255, 42, 42, 48);
        private readonly Color _cardHover = Color.FromArgb(255, 58, 63, 76);
        private readonly Color _accent = Color.FromArgb(255, 96, 165, 250);
        private readonly Color _border = Color.FromArgb(255, 72, 74, 86);
        private readonly Color _muted = Color.FromArgb(255, 148, 154, 170);

        struct CardLayout
        {
            public Rectangle Rect;
            public PinEntry Entry;
        }

        public int ScrollOffset { get { return _scrollOffset; } }
        public int MaxScroll
        {
            get
            {
                int viewH = Math.Max(1, Height - _headerH - S(8));
                return Math.Max(0, _totalContentH - viewH);
            }
        }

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

        public PinDrawerForm(Action<PinEntry> onPinClicked, Action onCloseRequested)
        {
            _onPinClicked = onPinClicked;
            _onCloseRequested = onCloseRequested;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = _bg;
            ForeColor = Color.WhiteSmoke;

            InitFonts();

            MouseMove += OnCanvasMouseMove;
            MouseLeave += (s, e) => { if (!_draggingThumb && _hoverIndex != -1) { _hoverIndex = -1; Invalidate(); } };
            MouseDown += OnCanvasMouseDown;
            MouseUp += (s, e) => { _draggingThumb = false; };
        }

        private void InitFonts()
        {
            DisposeFonts();
            _titleFont = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold);
            _countFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            _textFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            _metaFont = new Font("Segoe UI", 8f, FontStyle.Regular);
            _badgeFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        }

        private void DisposeFonts()
        {
            if (_titleFont != null) _titleFont.Dispose();
            if (_countFont != null) _countFont.Dispose();
            if (_textFont != null) _textFont.Dispose();
            if (_metaFont != null) _metaFont.Dispose();
            if (_badgeFont != null) _badgeFont.Dispose();
        }

        private int S(double dip) { return (int)Math.Round(dip * _scale); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDwmStyle();
            ApplyDpiLayout();
        }

        private void ApplyDwmStyle()
        {
            try
            {
                int pref = 2; // DWMWCP_ROUND
                Native.DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
                int dark = 1;
                Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            }
            catch { }
        }

        public void ApplyDpiLayout()
        {
            uint dpi = IsHandleCreated ? Native.GetWindowDpi(Handle) : 96u;
            _scale = Math.Max(1f, dpi / 96f);
            InitFonts();
            _headerH = S(40);
            int w = S(320);
            int h = S(420);
            var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
            if (h > scr.Height - S(80)) h = Math.Max(S(240), scr.Height - S(80));
            Size = new DrawingSize(w, h);
            RebuildLayout();
            Invalidate();
        }

        public void SetPins(List<PinEntry> pins)
        {
            _pins = pins ?? new List<PinEntry>();
            _scrollOffset = 0;
            RebuildLayout();
            Invalidate();
        }

        private void RebuildLayout()
        {
            var list = new List<CardLayout>(_pins.Count);
            int padX = S(10);
            int sbReserve = S(10);
            int cardW = Math.Max(S(180), Width - padX * 2 - sbReserve);
            int innerPadX = S(10);
            int innerPadY = S(8);
            int badgeW = S(26);
            int textW = Math.Max(S(100), cardW - innerPadX * 2 - badgeW);
            int y = S(4);

            using (var g = CreateGraphics())
            {
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                int maxTextH = (int)Math.Ceiling(_textFont.GetHeight(g) * 2.2);
                int metaH = (int)Math.Ceiling(_metaFont.GetHeight(g));

                foreach (var p in _pins)
                {
                    var measured = TextRenderer.MeasureText(g, p.Preview, _textFont,
                        new DrawingSize(textW, maxTextH),
                        TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    int th = Math.Min(maxTextH, Math.Max((int)_textFont.GetHeight(g), measured.Height));
                    int cardH = innerPadY * 2 + th + S(4) + metaH;
                    list.Add(new CardLayout
                    {
                        Rect = new Rectangle(padX, y, cardW, cardH),
                        Entry = p
                    });
                    y += cardH + S(6);
                }
            }

            _layouts = list;
            _totalContentH = y + S(4);
            ClampScroll();
        }

        public void ScrollByDelta(int wheelDelta)
        {
            int step = Math.Max(S(24), (int)Math.Round(S(56) * (Math.Abs(wheelDelta) / 120.0)));
            int dir = wheelDelta > 0 ? -1 : 1; // wheel up -> smaller offset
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

        private Rectangle GetScrollbarThumbRect()
        {
            int max = MaxScroll;
            if (max <= 0) return Rectangle.Empty;
            int trackTop = _headerH + S(4);
            int trackH = Math.Max(S(40), Height - trackTop - S(8));
            int viewH = Math.Max(1, Height - _headerH - S(8));
            int thumbH = Math.Max(S(28), (int)Math.Round((double)trackH * viewH / _totalContentH));
            int thumbY = trackTop + (int)Math.Round((double)(trackH - thumbH) * _scrollOffset / max);
            int thumbW = S(4);
            return new Rectangle(Width - S(8), thumbY, thumbW, thumbH);
        }

        private void UpdateHoverFromCursor()
        {
            var pt = PointToClient(Cursor.Position);
            int idx = HitTestCard(pt);
            if (idx != _hoverIndex)
            {
                _hoverIndex = idx;
                Cursor = (idx >= 0) ? Cursors.Hand : Cursors.Default;
            }
        }

        private int HitTestCard(DrawingPoint pt)
        {
            if (pt.Y < _headerH) return -1;
            int cy = pt.Y - _headerH + _scrollOffset;
            for (int i = 0; i < _layouts.Count; i++)
            {
                var r = _layouts[i].Rect;
                if (pt.X >= r.Left && pt.X <= r.Right && cy >= r.Top && cy <= r.Bottom)
                    return i;
            }
            return -1;
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingThumb)
            {
                int max = MaxScroll;
                if (max > 0)
                {
                    int trackH = Math.Max(S(40), Height - _headerH - S(12));
                    int dy = e.Y - _dragStartY;
                    _scrollOffset = _dragStartScroll + (int)Math.Round((double)dy * max / Math.Max(1, trackH - S(28)));
                    ClampScroll();
                    Invalidate();
                }
                return;
            }

            int idx = HitTestCard(e.Location);
            if (idx != _hoverIndex)
            {
                _hoverIndex = idx;
                Cursor = (idx >= 0) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        private void OnCanvasMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            var thumb = GetScrollbarThumbRect();
            if (!thumb.IsEmpty)
            {
                var hitTrack = new Rectangle(Width - S(14), _headerH, S(14), Height - _headerH);
                if (hitTrack.Contains(e.Location))
                {
                    _draggingThumb = true;
                    _dragStartY = e.Y;
                    _dragStartScroll = _scrollOffset;
                    return;
                }
            }

            int idx = HitTestCard(e.Location);
            if (idx >= 0 && idx < _layouts.Count)
            {
                _onPinClicked(_layouts[idx].Entry);
            }
        }

        public void ShowNoActivateAt(int x, int y)
        {
            Visible = true;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Invalidate();
        }

        public void HideFast()
        {
            _draggingThumb = false;
            _hoverIndex = -1;
            Native.ShowWindow(Handle, Native.SW_HIDE);
            Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Background
            g.Clear(_bg);

            // Header
            int padX = S(12);
            TextRenderer.DrawText(g, "📌 Đã ghim", _titleFont,
                new Rectangle(padX, 0, Width - S(100), _headerH),
                Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, _pins.Count + " mục", _countFont,
                new Rectangle(Width - S(96), 0, S(84), _headerH),
                _accent, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);

            // Header divider
            using (var div = new Pen(Color.FromArgb(255, 50, 52, 62), 1f))
                g.DrawLine(div, padX, _headerH - 1, Width - padX, _headerH - 1);

            // Clip cards viewport
            var clipRect = new Rectangle(0, _headerH, Width, Height - _headerH - S(4));
            g.SetClip(clipRect);

            if (_layouts.Count == 0)
            {
                TextRenderer.DrawText(g, "Chưa có mục ghim nào.\nNhấn biểu tượng ghim trong Win + V để thêm.",
                    _textFont, new Rectangle(padX, _headerH + S(16), Width - padX * 2, S(80)),
                    _muted, TextFormatFlags.WordBreak | TextFormatFlags.Left);
            }
            else
            {
                int innerPadX = S(10);
                int innerPadY = S(8);
                int badgeW = S(26);
                int radius = S(6);

                for (int i = 0; i < _layouts.Count; i++)
                {
                    var lay = _layouts[i];
                    int drawY = _headerH + lay.Rect.Top - _scrollOffset;
                    int drawH = lay.Rect.Height;
                    if (drawY + drawH < _headerH || drawY > Height) continue;

                    var r = new Rectangle(lay.Rect.Left, drawY, lay.Rect.Width, drawH);
                    Color cardBg = (i == _hoverIndex) ? _cardHover : _card;

                    using (var path = RoundedRect(r, radius))
                    using (var br = new SolidBrush(cardBg))
                    {
                        g.FillPath(br, path);
                    }

                    // Index badge
                    TextRenderer.DrawText(g, (i + 1).ToString(), _badgeFont,
                        new Rectangle(r.Left + innerPadX, r.Top + innerPadY, badgeW, S(22)),
                        _accent, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix);

                    // Preview text
                    int textX = r.Left + innerPadX + badgeW;
                    int textW = r.Width - innerPadX * 2 - badgeW;
                    int metaH = (int)Math.Ceiling(_metaFont.GetHeight(g));
                    int textH = Math.Max(S(18), r.Height - innerPadY * 2 - metaH - S(4));
                    TextRenderer.DrawText(g, lay.Entry.Preview, _textFont,
                        new Rectangle(textX, r.Top + innerPadY, textW, textH),
                        Color.WhiteSmoke,
                        TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    // Meta line
                    string meta = lay.Entry.KindTag + " · " + lay.Entry.Timestamp.ToLocalTime().ToString("dd/MM HH:mm");
                    TextRenderer.DrawText(g, meta, _metaFont,
                        new Rectangle(textX, r.Bottom - innerPadY - metaH, textW, metaH),
                        _muted, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
                }
            }

            g.ResetClip();

            // Thin scrollbar
            var thumb = GetScrollbarThumbRect();
            if (!thumb.IsEmpty)
            {
                using (var path = RoundedRect(thumb, Math.Max(2, thumb.Width / 2)))
                using (var br = new SolidBrush(Color.FromArgb(190, 125, 132, 152)))
                    g.FillPath(br, path);
            }

            // Outer border
            using (var pen = new Pen(_border, Math.Max(1f, _scale)))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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
            if (m.Msg == WM_WHEEL_SCROLL)
            {
                int delta = m.WParam.ToInt32();
                var h = WheelScrollSignal;
                if (h != null) h(delta);
                return;
            }
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(Native.MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeFonts();
            base.Dispose(disposing);
        }
    }

    static class Native
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MOUSEWHEEL = 0x020A;
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int MA_NOACTIVATE = 3;

        public const int VK_LWIN = 0x5B;
        public const int VK_RWIN = 0x5C;
        public const int VK_V = 0x56;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12;
        public const int VK_SHIFT = 0x10;
        public const int VK_ESCAPE = 0x1B;

        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        public delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] public static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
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

        public static List<IntPtr> FindAllTextInputHostWindows()
        {
            var res = new List<IntPtr>();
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
                            res.Add(hWnd);
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return res;
        }

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize, flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT rcCaret;
        }
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion U; }
        [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public MOUSEINPUT mi; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private static INPUT KeyInput(ushort vk, bool up)
        {
            return new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } } };
        }
        public static void SendKeyTap(ushort vk)
        {
            var inputs = new[] { KeyInput(vk, false), KeyInput(vk, true) };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
        public static void SendCtrlV()
        {
            var inputs = new[] { KeyInput(VK_CONTROL, false), KeyInput(VK_V, false), KeyInput(VK_V, true), KeyInput(VK_CONTROL, true) };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }
}
