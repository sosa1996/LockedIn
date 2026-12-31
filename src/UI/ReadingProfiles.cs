using MimeKit;

namespace LockedIn;

public sealed partial class MainWindow
{
    Border? currentProfile;
    internal ModifierKeys SimulatedModifiers { get; set; }
    ModifierKeys ReaderModifiers => TestMode ? SimulatedModifiers : Keyboard.Modifiers;
    internal sealed record ProfileAddress(string Name, string Email)
    {
        internal static ProfileAddress? Sender(Letter row, string from)
        {
            if (ProviderOptions.AddressValid(row.Address)) return new(row.Sender, row.Address);
            return row.Address.Length == 0 ? Parse(from) : null;
        }

        static ProfileAddress? Parse(string value) =>
            MailboxAddress.TryParse(value, out var box) && ProviderOptions.AddressValid(box.Address)
                ? new(Clean(box.Name, 160), box.Address) : null;

        // The visual line contains both names and addresses. Split at real
        // address boundaries only, then let MimeKit parse the selected part.
        // Never search by display name or substitute a Reply-To address.
        internal static ProfileAddress? At(string value, int index)
        {
            if ((uint)index >= value.Length) return null;
            int start = 0, comments = 0;
            bool quoted = false, bracket = false;
            for (int i = 0; i <= value.Length; i++)
            {
                char c = i == value.Length ? '\0' : value[i];
                if (c == '\\' && (quoted || comments > 0)) { i++; continue; }
                if (c == '"' && comments == 0) quoted = !quoted;
                if (quoted) continue;
                if (c == '(') comments++;
                if (c == ')' && comments > 0) comments--;
                if (comments > 0) continue;
                if (c == '<') bracket = true;
                if (c == '>') bracket = false;
                if (bracket || c is not (',' or ';' or ':' or '\0')) continue;
                if (index < i)
                {
                    if (c == ':' || c == '\0' && value.Length >= 4000) return null;
                    while (start < i && char.IsWhiteSpace(value[start])) start++;
                    int end = i;
                    while (end > start && char.IsWhiteSpace(value[end - 1])) end--;
                    return index < start || index >= end ? null : Parse(value[start..end]);
                }
                if (index == i) return null;
                start = i + 1;
            }
            return null;
        }
    }

    internal sealed class AddressField : TextBox
    {
        Point? down;
        internal void Listen(Action cancel, Action<int> clicked)
        {
            OnCancel = cancel;
            OnClicked = clicked;
            AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) =>
                BeginClick(e.GetPosition(this), e.ChangedButton == MouseButton.Left && e.ClickCount == 1 &&
                    Keyboard.Modifiers == ModifierKeys.None)), true);
            AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler((_, e) => MoveClick(e.GetPosition(this))), true);
            AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, e) =>
                EndClick(e.GetPosition(this), e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.None)), true);
        }
        Action? OnCancel;
        Action<int>? OnClicked;
        internal void BeginClick(Point position, bool single)
        {
            OnCancel?.Invoke();
            down = single ? position : null;
        }
        internal void MoveClick(Point position)
        {
            if (down is { } from && !ClickStayed(from, position)) down = null;
        }
        internal void EndClick(Point position, bool single)
        {
            var origin = down;
            down = null;
            if (origin is not { } from || !single || SelectionLength != 0 || !ClickStayed(from, position)) return;
            int index = GetCharacterIndexFromPoint(from, false);
            if (index >= 0) OnClicked?.Invoke(index);
        }
    }

    // An in-reader overlay keeps the card within the message window, even
    // with multiple monitors, zoomed text and right-to-left layouts.
    sealed partial class ReaderProfiles(MainWindow app, Window owner, Grid host, Letter message, bool mismatch)
    {
        Canvas? layer;
        Border? card;
        DispatcherTimer? pending;
        bool watching;
        FrameworkElement? anchor;
        static string OpenLabel => L("Open contact card", "فتح بطاقة جهة الاتصال");

        internal Button Avatar(Border image, ProfileAddress address)
        {
            var button = new Button
            {
                Content = image, Padding = default, BorderThickness = default, Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Name = "ReaderAvatar"
            }.Named(OpenLabel).Hint(OpenLabel + " · " + address.Email);
            button.Click += (_, _) => Open(button, new Point(0, button.ActualHeight), address, true);
            return button;
        }

        internal TextBox Bind(AddressField field, ProfileAddress? sender, bool recipients = false)
        {
            if (!recipients && sender == null) return field;
            field.Hint(L("Click or press Enter for a contact card. Drag to copy text.",
                "انقر أو اضغط Enter لعرض بطاقة جهة الاتصال. اسحب لتحديد النص ونسخه."));
            ProfileAddress? Resolve(int index) => recipients ? ProfileAddress.At(field.Text, index) : sender;
            field.Listen(() => Close(), index =>
            {
                if (Resolve(index) is not { } address) return;
                // Don't steal a second click from native word/address selection.
                Watch();
                pending = new DispatcherTimer(DispatcherPriority.Input)
                    { Interval = TimeSpan.FromMilliseconds(Forms.SystemInformation.DoubleClickTime) };
                pending.Tick += (_, _) =>
                {
                    Close();
                    if (field.SelectionLength == 0) OpenAt(index, address);
                };
                pending.Start();
            });
            field.LostKeyboardFocus += (_, _) => { if (pending != null) Close(); };
            void OpenAt(int index, ProfileAddress address)
            {
                var rect = field.GetRectFromCharacterIndex(index);
                // WPF can briefly invalidate the character rectangle while
                // wrapping a recipient line. The matched address is still valid.
                Open(field, rect.IsEmpty ? new Point(0, field.ActualHeight) : rect.BottomLeft, address, !recipients);
            }
            field.PreviewKeyDown += (_, e) =>
            {
                Close();
                if (e.Key != Key.Enter || app.ReaderModifiers != ModifierKeys.None || field.Text.Length == 0) return;
                int index = Math.Min(field.CaretIndex, field.Text.Length - 1);
                if (Resolve(index) is not { } address) return;
                e.Handled = true;
                OpenAt(index, address);
            };
            return field;
        }

        void Watch()
        {
            if (watching) return;
            watching = true;
            owner.PreviewMouseDown += Outside;
            owner.PreviewKeyDown += Keys;
            owner.Deactivated += Deactivated;
            host.Unloaded += Unloaded;
            host.SizeChanged += Resized;
        }

        void Outside(object sender, MouseButtonEventArgs e)
        {
            if (card?.IsMouseOver != true) Close();
        }
        void Keys(object sender, KeyEventArgs e)
        {
            if (pending != null) { Close(); return; }
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close(true);
        }
        void Deactivated(object? sender, EventArgs e)
        {
            if (!app.TestMode || !app.SimulatedReadingFocus) Close();
        }
        void Unloaded(object sender, RoutedEventArgs e) => Close();
        void Resized(object sender, SizeChangedEventArgs e) => Close();

        internal void Close(bool restore = false)
        {
            pending?.Stop();
            pending = null;
            if (watching)
            {
                watching = false;
                owner.PreviewMouseDown -= Outside;
                owner.PreviewKeyDown -= Keys;
                owner.Deactivated -= Deactivated;
                host.Unloaded -= Unloaded;
                host.SizeChanged -= Resized;
            }
            if (app.currentProfile == card) app.currentProfile = null;
            if (layer != null) host.Children.Remove(layer);
            layer = null;
            card = null;
            if (restore && owner.IsActive && anchor?.IsLoaded == true) anchor.Focus();
            anchor = null;
        }

        void Open(FrameworkElement target, Point point, ProfileAddress address, bool sender)
        {
            Close();
            if (app.closing || !host.IsLoaded || !target.IsLoaded || !target.IsHitTestVisible ||
                host.ActualWidth < 100 || host.ActualHeight < 120 || !ProviderOptions.AddressValid(address.Email)) return;
            Dialogs.Guard(owner, () =>
            {
                var saved = app.vault.ContactFor(address.Email);
                var recent = app.vault.SenderHistory(message, address.Email, 4);
                double width = Math.Min(recent.Count == 0 ? 390 : 780, host.ActualWidth - 16);
                var panel = BuildCard(address, saved, sender && mismatch, recent, width, out var first);
                var pos = target.TranslatePoint(point, host);
                // Measure with the same text direction as the attached card.
                // Keep the sender and subject visible when there's room below.
                panel.FlowDirection = host.FlowDirection;
                double available = host.ActualHeight - pos.Y - 15;
                double height = Math.Min(600, available >= 370 ? available : host.ActualHeight - 16);
                panel.Width = width;
                panel.MaxHeight = height;
                panel.Measure(new Size(width, height));
                Canvas.SetLeft(panel, Math.Clamp(pos.X - 12, 8, host.ActualWidth - width - 8));
                void Fit(double h) => Canvas.SetTop(panel, Math.Clamp(pos.Y + 7, 8, Math.Max(8, host.ActualHeight - h - 8)));
                Fit(panel.DesiredSize.Height);
                panel.SizeChanged += (_, e) => Fit(e.NewSize.Height);
                layer = new Canvas { ClipToBounds = true };
                layer.Children.Add(panel);
                Grid.SetRowSpan(layer, host.RowDefinitions.Count);
                host.Children.Add(layer);
                app.currentProfile = card = panel;
                anchor = target;
                Watch();
                if (owner.IsActive) first.Focus();
            });
        }

        Border BuildCard(ProfileAddress address, Person? saved, bool caution, List<Vault.HistoryEntry> recent, double width, out Button first)
        {
            var own = app.accounts.FirstOrDefault(a => address.Email.Equals(a.Address, StringComparison.OrdinalIgnoreCase));
            var name = saved?.Name ?? (address.Name.Contains('@') ? "" : address.Name);
            var person = saved ?? new Person { Name = name.Length == 0 ? address.Email : name, Email = address.Email };
            var label = own != null ? L("Your account", "حسابك") :
                saved != null ? L("Saved contact", "جهة اتصال محفوظة") : L("From this message", "من هذه الرسالة");
            var title = Cols(68, -2, 32);
            AvatarView(person.Name, 56).Pos(title);
            var heading = Txt(person.Name, 20, "Text", true).Hint(person.Name);
            V(heading, Txt(label, 12, "Muted").Space(0, 2, 0, 0)).Pos(title, 1).VerticalAlignment = VerticalAlignment.Center;
            IB(Cross, CloseText, () => Close(true), 13, 30).Pos(title, 2).VerticalAlignment = VerticalAlignment.Top;
            var content = V(Txt(L("Contact information", "معلومات جهة الاتصال"), 15, "Text", true).Space(0, 12, 0, 4));
            var line = Cols(-2, 34);
            var email = app.AddressLine("ProfileEmail", L("Email address", "عنوان البريد الإلكتروني"), address.Email, 14);
            email.Pos(line);
            Button copy = null!;
            copy = IB("\uE8C8", L("Copy email address", "نسخ عنوان البريد الإلكتروني"), () => Dialogs.Guard(owner, () =>
            {
                email.SelectAll();
                email.Copy();
                copy.Content = Icon(CheckMark, 16, "Success");
                copy.Hint(L("Copied", "تم النسخ"));
            }), 15, 32);
            copy.Name = "CopyProfileEmail";
            copy.Pos(line, 1);
            content.Children.Add(line);
            if (saved?.Organization is { Length: > 0 } organization)
                content.Children.Add(Txt(organization, 14, "Text", false, true).Space(0, 4, 0, 0));
            if (saved?.Phone is { Length: > 0 } phone)
            {
                var number = app.AddressLine("ProfilePhone", L("Phone", "الهاتف"), phone, 14);
                number.FlowDirection = FlowDirection.LeftToRight;
                content.Children.Add(number.Space(0, 6, 0, 0));
            }
            if (caution) content.Children.Add(Txt(L("The reply address or displayed identity may differ. Check the address above.",
                "قد يختلف عنوان الرد أو الاسم المعروض. تحقق من العنوان أعلاه."), 13, "Danger", false, true).Space(0, 8, 0, 0));
            var actions = new WrapPanel();
            first = Btn(NewMailText, () =>
            {
                Close();
                Dialogs.Guard(owner, () =>
                {
                    var source = app.accounts.FirstOrDefault(a => a.Id == message.Account) ?? app.CurrentAccount;
                    app.Compose(new Composition { Account = source?.Id ?? Ids.Local, From = source?.Address ?? "",
                        To = new MailboxAddress(name, address.Email).ToString() });
                });
            }, Edit, true).Space(0, 4, 8, 0);
            first.Name = "ComposeProfile";
            actions.Children.Add(first);
            var edit = Outline(saved == null ? L("Add to contacts", "إضافة إلى جهات الاتصال") : L("Edit contact", "تحرير جهة الاتصال"),
                () => { Close(); app.EditPerson(person, false, saved == null); }, saved == null ? Plus : PeopleIcon);
            edit.Name = "EditProfile";
            actions.Children.Add(edit.Space(0, 4, 0, 0));
            content.Children.Add(actions.Space(0, 10, 0, 0));
            var panel = Card(History(title, content, address with { Name = person.Name }, recent, width), 12, 18).Named(L("Contact card", "بطاقة جهة الاتصال"));
            panel.Background = Solid(Dark ? "#2C313B" : "#FFFFFF");
            panel.Name = "ReaderContactCard";
            panel.SetResourceReference(Border.BorderBrushProperty, "Border");
            KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Cycle);
            return panel;
        }
    }

    internal static bool ClickStayed(Point start, Point end) =>
        Math.Abs(start.X - end.X) < SystemParameters.MinimumHorizontalDragDistance &&
        Math.Abs(start.Y - end.Y) < SystemParameters.MinimumVerticalDragDistance;
}
