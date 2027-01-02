using Microsoft.Win32;
namespace LockedIn;

public sealed partial class MainWindow
{
    partial void Settings(string section)
    {
        var owner = Application.Current.Windows.OfType<Window>().LastOrDefault(w => w.IsActive) ?? this;
        var dialog = new SettingsDialog(this, owner, section);
        dialog.ShowDialog();
    }
    internal sealed partial class SettingsDialog : Window
    {
        readonly MainWindow parent;
        internal Preferences edit;
        Vault db => parent.vault;
        List<Account> Accounts => parent.accounts;
        readonly StackPanel categories = V(), sections = V(), form = V();
        readonly TextBox query = Box();
        readonly TextBlock heading = Txt("", 23, "Text", true, true);
        readonly ScrollViewer viewer;
        readonly TextBlock notice = Txt("", 13, "Danger", false, true);
        readonly Dictionary<string, string> groups = new()
        {
            ["accounts"] = L("Accounts", "الحسابات"),
            ["general"] = L("General", "عام"),
            ["mail"] = MailText,
            ["calendar"] = CalendarText,
            ["contacts"] = PeopleText,
            ["privacy"] = L("Privacy", "الخصوصية"),
            ["info"] = L("Info", "معلومات")
        };
        readonly Dictionary<string, string> icons = new()
        {
            ["accounts"] = "\uE77B",
            ["general"] = SettingsIcon,
            ["mail"] = MailIcon,
            ["calendar"] = CalendarIcon,
            ["contacts"] = PeopleIcon,
            ["privacy"] = "\uE72E",
            ["info"] = "\uE946"
        };
        readonly (string Id, string Group, string Title)[] pages = [
            ("accounts","accounts",L("Email accounts","حسابات البريد الإلكتروني")),
            ("vacation","accounts",L("Automatic replies","الردود التلقائية")),
            ("signatures","accounts",L("Signatures","التواقيع")),
            ("appearance","general",L("Appearance","المظهر")),
            ("notifications","general",L("Notifications","الإشعارات")),
            ("language","general",L("Language and time","اللغة والوقت")),
            ("keys","general",L("Keyboard shortcuts","اختصارات لوحة المفاتيح")),
            ("storage","general",L("Storage and offline","التخزين ودون اتصال")),
            ("startup","general",L("Startup","بدء التشغيل")),
            ("layout","mail",L("Layout","التخطيط")),
            ("compose","mail",L("Compose and reply","الإنشاء والرد")),
            ("templates","mail",L("Templates","القوالب")),
            ("rules","mail",L("Rules","القواعد")),
            ("categories","mail",L("Categories","الفئات")),
            ("junk","mail",Folders.Title(Folders.Junk)),
            ("calendar","calendar",L("View and reminders","العرض والتذكيرات")),
            ("contacts","contacts",ContactsText),
            ("privacy","privacy",L("Data and privacy","البيانات والخصوصية")),
            ("info","info",L("About and updates","حول التطبيق والتحديثات"))
        ];
        string selected = "";
        internal IEnumerable<string> Pages => pages.Select(x => x.Id);
        bool start;
        readonly bool started;
        bool processing;
        public SettingsDialog(MainWindow parent, Window owner, string section)
        {
            this.parent = parent;
            edit = parent.prefs.Copy();
            useUpdateFolder = !string.IsNullOrEmpty(edit.UpdateFolder);
            StyleWindow(this, SettingsText, owner);
            Width = Math.Min(1040, SystemParameters.WorkArea.Width - 30);
            Height = Math.Min(735, SystemParameters.WorkArea.Height - 34);
            MinWidth = 730;
            MinHeight = 470;
            started = start = DesktopIntegration.StartEnabled();
            var grid = Cols(196, 196, -2);
            grid.Background = B("Surface");
            var left = Rows(-1, -1, -2);
            left.Background = B("Canvas");
            Txt(SettingsText, 24, "Text", true).Space(20, 19, 12, 17).Pos(left);
            var filter = Cols(-2);
            var prompt = Txt(L("Search settings", "البحث في الإعدادات"), 13, "Muted").Space(9, 0, 0, 0);
            prompt.IsHitTestVisible = false;
            query.Named(prompt.Text);
            query.TextChanged += (_, _) => { prompt.ShowIf(query.Text == ""); DrawNav(); };
            query.Pos(filter);
            prompt.Pos(filter);
            filter.Space(14, 0, 14, 16).Pos(left, 0, 1);
            Scroll(categories.Space(9, 0, 8, 5)).Pos(left, 0, 2);
            left.Pos(grid);
            var secondary = Scroll(sections.Space(9, 22, 8, 12)).Pos(grid, 1);
            var content = Rows(-1, -2, -1);
            content.Pos(grid, 2);
            new Border { Width = 1, Background = B("Stroke"), HorizontalAlignment = HorizontalAlignment.Left }.Pos(grid, 2);
            heading.Space(25, 21, 20, 12).Pos(content);
            viewer = Scroll(form.Space(25, 0, 22, 20)).Pos(content, 0, 1);
            var footer = Cols(-2, -1, -1).Space(22, 13, 20, 13);
            notice.Space(0, 0, 9, 0).Pos(footer);
            var accept = Btn(SaveText, Apply, primary: true);
            accept.MinWidth = 92;
            accept.Pos(footer, 1);
            var cancel = Outline(CancelText, Close);
            cancel.MinWidth = 86;
            cancel.IsCancel = true;
            cancel.Space(9, 0, 0, 0).Pos(footer, 2);
            V(Line(), footer).Pos(content, 0, 2);
            Content = grid;
            Closing += (_, e) => { if (processing) e.Cancel = true; };
            parent.UpdateStatusChanged += RefreshUpdates;
            Closed += (_, _) => parent.UpdateStatusChanged -= RefreshUpdates;
            SizeChanged += (_, _) =>
            {
                bool small = ActualWidth < 865;
                grid.ColumnDefinitions[0].Width = new GridLength(small ? 160 : 196);
                grid.ColumnDefinitions[1].Width = new GridLength(small ? 154 : 196);
            };
            ShowSection(section);
        }
        void DrawNav()
        {
            categories.Children.Clear();
            sections.Children.Clear();
            var group = pages.First(x => x.Id == selected).Group;
            string q = query.Text.Trim();
            foreach (var g in groups)
            {
                var button = SideOption(g.Value, icons[g.Key], group == g.Key, () =>
                {
                    query.Text = "";
                    ShowSection(pages.First(p => p.Group == g.Key).Id);
                });
                categories.Children.Add(button.Space(0, 1, 0, 2));
            }
            foreach (var p in pages.Where(p => q == "" ? p.Group == group : (p.Title + " " + groups[p.Group] + " " + p.Id).Contains(q, StringComparison.CurrentCultureIgnoreCase)))
            {
                var b = new Button
                {
                    Content = Txt(p.Title, 14, p.Id == selected ? "AccentText" : "Text", selected == p.Id, true),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = selected == p.Id ? B("Tint") : Brushes.Transparent,
                    Padding = new Thickness(10, 9, 6, 9)
                }.Named(p.Title).WithClick(() => ShowSection(p.Id));
                sections.Children.Add(b.Space(0, 0, 0, 2));
            }
            if (sections.Children.Count == 0)
                sections.Children.Add(Note(L("No settings found.", "لم يتم العثور على إعدادات.")));
        }
        internal void ShowSection(string id)
        {
            selected = pages.Any(p => p.Id == id) ? id : "accounts";
            heading.Text = pages.First(p => p.Id == selected).Title;
            refreshUpdates = null;
            DrawNav();
            form.Children.Clear();
            viewer.ScrollToTop();
            notice.Text = "";
            switch (selected)
            {
                case "accounts":
                    AccountPage();
                    break;
                case "vacation":
                    VacationPage();
                    break;
                case "signatures":
                case "templates":
                    SnippetPage(selected == "signatures");
                    break;
                case "appearance":
                    Appearance();
                    break;
                case "notifications":
                    Notifications();
                    break;
                case "language":
                    Regional();
                    break;
                case "keys":
                    Shortcuts();
                    break;
                case "startup":
                    Startup();
                    break;
                case "info":
                    InfoPage();
                    break;
                case "storage":
                    Storage();
                    break;
                case "layout":
                    Layout();
                    break;
                case "compose":
                    ComposePage();
                    break;
                case "rules":
                    Rules();
                    break;
                case "categories":
                    Categories();
                    break;
                case "junk":
                    Junk();
                    break;
                case "calendar":
                    CalendarOptions();
                    break;
                case "contacts":
                    Contacts();
                    break;
                case "privacy":
                    Privacy();
                    break;
            }
        }
        void Add(params UIElement[] elements)
        {
            foreach (var e in elements)
                form.Children.Add(e);
        }
        void Section(string title, string? note = null)
        {
            if (form.Children.Count > 0)
                Add(Line().Space(0, 17, 0, 2));
            Add(Txt(title, 17, "Text", true, true).Space(0, 12, 0, 6));
            if (note != null)
                Add(Note(note));
        }
        Button ActionButton(string text, Action fn, string glyph = Plus, bool primary = false)
        {
            var b = (primary ? Btn(text, fn, glyph, true) : Outline(text, fn, glyph)).Space(0, 4, 7, 5);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            return b;
        }
        void Apply()
        {
            if (processing)
                return;
            try
            {
                if (edit.Block.Concat(edit.Safe).Concat(edit.OtherSenders).Concat(edit.FocusedSenders).Any(x => !ValidSender(x)))
                    throw new UserProblem(L("Check senders under Junk Email. Enter addresses or @domains.", "تحقق من عناوين المرسلين أو المجالات في البريد غير الهام."));
                if (useUpdateFolder && (edit.CheckUpdates || edit.UpdateFolder != parent.prefs.UpdateFolder || string.IsNullOrEmpty(edit.UpdateFolder)))
                    DesktopIntegration.ValidateUpdates(edit.UpdateFolder);
                if (start != started)
                    DesktopIntegration.StartWithWindows(start);
                bool changed = parent.prefs.Offline != edit.Offline;
                if (!edit.TaskLists.Contains("Tasks"))
                    edit.TaskLists.Insert(0, "Tasks");
                if (!edit.Calendars.Contains("Calendar"))
                    edit.Calendars.Insert(0, "Calendar");
                bool updatesChanged = parent.prefs.CheckUpdates != edit.CheckUpdates || parent.prefs.UpdateFolder != edit.UpdateFolder;
                bool disabledUpdates = parent.prefs.CheckUpdates && !edit.CheckUpdates;
                db.Save(edit);
                parent.prefs = edit;
                if (updatesChanged) parent.UpdatePreferencesChanged(disabledUpdates);
                if (changed)
                    parent.NetworkChanged();
                parent.ApplyAppearance();
                Close();
            }
            catch (Exception ex) { notice.Text = Problems.Describe(ex); }
        }
        void Appearance()
        {
            Section(L("Theme", "النسق"));
            var modes = new WrapPanel();
            var buttons = new List<Button>();
            foreach (var t in new[] { Theme.Light, Theme.Dark, Theme.System })
            {
                var art = Cols(30, -2);
                art.Width = 120;
                art.Height = 59;
                var sky = Solid(t == Theme.Light ? "#F3F5F7" : "#363636");
                var paper = Solid(t == Theme.Dark ? "#222326" : "#FFFFFF");
                art.Background = sky;
                new Border { Background = Solid(edit.Accent), Width = 5, HorizontalAlignment = HorizontalAlignment.Left }.Pos(art);
                var pageArt = Rows(9, 8, 8, 8, -2);
                pageArt.Margin = new Thickness(4, 5, 5, 5);
                pageArt.Background = paper;
                for (int i = 1; i < 4; i++)
                    new Border
                    {
                        Height = 3,
                        Margin = new Thickness(6, 1, 10 * i, 1),
                        CornerRadius = new CornerRadius(2),
                        Background = Solid(i == 1 ? edit.Accent : "#909090")
                    }.Pos(pageArt, 0, i);
                pageArt.Pos(art, 1);
                var button = new Button
                {
                    Content = V(art, Txt(ThemeName(t), 13, "Text", true).Space(1, 7, 1, 0)),
                    Padding = new Thickness(6),
                    BorderThickness = new Thickness(2),
                    BorderBrush = B(t == edit.Theme ? "Brand" : "Stroke")
                }.Named(ThemeName(t));
                buttons.Add(button);
                button.Click += (_, _) => { edit.Theme = t; foreach (var it in buttons) it.BorderBrush = B(it == button ? "Brand" : "Stroke"); };
                modes.Children.Add(button.Space(0, 3, 9, 5));
            }
            Add(modes);
            Section(L("Accent color", "لون التمييز"));
            var colors = new WrapPanel();
            foreach (var color in new[] { "#0F6CBD", "#0067B8", "#006666", "#107C41", "#6B4BAA", "#A4377A", "#B52B42", "#B65317", "#485861" })
            {
                var b = new Button
                {
                    Content = color == edit.Accent ? Icon(CheckMark, 15) : null,
                    Foreground = Brushes.White,
                    Padding = new Thickness(0),
                    Width = 38,
                    Height = 36,
                    Background = Solid(color)
                }.Hint(color);
                b.Click += (_, _) => { edit.Accent = color; ShowSection(selected); };
                colors.Children.Add(b.Space(0, 0, 8, 8));
            }
            Add(colors, Note(L("Save to apply these colors across LockedIn.", "احفظ لتطبيق الألوان في جميع أنحاء التطبيق.")));
            Section(L("Display density", "كثافة العرض"));
            Add(Choice(Enum.GetValues<Density>().Select(DensityName), (int)edit.Density, i => edit.Density = (Density)i));
        }
        void Layout()
        {
            Section(L("Message list", "قائمة الرسائل"));
            Add(Tick(L("Separate Focused and Other", "فصل المركّز وأخرى"), edit.Focused, v => edit.Focused = v),
                Tick(L("Group messages into conversations", "تجميع الرسائل في محادثات"), edit.Threads, v => edit.Threads = v),
                Tick(L("Show sender initials", "إظهار الأحرف الأولى للمرسل"), edit.Avatars, v => edit.Avatars = v),
                Tick(L("Show message preview except in Compact", "عرض معاينة الرسائل إلا في الوضع المضغوط"), edit.Preview, v => edit.Preview = v),
                Tick(L("Show folder pane", "عرض جزء المجلدات"), edit.FolderPane, v => edit.FolderPane = v),
                Tick(L("Show ribbon", "إظهار الشريط"), edit.Ribbon, v => edit.Ribbon = v));
            Section(L("Reading pane", "جزء القراءة"));
            Add(Choice(Enum.GetValues<Pane>().Select(PaneName), (int)edit.Pane, i => edit.Pane = (Pane)i),
                Note(L("On narrow screens the pane moves below the message list.", "في الشاشات الضيقة ينتقل الجزء إلى أسفل قائمة الرسائل.")));
            int[] read = [-1, 0, 2, 5, 10, 30];
            Add(Field(L("Mark as read", "وضع علامة كمقروء"), Choice(read.Select(i => i switch { -1 => L("Manually", "يدويًا"), 0 => L("Immediately", "فورًا"), _ => L($"After {i} seconds", $"بعد {i} ثانية") }),
                Array.IndexOf(read, edit.ReadDelay), i => edit.ReadDelay = read[i])));
        }
        void ComposePage()
        {
            Section(L("Writing messages", "كتابة الرسائل"));
            int[] sizes = [9, 10, 11, 12, 14, 16, 18, 20, 24];
            var pair = Cols(-2, 10, 114);
            Field(L("Default font", "الخط الافتراضي"), Choice(SafeContent.Fonts, Array.IndexOf(SafeContent.Fonts, edit.ComposeFont), i => edit.ComposeFont = SafeContent.Fonts[i])).Pos(pair);
            Field(L("Size", "الحجم"), Choice(sizes.Select(n => n.ToString()), Array.IndexOf(sizes, edit.ComposeSize), i => edit.ComposeSize = sizes[i])).Pos(pair, 2);
            Add(pair, Tick(L("Include original text when replying", "تضمين النص الأصلي عند الرد"), edit.IncludeOriginal, v => edit.IncludeOriginal = v),
                Tick(L("Confirm recipients before sending", "تأكيد المستلمين قبل الإرسال"), edit.ConfirmSend, v => edit.ConfirmSend = v));
            Section(L("Undo send", "التراجع عن الإرسال"), L("Messages wait in the local Outbox for this period before submission. Scheduled delivery requires LockedIn to be running.",
                "تنتظر الرسائل في علبة الصادر المحلية هذه المدة قبل الإرسال. يتطلب الإرسال المجدول بقاء التطبيق قيد التشغيل."));
            int[] delays = [0, 5, 10, 15, 30, 60];
            Add(Choice(delays.Select(i => L($"{i} seconds", $"{i} ثانية")), Array.IndexOf(delays, edit.UndoSeconds), i => edit.UndoSeconds = delays[i]));
        }
        void Notifications()
        {
            Section(L("Mail and reminders", "البريد والتذكيرات"));
            Add(Tick(L("Show desktop notifications", "إظهار إشعارات سطح المكتب"), edit.Notifications, v => edit.Notifications = v),
                Tick(L("Play a sound for notifications", "تشغيل صوت للإشعارات"), edit.Sounds, v => edit.Sounds = v),
                Note(L("Notifications use a count or a time to avoid exposing message subjects on the desktop. Windows notification settings also apply.",
                    "تستخدم الإشعارات عددًا أو وقتًا لتجنب كشف مواضيع الرسائل على سطح المكتب. تنطبق أيضًا إعدادات إشعارات Windows.")));
        }
        void Regional()
        {
            Section(L("Display language", "لغة العرض"));
            Add(Choice(["English", "العربية"], edit.Arabic ? 1 : 0, i => edit.Arabic = i == 1),
                Note(L("The main window changes direction when you save. Reopen other windows to update their language.", "تتغير جهة العرض عند الحفظ. أعد فتح النوافذ الأخرى لتحديث لغتها.")));
            Section(L("Regional settings", "الإعدادات الإقليمية"));
            Add(Tick(L("Use 24-hour time", "استخدام تنسيق ٢٤ ساعة"), edit.Clock24, v => edit.Clock24 = v),
                Tick(L("Start week on Sunday", "بدء الأسبوع يوم الأحد"), edit.SundayFirst, v => edit.SundayFirst = v), Note(TimeZoneInfo.Local.DisplayName));
        }
    }
}
