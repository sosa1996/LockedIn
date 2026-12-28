using Microsoft.Win32;
using MimeKit;

namespace LockedIn;

public sealed partial class MainWindow
{
    async Task<ParsedMail> ParseItem(Letter m)
    {
        return await Task.Run(() =>
        {
            if (vault.Draft(m.Id) is { } d)
            {
                var body = SafeContent.Parse(d.Html, d.Plain);
                return new ParsedMail(m, body, d.From, d.To, d.Cc, d.From, d.References, d.Files, d.CalendarData, "", false, false);
            }
            var bytes = vault.Raw(m.Id) ?? throw new UserProblem(L("This message is no longer in the cache.", "لم تعد الرسالة موجودة في ذاكرة التخزين المؤقت."));
            return MailCodec.Parse(bytes) with
            {
                Summary = m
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
        CurrentReading = ReadAsync(m, generation);
    }
    async Task ReadAsync(Letter m, int generation)
    {
        try
        {
            var parsed = await ParseItem(m);
            if (closing || generation != readerGeneration || page != Page.Mail)
                return;
            readerHost.Child = Reader(this, parsed, false);
            Fade(readerHost);
            if (!m.Read && prefs.ReadDelay >= 0 && m.Id != suppressReadId && m.Folder != Folders.Junk)
            {
                autoRead.Stop();
                autoRead.Interval = TimeSpan.FromMilliseconds(Math.Max(50, prefs.ReadDelay * 1000));
                autoRead.Start();
            }
            if (m.Id != suppressReadId)
                suppressReadId = 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!closing && generation == readerGeneration)
                readerHost.Child = Card(V(Txt(Problems.Describe(ex), 15, "Danger", false, true),
                Btn(L("View original", "عرض الأصل"), () => Source(m, false), "\uE943")), 8, 22);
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
            w.Show();
            if (!m.Read && prefs.ReadDelay >= 0 && m.Folder != Folders.Junk)
            {
                vault.Modify(m.Id, Change.Read, "1");
                QueueSync();
                Reload(m.Id);
            }
        });
    }
    Grid Reader(Window owner, ParsedMail data, bool popped)
    {
        var m = data.Summary;
        var grid = Rows(-1, -2);
        var title = Cols(-2, -1);
        Txt(m.Line2, 19, "Text", true, true).Space(6, 3, 10, 3).Pos(title);
        var extras = H().Pos(title, 1);
        if (m.Pin)
            extras.Children.Add(Icon(PinIcon, 15, "AccentText").Space(2, 0, 8, 0));
        if (m.Flag)
            extras.Children.Add(Icon(FlagIcon, 15, "Danger").Space(2, 0, 8, 0));
        if (!popped)
            extras.Children.Add(IB("\uE8A7", L("Open in new window", "فتح في نافذة جديدة"), () => PopOut(m), 15));
        Card(title, 8, 10).Space(0, 0, 0, 7).Pos(grid);
        var contents = new DockPanel();
        var top = V().Space(17, 15, 16, 0);
        var header = Cols(44, -2, -1);
        var avatar = AvatarView(m.Sender.Length > 0 ? m.Sender : m.Address, 38);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        avatar.Pos(header);
        var who = V().Space(6, 0, 3, 0).Pos(header, 1);
        var sender = Txt(m.Sender.Length > 0 ? m.Sender : m.Address, 15, "Text", true);
        sender.Hint(data.From);
        who.Children.Add(sender);
        if (m.Sender.Length > 0 && m.Address.Length > 0)
            who.Children.Add(Txt(m.Address, 12, "Muted").Hint(data.From));
        var tools = H().Pos(header, 2);
        tools.VerticalAlignment = VerticalAlignment.Top;
        bool editable = m.Folder == Folders.Drafts && m.Remote == "";
        bool canReply = m.Folder is not (Folders.Drafts or Folders.Outbox);
        if (canReply)
        {
            tools.Children.Add(IB(ReplyIcon, L("Reply", "رد"), () => Respond(data, 1), 16, 30, "AccentText"));
            tools.Children.Add(IB(ReplyAllIcon, L("Reply all", "رد على الكل"), () => Respond(data, 2), 16, 30, "AccentText"));
            tools.Children.Add(IB(ForwardIcon, L("Forward", "إعادة توجيه"), () => Respond(data, 3), 16, 30, "AccentText"));
        }
        Button more = null!;
        more = IB(More, L("More actions", "إجراءات إضافية"), () => PopupMenu(more,
            Item(L("Message details", "تفاصيل الرسالة"), () => Details(owner, data), "\uE946"),
            Item(L("Add sender to contacts", "إضافة المرسل إلى جهات الاتصال"), () => NewContact(m.Sender, m.Address), PeopleIcon, m.Address.Length > 0),
            Item(L("Message headers", "عناوين الرسالة"), () => Source(m, true), "\uE8A5"),
            Item(L("View original", "عرض الأصل"), () => Source(m, false), "\uE943"),
            Item(L("Save as EML", "حفظ بصيغة EML"), () => Export(m), "\uE74E"),
            Item(L("Print", "طباعة"), () => Print(m), "\uE749")), 17, 30);
        tools.Children.Add(more);
        var addressBar = Cols(-2, -1);
        var to = Btn(L("To: ", "إلى: ") + data.To, () => Details(owner, data));
        to.Padding = new Thickness(0);
        to.MinHeight = 22;
        to.HorizontalContentAlignment = HorizontalAlignment.Left;
        to.Content = Txt(L("To: ", "إلى: ") + data.To, 13, "Muted");
        to.Hint(data.To);
        to.Pos(addressBar);
        Txt(m.Date.LocalDateTime.ToString("g"), 12, "Muted").Space(8, 0, 0, 0).Pos(addressBar, 1);
        top.Children.Add(header);
        top.Children.Add(addressBar.Space(50, 3, 0, 6));
        if (m.Category.Length > 0)
            top.Children.Add(Txt(m.Category, 13, "AccentText", true).Space(50, 0, 0, 6));
        if (data.SenderMismatch || m.Folder == Folders.Junk)
            top.Children.Add(Card(Txt(data.SenderMismatch ?
            L("Check the sender. The display address or reply address differs.", "تحقق من المرسل. عنوان العرض أو عنوان الرد مختلف.") :
            L("This message is in Junk Email. Treat it with caution.", "هذه الرسالة في البريد غير الهام. تعامل معها بحذر."), 13, "Danger", true, true), 4, 9, "Tint", false).Space(0, 4, 0, 7));
        var attachments = data.Files.Where(f => !f.Inline).ToList();
        if (attachments.Count > 0)
        {
            var files = new WrapPanel();
            foreach (var file in attachments.Take(12))
                files.Children.Add(FileButton(owner, file));
            if (attachments.Count > 12)
                files.Children.Add(Btn(L($"All {attachments.Count} files", $"كل الملفات ({attachments.Count})"), () =>
                {
                    var s = new Sheet(owner, L("Attachments", "المرفقات"), 540);
                    s.ReadOnly();
                    foreach (var f in attachments)
                        s.Add(FileButton(s, f));
                    s.ShowDialog();
                }));
            top.Children.Add(files.Space(0, 2, 0, 8));
        }
        if (data.Calendar != "")
            InvitationBar(owner, top, data);
        if (data.Body.BlockedImages > 0 || data.Body.DisabledLinks > 0 || data.Body.Truncated)
        {
            var note = H(Icon("\uE72E", 13, "Muted").Space(0, 0, 6, 0),
                Txt(data.Body.Truncated ? L("Preview shortened for safety", "تم اختصار المعاينة للحماية") : L("Remote content blocked", "تم حظر المحتوى البعيد"), 12, "Muted"));
            note.Hint(L("External images, active content and unsafe links are disabled.", "الصور الخارجية والمحتوى النشط والروابط غير الآمنة معطلة."));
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
        scrollInfo.MaxHeight = 275;
        scrollInfo.DockAt(contents, Dock.Top);
        Line().Space(17, 0, 17, 0).DockAt(contents, Dock.Top);
        if (canReply)
        {
            var footer = new WrapPanel().Space(16, 4, 10, 15);
            footer.Children.Add(Outline(L("Reply", "رد"), () => Respond(data, 1), ReplyIcon).Space(0, 2, 7, 2));
            footer.Children.Add(Outline(L("Reply all", "رد على الكل"), () => Respond(data, 2), ReplyAllIcon).Space(0, 2, 7, 2));
            footer.Children.Add(Outline(L("Forward", "إعادة التوجيه"), () => Respond(data, 3), ForwardIcon).Space(0, 2, 7, 2));
            footer.DockAt(contents, Dock.Bottom);
        }
        var doc = RichMail.Render(owner, data.Body, m.Folder == Folders.Junk ? [] : data.Files);
        var viewer = new RichTextBox(doc)
        {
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
        contents.Children.Add(viewer);
        Card(contents).Pos(grid, 0, 1);
        return grid;
    }
    void Details(Window w, ParsedMail m) => Dialogs.TextView(w, L("Message details", "تفاصيل الرسالة"),
        $"{L("From", "من")}: {m.From}\n{L("Reply to", "الرد إلى")}: {m.ReplyTo}\n{L("To", "إلى")}: {m.To}\nCc: {m.Cc}\n" +
        $"{L("Subject", "الموضوع")}: {m.Summary.Subject}\n{m.Summary.Date.LocalDateTime:f}\n{AccountTitle(m.Summary.Account)} · {Folders.Title(m.Summary.Folder)}");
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
        _ = Dialogs.GuardAsync(this, async () => Respond(await ParseItem(m), mode));
    }
    void Respond(ParsedMail p, int mode)
    {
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
