using System.ComponentModel;
using System.Windows.Shell;
using Microsoft.Win32;

namespace LockedIn;

public sealed partial class MainWindow : Window
{
    internal readonly Vault vault;
    internal Preferences prefs;
    internal List<Account> accounts;
    readonly CancellationTokenSource lifetime = new();
    internal bool TestMode
    {
        get;
    }
    internal MainWindow(string directory, bool testing = false)
    {
        TestMode = testing;
        AnimateMail = !testing;
        vault = new Vault(directory);
        prefs = vault.LoadPreferences();
        accounts = vault.Accounts();
        // Read the first page while WPF builds the shell. No network request or
        // unread-count scan needs to finish before the inbox can be painted.
        var initial = ActiveQuery();
        openingPage = (initial, ReadPage(initial, null));
        ApplyTheme(prefs);
        StyleWindow(this, AppTitle);
        ResizeMode = ResizeMode.CanResize;
        WindowStyle = WindowStyle.SingleBorderWindow;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 45,
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false
        });
        MinWidth = 740;
        MinHeight = 490;
        bool restored = prefs.X.HasValue && prefs.Y.HasValue;
        var area = SystemParameters.WorkArea;
        Width = Math.Clamp(prefs.Width, MinWidth, Math.Max(MinWidth, restored || testing ? SystemParameters.VirtualScreenWidth : area.Width - 24));
        Height = Math.Clamp(prefs.Height, MinHeight, Math.Max(MinHeight, restored || testing ? SystemParameters.VirtualScreenHeight : area.Height - 20));
        if (prefs.X is double x && prefs.Y is double y && double.IsFinite(x) && double.IsFinite(y))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = x;
            Top = y;
        }
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (!testing)
        {
            SourceInitialized += (_, _) => FitMonitor();
            SystemEvents.DisplaySettingsChanged += OnDisplayChange;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        if (prefs.Maximized)
            WindowState = WindowState.Maximized;
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            SystemEvents.UserPreferenceChanged -= OnSystemTheme;
            SystemEvents.DisplaySettingsChanged -= OnDisplayChange;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            lifetime.Cancel();
            StopServices();
            vault.Dispose();
        };
        SystemEvents.UserPreferenceChanged += OnSystemTheme;
        try
        {
            InitializeShell();
        }
        catch { SystemEvents.UserPreferenceChanged -= OnSystemTheme; SystemEvents.DisplaySettingsChanged -= OnDisplayChange; SystemEvents.PowerModeChanged -= OnPowerModeChanged; vault.Dispose(); throw; }
    }
    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.InvokeAsync(() => { if (!closing && !lifetime.IsCancellationRequested) ScheduleUpdates(); });
    }
    void OnDisplayChange(object? sender, EventArgs e) => Dispatcher.InvokeAsync(FitMonitor);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public uint Size;
        public NativeRect Bounds, Work;
        public uint Flags;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern uint GetDoubleClickTime();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    void FitMonitor()
    {
        if (TestMode || lifetime.IsCancellationRequested || WindowState != WindowState.Normal)
            return;
        // Compare native pixels on both sides. WPF's DIP coordinates cannot be
        // compared directly to a secondary monitor's physical working area.
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r))
            return;
        var monitor = new MonitorInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2 /* nearest */), ref monitor))
            return;
        var area = monitor.Work;
        int width = Math.Min(area.Right - area.Left, r.Right - r.Left), height = Math.Min(area.Bottom - area.Top, r.Bottom - r.Top);
        if (width <= 0 || height <= 0)
            return;
        int left = Math.Clamp(r.Left, area.Left, area.Right - width), top = Math.Clamp(r.Top, area.Top, area.Bottom - height);
        if (left != r.Left || top != r.Top || width != r.Right - r.Left || height != r.Bottom - r.Top)
            SetWindowPos(hwnd, IntPtr.Zero, left, top, width, height, 0x0004 | 0x0010);
    }
    void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartServices();
    }
    void OnSystemTheme(object sender, UserPreferenceChangedEventArgs e)
    {
        if (prefs.Theme == Theme.System && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            Dispatcher.InvokeAsync(() => { if (!lifetime.IsCancellationRequested) { ApplyTheme(prefs); RefreshShell(); } });
    }
    void OnClosing(object? sender, CancelEventArgs e)
    {
        BeforeClose(e);
        if (e.Cancel)
            return;
        var b = RestoreBounds;
        if (!b.IsEmpty && double.IsFinite(b.X) && b.Width > 0)
        {
            prefs.X = b.X;
            prefs.Y = b.Y;
            prefs.Width = b.Width;
            prefs.Height = b.Height;
        }
        prefs.Maximized = WindowState == WindowState.Maximized;
        vault.Save(prefs);
    }
    partial void BeforeClose(CancelEventArgs e);
    partial void InitializeShell();
    partial void RefreshShell();
    partial void StartServices();
    partial void StopServices();
}
