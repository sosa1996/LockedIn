using System.Windows.Shapes;

namespace LockedIn;

public sealed partial class MainWindow
{
    internal ListBox messages = null!;
    internal Letter? Selected => messages?.SelectedItem as Letter;
    internal Letter[] Selection => messages?.SelectedItems.Cast<Letter>().ToArray() ?? [];
    internal readonly ObservableCollection<Letter> rows = [];
    Border folderHost = null!, listHost = null!, readerHost = null!, emptyList = null!;
    Button nextPage = null!;
    internal ScrollViewer? folderScroll;
    int listGeneration, readerGeneration;
    readonly DispatcherTimer autoRead = new();
    bool changing;
    long? restoreSelection;
    Point? dragStart;
    internal Task CurrentQuery { get; private set; } = Task.CompletedTask;
    internal Task CurrentReading { get; private set; } = Task.CompletedTask;

    void BuildMail()
    {
        ++readerGeneration;
        autoRead.Stop();
        if (messages != null)
        {
            restoreSelection = Selected?.Id;
            messages.SelectionChanged -= SelectionChanged;
            messages.ItemsSource = null;
        }
        bool showFolders = ShowMailFolders;
        bool right = ShowRight;
        var grid = Cols(MailFolderWidth, showFolders ? 5 : 0, -2);
        grid.Margin = new Thickness(0, 0, 10, 9);
        folderHost = new Border().Pos(grid);
        if (showFolders)
        {
            var cd = grid.ColumnDefinitions[0];
            cd.MinWidth = 160;
            cd.MaxWidth = Math.Max(170, Math.Min(360, WorkspaceWidth * .32));
            Split(true, () =>
            {
                prefs.FoldersWidth = cd.ActualWidth;
                if (ShowRight != right)
                    Dispatcher.InvokeAsync(DrawPage);
            }).Pos(grid, 1);
            grid.SizeChanged += (_, e) => cd.MaxWidth = Math.Max(170, Math.Min(360, e.NewSize.Width * .32));
        }
        listHost = Card(null);
        readerHost = new Border();
        BuildList();
        if (prefs.Pane == Pane.Off)
        {
            listHost.Pos(grid, 2);
        }
        else if (right)
        {
            var available = WorkspaceWidth - MailFolderWidth - 22;
            var body = Cols(Math.Clamp(prefs.ListWidth, 260, Math.Max(260, available - 325)), 9, -2).Pos(grid, 2);
            body.ColumnDefinitions[0].MinWidth = 250;
            body.ColumnDefinitions[0].MaxWidth = Math.Max(260, available - 305);
            body.ColumnDefinitions[2].MinWidth = 285;
            body.SizeChanged += (_, e) => body.ColumnDefinitions[0].MaxWidth = Math.Max(260, e.NewSize.Width - 302);
            listHost.Pos(body);
            Split(true, () => prefs.ListWidth = body.ColumnDefinitions[0].ActualWidth).Pos(body, 1);
            readerHost.Pos(body, 2);
        }
        else
        {
            var body = Rows(Math.Clamp(prefs.ListHeight, 125, Math.Max(125, (ActualHeight > 0 ? ActualHeight : Height) - 360)), 8, -2).Pos(grid, 2);
            body.RowDefinitions[0].MinHeight = 125;
            body.RowDefinitions[2].MinHeight = 160;
            body.SizeChanged += (_, e) => body.RowDefinitions[0].MaxHeight = Math.Max(125, e.NewSize.Height - 178);
            listHost.Pos(body);
            Split(false, () => prefs.ListHeight = body.RowDefinitions[0].ActualHeight).Pos(body, 0, 1);
            readerHost.Pos(body, 0, 2);
        }
        work.Child = grid;
        EmptyReading();
        Reload(restoreSelection);
        restoreSelection = null;
    }
    GridSplitter Split(bool vertical, Action end)
    {
        var split = new GridSplitter
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ResizeDirection = vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            ShowsPreview = true,
            Cursor = vertical ? Cursors.SizeWE : Cursors.SizeNS
        };
        split.MouseEnter += (_, _) => split.Background = B("Selected");
        split.MouseLeave += (_, _) => split.Background = Brushes.Transparent;
        split.DragCompleted += (_, _) => { end(); vault.Save(prefs); };
        return split.Named(vertical ? L("Resize columns", "تغيير عرض الأعمدة") : L("Resize rows", "تغيير ارتفاع الصفوف"));
    }
    void DrawFolders()
    {
        if (folderHost == null || !ShowMailFolders)
            return;
        double prior = folderScroll?.VerticalOffset ?? 0;
        var content = new DockPanel();
        var bottom = V(Line().Space(10, 0, 10, 5));
        var add = Btn(AddAccountText, () => AccountEditor(), Plus, false, "AccentText").Space(7, 0, 6, 1);
        add.Foreground = B("AccentText");
        add.HorizontalContentAlignment = HorizontalAlignment.Left;
        add.Padding = new Thickness(13, 6, 4, 6);
        bottom.Children.Add(add);
        bottom.DockAt(content, Dock.Bottom);
        var stack = V().Space(7, 3, 3, 7);
        var counts = vault.Counts();
        void Header(string id, string text, bool favorite = false)
        {
            bool collapsed = prefs.Collapsed.Contains(id);
            var g = Cols(23, -2, 23);
            Icon(collapsed ? (Arabic ? "\uE76B" : Arrow) : Down, 11, "Muted").Pos(g);
            Txt(text, 14, "Text", true).Space(4, 0, 2, 0).Pos(g, 1);
            var b = new Button { Content = g, Padding = new Thickness(0), Height = 35, HorizontalContentAlignment = HorizontalAlignment.Stretch }.Hint(text);
            b.Click += (_, _) => { if (!prefs.Collapsed.Remove(id)) prefs.Collapsed.Add(id); vault.Save(prefs); DrawFolders(); };
            var row = Cols(-2);
            b.Pos(row);
            if (!favorite)
            {
                var plus = IB(Plus, L("New folder", "مجلد جديد"), () => NewFolder(id, ""), 13, 26, "Muted");
                plus.HorizontalAlignment = HorizontalAlignment.Right;
                plus.Pos(row);
                b.ContextMenu = MenuOf(Item(L("New folder", "مجلد جديد"), () => NewFolder(id, ""), "\uE8F4"),
                    Item(L("All mail", "كل البريد"), () => OpenFolder(id, Folders.All), MailIcon));
            }
            stack.Children.Add(row);
        }
        void Entry(string id, string name, bool favorite = false)
        {
            bool active = account == id && folder == name && term == "" && (!favorite || id == Ids.All);
            var title = Folders.Title(name.Split('/').Last());
            var row = Cols(26, -2, -1);
            var nested = Math.Min(4, name.Count(c => c == '/'));
            row.Margin = new Thickness(18 + nested * 12, 0, 10, 0);
            var glyph = Icon(Folders.Glyph(name), 16, active ? "AccentText" : "Muted");
            glyph.Pos(row);
            var caption = Txt(title, 14, active ? "Text" : "Text", active).Space(7, 0, 2, 0);
            caption.Pos(row, 1);
            if (counts.TryGetValue((id, name), out var n) && n > 0)
                Txt(n > 9999 ? "9999+" : n.ToString(), 13, active ? "AccentText" : "Muted", active).Pos(row, 2);
            var b = new Button
            {
                Content = row,
                Height = prefs.Density == Density.Compact ? 29 : 34,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = active ? B("Selected") : Brushes.Transparent,
                Padding = new Thickness(0)
            }
                .Hint(AccountTitle(id) + " · " + Folders.Title(name));
            b.Click += (_, _) => OpenFolder(id, name);
            var fav = new Favorite(id, name);
            var starred = prefs.Favorites.Contains(fav);
            List<Control> menu = [Item(starred?L("Remove from Favorites","إزالة من المفضلة"):L("Add to Favorites","إضافة إلى المفضلة"),
                ()=>{if(!prefs.Favorites.Remove(fav))prefs.Favorites.Add(fav);vault.Save(prefs);DrawFolders();},starred?"\uE8D9":StarIcon)];
            if (id != Ids.All && !Folders.Virtual(name) && !Folders.Standard.Contains(name))
                menu.Add(Item(L("New subfolder", "مجلد فرعي جديد"), () => NewFolder(id, name), "\uE8F4"));
            menu.Add(Item(L("Search this folder", "البحث في هذا المجلد"), () => { OpenFolder(id, name); search.Text = "folder:\"" + name + "\" "; search.Focus(); search.CaretIndex = search.Text.Length; }, SearchIcon));
            b.ContextMenu = MenuOf(menu.ToArray());
            if (Folders.Destinations.Contains(name) || !Folders.Standard.Contains(name) && !Folders.Virtual(name))
            {
                b.AllowDrop = true;
                b.DragOver += (_, e) =>
                {
                    e.Effects = CanDrop(e, id) ? DragDropEffects.Move : DragDropEffects.None;
                    e.Handled = true;
                };
                b.Drop += (_, e) => { if (CanDrop(e, id)) MoveSelected(name); e.Handled = true; };
            }
            stack.Children.Add(b);
        }
        Header("$favorites", L("Favorites", "المفضلة"), true);
        if (!prefs.Collapsed.Contains("$favorites"))
        foreach (var fav in prefs.Favorites)
            if (fav.Account is Ids.All or Ids.Local || accounts.Any(a => a.Id == fav.Account))
                Entry(fav.Account, fav.Folder, true);
        stack.Children.Add(Line().Space(10, 10, 10, 7));
        var ids = accounts.Select(a => a.Id).Append(Ids.Local);
        foreach (var id in ids)
        {
            Header(id, AccountTitle(id));
            if (!prefs.Collapsed.Contains(id))
            {
                foreach (var f in Folders.Standard)
                    Entry(id, f);
                foreach (var f in vault.FolderList(id).Where(f => !Folders.Standard.Contains(f.Name) && !Folders.Virtual(f.Name)))
                    Entry(id, f.Name);
            }
            stack.Children.Add(new Border { Height = 9 });
        }
        folderScroll = Scroll(stack);
        content.Children.Add(folderScroll);
        folderHost.Child = content;
        if (prior > 0)
            folderScroll.ScrollToVerticalOffset(prior);
    }
    bool CanDrop(DragEventArgs e, string id) => e.Data.GetDataPresent("LockedIn.MessageIds", false) && Selection.Length > 0 &&
        Selection.All(m => m.Folder is not (Folders.Outbox or Folders.Drafts) && (id == Ids.All || m.Account == id));
    void NewFolder(string id, string prefix)
    {
        var name = Dialogs.Ask(this, L("New folder", "مجلد جديد"), L("Folder name", "اسم المجلد"), valid: Folders.ValidName, hint: AccountTitle(id) + (prefix.Length > 0 ? " / " + prefix : ""));
        if (name == null)
            return;
        Dialogs.Guard(this, () =>
        {
            var path = (prefix == "" ? "" : prefix + "/") + name;
            vault.CreateFolder(id, path, id == Ids.Local || accounts.FirstOrDefault(a => a.Id == id)?.Provider == Provider.Pop);
            prefs.Collapsed.Remove(id);
            OpenFolder(id, path);
            QueueSync();
        });
    }
    internal void OpenFolder(string id, string name, bool keepSearch = false)
    {
        account = id;
        folder = name;
        other = false;
        filter = Filter.All;
        sort = Sort.Newest;
        if (!keepSearch)
        {
            term = "";
            search.Text = "";
        }
        suggestions.IsOpen = false;
        restoreSelection = null;
        RefreshProfile();
        if (page != Page.Mail)
        {
            Navigate(Page.Mail);
            return;
        }
        if (messages != null)
        {
            changing = true;
            messages.UnselectAll();
            changing = false;
        }
        BuildList();
        Reload();
        EmptyReading();
        UpdateActions();
    }
    void BuildList()
    {
        ++listGeneration;
        if (messages != null)
        {
            messages.SelectionChanged -= SelectionChanged;
            messages.ItemsSource = null;
        }
        var p = Rows(48, -2, -1);
        var header = Cols(-2, -1).Pos(p);
        header.Margin = new Thickness(8, 1, 5, 0);
        if (prefs.Focused && folder == Folders.Inbox && term == "")
        {
            var left = H();
            foreach (bool side in new[] { false, true })
            {
                var tab = Tab(side ? L("Other", "أخرى") : L("Focused", "المركّز"), other == side, () =>
                {
                    if (other == side)
                        return;
                    other = side;
                    BuildList();
                    Reload();
                    EmptyReading();
                }, 15);
                tab.Padding = new Thickness(7, 3, 7, 0);
                left.Children.Add(tab);
            }
            left.Pos(header);
        }
        else
            Txt(term == "" ? Folders.Title(folder) : L("Search results", "نتائج البحث"), 16, "Text", true).Space(8, 0, 1, 0).Pos(header);
        var actions = H().Pos(header, 1);
        actions.Children.Add(IB("\uE8B3", L("Select all loaded messages", "تحديد كل الرسائل المحمّلة"), SelectLoaded, 15, 30));
        Button filters = null!, sorting = null!;
        filters = IB("\uE71C", L("Filter", "تصفية"), () => PopupMenu(filters, FilterItems()), 16, 32, filter == Filter.All ? "Text" : "AccentText");
        sorting = IB("\uE8CB", L("Sort", "فرز"), () => PopupMenu(sorting, SortItems()), 16, 32);
        actions.Children.Add(filters);
        actions.Children.Add(sorting);
        Line().Pos(p).VerticalAlignment = VerticalAlignment.Bottom;
        messages = new ListBox
        {
            SelectionMode = SelectionMode.Extended,
            ItemsSource = rows,
            ItemTemplate = (DataTemplate)FindResource("MailRow"),
            AllowDrop = true,
            Margin = new Thickness(1, 0, 1, 2)
        }.Named(L("Message list", "قائمة الرسائل"));
        messages.SelectionChanged += SelectionChanged;
        messages.MouseDoubleClick += (_, e) => { if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null) OpenSelected(); };
        messages.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { } item && !item.IsSelected)
                messages.SelectedItem = item.DataContext;
        };
        messages.ContextMenu = new ContextMenu();
        messages.ContextMenuOpening += (_, e) =>
        {
            if (Selected == null)
            {
                e.Handled = true;
                return;
            }
            var menu = messages.ContextMenu;
            menu.Items.Clear();
            menu.FlowDirection = Direction;
            foreach (var it in MailMenu())
                menu.Items.Add(it);
        };
        messages.PreviewMouseLeftButtonDown += (_, e) => dragStart = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null ? e.GetPosition(messages) : null;
        messages.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed && dragStart is Point start && (e.GetPosition(messages) - start).Length > 8 && Selection.Length > 0)
            {
                dragStart = null;
                var data = new DataObject("LockedIn.MessageIds", Selection.Select(x => x.Id).ToArray());
                DragDrop.DoDragDrop(messages, data, DragDropEffects.Move);
            }
        };
        messages.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            {
                ImportPaths(paths);
                e.Handled = true;
            }
        };
        messages.Pos(p, 0, 1);
        emptyList = new Border().Pos(p, 0, 1);
        nextPage = Btn(L("Load more", "تحميل المزيد"), () => Reload(null, true), Down).Space(6, 3, 6, 5).Pos(p, 0, 2);
        nextPage.Visibility = Visibility.Collapsed;
        listHost.Child = p;
    }
    Control[] FilterItems() => Enum.GetValues<Filter>().Select(f => Item(f switch
    {
        Filter.All => L("All", "الكل"),
        Filter.Unread => L("Unread", "غير مقروء"),
        Filter.Flagged => Folders.Title(Folders.Flagged),
        Filter.Attachments => L("Has attachments", "فيها مرفقات"),
        Filter.Pinned => L("Pinned", "مثبتة"),
        _ => L("Categorized", "مصنفة")
    }, () => { filter = f; BuildList(); Reload(); }, check: filter == f)).Cast<Control>().ToArray();
    Control[] SortItems() => Enum.GetValues<Sort>().Select(s => Item(s switch
    {
        Sort.Newest => L("Newest on top", "الأحدث أولًا"),
        Sort.Oldest => L("Oldest on top", "الأقدم أولًا"),
        Sort.Sender => L("Sender", "المرسل"),
        _ => L("Subject", "الموضوع")
    }, () => { sort = s; Reload(); }, check: sort == s)).Cast<Control>().ToArray();

    internal void Reload(long? select = null, bool more = false)
    {
        if (page != Page.Mail || messages == null || lifetime.IsCancellationRequested)
            return;
        CurrentQuery = LoadList(select, more);
    }
    async Task LoadList(long? select, bool more)
    {
        int generation = ++listGeneration;
        var q = new MailQuery(account, term.Length > 0 ? Folders.All : folder, prefs.Focused && term == "" ? other : null,
            term, filter, sort, prefs.Threads, more ? rows.Count : 0, 151);
        nextPage.IsEnabled = false;
        try
        {
            var records = await Task.Run(() => vault.List(q), lifetime.Token);
            if (generation != listGeneration || page != Page.Mail || lifetime.IsCancellationRequested)
                return;
            changing = true;
            if (!more)
                rows.Clear();
            foreach (var m in records.Take(150))
                rows.Add(m);
            nextPage.ShowIf(records.Count > 150);
            nextPage.IsEnabled = true;
            emptyList.ShowIf(rows.Count == 0);
            if (rows.Count == 0)
                emptyList.Child = BlankList();
            if (!more && select.HasValue)
                messages.SelectedItem = rows.FirstOrDefault(m => m.Id == select);
            changing = false;
            if (!more)
                OnSelection();
            if (!more)
                DrawFolders();
            UpdateActions();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (generation == listGeneration)
            {
                changing = false;
                nextPage.IsEnabled = true;
                if (!lifetime.IsCancellationRequested)
                    Toast(Problems.Describe(ex));
            }
        }
    }
    void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!changing)
            OnSelection();
    }
    void OnSelection()
    {
        autoRead.Stop();
        ++readerGeneration;
        UpdateActions();
        if (Selected == null || messages.SelectedItems.Count != 1)
        {
            EmptyReading();
            return;
        }
        if (prefs.Pane == Pane.Off)
            return;
        ShowReader(Selected, readerGeneration);
    }
    void SelectLoaded()
    {
        if (messages.SelectedItems.Count == rows.Count)
            messages.UnselectAll();
        else
            messages.SelectAll();
    }
    void OpenSelected()
    {
        if (Selected == null)
            return;
        if (Selected.Folder == Folders.Drafts && vault.Draft(Selected.Id) is { } d)
            Compose(d, Selected.Id);
        else
            PopOut(Selected);
    }
    UIElement BlankList()
    {
        bool filtered = term.Length > 0 || filter != Filter.All;
        var body = V(Icon(filtered ? SearchIcon : MailIcon, 30, "Inactive").Space(0, 0, 0, 13),
            Txt(filtered ? L("No results", "لا توجد نتائج") : L("Nothing to show here", "لا يوجد شيء لعرضه هنا"), 16, "Text", true),
            Txt(filtered ? L("Try a different search or filter.", "جرّب بحثًا أو عامل تصفية آخر.") : L("This folder is empty.", "هذا المجلد فارغ."), 13, "Muted").Space(0, 5, 0, 0));
        foreach (FrameworkElement e in body.Children)
            e.HorizontalAlignment = HorizontalAlignment.Center;
        if (filtered)
            body.Children.Add(Btn(L("Clear filters", "مسح عوامل التصفية"), () => { filter = Filter.All; ClearSearch(); }).Space(0, 6, 0, 0));
        body.VerticalAlignment = VerticalAlignment.Center;
        body.HorizontalAlignment = HorizontalAlignment.Center;
        return body;
    }
    void EmptyReading()
    {
        if (readerHost == null || prefs.Pane == Pane.Off)
            return;
        int count = messages?.SelectedItems.Count ?? 0;
        bool fresh = accounts.Count == 0 && count == 0 && rows.Count == 0 && account is Ids.All or Ids.Local && term == "" && folder == Folders.Inbox;
        var title = count > 1 ? L($"{count} selected", $"تم تحديد {count}") : fresh ? L("Welcome to LockedIn", "مرحبًا بك في LockedIn") : L("Select an item to read", "حدد عنصرًا لقراءته");
        var sub = count > 1 ? L("Choose an action from the ribbon.", "اختر إجراء من الشريط.") : fresh ?
            L("Connect an email account or open mail from this computer.", "اربط حساب بريد إلكتروني أو افتح بريدًا من هذا الكمبيوتر.") : L("Nothing is selected", "لم يتم تحديد أي شيء");
        var center = V(Envelope().Space(0, 0, 0, 9), Txt(title, 21, "Text", true, true), Txt(sub, 14, "Muted", false, true).Space(4, 7, 4, 5));
        center.MaxWidth = 370;
        if (fresh)
        {
            var buttons = H(Btn(AddAccountText, () => AccountEditor(), Plus, true).Space(2, 0, 6, 0),
                Outline(L("Open files", "فتح ملفات"), () => ImportMail(), "\uE8E5")).Space(0, 14, 0, 4);
            center.Children.Add(buttons);
        }
        foreach (FrameworkElement e in center.Children)
        {
            e.HorizontalAlignment = HorizontalAlignment.Center;
            if (e is TextBlock t)
                t.TextAlignment = TextAlignment.Center;
        }
        center.VerticalAlignment = VerticalAlignment.Center;
        center.HorizontalAlignment = HorizontalAlignment.Center;
        var box = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = center, Margin = new Thickness(14) };
        readerHost.Child = box;
    }
    // This illustration uses only local WPF geometry, with the selected accent.
    static FrameworkElement Envelope()
    {
        var canvas = new Canvas { Width = 174, Height = 127, FlowDirection = FlowDirection.LeftToRight };
        void Shape(string path, Brush? fill, Brush? stroke = null, double width = 1.7)
        {
            var p = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(path),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = width,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            canvas.Children.Add(p);
        }
        var brand = B("AccentText");
        var sky = B("Selected");
        var ink = Dark ? Solid("#87C6FF") : Solid("#4395D0");
        var shadow = new Ellipse { Width = 111, Height = 10, Fill = B("Stroke"), Opacity = .72 };
        Canvas.SetLeft(shadow, 33);
        Canvas.SetTop(shadow, 108);
        canvas.Children.Add(shadow);
        Shape("M 18,60 C 5,27 56,10 90,16 C 120,17 159,41 153,75 C 149,108 105,107 67,103 C 42,100 24,87 18,60Z", sky);
        canvas.Children[^1].Opacity = .52;
        Shape("M37,53 L78,24 Q86,18 94,24 L137,53 L137,94 Q137,103 128,103 L45,103 Q37,103 37,94Z", ink);
        Shape("M52,26 Q52,20 58,20 L110,20 L122,32 L122,85 L52,85Z", B("Surface"), sky, 1.2);
        Shape("M110,20 L110,32 L122,32", sky);
        Shape("M65,37 L96,37 M65,46 L109,46 M65,55 L99,55", null, sky, 4);
        Shape("M37,53 L86,83 L137,53 L137,94 Q137,103 128,103 L45,103 Q37,103 37,94Z", new LinearGradientBrush(Parse("#71CDFE"), Parse("#3194DC"), 45));
        Shape("M39,100 L77,73 Q86,66 95,73 L135,100 Q132,104 127,104 L46,104 Q41,104 39,100Z", new LinearGradientBrush(Parse("#40A4ED"), Parse("#0B65B9"), 70));
        Shape("M119,76 L136,71 L153,76 L153,88 C153,101 144,109 136,113 C126,109 119,101 119,88Z", new LinearGradientBrush(Parse("#26C2AD"), Parse("#008081"), 65), B("Canvas"), 2.7);
        Shape("M128,90 L134,96 L145,83", null, Brushes.White, 3.6);
        Shape("M26,24 L26,34 M21,29 L31,29 M144,25 L144,33 M140,29 L148,29", null, ink, 2.4);
        Shape("M12,86 L16,86 M14,84 L14,88 M157,46 L161,46 M159,44 L159,48", null, brand, 2.7);
        return canvas;
    }
    partial void ShowReader(Letter m, int generation);
    partial void PopOut(Letter m);
    partial void QueueSync();
    partial void ImportPaths(string[] paths);
}
