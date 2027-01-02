using System.Windows.Shapes;
using System.Collections.Specialized;
using System.ComponentModel;

namespace LockedIn;

internal sealed class InboxRows : ObservableCollection<Letter>
{
    internal void Replace(List<Letter> page, int count)
    {
        CheckReentrancy();
        Items.Clear();
        for (int i = 0; i < count; i++) Items.Add(page[i]);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public sealed partial class MainWindow
{
    internal ListBox messages = null!;
    internal Letter? Selected => messages?.SelectedItem as Letter;
    internal Letter[] Selection => messages?.SelectedItems.Cast<Letter>().ToArray() ?? [];
    internal readonly InboxRows rows = [];
    Border folderHost = null!, listHost = null!, listHeader = null!, readerHost = null!, emptyList = null!;
    Button nextPage = null!;
    ScrollViewer? mailScroller;
    bool refreshAtTop;
    readonly HashSet<long> shownIds = [];
    CancellationTokenSource? olderRequest;
    MailQuery? pendingOlder;
    List<Account> olderAccounts = [];
    internal Func<Account, string, long, CancellationToken, Task<SyncResult?>>? HistoryReader { get; init; }
    bool CanBrowseHistory => !prefs.Offline && (!TestMode || HistoryReader != null);
    internal ScrollViewer? folderScroll;
    int listGeneration, readerGeneration;
    readonly DispatcherTimer autoRead = new();
    bool changing;
    long? restoreSelection;
    Point? dragStart;
    internal Task CurrentQuery { get; private set; } = Task.CompletedTask;
    internal Task CurrentReading { get; private set; } = Task.CompletedTask;
    sealed record MailPage(List<Letter> Rows, List<Account> OlderAccounts);
    (MailQuery Query, Task<MailPage> Result)? openingPage;
    int folderGeneration;

    void BuildMail()
    {
        StopReading();
        folderLayout = null;
        folderEntries.Clear();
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
    sealed record FolderSnapshot(Dictionary<(string, string), long> Counts, Dictionary<string, List<FolderInfo>> Folders);
    FolderSnapshot? folderLayout;
    readonly List<Action<Dictionary<(string, string), long>>> folderEntries = [];
    FolderSnapshot ReadFolders(string[] ids) => new(vault.Counts(), ids.ToDictionary(id => id, vault.FolderList));
    string[] FolderAccounts() => accounts.Select(a => a.Id).Append(Ids.Local).ToArray();
    void DrawFolders(bool force = false, FolderSnapshot? snapshot = null)
    {
        if (folderHost == null || !ShowMailFolders)
            return;
        ++folderGeneration;
        snapshot ??= ReadFolders(FolderAccounts());
        if (!force && folderLayout is { } previous && folderHost.Child != null &&
            previous.Folders.Keys.SequenceEqual(snapshot.Folders.Keys) &&
            previous.Folders.All(pair => pair.Value.SequenceEqual(snapshot.Folders[pair.Key])))
        {
            foreach (var update in folderEntries) update(snapshot.Counts);
            folderLayout = snapshot;
            return;
        }
        folderLayout = snapshot;
        folderEntries.Clear();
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
        var counts = snapshot.Counts;
        void Header(string id, string text, bool favorite = false)
        {
            bool collapsed = prefs.Collapsed.Contains(id);
            var g = Cols(23, -2, 23);
            Icon(collapsed ? (Arabic ? "\uE76B" : Arrow) : Down, 11, "Muted").Pos(g);
            Txt(text, 14, "Text", true).Space(4, 0, 2, 0).Pos(g, 1);
            var b = new Button { Content = g, Padding = new Thickness(0), Height = 35, HorizontalContentAlignment = HorizontalAlignment.Stretch }.Hint(text);
            b.Click += (_, _) => { if (!prefs.Collapsed.Remove(id)) prefs.Collapsed.Add(id); vault.Save(prefs); DrawFolders(true); };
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
        void Entry(string id, string name, FavoriteRow? shortcut = null)
        {
            bool favorite = shortcut != null;
            var title = shortcut?.Label ?? FolderLeaf(name);
            var row = Cols(26, -2, -1);
            var nested = favorite ? 0 : Math.Min(4, name.Count(c => c == '/'));
            row.Margin = new Thickness(18 + nested * 12, 0, 10, 0);
            var glyph = Icon(Folders.Glyph(name), 16, "Muted");
            glyph.Pos(row);
            var caption = Txt(title, 14, "Text");
            bool detail = shortcut?.Detail.Length > 0;
            if (detail)
            {
                var subtitle = Txt(shortcut!.Detail, 12, "Muted");
                if (subtitle.Text.Contains('@'))
                {
                    subtitle.FlowDirection = FlowDirection.LeftToRight;
                    subtitle.TextAlignment = Arabic ? TextAlignment.Right : TextAlignment.Left;
                }
                var labels = V(caption, subtitle).Space(7, 0, 3, 0);
                labels.VerticalAlignment = VerticalAlignment.Center;
                labels.Pos(row, 1);
            }
            else caption.Space(7, 0, 2, 0).Pos(row, 1);
            var badge = Txt("", 13, "Muted").Pos(row, 2);
            var b = new Button
            {
                Content = row,
                Height = (prefs.Density == Density.Compact ? 29 : 34) + (detail ? 15 : 0),
                Tag = shortcut?.Item,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0)
            }
                .Hint(AccountTitle(id) + " · " + Folders.Title(name));
            if (shortcut != null)
            {
                string label = title + " · " + (detail ? shortcut.Detail : AccountTitle(id));
                string hint = shortcut.Item.Label == null ? label : label + "\n" + Folders.Title(name);
                b.Named(label).Hint(hint);
                b.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key != Key.F2 || !prefs.Shortcuts || Keyboard.Modifiers != ModifierKeys.None) return;
                    e.Handled = true;
                    FavoriteEditor(shortcut.Item).ShowDialog();
                };
            }
            b.Click += (_, _) => OpenFolder(id, name, favorite: favorite);
            bool? highlighted = null;
            long previousCount = -1;
            void Update(Dictionary<(string, string), long> state)
            {
                bool active = account == id && folder == name && term == "" && (id == Ids.All || favorite == favoriteSelected);
                if (active != highlighted)
                {
                    b.Background = active ? B("Selected") : Brushes.Transparent;
                    glyph.Foreground = badge.Foreground = B(active ? "AccentText" : "Muted");
                    caption.FontWeight = badge.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                    highlighted = active;
                }
                long count = state.GetValueOrDefault((id, name));
                if (count != previousCount)
                    badge.Text = count <= 0 ? "" : count > 9999 ? "9999+" : count.ToString();
                previousCount = count;
            }
            Update(counts);
            folderEntries.Add(Update);
            // Build menu items only when requested, even with hundreds of folders.
            b.ContextMenu = new ContextMenu();
            b.ContextMenuOpening += (_, _) =>
            {
                var menu = b.ContextMenu;
                menu.FlowDirection = Direction;
                menu.Items.Clear();
                AddFavoriteActions(menu, id, name, favorite);
                if (id != Ids.All && !Folders.Virtual(name) && !Folders.Standard.Contains(name))
                    menu.Items.Add(Item(L("New subfolder", "مجلد فرعي جديد"), () => NewFolder(id, name), "\uE8F4"));
                menu.Items.Add(Item(L("Search this folder", "البحث في هذا المجلد"), () => { OpenFolder(id, name); search.Text = "folder:\"" + name + "\" "; search.Focus(); search.CaretIndex = search.Text.Length; }, SearchIcon));
            };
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
            foreach (var shortcut in FavoriteRows())
                Entry(shortcut.Item.Account, shortcut.Item.Folder, shortcut);
        stack.Children.Add(Line().Space(10, 10, 10, 7));
        foreach (var id in snapshot.Folders.Keys)
        {
            Header(id, AccountTitle(id));
            if (!prefs.Collapsed.Contains(id))
            {
                foreach (var f in Folders.Standard)
                    Entry(id, f);
                foreach (var f in snapshot.Folders[id].Where(f => !Folders.Standard.Contains(f.Name) && !Folders.Virtual(f.Name)))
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
    bool CanDrop(DragEventArgs e, string id) => expanded == null && e.Data.GetDataPresent("LockedIn.MessageIds", false) && Selection.Length > 0 &&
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
    internal void OpenFolder(string id, string name, bool keepSearch = false, bool favorite = false)
    {
        StopReading();
        favoriteSelected = favorite;
        suppressReadId = 0;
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
        if (folderLayout != null)
            foreach (var update in folderEntries) update(folderLayout.Counts);
        Reload();
        EmptyReading();
        UpdateActions();
    }
    void BuildList()
    {
        StopReading();
        expanded = null;
        moreAvailable = false;
        olderRequest?.Cancel();
        olderRequest = null;
        pendingOlder = null;
        olderAccounts = [];
        refreshAtTop = false;
        ++listGeneration;
        // Keep the same virtualizing panel and its realized row containers when
        // switching folders, search or tabs. A layout change owns a new listHost.
        if (listHost.Child != null && messages?.ItemsSource == rows)
        {
            changing = true;
            try { messages.UnselectAll(); }
            finally { changing = false; }
            dragStart = null;
            messages.IsEnabled = false;
            messages.ContextMenu?.Items.Clear();
            listHeader.Child = BuildListHeader();
            UpdateActions();
            return;
        }
        matchAll = null;
        clearBulk = null;
        if (messages != null)
        {
            messages.SelectionChanged -= SelectionChanged;
            messages.ItemsSource = null;
        }
        var p = Rows(48, -2, -1);
        listHeader = new Border { Child = BuildListHeader() }.Pos(p);
        Line().Pos(p).VerticalAlignment = VerticalAlignment.Bottom;
        BuildListBody(p);
    }
    Grid BuildListHeader()
    {
        var header = Cols(-2, -1);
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
        actions.Children.Add(SelectionControl());
        Button filters = null!, sorting = null!;
        filters = IB("\uE71C", L("Filter", "تصفية"), () => PopupMenu(filters, FilterItems()), 16, 32, filter == Filter.All ? "Text" : "AccentText");
        sorting = IB("\uE8CB", L("Sort", "فرز"), () => PopupMenu(sorting, SortItems()), 16, 32);
        actions.Children.Add(filters);
        actions.Children.Add(sorting);
        return header;
    }
    void BuildListBody(Grid p)
    {
        messages = new ListBox
        {
            SelectionMode = SelectionMode.Extended,
            ItemsSource = rows,
            ItemTemplate = (DataTemplate)FindResource("MailRow"),
            AllowDrop = true,
            Margin = new Thickness(1, 0, 1, 2)
        }.Named(L("Message list", "قائمة الرسائل"));
        messages.ItemContainerStyle = (Style)FindResource("InboxItem");
        mailScroller = null;
        messages.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(MailScrolled));
        messages.PreviewMouseWheel += (_, e) =>
        {
            // A short folder (or a second wheel turn at the bottom) cannot
            // raise ScrollChanged because the offset is already at its limit.
            if (e.Delta < 0 && messages.IsEnabled &&
                (mailScroller == null || mailScroller.ScrollableHeight - mailScroller.VerticalOffset < 1))
                RequestMoreMail();
        };
        VirtualizingPanel.SetCacheLength(messages, new VirtualizationCacheLength(0.25, 0.5));
        VirtualizingPanel.SetCacheLengthUnit(messages, VirtualizationCacheLengthUnit.Page);
        messages.IsEnabled = false;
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
            if (expanded == null && e.LeftButton == MouseButtonState.Pressed && dragStart is Point start && (e.GetPosition(messages) - start).Length > 8 && messages.SelectedItems.Count > 0)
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
        nextPage = Btn(L("Load more", "تحميل المزيد"), RequestMoreMail, Down).Space(6, 3, 6, 5).Pos(p, 0, 2);
        nextPage.Visibility = Visibility.Collapsed;
        matchAll = Btn(L("Select all matching messages", "تحديد كل الرسائل المطابقة"),
            () => _ = Dialogs.GuardAsync(this, SelectMatching), CheckMark, false, "AccentText").Space(6, 3, 6, 5).Pos(p, 0, 2);
        matchAll.Foreground = B("AccentText");
        matchAll.Name = "SelectAllMatching";
        matchAll.Hint(L("Include matching mail on other pages and in grouped conversations on this PC.",
            "تضمين الرسائل المطابقة في الصفحات الأخرى والمحادثات المجمعة على هذا الجهاز."));
        matchAll.Visibility = Visibility.Collapsed;
        clearBulk = Btn("", () => messages.UnselectAll()).Space(6, 3, 6, 5).Pos(p, 0, 2);
        clearBulk.Name = "ClearMailSelection";
        clearBulk.Foreground = B("AccentText");
        clearBulk.Visibility = Visibility.Collapsed;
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

    void MailScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (sender != messages || e.OriginalSource is not ScrollViewer scroller || page != Page.Mail) return;
        mailScroller = scroller;
        if (!messages.IsEnabled || closing || applyingSelection || changing || expanded != null || SelectedCount > 1)
            return;
        if (refreshAtTop && e.VerticalOffset < 2 && e.VerticalChange < 0 && CurrentQuery.IsCompleted)
        {
            refreshAtTop = false;
            Reload(Selected?.Id);
            return;
        }
        if (e.VerticalChange > 0 && e.VerticalOffset > 0 && e.ViewportHeight > 0 &&
            e.ExtentHeight - e.ViewportHeight - e.VerticalOffset < Math.Clamp(e.ViewportHeight * 1.3, 420, 1800))
            RequestMoreMail();
    }
    void RequestMoreMail()
    {
        if (!nextPage.IsEnabled || !messages.IsEnabled || changing || closing ||
            applyingSelection || expanded != null || SelectedCount > 1 || page != Page.Mail) return;
        if (moreAvailable) { Reload(more: true); return; }
        if (olderAccounts.Count == 0 || !CanBrowseHistory || olderRequest != null) return;
        if (running)
        {
            pendingOlder = ActiveQuery();
            PageButton(true);
            return;
        }
        CurrentQuery = FetchOlderAsync();
    }
    void PageButton(bool busy = false)
    {
        string title = busy ? L("Loading older mail…", "جارٍ تحميل البريد الأقدم…") :
            moreAvailable ? L("Load more", "تحميل المزيد") : L("Load older mail", "تحميل البريد الأقدم");
        if (System.Windows.Automation.AutomationProperties.GetName(nextPage) != title)
        {
            nextPage.Named(title);
            nextPage.Content = H(Icon(Down, 15).Space(0, 0, 7, 0), Txt(title, 13));
        }
        nextPage.IsEnabled = !busy;
    }
    async Task FetchOlderAsync()
    {
        var query = ActiveQuery();
        long before = rows.Count == 0 ? Now + 1 : rows[^1].Date.ToUnixTimeSeconds() + 1;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(network.Token, lifetime.Token);
        olderRequest = request;
        var token = request.Token;
        var plan = prefs.Copy();
        PageButton(true);
        try
        {
            using var concurrency = new SemaphoreSlim(2, 2);
            // A server page can consist entirely of already-cached mail or
            // messages for the other Inbox tab. Look ahead a little in that
            // case, but never loop indefinitely on a stale server cursor.
            int visible = rows.Count;
            for (int pageNumber = 0; pageNumber < 3 && olderAccounts.Count > 0; pageNumber++)
            {
                var results = await Task.WhenAll(olderAccounts.Select(a => Task.Run(async () =>
                {
                    await concurrency.WaitAsync(token);
                    try
                    {
                        return HistoryReader is { } read
                            ? await read(a, query.Folder, before, token)
                            : await syncer.Run(a, plan, true, false, token, olderFolder: query.Folder, before: before);
                    }
                    finally { concurrency.Release(); }
                }, token)));
                if (closing || token.IsCancellationRequested || page != Page.Mail || query != ActiveQuery() ||
                    applyingSelection || SelectedCount > 1) return;
                bool failed = results.Any(r => r?.Problems.Length > 0);
                if (failed) Toast(L("Couldn’t load some older messages. Try again later.", "تعذّر تحميل بعض الرسائل الأقدم. حاول لاحقًا."));
                await LoadList(null, rows.Count > 0);
                if (closing || token.IsCancellationRequested || page != Page.Mail || query != ActiveQuery() ||
                    applyingSelection || SelectedCount > 1 || failed || results.All(r => r == null) ||
                    moreAvailable || rows.Count > visible) return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!closing && !token.IsCancellationRequested) Toast(Problems.Describe(ex));
        }
        finally
        {
            if (olderRequest == request)
            {
                olderRequest = null;
                if (!closing && query == ActiveQuery()) PageButton();
            }
        }
    }
    void RefreshReceivedMail()
    {
        if (page != Page.Mail || applyingSelection || SelectedCount > 1 || closing) return;
        if (mailScroller is { } view && view.VerticalOffset > Math.Max(1, view.ViewportHeight))
        {
            refreshAtTop = true;
            if (!moreAvailable && CurrentQuery.IsCompleted && rows.Count > 0) Reload(more: true);
            return;
        }
        Reload(Selected?.Id);
    }
    internal void Reload(long? select = null, bool more = false)
    {
        if (page != Page.Mail || messages == null || lifetime.IsCancellationRequested)
            return;
        CurrentQuery = LoadList(select, more);
    }
    Task<MailPage> ReadPage(MailQuery query, Letter? after)
    {
        int generation = listGeneration;
        var token = lifetime.Token;
        var candidates = CanBrowseHistory && query.Search == "" &&
            query.Sort == Sort.Newest && query.Filter == Filter.All
            ? accounts.Where(a => query.Account == Ids.All || a.Id == query.Account).ToArray() : [];
        return Task.Run(() =>
        {
            const int maxQuery = 2000;
            var list = vault.List(query, after);
            // A refresh may need to retain more than a single SQL page.
            // Only reread rows the user already loaded, in bounded queries.
            while (list.Count >= maxQuery && list.Count < query.Limit)
            {
                if (generation != Volatile.Read(ref listGeneration)) break;
                token.ThrowIfCancellationRequested();
                int count = Math.Min(maxQuery, query.Limit - list.Count);
                var next = vault.List(query with { Limit = count }, list[^1]);
                list.AddRange(next);
                if (next.Count < count) break;
            }
            var older = list.Count >= query.Limit ? [] : candidates.Where(a => MailCache.CanExtend(vault, a, query.Folder)).ToList();
            return new MailPage(list, older);
        }, token);
    }
    async Task LoadList(long? select, bool more)
    {
        int generation = ++listGeneration;
        int revision = selectionRevision;
        var q = ActiveQuery();
        var after = more && rows.Count > 0 ? rows[^1] : null;
        int limit = !more && select.HasValue ? Math.Max(rows.Count, 150) : 150;
        if (!more && select.HasValue && Selected?.Id == select && messages.SelectedIndex >= limit - 10)
            limit += 10; // Small headroom for mail arriving above the selected tail.
        q = q with { Limit = limit + 1 };
        nextPage.IsEnabled = false;
        try
        {
            var ids = !more && ShowMailFolders ? FolderAccounts() : null;
            var initial = openingPage;
            openingPage = null;
            var (records, remote) = await (initial is { } first && first.Query == q && after == null
                ? first.Result : ReadPage(q, after));
            if (generation != listGeneration || page != Page.Mail || lifetime.IsCancellationRequested)
                return;
            // A user may have moved to another message while sync was reading
            // the cache. Never restore an obsolete selection over that click.
            if (!more && revision != selectionRevision)
            {
                if (SelectedCount > 1)
                {
                    nextPage.IsEnabled = true;
                    if (ids != null) await UpdateFoldersAsync(ids, generation);
                    return;
                }
                select = Selected?.Id;
            }
            changing = true;
            int count = Math.Min(limit, records.Count);
            bool resetScroll = !more && !messages.IsEnabled && !applyingSelection;
            bool same = !more && messages.IsEnabled && count == rows.Count;
            for (int i = 0; same && i < count; i++)
                same = rows[i] == records[i];
            bool keepReader = !more && select.HasValue && Selected is { } open && open.Id == select &&
                messages.SelectedItems.Count == 1 && expanded == null &&
                (same || records.FindIndex(0, count, m => m.Id == open.Id && m == (open with { Read = m.Read })) >= 0);
            if (more)
            {
                for (int i = 0; i < count; i++)
                    if (shownIds.Add(records[i].Id)) rows.Add(records[i]);
            }
            else if (!same)
            {
                shownIds.Clear();
                for (int i = 0; i < count; i++) shownIds.Add(records[i].Id);
                rows.Replace(records, count);
            }
            messages.IsEnabled = true;
            moreAvailable = records.Count > limit;
            olderAccounts = remote;
            PageButton(pendingOlder != null || olderRequest != null);
            emptyList.ShowIf(rows.Count == 0);
            if (rows.Count == 0)
                emptyList.Child = BlankList();
            if (!more && (!keepReader || !same))
            {
                messages.UnselectAll();
                if (select.HasValue) messages.SelectedItem = rows.FirstOrDefault(m => m.Id == select);
            }
            if (resetScroll && rows.Count > 0) messages.ScrollIntoView(Selected ?? rows[0]);
            changing = false;
            if (!more && !keepReader)
                OnSelection();
            UpdateSelectionControl();
            UpdateActions();
            // Paint the inbox before counting unread mail or building folders.
            if (ids != null) await UpdateFoldersAsync(ids, generation);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (generation == listGeneration)
            {
                changing = false;
                if (!messages.IsEnabled)
                {
                    rows.Clear();
                    shownIds.Clear();
                    messages.IsEnabled = true;
                    UpdateSelectionControl();
                }
                nextPage.IsEnabled = true;
                if (!lifetime.IsCancellationRequested)
                    Toast(Problems.Describe(ex));
            }
        }
    }
    async Task UpdateFoldersAsync(string[] ids, int generation)
    {
        var revision = ++folderGeneration;
        try
        {
            var snapshot = await Task.Run(() => ReadFolders(ids), lifetime.Token);
            if (revision == folderGeneration && generation == listGeneration && !closing && page == Page.Mail)
                DrawFolders(snapshot: snapshot);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!closing && !lifetime.IsCancellationRequested && revision == folderGeneration) Toast(Problems.Describe(ex));
        }
    }
    void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!changing)
        {
            OnSelection();
            if (SelectedCount == 1) AnimateRow();
        }
    }
    void OnSelection()
    {
        StopReading();
        selectionRevision++;
        expanded = null;
        if (Selected?.Id != suppressReadId || messages.SelectedItems.Count != 1)
            suppressReadId = 0;
        UpdateSelectionControl();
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
        int count = SelectedCount;
        if (count > 1)
        {
            MultipleSelection(count);
            return;
        }
        bool fresh = accounts.Count == 0 && count == 0 && rows.Count == 0 && account is Ids.All or Ids.Local && term == "" && folder == Folders.Inbox;
        var title = fresh ? L("Welcome to LockedIn", "مرحبًا بك في LockedIn") : L("Select an item to read", "حدد عنصرًا لقراءته");
        var sub = fresh ?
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
