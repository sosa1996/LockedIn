using System.Windows.Media.Animation;

namespace LockedIn;

public sealed partial class MainWindow
{
    internal CheckBox selectAll = null!;
    CancellationTokenSource? reading;
    long displayedId;
    Vault.CachedSelection? expanded;
    Button? matchAll, clearBulk;
    bool moreAvailable, applyingSelection;
    int selectionRevision;
    internal int SelectedCount => expanded?.Ids.Count ?? messages?.SelectedItems.Count ?? 0;
    internal Task BulkOperation { get; private set; } = Task.CompletedTask;
    MailQuery ActiveQuery(int offset = 0) => new(account, term.Length > 0 ? Folders.All : folder,
        prefs.Focused && term == "" ? other : null, term, filter, sort, prefs.Threads, offset, 151);

    internal async Task SelectMatching()
    {
        if (applyingSelection || Selected == null || messages.SelectedItems.Count != rows.Count ||
            rows.Count == 0 || expanded != null || matchAll == null) return;
        int revision = selectionRevision, generation = listGeneration;
        var query = ActiveQuery();
        var button = matchAll;
        button.IsEnabled = false;
        try
        {
            var snapshot = await Task.Run(() => vault.MatchingSelection(query), lifetime.Token);
            if (closing || page != Page.Mail || selectionRevision != revision || generation != listGeneration || query != ActiveQuery()) return;
            if (rows.Any(m => snapshot.Ids.BinarySearch(m.Id) < 0))
            {
                Toast(L("The folder changed. Select your messages again.", "تغيّر المجلد. أعد تحديد الرسائل."));
                Reload();
                return;
            }
            StopReading();
            expanded = snapshot;
            UpdateSelectionControl();
            UpdateActions();
            EmptyReading();
        }
        finally { button.IsEnabled = true; }
    }

    CheckBox SelectionControl()
    {
        selectAll = new CheckBox
        {
            Name = "SelectAllMail",
            Style = (Style)FindResource("InboxCheck"),
            Width = 32, Height = 34, IsEnabled = false, Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(.5, .5)
        };
        selectAll.Click += (_, _) => SelectLoaded(toggle: true);
        UpdateSelectionControl();
        return selectAll;
    }

    void UpdateSelectionControl()
    {
        if (selectAll == null) return;
        int count = SelectedCount;
        bool full = count > 0 && (expanded != null || count == rows.Count);
        selectAll.IsEnabled = messages?.IsEnabled == true && rows.Count > 0;
        selectAll.IsChecked = full ? true : count == 0 ? false : null;
        string title = full ? L("Clear selection", "إلغاء التحديد") :
            L("Select all loaded messages", "تحديد كل الرسائل المحمّلة");
        selectAll.Named(title);
        selectAll.ToolTip = count == 0 ? title : title + " · " + L($"{count} selected", $"تم تحديد {count}");
        if (messages != null) messages.Tag = count > 1;
        if (matchAll != null)
        {
            bool extend = full && expanded == null && (moreAvailable || rows.Any(m => m.GroupSize > 1));
            matchAll.ShowIf(extend);
            bool showCount = !extend && prefs.Pane == Pane.Off && count > 1 && (full || !moreAvailable);
            if (clearBulk != null)
            {
                if (showCount)
                {
                    string label = L($"{count:N0} selected · Clear selection", $"تم تحديد {count:N0} · إلغاء التحديد");
                    clearBulk.Content = label;
                    clearBulk.Named(label);
                }
                clearBulk.ShowIf(showCount);
            }
            nextPage.ShowIf(!extend && !showCount && (moreAvailable || olderAccounts.Count > 0) && expanded == null && count <= 1);
        }
    }

    internal void SelectLoaded() => SelectLoaded(false);
    void SelectLoaded(bool toggle)
    {
        if (!messages.IsEnabled || rows.Count == 0)
        {
            UpdateSelectionControl();
            return;
        }
        if (toggle && messages.SelectedItems.Count == rows.Count)
            messages.UnselectAll();
        else if (messages.SelectedItems.Count != rows.Count)
            messages.SelectAll();
        UpdateSelectionControl();
        if (!SystemParameters.ClientAreaAnimation) return;
        var zoom = new ScaleTransform();
        selectAll.RenderTransform = zoom;
        var a = Ease(.8, 1, 150);
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    void MultipleSelection(int count)
    {
        string detail = expanded != null
            ? L("All matching messages on this PC", "كل الرسائل المطابقة على هذا الجهاز")
            : moreAvailable && count == rows.Count
                ? L("Only the messages loaded so far", "الرسائل المحمّلة حتى الآن فقط")
                : L("Message selection", "الرسائل المحددة");
        var mark = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(32),
            Background = B("Selected"), Child = Icon(CheckMark, 28, "AccentText")
        };
        var title = Txt(L($"{count:N0} selected", $"تم تحديد {count:N0}"), 24, "Text", true);
        bool markRead = expanded?.Unread ?? messages.SelectedItems.Cast<Letter>().Any(m => !m.Read);
        var buttons = H(
            Outline(markRead ? L("Mark read", "تعيين كمقروء") : L("Mark unread", "تعيين كغير مقروء"),
                () => ReadSelected(markRead), MailIcon).Space(0, 0, 6, 0),
            Outline(Folders.Title(Folders.Archive), () => MoveSelected(Folders.Archive), ArchiveIcon).Space(0, 0, 6, 0),
            Outline(DeleteText, () => MoveSelected(Folders.Trash), TrashIcon));
        var clear = Btn(L("Clear selection", "إلغاء التحديد"), () => messages.UnselectAll());
        clear.Foreground = B("AccentText");
        var panel = V(mark.Space(0, 0, 0, 16), title, Txt(detail, 14, "Muted").Space(0, 6, 0, 20),
            buttons, clear.Space(0, 9, 0, 0));
        foreach (FrameworkElement child in panel.Children) child.HorizontalAlignment = HorizontalAlignment.Center;
        var wrap = new Viewbox { StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(18), Child = panel };
        readerHost.Child = Card(wrap);
        AnimateReading(panel);
    }

    static DoubleAnimation Ease(double from, double to, int ms) => new(from, to, TimeSpan.FromMilliseconds(ms))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop
    };

    internal bool AnimateMail { get; set; }

    void AnimateRow()
    {
        if (!AnimateMail || !SystemParameters.ClientAreaAnimation ||
            messages.ItemContainerGenerator.ContainerFromIndex(messages.SelectedIndex) is not ListBoxItem item) return;
        var motion = new TranslateTransform();
        item.RenderTransform = motion;
        motion.BeginAnimation(TranslateTransform.XProperty, Ease(-3, 0, 125));
        item.BeginAnimation(OpacityProperty, Ease(.82, 1, 100));
    }

    void AnimateReading(FrameworkElement body)
    {
        if (!AnimateMail || !SystemParameters.ClientAreaAnimation) return;
        var motion = new TranslateTransform();
        body.RenderTransform = motion;
        motion.BeginAnimation(TranslateTransform.YProperty, Ease(7, 0, 160));
        body.BeginAnimation(OpacityProperty, Ease(.40, 1, 140));
    }

    void StopReading()
    {
        ++readerGeneration;
        autoRead.Stop();
        displayedId = 0;
        readingGraphics = null;
        CurrentPictures = Task.CompletedTask;
        reading?.Cancel();
        reading?.Dispose();
        reading = null;
        if (readerHost != null) readerHost.IsHitTestVisible = true;
    }

    // The off-screen test window can exercise the actual timer without
    // activating a desktop window or taking focus from the user's application.
    internal bool SimulatedReadingFocus { get; set; }
    bool ReadingActive => TestMode ? SimulatedReadingFocus : IsActive;
    internal void ScheduleSeen()
    {
        autoRead.Stop();
        if (!ReadingActive || !CanMarkViewed()) return;
        // ReadAsync has committed the current preview. Update the visible
        // row and the local store before waiting for any remote pictures.
        if (prefs.ReadDelay == 0)
        {
            AutoReadTick(this, EventArgs.Empty);
            return;
        }
        autoRead.Interval = TimeSpan.FromSeconds(prefs.ReadDelay);
        autoRead.Start();
    }

    bool CanMarkViewed() => !closing && page == Page.Mail && prefs.Pane != Pane.Off &&
        prefs.ReadDelay >= 0 && WindowState != WindowState.Minimized && messages?.SelectedItems.Count == 1 &&
        Selected is { Read: false, Folder: not Folders.Junk } selected &&
        selected.Id == displayedId && selected.Id != suppressReadId && expanded == null;

    // Only the item whose preview is actually on screen can be marked by this timer.
    internal bool MarkViewed(bool foreground)
    {
        autoRead.Stop();
        if (!foreground || !CanMarkViewed()) return false;
        var letter = Selected!;
        int index = messages.SelectedIndex;
        vault.Modify(letter.Id, Change.Read, "1");
        if (filter == Filter.Unread || term.Contains("is:", StringComparison.OrdinalIgnoreCase) || !CurrentQuery.IsCompleted)
            Reload(letter.Id);
        else
        {
            changing = true;
            try
            {
                rows[index] = letter with { Read = true };
                messages.SelectedIndex = index;
            }
            finally { changing = false; }
            UpdateSelectionControl();
            UpdateActions();
            if (ShowMailFolders) _ = UpdateFoldersAsync(FolderAccounts(), listGeneration);
        }
        QueueSync();
        return true;
    }

    // A separate reader gets its own timer. Focus changes must not accidentally
    // mark a different selection in the main window.
    void TrackPopOut(Window window, Letter letter)
    {
        if (letter.Read || prefs.ReadDelay < 0 || letter.Folder == Folders.Junk) return;
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        bool rendered = false, done = false;
        void Mark()
        {
            timer.Stop();
            if (done || !window.IsActive || window.WindowState == WindowState.Minimized) return;
            done = true;
            Dialogs.Guard(window, () => MarkPopOutViewed(letter.Id));
        }
        void Schedule()
        {
            timer.Stop();
            if (done || !rendered || !window.IsActive || window.WindowState == WindowState.Minimized ||
                prefs.ReadDelay < 0 || closing) return;
            if (prefs.ReadDelay == 0) { Mark(); return; }
            timer.Interval = TimeSpan.FromSeconds(prefs.ReadDelay);
            timer.Start();
        }
        window.ContentRendered += (_, _) => { rendered = true; Schedule(); };
        window.Activated += (_, _) => Schedule();
        window.StateChanged += (_, _) => Schedule();
        window.Deactivated += (_, _) => timer.Stop();
        window.Closed += (_, _) => { done = true; timer.Stop(); };
        timer.Tick += (_, _) => Mark();
    }

    internal bool MarkPopOutViewed(long id)
    {
        if (closing || applyingSelection || prefs.ReadDelay < 0 ||
            vault.LetterById(id) is not { Read: false, Folder: not Folders.Junk }) return false;
        vault.Modify(id, Change.Read, "1");
        QueueSync();
        if (page == Page.Mail && SelectedCount <= 1) Reload(Selected?.Id);
        return true;
    }
}
