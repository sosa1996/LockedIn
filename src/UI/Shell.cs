using System.Windows.Shell;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;

namespace LockedIn;

public sealed partial class MainWindow
{
    internal Page page = Page.Mail;
    internal string account = Ids.All, folder = Folders.Inbox, term = "";
    internal bool other;
    internal Filter filter;
    internal Sort sort;
    int ribbonTab;
    bool shellReady;
    int layoutBand;
    Button accountProfile = null!;
    bool ShowMailFolders => prefs.FolderPane && WorkspaceWidth >= 675;
    double MailFolderWidth => ShowMailFolders ? Math.Clamp(prefs.FoldersWidth, 166, Math.Max(166, Math.Min(360, WorkspaceWidth * .30))) : 7;
    bool ShowRight => prefs.Pane == Pane.Right && WorkspaceWidth - MailFolderWidth >= 660;
    int LayoutBand => page == Page.Mail ? (ShowMailFolders ? 2 : 0) + (ShowRight ? 1 : 0) :
        WorkspaceWidth > 1020 ? 4 : WorkspaceWidth > 860 ? 3 : WorkspaceWidth >= 760 ? 2 : WorkspaceWidth >= 675 ? 1 : 0;
    TextBox search = null!;
    Popup suggestions = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PopupAnimation = PopupAnimation.Fade };
    readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(170) };
    readonly DispatcherTimer toastTimer = new();
    readonly DispatcherTimer resizeDelay = new() { Interval = TimeSpan.FromMilliseconds(160) };
    Border work = null!, dayHost = null!, rail = null!, ribbon = null!, tabs = null!, toast = null!;
    Grid host = null!, area = null!;
    internal string AccountTitle(string id) => id switch { Ids.All => AllAccounts, Ids.Local => LocalTitle, _ => accounts.FirstOrDefault(a => a.Id == id)?.Address ?? LocalTitle };
    internal Account? CurrentAccount => accounts.FirstOrDefault(a => a.Id == account) ?? accounts.FirstOrDefault(a => a.Id == prefs.DefaultAccount) ?? accounts.FirstOrDefault();
    double ClientWidth => ActualWidth > 0 ? ActualWidth : Width;
    double WorkspaceWidth => ClientWidth - 52 - (prefs.MyDay ? 306 : 0);
    partial void InitializeShell()
    {
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); Suggest(); };
        resizeDelay.Tick += (_, _) =>
        {
            resizeDelay.Stop();
            if (!shellReady)
                return;
            if (Math.Abs(ribbonWidth - WorkspaceWidth) >= 1) DrawRibbon();
            if (layoutBand != LayoutBand)
                DrawPage();
        };
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); toast.Visibility = Visibility.Collapsed; };
        SizeChanged += (_, _) => { resizeDelay.Stop(); resizeDelay.Start(); };
        PreviewKeyDown += Keys;
        ContentRendered += (_, _) => { if (page == Page.Mail && IsActive) messages?.Focus(); };
        RefreshShell();
    }
    partial void RefreshShell()
    {
        if (shellReady) accounts = vault.Accounts();
        shellReady = false;
        suggestions.IsOpen = false;
        FlowDirection = Direction;
        layoutBand = LayoutBand;
        host = Rows(46, -2);
        host.SetResourceReference(Panel.BackgroundProperty, "Canvas");
        var top = TitleArea();
        top.Pos(host);
        area = Cols(52, -2, -1);
        area.Pos(host, 0, 1);
        rail = new Border { Background = B("Rail") }.Pos(area);
        var mid = Rows(34, -1, -2).Pos(area, 1);
        tabs = new Border { Background = B("Canvas") }.Pos(mid);
        ribbon = new Border().Pos(mid, 0, 1);
        work = new Border().Pos(mid, 0, 2);
        dayHost = new Border().Pos(area, 2);
        toast = Card(null, 7, 0, Dark ? "Surface" : "Text", false);
        toast.HorizontalAlignment = HorizontalAlignment.Left;
        toast.VerticalAlignment = VerticalAlignment.Bottom;
        toast.Margin = new Thickness(68, 0, 12, 18);
        toast.MaxWidth = 540;
        toast.Visibility = Visibility.Collapsed;
        Panel.SetZIndex(toast, 50);
        toast.Pos(host, 0, 1);
        var frame = new Border { Child = host, BorderBrush = B("Stroke"), BorderThickness = new Thickness(1) };
        Content = frame;
        layoutFrame = frame;
        FitCaption();
        DrawRail();
        DrawTabs();
        DrawRibbon();
        DrawPage();
        DrawDay();
        shellReady = true;
    }
    Border layoutFrame = null!;
    Button maxCaption = null!;
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        FitCaption();
        NoteActivity();
        if (WindowState != WindowState.Minimized) _ = readingGraphics?.SleepImages(false);
        if (WindowState == WindowState.Minimized && prefs.Tray && !TestMode)
            MinimizeToTray();
    }
    void FitCaption()
    {
        if (layoutFrame == null)
            return;
        var zoom = WindowState == WindowState.Maximized;
        layoutFrame.Padding = zoom ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 4) : new Thickness(0);
        maxCaption.Content = Icon(zoom ? "\uE923" : "\uE922", 12);
        maxCaption.Hint(zoom ? L("Restore", "استعادة") : L("Maximize", "تكبير"));
    }
    static T Clickable<T>(T item) where T : FrameworkElement
    {
        WindowChrome.SetIsHitTestVisibleInChrome(item, true);
        return item;
    }
    Grid TitleArea()
    {
        var g = Cols(-1, -2, -1);
        g.Background = B("TitleBar");
        var brand = H(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/LockedIn;component/Assets/LockedIn.png")), Width = 29, Height = 29 }.Space(12, 0, 10, 0),
            Txt(AppTitle, 17, "Text", true));
        brand.Width = Math.Clamp(prefs.FolderPane ? prefs.FoldersWidth + 52 : 188, 156, 317);
        brand.Pos(g);
        var bar = Cols(37, -2, 32, 36);
        var searchPanel = Card(bar, 5, 0, "Search", false);
        searchPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        searchPanel.MaxWidth = 565;
        searchPanel.Height = 32;
        Clickable(searchPanel).Pos(holderGrid(), 0);
        Grid holderGrid()
        {
            var line = Cols(-2);
            line.MaxWidth = 565;
            line.HorizontalAlignment = HorizontalAlignment.Stretch;
            line.Pos(g, 1);
            return line;
        }
        search = Box(term);
        search.Background = Brushes.Transparent;
        search.Padding = new Thickness(0, 3, 4, 3);
        search.BorderThickness = new Thickness(0);
        search.Named(SearchText);
        search.MaxLength = 1024;
        var label = Txt(SearchText, 14, "Muted").Pos(bar, 1);
        label.IsHitTestVisible = false;
        search.Pos(bar, 1);
        IB(SearchIcon, SearchText + "  Ctrl+E", () => { search.Focus(); search.SelectAll(); }, 15, 36, "AccentText").Pos(bar);
        var clear = IB(Cross, L("Clear search", "مسح البحث"), ClearSearch, 12, 30).Pos(bar, 2);
        IB("\uE71C", L("Advanced search", "بحث متقدم"), AdvancedSearch, 15, 34).Pos(bar, 3);
        void ShowHint()
        {
            label.ShowIf(search.Text.Length == 0);
            clear.ShowIf(search.Text.Length > 0);
        }
        ShowHint();
        search.TextChanged += (_, _) => { ShowHint(); searchDelay.Stop(); if (search.IsKeyboardFocusWithin) searchDelay.Start(); };
        search.GotKeyboardFocus += (_, _) => { if (search.Text.Length > 0) searchDelay.Start(); };
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                RunSearch(search.Text);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ClearSearch();
                e.Handled = true;
            }
        };
        suggestions.PlacementTarget = searchPanel;
        var buttons = H();
        buttons.VerticalAlignment = VerticalAlignment.Center;
        buttons.Children.Add(IB(CalendarIcon, MyDayText, ToggleDay, 18, 40).Space(8, 0, 0, 0));
        buttons.Children.Add(IB("\uE7E7", L("Reminders and sync activity", "التذكيرات ونشاط المزامنة"), () => Activity(), 17, 40));
        buttons.Children.Add(IB(SettingsIcon, SettingsText, () => Settings(), 18, 40));
        var profile = new Button
        {
            Width = 38,
            Padding = new Thickness(2),
            Height = 38
        }.Hint(L("Accounts", "الحسابات")).Space(2, 0, 10, 0);
        accountProfile = profile;
        RefreshProfile();
        profile.Click += (_, _) => PopupMenu(profile, AccountMenu());
        buttons.Children.Add(profile);
        var min = IB("\uE921", L("Minimize", "تصغير"), () => WindowState = WindowState.Minimized, 12, 46);
        maxCaption = IB("\uE922", L("Maximize", "تكبير"), () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, 12, 46);
        var close = IB("\uE8BB", CloseText, Close, 12, 46);
        close.MouseEnter += (_, _) => { close.Background = Solid("#C42B1C"); close.Foreground = Brushes.White; };
        close.MouseLeave += (_, _) => { close.Background = Brushes.Transparent; close.ClearValue(Control.ForegroundProperty); };
        foreach (var b in new[] { min, maxCaption, close })
        {
            b.Height = 44;
            buttons.Children.Add(b);
        }
        Clickable(buttons).Pos(g, 2);
        return g;
    }
    void RefreshProfile()
    {
        if (accountProfile == null)
            return;
        accountProfile.Content = CurrentAccount is Account a ? AvatarView(a.Display.Length == 0 ? a.Address : a.Display, 29) : Icon("\uE77B", 18, "AccentText");
        accountProfile.Hint(L("Accounts", "الحسابات") + " · " + AccountTitle(account));
    }
    Control[] AccountMenu()
    {
        List<Control> list = [Item(AllAccounts, () => OpenFolder(Ids.All, Folders.Inbox), MailIcon, check: account == Ids.All)];
        foreach (var a in accounts)
            list.Add(Item(a.Address, () => OpenFolder(a.Id, Folders.Inbox), "\uE77B", check: account == a.Id));
        list.Add(new Separator());
        list.Add(Item(AddAccountText, () => AccountEditor(), Plus));
        list.Add(Item(L("Manage accounts", "إدارة الحسابات"), () => Settings("accounts"), SettingsIcon));
        return list.ToArray();
    }
    void DrawRail()
    {
        var container = new DockPanel();
        var lower = V(IB("\uE897", L("Help and shortcuts", "المساعدة والاختصارات"), Help, 18, 40).Space(6, 2, 6, 11));
        lower.DockAt(container, Dock.Bottom);
        var apps = V().Space(0, 5, 0, 0);
        void Add(Page p, string name, string glyph, string light, string dark)
        {
            bool active = page == p;
            var i = Icon(glyph, 21);
            i.Foreground = active ? B("AccentText") : Solid(Dark ? dark : light);
            var b = new Button
            {
                Content = i,
                Width = 40,
                Height = 41,
                Padding = new Thickness(4),
                Background = active ? B("Surface") : Brushes.Transparent
            }.Hint(name + "   Ctrl+" + ((int)p + 1));
            b.Click += (_, _) => Navigate(p);
            var row = Cols(4, -2, 4);
            row.Height = 49;
            if (active)
                new Border { CornerRadius = new CornerRadius(2), Background = B("Brand"), Height = 28, Width = 3 }.Pos(row);
            b.Pos(row, 1);
            apps.Children.Add(row);
        }
        Add(Page.Mail, MailText, MailIcon, "#0F6CBD", "#78BDF3");
        Add(Page.Calendar, CalendarText, CalendarIcon, "#1477C9", "#6CB8F5");
        Add(Page.People, PeopleText, PeopleIcon, "#087F8C", "#67D2DA");
        Add(Page.Tasks, TasksText, CheckMark, "#4F61BB", "#A8AEFF");
        apps.Children.Add(Line().Space(11, 6, 11, 7));
        var open = IB("\uE8E5", L("Open mail files", "فتح ملفات بريد"), () => ImportMail(), 19, 40, "Muted");
        open.Height = 40;
        apps.Children.Add(open);
        container.Children.Add(apps);
        rail.Child = container;
    }
    Button Tab(string text, bool active, Action clicked, double size = 14)
    {
        var b = Btn(text, clicked);
        b.Padding = new Thickness(9, 1, 9, 0);
        var t = Txt(text, size, active ? "Text" : "Muted", active);
        var stack = Rows(-2, 3);
        t.Pos(stack);
        new Border { CornerRadius = new CornerRadius(1.5), Background = active ? B("AccentText") : Brushes.Transparent }.Pos(stack, 0, 1);
        b.VerticalContentAlignment = VerticalAlignment.Stretch;
        b.Content = stack;
        return b;
    }
    void DrawTabs()
    {
        var g = Cols(-1, -2, -1);
        IB("\uE700", L("Toggle folder pane", "تبديل جزء المجلدات"), ToggleFolders, 16, 40).Space(7, 0, 3, 0).Pos(g);
        var strip = H().Pos(g, 1);
        string[] names = [L("Home", "الصفحة الرئيسية"), L("View", "عرض"), L("Help", "تعليمات")];
        for (int i = 0; i < names.Length; i++)
        {
            int n = i;
            strip.Children.Add(Tab(names[n], ribbonTab == i, () => { ribbonTab = n; prefs.Ribbon = true; DrawTabs(); DrawRibbon(); }));
        }
        var right = H().Space(0, 0, 12, 0).Pos(g, 2);
        if (prefs.Offline)
            right.Children.Add(Btn(L("Working offline", "العمل دون اتصال"), ToggleOffline, "\uE8CD"));
        if (!prefs.Ribbon)
            right.Children.Add(IB(Down, L("Show ribbon", "إظهار الشريط"), ToggleRibbon, 11));
        tabs.Child = g;
    }
    void ToggleRibbon()
    {
        prefs.Ribbon = !prefs.Ribbon;
        DrawTabs();
        DrawRibbon();
        vault.Save(prefs);
    }
    void ToggleFolders()
    {
        double threshold = page switch
        {
            Page.Mail => 675,
            Page.Calendar => 861,
            _ => 760
        };
        if (WorkspaceWidth < threshold && prefs.MyDay)
        {
            prefs.MyDay = false;
            prefs.FolderPane = true;
            DrawDay();
            DrawRibbon();
        }
        else
            prefs.FolderPane = !prefs.FolderPane;
        vault.Save(prefs);
        DrawPage();
    }
    void ToggleDay()
    {
        prefs.MyDay = !prefs.MyDay;
        vault.Save(prefs);
        DrawDay();
        DrawPage();
        DrawRibbon();
    }
    void ToggleOffline()
    {
        prefs.Offline = !prefs.Offline;
        vault.Save(prefs);
        DrawTabs();
        DrawRibbon();
        NetworkChanged();
        if (page == Page.Mail && SelectedCount == 1 && prefs.Pane != Pane.Off) OnSelection();
        Toast(prefs.Offline ? L("Working offline", "العمل دون اتصال") : L("Back online", "العمل عبر الإنترنت"));
    }
    void DrawDay()
    {
        dayHost.ShowIf(prefs.MyDay);
        dayHost.Width = prefs.MyDay ? 306 : 0;
        if (prefs.MyDay)
            BuildMyDay(dayHost);
        else
            dayHost.Child = null;
    }
    internal void Navigate(Page target)
    {
        if (target == page)
            return;
        if (page == Page.Mail) StopReading();
        page = target;
        ribbonTab = 0;
        term = "";
        search.Text = "";
        suggestions.IsOpen = false;
        DrawRail();
        DrawTabs();
        DrawRibbon();
        DrawPage();
    }
    void DrawPage()
    {
        layoutBand = LayoutBand;
        switch (page)
        {
            case Page.Mail:
                BuildMail();
                break;
            case Page.Calendar:
                BuildCalendar();
                break;
            case Page.People:
                BuildPeople();
                break;
            case Page.Tasks:
                BuildTasks();
                break;
        }
        Fade(work);
    }
    internal void Toast(string text, string? action = null, Action? click = null, int seconds = 5)
    {
        if (!IsLoaded || lifetime.IsCancellationRequested)
            return;
        var content = Cols(-2, -1, -1);
        var message = Txt(text, 14, null, false, true).Space(15, 10, 10, 10);
        message.Foreground = Brushes.White;
        message.Pos(content);
        if (action != null && click != null)
        {
            var button = Btn(action, () => { toast.Visibility = Visibility.Collapsed; click(); });
            button.Foreground = Solid("#A9D9FF");
            button.Pos(content, 1);
        }
        var dismiss = IB(Cross, CloseText, () => toast.Visibility = Visibility.Collapsed, 12, 34);
        dismiss.Foreground = Brushes.White;
        dismiss.Pos(content, 2);
        toast.Child = content;
        toast.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, seconds));
        toastTimer.Start();
        Fade(toast);
    }
    partial void Settings(string section = "accounts");
    partial void AccountEditor(Account? existing = null);
    partial void MinimizeToTray();
    partial void NetworkChanged();
    partial void Activity();
    partial void BuildMyDay(Border destination);
    partial void BuildCalendar();
    partial void BuildPeople();
    partial void BuildTasks();
    partial void ImportMail();
}
