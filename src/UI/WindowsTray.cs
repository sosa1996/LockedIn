using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace LockedIn;

// Reuse the WPF window's message pump for taskbar events. No second UI
// framework, hidden window or extra thread is needed for the tray.
internal sealed class WindowsTray : IDisposable
{
    const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    const uint Message = 1, Icon = 2, Tip = 4, Info = 16, ShowTip = 128;
    const int Callback = 0x8000 + 313;
    static readonly uint ExplorerStarted = RegisterWindowMessageW("TaskbarCreated");
    readonly HwndSource source;
    readonly System.Drawing.Icon icon;
    readonly Signal notify;
    readonly Action open, dismissed;
    readonly (string Text, Action Select)[] commands;
    readonly bool rtl;
    IconData data;
    bool present, disposed;
    internal delegate bool Signal(uint operation, ref IconData data);
    internal WindowsTray(Window owner, string title, Action open, Action dismissed,
        (string Text, Action Select)[] commands, Signal? notify = null)
    {
        source = HwndSource.FromHwnd(new WindowInteropHelper(owner).Handle);
        using var resource = Application.GetResourceStream(new Uri("pack://application:,,,/LockedIn;component/Assets/LockedIn.ico")).Stream;
        icon = new System.Drawing.Icon(resource, 32, 32);
        data = new IconData
        {
            Size = (uint)Marshal.SizeOf<IconData>(), Window = source.Handle, Id = 1,
            CallbackMessage = Callback, IconHandle = icon.Handle, Tip = Limit(title, 127),
            Info = "", Title = ""
        };
        this.open = open;
        this.dismissed = dismissed;
        this.commands = commands;
        this.notify = notify ?? Shell_NotifyIconW;
        rtl = owner.FlowDirection == FlowDirection.RightToLeft;
        source.AddHook(Receive);
    }
    internal bool Visible
    {
        get => present;
        set
        {
            if (disposed || value == present) return;
            if (value)
            {
                data.Flags = Message | Icon | Tip | ShowTip;
                if (!(present = notify(Add, ref data))) return;
                data.Version = 4;
                notify(SetVersion, ref data);
            }
            else
            {
                notify(Delete, ref data);
                present = false;
            }
        }
    }
    static string Limit(string s, int max) => s.Length <= max ? s :
        s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)];
    internal void ShowBalloonTip(string title, string body)
    {
        Visible = true;
        if (!present) return;
        var message = data;
        message.Flags = Info;
        message.Title = Limit(title, 63);
        message.Info = Limit(body, 255);
        notify(Modify, ref message);
    }
    nint Receive(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (disposed || !present) return 0;
        if (ExplorerStarted != 0 && msg == ExplorerStarted)
        {
            present = false;
            Visible = true;
            if (!present) open(); // Don't leave a hidden window unreachable.
        }
        else if (msg == Callback)
        {
            handled = true;
            Dispatch((int)(l & 0xffff));
        }
        return 0;
    }
    internal void Dispatch(int code)
    {
        if (disposed || !present) return;
        switch (code)
        {
            case 0x400: case 0x401: case 0x405: // select, keyboard select, balloon click
            case 0x202: // left button up on older shells
                open();
                break;
            case 0x403: case 0x404: // balloon dismissed or timed out
                dismissed();
                break;
            case 0x7b: case 0x205: // context menu, legacy right button up
                ShowMenu();
                break;
        }
    }
    void ShowMenu()
    {
        if (!GetCursorPos(out var point)) return;
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        uint selected;
        try
        {
            for (int i = 0; i < commands.Length; i++)
                AppendMenuW(menu, 0, (nuint)(i + 1), commands[i].Text);
            SetForegroundWindow(data.Window);
            selected = TrackPopupMenuEx(menu, 0x102u | (rtl ? 0x8000u : 0u), point.X, point.Y, data.Window, 0);
            PostMessageW(data.Window, 0, 0, 0);
        }
        finally { DestroyMenu(menu); }
        if (!disposed && selected > 0 && selected <= commands.Length) commands[selected - 1].Select();
    }
    public void Dispose()
    {
        if (disposed) return;
        Visible = false;
        disposed = true;
        if (!source.IsDisposed) source.RemoveHook(Receive);
        icon.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct IconData
    {
        internal uint Size;
        internal nint Window;
        internal uint Id, Flags, CallbackMessage;
        internal nint IconHandle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Tip;
        internal uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Info;
        internal uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string Title;
        internal uint InfoFlags;
        internal Guid Guid;
        internal nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Position { internal int X, Y; }
    [DllImport("shell32.dll", ExactSpelling = true)] static extern bool Shell_NotifyIconW(uint action, ref IconData data);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Position point);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern bool AppendMenuW(nint menu, uint flags, nuint id, string label);
    [DllImport("user32.dll")] static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint reserved);
}
