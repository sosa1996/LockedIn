namespace LockedIn;

public sealed partial class MainWindow
{
    static string SearchHelp() => L("Use from:, to:, subject:, body:, folder:, category:, is:unread, is:flagged, has:attachment, before: or after: with YYYY-MM-DD. Searches include cached mail across folders in the selected account.",
        "استخدم from: وto: وsubject: وbody: وfolder: وcategory: وis:unread وis:flagged وhas:attachment وbefore: وafter: مع YYYY-MM-DD. يشمل البحث البريد المخزن في جميع مجلدات الحساب المحدد.");
    void Suggest()
    {
        if (!search.IsKeyboardFocusWithin || search.Text.Trim().Length == 0 || page != Page.Mail)
        {
            suggestions.IsOpen = false;
            return;
        }
        var q = search.Text.Trim();
        var stack = V(Txt(L("Search in ", "البحث في ") + AccountTitle(account), 12, "Muted", true).Space(11, 7, 6, 6));
        void Row(string value, string label, string glyph)
        {
            var b = Btn(label, () => RunSearch(value), glyph);
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Padding = new Thickness(11, 5, 8, 5);
            stack.Children.Add(b);
        }
        Row(q, q, SearchIcon);
        if (!q.Contains(':'))
        {
            foreach (var addr in vault.Addresses(q, 4))
                Row("from:\"" + addr + "\"", addr, "\uE77B");
            Row("subject:\"" + q.Replace("\"", "") + "\"", L("Subject contains ", "الموضوع يتضمن ") + q, MailIcon);
        }
        stack.Children.Add(Line().Space(4, 3, 4, 3));
        stack.Children.Add(Btn(L("Advanced search", "بحث متقدم"), AdvancedSearch, "\uE71C", false, "AccentText"));
        var card = Card(stack, 6, 5);
        card.Width = Math.Max(240, search.ActualWidth + 100);
        card.FlowDirection = Direction;
        TextElement.SetForeground(card, B("Text"));
        suggestions.Child = card;
        suggestions.IsOpen = true;
    }
    void AdvancedSearch()
    {
        suggestions.IsOpen = false;
        searchDelay.Stop();
        if (page != Page.Mail)
            Navigate(Page.Mail);
        var s = new Sheet(this, L("Advanced search", "بحث متقدم"), 540, SearchText);
        var accountIds = new[] { Ids.All }.Concat(accounts.Select(a => a.Id)).Append(Ids.Local).ToList();
        var scope = Choice(accountIds.Select(AccountTitle), Math.Max(0, accountIds.IndexOf(account)));
        var from = Box(ltr: true);
        var to = Box(ltr: true);
        var subject = Box();
        var has = Box(search.Text);
        var start = new DatePicker();
        var end = new DatePicker();
        var file = Tick(L("Has attachments", "بها مرفقات"), false);
        var unread = Tick(L("Unread only", "غير المقروء فقط"), false);
        var flags = Tick(L("Flagged", "مميزة بعلامة"), false);
        var dates = Cols(-2, 12, -2);
        Field(L("After or on", "في أو بعد"), start).Pos(dates);
        Field(L("Before", "قبل"), end).Pos(dates, 2);
        var fields = Cols(-2, 12, -2);
        Field(L("From", "من"), from).Pos(fields);
        Field(L("To", "إلى"), to).Pos(fields, 2);
        s.Add(Field(L("Search in", "البحث في"), scope), fields, Field(L("Subject", "الموضوع"), subject), Field(L("Keywords", "الكلمات الأساسية"), has), dates, file, unread, flags);
        if (s.ShowDialog() != true)
            return;
        account = accountIds[scope.SelectedIndex];
        RefreshProfile();
        List<string> query = [has.Text.Trim()];
        void Add(TextBox b, string key)
        {
            if (b.Text.Trim().Length > 0)
                query.Add(key + ":\"" + b.Text.Trim().Replace("\"", "") + "\"");
        }
        Add(from, "from");
        Add(to, "to");
        Add(subject, "subject");
        if (file.IsChecked == true)
            query.Add("has:attachment");
        if (unread.IsChecked == true)
            query.Add("is:unread");
        if (flags.IsChecked == true)
            query.Add("is:flagged");
        if (start.SelectedDate.HasValue)
            query.Add("after:" + start.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (end.SelectedDate.HasValue)
            query.Add("before:" + end.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        RunSearch(string.Join(" ", query).Trim());
    }
    internal void RunSearch(string q)
    {
        searchDelay.Stop();
        suggestions.IsOpen = false;
        term = q.Trim();
        search.Text = term;
        if (page == Page.Mail)
        {
            filter = Filter.All;
            BuildList();
            Reload();
            messages.Focus();
        }
        else
            DrawPage();
    }
    void ClearSearch()
    {
        RunSearch("");
    }
    internal static bool TextOwnsShortcut(IInputElement? focused, bool ctrl, Key key) =>
        focused is TextBox or RichTextBox { IsReadOnly: false } or PasswordBox or ComboBox { IsEditable: true } ||
        ctrl && key == Key.A && focused is RichTextBox { IsReadOnly: true };

    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Handled || !prefs.Shortcuts || currentProfile != null && Window.GetWindow(currentProfile) == this ||
            e.Key == Key.Enter && Keyboard.FocusedElement is ButtonBase)
            return;
        bool ctrl = ReaderModifiers.HasFlag(ModifierKeys.Control);
        bool shift = ReaderModifiers.HasFlag(ModifierKeys.Shift);
        // Header addresses are read-only text fields. Leave selection, copy
        // and editing keys to the field, including Delete and Backspace.
        if (ctrl && e.Key == Key.E || e.Key == Key.F3)
        {
            search.Focus();
            search.SelectAll();
        }
        else if (TextOwnsShortcut(e.OriginalSource as IInputElement, ctrl, e.Key) ||
            TextOwnsShortcut(Keyboard.FocusedElement, ctrl, e.Key))
            return;
        else if (ctrl && e.Key >= Key.D1 && e.Key <= Key.D4)
            Navigate((Page)(e.Key - Key.D1));
        else if (!ctrl && e.Key == Key.F1)
            Help();
        else if (e.Key == Key.F9)
            SyncNow();
        else if (ctrl && e.Key == Key.O)
            ImportMail();
        else if (ctrl && e.Key == Key.N)
        {
            if (page == Page.Mail)
                Compose();
            else
                OrganizerNew();
        }
        else if (e.Key == Key.Escape && page == Page.Mail && SelectedCount > 1)
            messages.UnselectAll();
        else if (e.Key == Key.Escape && term.Length > 0)
            ClearSearch();
        else if (e.Key == Key.Escape && page == Page.Mail)
            messages.UnselectAll();
        else if (ctrl && e.Key == Key.F1)
            ToggleRibbon();
        else if (page != Page.Mail)
            return;
        else if (ctrl && e.Key == Key.A)
            SelectLoaded();
        else if (Selected == null)
            return;
        else if (ctrl && e.Key == Key.R)
            Reply(shift ? 2 : 1);
        else if (ctrl && e.Key == Key.F)
            Reply(3);
        else if (ctrl && e.Key == Key.Q)
            ReadSelected(true);
        else if (ctrl && e.Key == Key.U)
            ReadSelected(false);
        else if (ctrl && e.Key == Key.P)
            PrintSelected();
        else if (ctrl && e.Key == Key.S)
            ExportSelected();
        else if (ctrl && shift && e.Key == Key.G)
            Remind();
        else if (ctrl && shift && e.Key == Key.V)
            MoveDialog();
        else if (e.Key == Key.Delete || ctrl && e.Key == Key.D)
            MoveSelected(Folders.Trash);
        else if (e.Key == Key.Back)
            MoveSelected(Folders.Archive);
        else if (e.Key == Key.Enter)
            OpenSelected();
        else
            return;
        e.Handled = true;
    }
    partial void OrganizerNew();
    partial void ExportSelected();
}
