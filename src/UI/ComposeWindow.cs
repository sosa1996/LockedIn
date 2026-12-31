using System.ComponentModel;
using Microsoft.Win32;
using MimeKit;

namespace LockedIn;

public sealed partial class MainWindow
{
    partial void Compose(Composition? draft, long id)
    {
        if (id != 0 && OwnedWindows.OfType<ComposeWindow>().FirstOrDefault(w => w.DraftId == id) is { } existing)
        {
            existing.Activate();
            return;
        }
        var data = draft ?? new Composition { Account = CurrentAccount?.Id ?? Ids.Local, From = CurrentAccount?.Address ?? "" };
        var editor = new ComposeWindow(this, data, id);
        ShowChild(editor);
    }
    internal void EditSettings(string name) => Settings(name);
    internal void AddSendingAccount() => AccountEditor();
    internal void DraftChanged()
    {
        if (closing)
            return;
        if (page == Page.Mail && folder is Folders.Drafts or Folders.Outbox)
            Reload(Selected?.Id);
        else if (page == Page.Mail)
            DrawFolders();
    }
    internal void Queued(long id, long when)
    {
        DraftChanged();
        var seconds = prefs.UndoSeconds;
        bool later = when > Now + seconds + 1;
        Toast(later ? L("Scheduled for ", "مجدول في ") + When(when) :
            prefs.Offline ? L("Queued offline", "في انتظار الاتصال") : L("Message queued", "تمت إضافة الرسالة لقائمة الانتظار"),
            L("Undo", "تراجع"), () => CancelOutbox(id), later ? 9 : Math.Max(2, seconds));
        QueueSync();
    }
}

internal sealed partial class ComposeWindow : Window, IDraftWindow
{
    readonly MainWindow main;
    readonly Vault db;
    Preferences prefs => main.prefs;
    readonly Composition data;
    readonly List<Identity> identities = [];
    internal long DraftId
    {
        get; private set;
    }
    internal RichTextBox editor = null!;
    internal TextBox to = null!, cc = null!, bcc = null!, subject = null!;
    ComboBox from = null!;
    WrapPanel files = null!;
    TextBlock status = null!;
    CheckBox readReceipt = null!, deliveryReceipt = null!;
    readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer checkpoint = new() { Interval = TimeSpan.FromSeconds(25) };
    readonly Popup suggest = new() { AllowsTransparency = true, Placement = PlacementMode.Bottom, StaysOpen = false, PopupAnimation = PopupAnimation.Fade };
    bool dirty, initializing = true, finished;
    long lastWrite;
    string previousSignature = "";
    internal ComposeWindow(MainWindow parent, Composition draft, long id)
    {
        main = parent;
        db = parent.vault;
        data = draft;
        DraftId = id;
        StyleWindow(this, draft.Subject.Length > 0 ? draft.Subject : NewMailText, parent);
        ShowInTaskbar = true;
        Width = Math.Min(920, SystemParameters.WorkArea.Width - 38);
        Height = Math.Min(770, SystemParameters.WorkArea.Height - 40);
        MinWidth = 640;
        MinHeight = 490;
        AllowDrop = true;
        var grid = Rows(-1, -1, -1, -1, -2, -1);
        grid.Background = B("Canvas");
        var top = Cols(-1, -1, -1, -2, -1);
        var send = Btn(L("Send", "إرسال"), () => Queue(null), SendIcon, true).Hint(L("Send (Ctrl+Enter)", "إرسال (Ctrl+Enter)"));
        send.Pos(top);
        Button schedule = null!;
        schedule = IB(Down, L("Schedule send", "جدولة الإرسال"), () => PopupMenu(schedule,
            Item(L("Schedule send", "جدولة الإرسال"), Schedule, ClockIcon), Item(L("Save draft", "حفظ المسودة"), SaveNow, "\uE74E")), 12, 28);
        schedule.Background = B("Brand");
        schedule.Foreground = Brushes.White;
        schedule.Space(1, 0, 12, 0).Pos(top, 1);
        var commands = H();
        commands.Children.Add(Btn(L("Attach", "إرفاق"), () => PickFiles(false), Attach).Hint(L("Attach files", "إرفاق ملفات")));
        commands.Children.Add(Dropdown(L("Signature", "التوقيع"), "\uE70F", Signatures));
        commands.Children.Add(Dropdown(L("Templates", "القوالب"), "\uE8A5", Templates));
        commands.Pos(top, 2);
        H(IB("\uE74E", L("Save draft", "حفظ المسودة"), SaveNow), IB(TrashIcon, L("Discard", "تجاهل"), Discard, 16, 34, "Danger")).Pos(top, 4);
        Card(top, 7, 6).Space(10, 10, 10, 7).Pos(grid);
        var info = V();
        from = Choice([]).Named(L("From", "من"));
        from.MinWidth = 200;
        from.MaxWidth = 410;
        from.HorizontalAlignment = HorizontalAlignment.Left;
        RefreshIdentities();
        from.SelectionChanged += (_, _) => { if (!initializing) { SetIdentity(); ChangeSignature(); Changed(); } };
        var sender = Cols(67, -2, -1);
        Txt(L("From", "من"), 14, "Muted").Space(9, 0, 0, 0).Pos(sender);
        from.Pos(sender, 1);
        Btn(AddAccountText, () => { main.AddSendingAccount(); RefreshIdentities(); }, Plus, false, "AccentText").Pos(sender, 2);
        info.Children.Add(sender.Space(0, 1, 0, 4));
        to = Box(draft.To, ltr: true);
        cc = Box(draft.Cc, ltr: true);
        bcc = Box(draft.Bcc, ltr: true);
        subject = Box(draft.Subject);
        var ccRow = Recipient(cc, L("Cc", "نسخة"));
        var bccRow = Recipient(bcc, L("Bcc", "مخفية"));
        ccRow.ShowIf(draft.Cc.Length > 0);
        bccRow.ShowIf(draft.Bcc.Length > 0);
        var recipients = Recipient(to, L("To", "إلى"));
        void Toggle(FrameworkElement row, TextBox input)
        {
            if (row.Visibility == Visibility.Visible && input.Text.Length == 0)
                row.Visibility = Visibility.Collapsed;
            else
            {
                row.Visibility = Visibility.Visible;
                input.Focus();
            }
        }
        H(Btn("Cc", () => Toggle(ccRow, cc)), Btn("Bcc", () => Toggle(bccRow, bcc))).Pos(recipients, 2);
        info.Children.Add(recipients);
        info.Children.Add(ccRow);
        info.Children.Add(bccRow);
        info.Children.Add(Line().Space(3, 5, 3, 0));
        var subj = Cols(-2);
        subject.MaxLength = 1500;
        subject.FontSize = 16;
        subject.Padding = new Thickness(8, 6, 3, 5);
        subject.BorderThickness = new Thickness(0);
        var hint = Txt(L("Add a subject", "إضافة موضوع"), 15, "Muted").Space(9, 0, 0, 0).Pos(subj);
        hint.IsHitTestVisible = false;
        hint.ShowIf(draft.Subject.Length == 0);
        subject.Background = Brushes.Transparent;
        subject.Named(L("Subject", "الموضوع")).Pos(subj);
        subject.TextChanged += (_, _) => { hint.ShowIf(subject.Text.Length == 0); Title = subject.Text.Length == 0 ? NewMailText : subject.Text; Changed(); };
        info.Children.Add(subj);
        Card(info, 6, 9).Space(10, 0, 10, 5).Pos(grid, 0, 1);
        var body = SafeContent.Parse(data.Html, data.Plain);
        editor = new RichTextBox(RichMail.Render(this, body, data.Files, prefs.ComposeFont, prefs.ComposeSize * 96 / 72d, true))
        {
            Padding = new Thickness(16, 12, 16, 14),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Background = B("Surface"),
            Foreground = B("Text"),
            AllowDrop = false,
            UndoLimit = 100,
            AcceptsTab = true,
            IsDocumentEnabled = true
        }.Named(L("Message body", "نص الرسالة"));
        editor.TextChanged += (_, _) => Changed();
        DataObject.AddPastingHandler(editor, (_, e) =>
        {
            if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
            {
                e.CancelCommand();
                return;
            }
            e.FormatToApply = DataFormats.UnicodeText;
        });
        var formatting = FormatBar();
        Card(formatting, 6, 4).Space(10, 0, 10, 4).Pos(grid, 0, 2);
        files = new WrapPanel().Space(8, 0, 8, 0);
        var scroll = Scroll(files);
        scroll.MaxHeight = 78;
        scroll.Pos(grid, 0, 3);
        RenderFiles();
        Card(editor, 6, 1).Space(10, 1, 10, 3).Pos(grid, 0, 4);
        var bottom = Cols(-1, -1, -2);
        readReceipt = Tick(L("Read receipt", "إيصال قراءة"), data.ReadReceipt, _ => Changed()).Space(0, 0, 15, 0).Pos(bottom);
        deliveryReceipt = Tick(L("Delivery receipt", "إيصال تسليم"), data.DeliveryReceipt, _ => Changed()).Pos(bottom, 1);
        status = Txt("", 12, "Muted").Pos(bottom, 2);
        status.HorizontalAlignment = HorizontalAlignment.Right;
        bottom.Space(15, 3, 15, 6).Pos(grid, 0, 5);
        Content = grid;
        PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop, false) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        PreviewDrop += (_, e) => { e.Handled = true; ReceiveDrop(e.Data); };
        PreviewKeyDown += (_, e) =>
        {
            if (prefs.Shortcuts && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter)
            {
                e.Handled = true;
                Queue(null);
            }
            if (prefs.Shortcuts && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
            {
                e.Handled = true;
                SaveNow();
            }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (suggest.IsOpen)
                    suggest.IsOpen = false;
                else
                    Close();
            }
        };
        autosave.Tick += (_, _) => { autosave.Stop(); TrySave(); };
        checkpoint.Tick += (_, _) => { if (dirty && Now - lastWrite >= 20) TrySave(); };
        Closing += ClosingCompose;
        Closed += (_, _) => { autosave.Stop(); checkpoint.Stop(); suggest.IsOpen = false; };
        if (id == 0 && draft.Html.Length == 0)
            ChangeSignature();
        initializing = false;
        Loaded += (_, _) =>
        {
            checkpoint.Start();
            // An off-screen test composition must never request keyboard input.
            if (main.TestMode && !ShowActivated) return;
            if (to.Text.Length == 0)
                to.Focus();
            else
            {
                editor.Focus();
                editor.CaretPosition = editor.Document.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
            }
        };
    }
    internal void ReceiveDrop(IDataObject dropped)
    {
        if (dropped.GetDataPresent(DataFormats.FileDrop, false) &&
            dropped.GetData(DataFormats.FileDrop, false) is string[] { Length: > 0 } paths)
            AddFiles(paths, false);
    }
    void RefreshIdentities()
    {
        bool was = initializing;
        initializing = true;
        identities.Clear();
        foreach (var a in main.accounts)
        foreach (var address in a.Aliases.Prepend(a.Address))
            identities.Add(new(a.Id, address, a.Display));
        int idx = identities.FindIndex(i => i.Account == data.Account && i.Address.Equals(data.From, StringComparison.OrdinalIgnoreCase));
        if (identities.Count == 0)
            identities.Add(new(Ids.Local, L("Local draft", "مسودة محلية"), ""));
        else if (idx < 0 && (DraftId != 0 || data.From.Length != 0))
        {
            // Do not silently assign another identity when an account or alias has disappeared.
            identities.Insert(0, new(Ids.Local, L("Choose a sending address", "اختر عنوان إرسال"), ""));
            idx = 0;
        }
        else if (idx < 0)
            idx = identities.FindIndex(i => i.Account == prefs.DefaultAccount);
        from.ItemsSource = identities.Select(x => x.Address).ToList();
        from.SelectedIndex = Math.Max(0, idx);
        SetIdentity();
        initializing = was;
    }
    void SetIdentity()
    {
        if (from.SelectedIndex < 0)
            return;
        var identity = identities[from.SelectedIndex];
        data.Account = identity.Account;
        data.From = identity.Account == Ids.Local ? "" : identity.Address;
    }
    Grid Recipient(TextBox input, string label)
    {
        var g = Cols(67, -2, -1);
        var b = Outline(label, () => PickRecipient(input));
        b.Margin = new Thickness(1, 2, 5, 2);
        b.Pos(g);
        input.BorderThickness = new Thickness(0, 0, 0, 1);
        input.BorderBrush = B("Stroke");
        input.Named(label);
        input.TextChanged += (_, _) => { Changed(); if (!initializing && input.IsKeyboardFocusWithin && prefs.SuggestMail) SuggestRecipients(input); };
        input.LostKeyboardFocus += (_, _) => Dispatcher.InvokeAsync(() => { if (!suggest.IsKeyboardFocusWithin) suggest.IsOpen = false; }, DispatcherPriority.Background);
        input.Pos(g, 1);
        return g;
    }
    static string ContactText(Person person) => person.Group ? string.Join(", ", person.Members) : new MailboxAddress(person.Name, person.Email).ToString();
    void PickRecipient(TextBox box)
    {
        var people = db.All<Person>("person").OrderBy(p => p.Name).ToList();
        if (people.Count == 0)
        {
            Dialogs.Info(this, PeopleText, L("Add contacts in People, or type an email address directly.", "أضف جهات اتصال في الأشخاص أو اكتب عنوان بريد مباشرة."));
            return;
        }
        var s = new Sheet(this, PeopleText, 490, L("Add", "إضافة"));
        var list = new ListBox { ItemsSource = people, MaxHeight = 320, SelectionMode = SelectionMode.Multiple };
        s.Add(list);
        if (s.ShowDialog() == true)
        {
            var addresses = list.SelectedItems.Cast<Person>().Select(ContactText);
            box.Text = string.Join(", ", addresses.Prepend(box.Text.Trim().TrimEnd(',', ';')).Where(x => x.Length > 0));
        }
    }
    void SuggestRecipients(TextBox input)
    {
        var start = Math.Max(input.Text.LastIndexOf(';'), input.Text.LastIndexOf(',')) + 1;
        string text = input.Text[start..].Trim();
        if (text.Length < 2 || text.Length > 180)
        {
            suggest.IsOpen = false;
            return;
        }
        var choices = db.All<Person>("person").Where(p => p.ToString().Contains(text, StringComparison.CurrentCultureIgnoreCase)).Take(6)
            .Select(p => (Label: p.ToString(), Address: ContactText(p))).ToList();
        foreach (var addr in db.Addresses(text, 4).Where(ProviderOptions.AddressValid))
            choices.Add((addr, addr));
        if (choices.Count == 0)
        {
            suggest.IsOpen = false;
            return;
        }
        var items = V();
        foreach (var entry in choices.DistinctBy(c => c.Address).Take(8))
        {
            var option = Btn(entry.Label, () =>
            {
                input.Text = input.Text[..start] + (start > 0 ? " " : "") + entry.Address + ", ";
                input.Focus();
                input.CaretIndex = input.Text.Length;
                suggest.IsOpen = false;
            }, "\uE77B");
            option.HorizontalContentAlignment = HorizontalAlignment.Left;
            items.Children.Add(option);
        }
        suggest.PlacementTarget = input;
        var panel = Card(items, 6, 5);
        panel.Width = Math.Min(480, Math.Max(265, input.ActualWidth));
        panel.FlowDirection = Direction;
        TextElement.SetForeground(panel, B("Text"));
        suggest.Child = panel;
        suggest.IsOpen = true;
    }
    void Changed()
    {
        if (initializing || finished)
            return;
        dirty = true;
        status.Text = L("Editing", "قيد التحرير");
        autosave.Stop();
        autosave.Start();
    }
    internal void Collect()
    {
        SetIdentity();
        data.To = to.Text.Trim();
        data.Cc = cc.Text.Trim();
        data.Bcc = bcc.Text.Trim();
        data.Subject = subject.Text;
        data.ReadReceipt = readReceipt.IsChecked == true;
        data.DeliveryReceipt = deliveryReceipt.IsChecked == true;
        data.Plain = RichMail.Text(editor.Document);
        data.Html = RichMail.Html(editor.Document);
        data.Files.RemoveAll(f => f.Inline && !data.Html.Contains("cid:" + f.ContentId, StringComparison.Ordinal));
    }
    public void Persist()
    {
        if (!dirty || finished)
            return;
        Collect();
        DraftId = MailCodec.SaveDraft(db, data, DraftId);
        dirty = false;
        lastWrite = Now;
        status.Text = L("Saved at ", "تم الحفظ في ") + DateTime.Now.ToString("t");
        main.DraftChanged();
    }
    void TrySave()
    {
        try
        {
            Persist();
        }
        catch (Exception ex) { status.Text = Problems.Describe(ex); }
    }
    void SaveNow()
    {
        dirty = true;
        Dialogs.Guard(this, Persist);
    }
    void ClosingCompose(object? sender, CancelEventArgs e)
    {
        try
        {
            Persist();
        }
        catch (Exception ex) { e.Cancel = true; Dialogs.Info(this, L("Draft could not be saved", "تعذر حفظ المسودة"), Problems.Describe(ex)); }
    }
    void Discard()
    {
        if ((dirty || DraftId != 0) && !Dialogs.Confirm(this, L("Discard draft?", "هل تريد تجاهل المسودة؟"),
            L("This draft will move to Deleted Items.", "سيتم نقل المسودة إلى العناصر المحذوفة."), L("Discard", "تجاهل")))
            return;
        if (DraftId != 0)
            db.Modify(DraftId, Change.Move, Folders.Trash, false);
        finished = true;
        main.DraftChanged();
        Close();
    }
    void Schedule()
    {
        var time = Dialogs.PickTime(this, L("Schedule send", "جدولة الإرسال"), DateTimeOffset.Now.AddHours(1));
        if (time != null)
            Queue(time.Value);
    }
    internal void Queue(DateTimeOffset? time)
    {
        if (finished)
            return;
        Dialogs.Guard(this, () =>
        {
            Collect();
            var a = main.accounts.FirstOrDefault(x => x.Id == data.Account);
            if (a == null || !a.Enabled)
                throw new UserProblem(L("Add or enable a sending account first. Your draft can be saved offline.", "أضف حساب إرسال أو فعّله أولاً. يمكنك حفظ المسودة دون اتصال."));
            using var check = MailCodec.Build(data, a);
            if (a.Provider == Provider.Microsoft)
            {
                using var envelope = MailCodec.Build(data with
                {
                    Files = []
                }, a);
                if (MailCodec.Bytes(envelope).Length > 3 * 1024 * 1024)
                    throw new UserProblem(L("The message text exceeds the Microsoft limit.", "يتجاوز نص الرسالة حد Microsoft."));
            }
            if (string.IsNullOrWhiteSpace(data.Subject) && !Dialogs.Confirm(this, L("Send without a subject?", "إرسال بلا موضوع؟"), data.To, L("Send", "إرسال")))
                return;
            if ((prefs.ConfirmSend || time.HasValue) && !Dialogs.Confirm(this, time.HasValue ? L("Schedule message", "جدولة الرسالة") : L("Send message?", "هل تريد إرسال الرسالة؟"),
                string.Join("\n", new[] { data.From, data.To, data.Cc, data.Bcc, data.Subject }.Where(x => x.Length > 0)) +
                (time.HasValue ? "\n\n" + time.Value.LocalDateTime.ToString("f") + "\n" + L("Leave LockedIn running for scheduled delivery.", "اترك التطبيق قيد التشغيل للإرسال المجدول.") : "")))
                return;
            var due = time?.ToUnixTimeSeconds() ?? Now + prefs.UndoSeconds;
            DraftId = MailCodec.SaveDraft(db, data, DraftId, due);
            finished = true;
            Close();
            main.Queued(DraftId, due);
        });
    }
}
