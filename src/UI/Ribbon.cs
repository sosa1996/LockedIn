namespace LockedIn;

public sealed partial class MainWindow
{
    readonly List<(Button Button, bool Single)> selectionButtons = [];
    void UpdateActions()
    {
        var count = messages?.SelectedItems.Count ?? 0;
        foreach (var pair in selectionButtons)
            pair.Button.IsEnabled = page == Page.Mail && (pair.Single ? count == 1 && Selected?.Folder is not (Folders.Drafts or Folders.Outbox) : count > 0);
    }
    void DrawRibbon()
    {
        selectionButtons.Clear();
        ribbon.ShowIf(prefs.Ribbon);
        if (!prefs.Ribbon)
            return;
        var g = Cols(-2, 34);
        var band = H().Space(6, 4, 4, 4).Pos(g);
        band.ClipToBounds = true;
        IB("\uE70E", L("Collapse ribbon", "طي الشريط"), ToggleRibbon, 11, 32).Pos(g, 1);
        ribbon.Child = Card(g, 8).Space(8, 3, 10, 7);
        List<Control> extra = [];
        double available = WorkspaceWidth - 18 - 36 - 13 - 46;
        void Add(Button b, Func<Control> alternative, bool selection = false, bool one = false, bool force = false)
        {
            b.Margin = new Thickness(1, 0, 1, 0);
            b.Measure(new Size(double.PositiveInfinity, 40));
            var width = b.DesiredSize.Width;
            if (!force && available < width)
            {
                extra.Add(alternative());
                return;
            }
            available -= width;
            if (selection)
                selectionButtons.Add((b, one));
            band.Children.Add(b);
        }
        void Command(string title, string glyph, Action action, bool selection = false, bool primary = false, bool one = false, bool compact = false, string? color = null)
        {
            var btn = compact ? IB(glyph, title, action, 16, 34, color) : Btn(title, action, glyph, primary, color);
            Add(btn, () => Item(title, action, glyph, !selection || messages?.SelectedItems.Count > 0), selection, one);
        }
        void Drop(string title, string glyph, Func<Control[]> menu, bool selection = false, string? color = null)
        {
            Add(Dropdown(title, glyph, menu, color), () => Sub(title, menu(), glyph), selection);
        }
        void Sep()
        {
            if (available > 36)
            {
                band.Children.Add(Line(true));
                available -= 13;
            }
        }
        if (ribbonTab == 2)
        {
            Command(L("Help", "تعليمات"), "\uE897", Help);
            Command(L("Account setup", "إعداد الحساب"), "\uE77B", () => AccountGuide(this));
            Command(L("Licenses", "التراخيص"), "\uE8A5", Notices);
            Command(L("Keyboard shortcuts", "اختصارات لوحة المفاتيح"), "\uE92E", () => Settings("keys"));
            Command(L("Privacy", "الخصوصية"), "\uE72E", () => Settings("privacy"));
            Command(L("About LockedIn", "حول LockedIn"), "\uE946", About);
        }
        else if (ribbonTab == 1)
        {
            Command(L("Folder pane", "جزء المجلدات"), "\uE8A0", ToggleFolders);
            if (page == Page.Mail)
            {
                Drop(L("Reading pane", "جزء القراءة"), "\uE90D", () => Enum.GetValues<Pane>().Select(p => Item(PaneName(p), () => { prefs.Pane = p; ApplyAppearance(); }, check: prefs.Pane == p)).Cast<Control>().ToArray());
                Drop(L("Density", "الكثافة"), "\uE8A9", () => Enum.GetValues<Density>().Select(d => Item(DensityName(d), () => { prefs.Density = d; ApplyAppearance(); }, check: prefs.Density == d)).Cast<Control>().ToArray());
                Drop(L("Messages", "الرسائل"), MailIcon, () => [
                    Item(L("Focused Inbox","علبة الوارد المركّز"),()=>{prefs.Focused=!prefs.Focused;other=false;ApplyAppearance();},check:prefs.Focused),
                    Item(L("Group into conversations","تجميع في محادثات"),()=>{prefs.Threads=!prefs.Threads;ApplyAppearance();},check:prefs.Threads),
                    Item(L("Sender images","صور المرسلين"),()=>{prefs.Avatars=!prefs.Avatars;ApplyAppearance();},check:prefs.Avatars),
                    Item(L("Show preview","إظهار المعاينة"),()=>{prefs.Preview=!prefs.Preview;ApplyAppearance();},check:prefs.Preview)
                ]);
            }
            Drop(L("Theme", "النسق"), "\uE790", () => Enum.GetValues<Theme>().Select(t => Item(ThemeName(t), () => { prefs.Theme = t; ApplyAppearance(); }, check: prefs.Theme == t)).Cast<Control>().ToArray());
            Command(MyDayText, CalendarIcon, ToggleDay);
            Command(L("View settings", "إعدادات العرض"), SettingsIcon, () => Settings("layout"));
        }
        else if (page == Page.Mail)
        {
            Command(NewMailText, Edit, () => Compose(), primary: true);
            Sep();
            bool tiny = ClientWidth < 1100;
            Command(DeleteText, TrashIcon, () => MoveSelected(Folders.Trash), true, compact: tiny, color: "Danger");
            Command(Folders.Title(Folders.Archive), ArchiveIcon, () => MoveSelected(Folders.Archive), true, compact: tiny, color: "Success");
            Command(L("Junk", "غير هام"), "\uE7BA", () => MoveSelected(Folders.Junk), true, compact: true);
            Drop(L("Move to", "نقل إلى"), "\uE8DE", () => MoveItems(), true, "AccentText");
            Sep();
            Command(L("Reply", "رد"), ReplyIcon, () => Reply(1), true, one: true, compact: true, color: "AccentText");
            Command(L("Reply all", "رد على الكل"), ReplyAllIcon, () => Reply(2), true, one: true, compact: true, color: "AccentText");
            Command(L("Forward", "إعادة التوجيه"), ForwardIcon, () => Reply(3), true, one: true, compact: true, color: "AccentText");
            Sep();
            Command(L("Read / Unread", "مقروء / غير مقروء"), "\uE8C3", ToggleRead, true, compact: tiny);
            Drop(L("Categorize", "تصنيف"), "\uE8EC", CategoryItems, true, "Success");
            Command(L("Flag", "وضع علامة"), FlagIcon, ToggleFlag, true, compact: true, color: "Danger");
            Command(L("Pin", "تثبيت"), PinIcon, TogglePin, true, compact: true, color: "AccentText");
            Command(L("Snooze", "تأجيل"), ClockIcon, Snooze, true, compact: true);
            Sep();
            Command(L("Sync", "مزامنة"), SyncIcon, () => SyncNow(), compact: tiny);
            extra.Add(Item(L("Open mail files", "فتح ملفات البريد"), () => ImportMail(), "\uE8E5", shortcut: "Ctrl+O"));
            extra.Add(Item(L("Select all loaded messages", "تحديد كل الرسائل المحمّلة"), SelectLoaded, "\uE8B3", shortcut: "Ctrl+A"));
            extra.Add(Item(L("Print", "طباعة"), () => PrintSelected(), "\uE749", Selected != null, shortcut: "Ctrl+P"));
            extra.Add(Item(L("Rules", "القواعد"), () => Settings("rules"), "\uE8F7"));
            extra.Add(Item(L("Work offline", "العمل دون اتصال"), ToggleOffline, "\uE8CD", check: prefs.Offline));
        }
        else
        {
            OrganizerRibbon(band, extra);
        }
        if (extra.Count > 0)
        {
            Button b = null!;
            b = IB(More, L("More actions", "المزيد من الإجراءات"), () =>
            {
                if (page == Page.Mail && ribbonTab == 0)
                {
                    var items = MailMenu();
                    var all = items.Concat(new Control[]{new Separator(), Item(L("Open mail files","فتح ملفات البريد"),()=>ImportMail(),"\uE8E5"),
                        Item(L("Select all loaded messages","تحديد كل الرسائل المحمّلة"),SelectLoaded,"\uE8B3"),
                        Item(L("Sync","مزامنة"),()=>SyncNow(),SyncIcon),Item(L("Rules","القواعد"),()=>Settings("rules"),"\uE8F7"),
                        Item(L("Work offline","العمل دون اتصال"),ToggleOffline,"\uE8CD",check:prefs.Offline)}).ToArray();
                    PopupMenu(b, all);
                }
                else
                    PopupMenu(b, extra.ToArray());
            }, 18, 36);
            band.Children.Add(b);
        }
        UpdateActions();
    }
    static string ThemeName(Theme t) => t switch { Theme.Light => L("Light", "فاتح"), Theme.Dark => L("Dark", "داكن"), _ => L("Use system setting", "استخدام إعداد النظام") };
    static string DensityName(Density d) => d switch { Density.Compact => L("Compact", "مضغوط"), Density.Roomy => L("Roomy", "واسع"), _ => L("Cozy", "مريح") };
    static string PaneName(Pane p) => p switch { Pane.Right => L("On the right", "على اليمين"), Pane.Bottom => L("At the bottom", "في الأسفل"), _ => L("Off", "إيقاف") };
    internal void ApplyAppearance()
    {
        vault.Save(prefs);
        ApplyTheme(prefs);
        RefreshShell();
    }
    internal static string Document(string name)
    {
        using var file = typeof(App).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException();
        using var r = new StreamReader(file);
        return r.ReadToEnd();
    }
    internal static void AccountGuide(Window owner) => Dialogs.TextView(owner, L("Account setup", "إعداد الحساب"),
        Document(L("Help.Account-setup.txt", "Help.Account-setup-ar.txt")));
    void Notices()
    {
        var items = typeof(App).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("Notices.")).OrderBy(n => n).ToList();
        var sheet = new Sheet(this, L("Third-party licenses", "تراخيص المكونات الخارجية"), 745);
        sheet.ReadOnly();
        var choice = Choice(items.Select(x => x[8..]).ToArray(), items.IndexOf("Notices.Components.txt"));
        var text = Box(Document(items[choice.SelectedIndex]), true, true);
        text.Height = Math.Min(440, SystemParameters.WorkArea.Height * .55);
        text.IsReadOnly = true;
        choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) { text.Text = Document(items[choice.SelectedIndex]); text.ScrollToHome(); } };
        sheet.Add(choice.Space(0, 0, 0, 10), text);
        sheet.ShowDialog();
    }
    void Help()
    {
        var s = new Sheet(this, L("Getting started", "بدء الاستخدام"), 575);
        s.ReadOnly();
        s.Add(Txt(L("Connect your mail", "توصيل بريدك"), 16, "Text", true),
            Note(L("Select Add account, enter your email address and choose Continue. You can also select Microsoft or Google directly. Use advanced setup for shared mailboxes and other servers.",
                "اختر إضافة حساب وأدخل عنوان بريدك ثم اختر متابعة. يمكنك أيضًا اختيار Microsoft أو Google مباشرة. استخدم الإعداد المتقدم لصناديق البريد المشتركة والخوادم الأخرى.")),
            Outline(L("Account setup", "إعداد الحساب"), () => AccountGuide(s)).Space(0, 0, 0, 12),
            Txt(L("Work locally", "العمل محليًا"), 16, "Text", true),
            Note(L("Open mail files with Ctrl+O. Drafts and scheduled messages stay on this computer. Keep LockedIn running for reminders, automatic sync and delivery.",
                "افتح ملفات البريد عبر Ctrl+O. تبقى المسودات والرسائل المجدولة على هذا الكمبيوتر. اترك التطبيق قيد التشغيل للتذكيرات والمزامنة والإرسال.")),
            Txt(L("Find mail", "البحث في البريد"), 16, "Text", true), Note(SearchHelp()),
            Txt(L("Stay private", "حماية خصوصيتك"), 16, "Text", true),
            Note(L("Remote email images are never loaded. Inspect the destination before opening a link. Treat attachments like any other untrusted download.",
                "لا يتم تحميل الصور البعيدة في البريد. افحص الوجهة قبل فتح الروابط وتعامل مع المرفقات كملفات غير موثوقة.")));
        s.ShowDialog();
    }
    void About() => Dialogs.Info(this, L("About LockedIn", "حول LockedIn"),
        $"LockedIn  {typeof(App).Assembly.GetName().Version?.ToString(3)}  ·  Windows x64\n\n" +
        L("Independent desktop mail, calendar, contacts and tasks. No advertising or analytics. LockedIn is unaffiliated with Microsoft.", "بريد وتقويم وجهات اتصال ومهام مستقلة لسطح المكتب. بلا إعلانات أو تحليلات. لا يتبع LockedIn لشركة Microsoft.") +
        $"\n\n.NET {Environment.Version}\n{vault.Engine}\n\n" + L("See the included third-party notices for licenses.", "راجع إشعارات الأطراف الخارجية المرفقة للاطلاع على التراخيص."));
    partial void OrganizerRibbon(StackPanel band, List<Control> extra);
    partial void SyncNow();
    partial void Compose(Composition? draft = null, long id = 0);
    partial void Reply(int mode);
    partial void PrintSelected();
}
