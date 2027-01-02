using Microsoft.Win32;
using MimeKit;

namespace LockedIn;

public sealed partial class MainWindow
{
    Task<ParsedMail> ParseItem(Letter m, bool includeFiles = false, CancellationToken cancellation = default)
    {
        return Task.Run(() =>
        {
            cancellation.ThrowIfCancellationRequested();
            var (draft, message) = vault.ReaderBody(m.Id);
            cancellation.ThrowIfCancellationRequested();
            if (draft is { } d)
            {
                var body = SafeContent.Parse(d.Html, d.Plain);
                return new ParsedMail(m, body, d.From, d.To, d.Cc, d.From, d.References, d.Files, d.CalendarData, "", false, false);
            }
            var bytes = message.Unpack() ?? throw new UserProblem(L("This message is no longer in the cache.", "لم تعد الرسالة موجودة في ذاكرة التخزين المؤقت."));
            cancellation.ThrowIfCancellationRequested();
            var parsed = MailCodec.Parse(bytes, forReader: !includeFiles);
            bool different = !parsed.Summary.Address.Equals(m.Address, StringComparison.OrdinalIgnoreCase);
            return parsed with
            {
                Summary = m,
                SenderMismatch = parsed.SenderMismatch || different,
                Authentication = different ? null : parsed.Authentication
            };
        }, lifetime.Token);
    }
    byte[] Original(Letter m)
    {
        if (vault.Raw(m.Id) is { } bytes)
            return bytes;
        var d = vault.Draft(m.Id) ?? throw new FileNotFoundException();
        using var mime = MailCodec.Build(d, accounts.FirstOrDefault(a => a.Id == d.Account), false);
        return MailCodec.Bytes(mime);
    }
    partial void ShowReader(Letter m, int generation)
    {
        reading = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        readerHost.IsHitTestVisible = false;
        CurrentReading = ReadAsync(m, generation, reading.Token);
    }
    async Task ReadAsync(Letter m, int generation, CancellationToken ct)
    {
        try
        {
            // Coalesce keyboard/drag selection in the current dispatch cycle.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Input);
            if (ct.IsCancellationRequested) return;
            var parsed = await ParseItem(m, cancellation: ct);
            if (closing || generation != readerGeneration || page != Page.Mail)
                return;
            var body = Reader(this, parsed, false);
            readerHost.Child = body;
            AnimateReading(body);
            displayedId = m.Id;
            ScheduleSeen();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!closing && generation == readerGeneration)
                readerHost.Child = Card(V(Txt(Problems.Describe(ex), 15, "Danger", false, true),
                Btn(L("View original", "عرض الأصل"), () => Source(m, false), "\uE943")), 8, 22);
        }
        finally
        {
            if (generation == readerGeneration) readerHost.IsHitTestVisible = true;
        }
    }
    partial void PopOut(Letter m)
    {
        _ = Dialogs.GuardAsync(this, async () =>
        {
            var parsed = await ParseItem(m);
            var w = new Window { Width = Math.Min(900, SystemParameters.WorkArea.Width - 44), Height = Math.Min(780, SystemParameters.WorkArea.Height - 48), MinWidth = 450, MinHeight = 350 };
            StyleWindow(w, m.Line2, this);
            w.ShowInTaskbar = true;
            w.Content = Reader(w, parsed, true).Space(10, 10, 10, 10);
            TrackPopOut(w, m);
            ShowChild(w);
        });
    }
    void ShowChild(Window child)
    {
        if (TestMode)
        {
            child.ShowActivated = child.ShowInTaskbar = false;
            child.WindowStartupLocation = WindowStartupLocation.Manual;
            child.Left = child.Top = -20000;
        }
        child.Show();
    }
    // Keep the native selection surface in both the pane and pop-out.
    AddressField AddressLine(string name, string label, string text, int size, bool bold = false, bool multiple = false)
    {
        var field = new AddressField
        {
            Name = name, Text = text, Template = (ControlTemplate)FindResource("ReaderAddress"),
            IsReadOnly = true, IsUndoEnabled = false, AllowDrop = false, IsReadOnlyCaretVisible = false,
            MinHeight = 0, Padding = new Thickness(), BorderThickness = new Thickness(),
            FontFamily = UiFont, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = B(bold ? "Text" : "Muted"), Background = Brushes.Transparent,
            FlowDirection = text.Contains('@') ? FlowDirection.LeftToRight : RichMail.TextDirection(text),
            TextAlignment = Direction == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left,
            TextWrapping = multiple ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxLines = multiple ? 3 : 1,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.IBeam
        }.Named(label);
        field.Hint(text);
        field.PreviewMouseDoubleClick += (_, e) =>
        {
            int index = field.GetCharacterIndexFromPoint(e.GetPosition(field), false);
            if (index < 0 || !SelectAddress(field, index)) return;
            field.Focus();
            e.Handled = true;
        };
        return field;
    }
    internal static bool SelectAddress(TextBox field, int index)
    {
        var text = field.Text;
        static bool Stop(char c) => char.IsWhiteSpace(c) || c is '<' or '>' or '"' or ',' or ';' or '(' or ')';
        if ((uint)index >= text.Length || Stop(text[index])) return false;
        int first = index, end = index + 1;
        while (first > 0 && !Stop(text[first - 1])) --first;
        while (end < text.Length && !Stop(text[end])) ++end;
        if (!text.AsSpan(first, end - first).Contains('@')) return false;
        field.Select(first, end - first);
        return true;
    }
    // One set of large hit targets. Draw the arrows at device independent
    // sizes so their shapes don't depend on a particular Windows icon font.
    static readonly Geometry[] ResponseIcons =
    [
        ArrowPath("M9,5 L3,11 L9,17 M3,11 H12 C17,11 20,14 21,20"),
        ArrowPath("M8,5 L2,11 L8,17 M14,5 L8,11 L14,17 M8,11 H14 C19,11 21,14 22,20"),
        ArrowPath("M15,5 L21,11 L15,17 M21,11 H12 C7,11 4,14 3,20")
    ];
    static Geometry ArrowPath(string commands)
    {
        var shape = Geometry.Parse(commands);
        shape.Freeze();
        return shape;
    }
    static Button ResponseArrow(int mode, string title, string keys, Action respond)
    {
        var path = new System.Windows.Shapes.Path
        {
            Width = 24, Height = 24, Data = ResponseIcons[mode - 1], Stretch = Stretch.None,
            Stroke = Solid(mode == 3 ? Dark ? "#65BDFF" : "#0067AE" : Dark ? "#D898F5" : "#893BA1"),
            StrokeThickness = 1.9, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        var control = new Button
        {
            Content = path, Width = 36, Height = 34, Padding = default,
            Name = mode switch { 1 => "SubjectReply", 2 => "SubjectReplyAll", _ => "SubjectForward" }
        }.Named(title).Hint($"{title}  ({keys})");
        System.Windows.Automation.AutomationProperties.SetAcceleratorKey(control, keys);
        control.Click += (_, _) => respond();
        return control;
    }

    internal Grid Reader(Window owner, ParsedMail data, bool popped)
    {
        var m = data.Summary;
        var grid = Rows(-1, -2);
        var title = Cols(-2, -1);
        var subject = Txt(m.Line2, 19, "Text", true, true).Space(6, 3, 10, 3).Pos(title);
        subject.MaxHeight = 80;
        subject.TextTrimming = TextTrimming.CharacterEllipsis;
        subject.Hint(m.Line2);
        var extras = H().Pos(title, 1);
        if (m.Pin)
            extras.Children.Add(Icon(PinIcon, 15, "AccentText").Space(2, 0, 8, 0));
        if (m.Flag)
            extras.Children.Add(Icon(FlagIcon, 15, "Danger").Space(2, 0, 8, 0));
        bool canReply = m.Folder is not (Folders.Drafts or Folders.Outbox);
        if (canReply)
        {
            extras.Children.Add(ResponseArrow(1, L("Reply", "رد"), "Ctrl+R", () => Respond(data, 1)));
            extras.Children.Add(ResponseArrow(2, L("Reply all", "رد على الكل"), "Ctrl+Shift+R", () => Respond(data, 2)));
            extras.Children.Add(ResponseArrow(3, L("Forward", "إعادة توجيه"), "Ctrl+F", () => Respond(data, 3)));
            if (!popped) extras.Children.Add(Line(true));
            if (popped) grid.PreviewKeyDown += (_, e) =>
            {
                if (e.Handled || !prefs.Shortcuts || currentProfile?.IsKeyboardFocusWithin == true ||
                    TextOwnsShortcut(Keyboard.FocusedElement, true, e.Key)) return;
                int mode = (ReaderModifiers, e.Key) switch
                {
                    (ModifierKeys.Control, Key.R) => 1,
                    (ModifierKeys.Control | ModifierKeys.Shift, Key.R) => 2,
                    (ModifierKeys.Control, Key.F) => 3,
                    _ => 0
                };
                if (mode == 0) return;
                e.Handled = true;
                Respond(data, mode);
            };
        }
        if (!popped)
            extras.Children.Add(IB("\uE8A7", L("Open in new window", "فتح في نافذة جديدة"), () => PopOut(m), 15));
        Card(title, 8, 10).Space(0, 0, 0, 7).Pos(grid);
        var contents = new DockPanel();
        var top = V().Space(17, 15, 16, 0);
        var header = Cols(44, -2, -1);
        var profiles = new ReaderProfiles(this, owner, grid, m, data.SenderMismatch);
        var avatar = AvatarView(m.Sender.Length > 0 ? m.Sender : m.Address, 38);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        var identity = ProfileAddress.Sender(m, data.From);
        if (identity == null) avatar.Pos(header);
        else profiles.Avatar(avatar, identity).Pos(header);
        var who = V().Space(6, 0, 3, 0).Pos(header, 1);
        bool named = m.Sender.Length > 0 && !m.Sender.Equals(m.Address, StringComparison.OrdinalIgnoreCase);
        if (named) who.Children.Add(profiles.Bind(AddressLine("ReaderSenderName", L("Sender", "المرسل"), m.Sender, 15, true), identity));
        if (m.Address.Length > 0 || !named)
            who.Children.Add(profiles.Bind(AddressLine("ReaderFrom", L("Sender address", "عنوان المرسل"),
                m.Address.Length > 0 ? m.Address : data.From, named ? 12 : 15, !named), identity));
        var tools = H().Pos(header, 2);
        tools.VerticalAlignment = VerticalAlignment.Top;
        bool editable = m.Folder == Folders.Drafts && m.Remote == "";
        Button more = null!;
        more = IB(More, L("More actions", "إجراءات إضافية"), () => PopupMenu(more,
            Item(L("Message details", "تفاصيل الرسالة"), () => Details(owner, data), "\uE946"),
            Item(L("Add sender to contacts", "إضافة المرسل إلى جهات الاتصال"), () => NewContact(m.Sender, m.Address), PeopleIcon, m.Address.Length > 0),
            Item(L("Message headers", "عناوين الرسالة"), () => Source(m, true), "\uE8A5"),
            Item(L("View original", "عرض الأصل"), () => Source(m, false), "\uE943"),
            Item(L("Save as EML", "حفظ بصيغة EML"), () => Export(m), "\uE74E"),
            Item(L("Print", "طباعة"), () => Print(m), "\uE749")), 17, 30);
        tools.Children.Add(more);
        top.Children.Add(header);
        void Recipients(string name, string label, string value, bool date)
        {
            var line = Cols(-1, -2, -1);
            Txt(label + ": ", 13, "Muted").Pos(line).VerticalAlignment = VerticalAlignment.Top;
            var addresses = profiles.Bind(AddressLine(name, label, value, 13, multiple: true), null, recipients: true).Pos(line, 1);
            if (date)
            {
                line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var stamp = Txt(m.Date.LocalDateTime.ToString("g"), 12, "Muted").Space(8, 0, 0, 0).Pos(line, 2);
                stamp.Name = "ReaderDate";
                stamp.VerticalAlignment = VerticalAlignment.Top;
                stamp.HorizontalAlignment = HorizontalAlignment.Right;
                line.SizeChanged += (_, e) =>
                {
                    if (!e.WidthChanged) return;
                    bool compact = e.NewSize.Width < 410;
                    Grid.SetColumnSpan(addresses, compact ? 2 : 1);
                    Grid.SetRow(stamp, compact ? 1 : 0);
                    Grid.SetColumn(stamp, compact ? 0 : 2);
                    Grid.SetColumnSpan(stamp, compact ? 3 : 1);
                    stamp.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(8, 0, 0, 0);
                };
            }
            top.Children.Add(line.Space(50, 4, 0, 6));
        }
        Recipients("ReaderTo", L("To", "إلى"), data.To, true);
        if (!string.IsNullOrWhiteSpace(data.Cc)) Recipients("ReaderCc", L("Cc", "نسخة"), data.Cc, false);
        if (m.Category.Length > 0)
            top.Children.Add(Txt(m.Category, 13, "AccentText", true).Space(50, 0, 0, 6));
        if (data.SenderMismatch || m.Folder == Folders.Junk)
            top.Children.Add(Card(Txt(data.SenderMismatch ?
            L("Check the sender. The display address or reply address differs.", "تحقق من المرسل. عنوان العرض أو عنوان الرد مختلف.") :
            L("This message is in Junk Email. Treat it with caution.", "هذه الرسالة في البريد غير الهام. تعامل معها بحذر."), 13, "Danger", true, true), 4, 9, "Tint", false).Space(0, 4, 0, 7));
        var attachments = data.Files.Where(f => !f.Inline).ToList();
        int fileCount = attachments.Count + data.Deferred.Count;
        if (fileCount > 0)
        {
            Button ButtonFor(Window parent, int i) => i < attachments.Count ? FileButton(parent, attachments[i]) :
                DeferredButton(parent, m.Id, data.Deferred[i - attachments.Count]);
            var files = new WrapPanel();
            for (int i = 0; i < Math.Min(12, fileCount); ++i)
                files.Children.Add(ButtonFor(owner, i));
            if (fileCount > 12)
                files.Children.Add(Btn(L($"All {fileCount} files", $"كل الملفات ({fileCount})"), () =>
                {
                    var s = new Sheet(owner, L("Attachments", "المرفقات"), 540);
                    s.ReadOnly();
                    for (int i = 0; i < fileCount; ++i)
                        s.Add(ButtonFor(s, i));
                    s.ShowDialog();
                }));
            top.Children.Add(files.Space(0, 2, 0, 8));
        }
        if (data.Calendar != "")
            InvitationBar(owner, top, data);
        if (data.Body.Truncated)
        {
            var note = H(Icon("\uE72E", 13, "Muted").Space(0, 0, 6, 0),
                Txt(L("Preview shortened for safety", "تم اختصار المعاينة للحماية"), 12, "Muted"));
            top.Children.Add(note.Space(0, 0, 0, 8));
        }
        if (editable)
            top.Children.Add(Btn(L("Continue editing", "متابعة التحرير"), () => { if (vault.Draft(m.Id) is { } d) Compose(d, m.Id); }, Edit, true).Space(0, 4, 0, 8));
        if (m.Folder == Folders.Outbox)
        {
            top.Children.Add(Txt(m.Line3, 13, m.Delivery == Delivery.Review ? "Danger" : "Muted", true, true).Space(0, 3, 0, 5));
            if (m.Delivery != Delivery.Submitting)
                top.Children.Add(Outline(L("Cancel send and return to Drafts", "إلغاء الإرسال وإرجاع الرسالة إلى المسودات"), () => CancelOutbox(m.Id)).Space(0, 2, 0, 7));
        }
        if (prefs.Threads && m.Thread != "" && canReply && m.Folder is not (Folders.Junk or Folders.Trash))
        {
            var thread = vault.Conversation(m);
            if (thread.Count > 1)
            {
                var threadBtn = Dropdown(L($"{thread.Count} messages in this conversation", $"رسائل المحادثة ({thread.Count})"), "\uE8F2",
                    () => thread.Select(t => Item(t.Line1 + " · " + When(t.Date.ToUnixTimeSeconds()), () => PopOut(t), MailIcon, t.Id != m.Id)).Cast<Control>().ToArray());
                top.Children.Add(threadBtn.Space(0, 0, 0, 7));
            }
        }
        var scrollInfo = Scroll(top);
        scrollInfo.ScrollChanged += (_, e) => { if (e.VerticalChange != 0) profiles.Close(); };
        scrollInfo.MaxHeight = 275;
        scrollInfo.DockAt(contents, Dock.Top);
        var graphics = new ReaderGraphics(data.Body, data.Files, m.Folder == Folders.Junk);
        var doc = RichMail.Reader(owner, data.Body, graphics);
        if (graphics.Targets.Count > 0 || data.Body.UnsupportedPictures > 0 || graphics.Missing > 0 ||
            data.Body.BlockedImages > 0 || data.Body.Truncated || data.Body.Nodes.Any(n => n.Tag != "#"))
        {
            // Keep the action outside the scrollable headers and attachment list.
            var action = V();
            ConfigurePictures(owner, grid, action, data, graphics);
            action.DockAt(contents, Dock.Top);
        }
        Line().Space(17, 0, 17, 0).DockAt(contents, Dock.Top);
        var viewer = new RichTextBox(doc)
        {
            Template = (ControlTemplate)FindResource("MessageBodyChrome"),
            IsReadOnly = true,
            IsDocumentEnabled = true,
            Background = Brushes.Transparent,
            Foreground = B("Text"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(17, 19, 17, 12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsUndoEnabled = false,
            AllowDrop = false,
            IsReadOnlyCaretVisible = false
        };
        viewer.Named(L("Message body", "نص الرسالة"));
        graphics.Attach(viewer);
        if (!popped) readingGraphics = graphics;
        contents.Children.Add(viewer);
        Card(contents).Pos(grid, 0, 1);
        return grid;
    }
    void Details(Window w, ParsedMail m) => Dialogs.TextView(w, L("Message details", "تفاصيل الرسالة"),
        $"{L("From", "من")}: {m.From}\n{L("Reply to", "الرد إلى")}: {m.ReplyTo}\n{L("To", "إلى")}: {m.To}\nCc: {m.Cc}\n" +
        $"{L("Subject", "الموضوع")}: {m.Summary.Subject}\n{m.Summary.Date.LocalDateTime:f}\n{AccountTitle(m.Summary.Account)} · {Folders.Title(m.Summary.Folder)}");
    Button DeferredButton(Window owner, long message, StoredAttachment attachment)
    {
        Button button = null!;
        button = Outline(Clean(attachment.Name, 32), () => _ = Dialogs.GuardAsync(owner, async () =>
        {
            button.IsEnabled = false;
            try
            {
                var file = await Task.Run(() => MailCodec.ReadAttachment(vault.Raw(message) ?? throw new FileNotFoundException(), attachment), lifetime.Token);
                if (!closing && owner.IsVisible && button.IsLoaded)
                    PreviewFile(owner, file);
            }
            finally { button.IsEnabled = true; }
        }), Attach);
        button.MaxWidth = 275;
        button.Hint(attachment.Name);
        return button.Space(0, 3, 7, 3);
    }
    Button FileButton(Window owner, FilePart file)
    {
        var b = Outline(Clean(file.Name, 34) + "  ·  " + file.Size, () => PreviewFile(owner, file), Attach);
        b.Content = H(Icon(Attach, 14, "Muted").Space(0, 0, 6, 0), Txt(Clean(file.Name, 24), 13), Txt(file.Size, 12, "Muted").Space(7, 0, 0, 0));
        b.MaxWidth = 275;
        b.Hint(file.Name);
        return b.Space(0, 3, 7, 3);
    }
    internal static void PreviewFile(Window owner, FilePart file)
    {
        if (FileSafety.Blocked(file.Name, file.Data) || file.Name.EndsWith(".unsafe", StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Info(owner, L("Blocked attachment", "مرفق محظور"), L("This file can run code or has an unsafe name. LockedIn will not open or extract it.", "يمكن لهذا الملف تشغيل تعليمات برمجية أو أن اسمه غير آمن. لن يتم فتحه أو استخراجه."));
            return;
        }
        var s = new Sheet(owner, L("Attachment", "مرفق"), 655, L("Save as", "حفظ باسم"), CloseText);
        s.Add(Txt(file.Name, 16, "Text", true, true), Note(file.Type + "  ·  " + file.Size));
        var image = FileSafety.Decode(file.Data);
        if (image != null)
            s.Add(new Image { Source = image, Stretch = Stretch.Uniform, MaxHeight = 400, MaxWidth = 590 });
        else if (IOPath.GetExtension(file.Name).ToLowerInvariant() is ".csv" or ".txt" or ".md" or ".ics" or ".json" or ".log" or ".vcf")
        {
            var b = Box(Encoding.UTF8.GetString(file.Data, 0, Math.Min(128000, file.Data.Length)), true);
            b.Height = 280;
            b.IsReadOnly = true;
            s.Add(b);
            if (file.Data.Length > 128000)
                s.Add(Note(L("First 128 KB only.", "أول ١٢٨ كيلوبايت فقط.")));
        }
        else
            s.Add(Note(L("Preview is unavailable for this format. Save only files you trust. Files are never run automatically.", "المعاينة غير متاحة لهذا التنسيق. احفظ الملفات الموثوقة فقط. لا يتم تشغيل الملفات تلقائيًا.")));
        s.Submit = async () =>
        {
            var picker = new SaveFileDialog { FileName = FileSafety.FileName(file.Name), OverwritePrompt = true, AddExtension = true };
            if (picker.ShowDialog(s) != true)
                return false;
            await Task.Run(() => FileSafety.Download(picker.FileName, file.Data));
            return true;
        };
        s.ShowDialog();
    }
    partial void Reply(int mode)
    {
        if (Selected is not { } m || m.Folder is Folders.Drafts or Folders.Outbox)
            return;
        _ = Dialogs.GuardAsync(this, async () => Respond(await ParseItem(m, mode == 3), mode));
    }
    void Respond(ParsedMail p, int mode)
    {
        if (mode == 3 && p.Deferred.Count > 0)
        {
            _ = Dialogs.GuardAsync(this, async () => Respond(await ParseItem(p.Summary, true), mode));
            return;
        }
        if (mode != 3 && p.SenderMismatch && !Dialogs.Confirm(this, L("Check reply address", "تحقق من عنوان الرد"), p.ReplyTo))
            return;
        var sender = accounts.FirstOrDefault(x => x.Id == p.Summary.Account) ?? CurrentAccount;
        Dialogs.Guard(this, () => Compose(MailCodec.Respond(p, sender, mode, prefs.IncludeOriginal)));
    }
    partial void Source(Letter m, bool headers)
    {
        Dialogs.Guard(this, () =>
        {
            var original = Original(m);
            var value = Encoding.UTF8.GetString(original);
            if (headers)
            {
                var stop = Regex.Match(value, @"\r?\n\r?\n");
                if (stop.Success)
                    value = value[..stop.Index];
            }
            Dialogs.TextView(this, headers ? L("Message headers", "عناوين الرسالة") : L("Original message", "الرسالة الأصلية"), value, true);
        });
    }
    partial void ExportSelected()
    {
        if (Selected != null)
            Export(Selected);
    }
    void Export(Letter m)
    {
        var dlg = new SaveFileDialog { FileName = FileSafety.FileName(m.Line2, "message") + ".eml", Filter = "Email (*.eml)|*.eml", DefaultExt = ".eml", OverwritePrompt = true };
        if (dlg.ShowDialog(this) != true)
            return;
        Dialogs.Guard(this, () =>
        {
            if (!dlg.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase))
                throw new FormatException();
            FileSafety.Download(dlg.FileName, Original(m), false);
        });
    }
    partial void PrintSelected()
    {
        if (Selected != null)
            Print(Selected);
    }
    void Print(Letter m)
    {
        _ = Dialogs.GuardAsync(this, async () =>
        {
            var data = await ParseItem(m);
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true)
                return;
            var doc = new FlowDocument
            {
                PageWidth = dialog.PrintableAreaWidth,
                PageHeight = dialog.PrintableAreaHeight,
                PagePadding = new Thickness(42),
                ColumnWidth = double.PositiveInfinity,
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = Brushes.Black,
                Background = Brushes.White,
                FlowDirection = RichMail.TextDirection(data.Body.Text)
            };
            doc.Blocks.Add(new Paragraph(new Bold(new Run(m.Line2))) { FontSize = 19 });
            doc.Blocks.Add(RichMail.Para(data.From + "\n" + data.To + "\n" + m.Date.LocalDateTime.ToString("f"), 20));
            doc.Blocks.Add(RichMail.Para(data.Body.Text));
            dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, m.Line2);
        });
    }
    partial void InvitationBar(Window owner, StackPanel top, ParsedMail data);
}
