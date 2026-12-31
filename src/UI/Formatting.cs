using Microsoft.Win32;
using MimeKit;

namespace LockedIn;

internal sealed partial class ComposeWindow
{
    WrapPanel FormatBar()
    {
        var bar = new WrapPanel();
        var fonts = SafeContent.Fonts;
        var font = Choice(fonts, Math.Max(0, Array.IndexOf(fonts, prefs.ComposeFont)),
            i => SetFormat(TextElement.FontFamilyProperty, new FontFamily(fonts[i])));
        font.Named(L("Font", "الخط"));
        font.Width = 132;
        bar.Children.Add(font.Space(2, 0, 4, 0));
        int[] sizes = [8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36];
        var size = Choice(sizes.Select(n => n.ToString()), Math.Max(0, Array.IndexOf(sizes, prefs.ComposeSize)),
            i => SetFormat(TextElement.FontSizeProperty, sizes[i] * 96 / 72d));
        size.Width = 72;
        size.Named(L("Font size", "حجم الخط"));
        bar.Children.Add(size.Space(0, 0, 4, 0));
        void Cmd(string glyph, string tip, RoutedUICommand command)
        {
            var b = IB(glyph, tip, () => { editor.Focus(); if (command.CanExecute(null, editor)) command.Execute(null, editor); }, 15, 32);
            b.Focusable = false;
            bar.Children.Add(b);
        }
        void Rule()
        {
            var line = Line(true);
            line.Height = 19;
            bar.Children.Add(line);
        }
        Cmd("\uE8DD", L("Bold", "غامق") + "  Ctrl+B", EditingCommands.ToggleBold);
        Cmd("\uE8DB", L("Italic", "مائل") + "  Ctrl+I", EditingCommands.ToggleItalic);
        Cmd("\uE8DC", L("Underline", "تسطير") + "  Ctrl+U", EditingCommands.ToggleUnderline);
        Button color = null!;
        color = IB("\uE8D3", L("Font color", "لون الخط"), () =>
        {
            List<Control> choices = [];
            string[] values = ["#202020", "#C4314B", "#C45800", "#007F61", "#0F6CBD", "#8045B9", "#A23974", "#636363"];
            string[] names = [L("Black", "أسود"), L("Red", "أحمر"), L("Orange", "برتقالي"), L("Green", "أخضر"), L("Blue", "أزرق"), L("Purple", "بنفسجي"), L("Pink", "وردي"), L("Gray", "رمادي")];
            choices.Add(Item(L("Automatic", "تلقائي"), () => SetFormat(TextElement.ForegroundProperty, B("Text"))));
            for (int i = 0; i < values.Length; i++)
            {
                var brush = Solid(Readable(Parse(values[i]), Dark));
                var option = Item(names[i], () => SetFormat(TextElement.ForegroundProperty, brush));
                option.Icon = new Border { Width = 14, Height = 14, Background = brush, CornerRadius = new CornerRadius(2) };
                choices.Add(option);
            }
            PopupMenu(color, choices.ToArray());
        }, 16, 33);
        bar.Children.Add(color);
        Rule();
        Cmd("\uE8FD", L("Bullets", "تعداد نقطي"), EditingCommands.ToggleBullets);
        Cmd("\uE8E4", L("Align left", "محاذاة لليسار"), EditingCommands.AlignLeft);
        Cmd("\uE8E3", L("Center", "توسيط"), EditingCommands.AlignCenter);
        Cmd("\uE8E2", L("Align right", "محاذاة لليمين"), EditingCommands.AlignRight);
        Rule();
        bar.Children.Add(IB("\uE71B", L("Insert link", "إدراج رابط"), InsertLink, 16, 34));
        bar.Children.Add(IB("\uE8B9", L("Insert picture", "إدراج صورة"), () => PickFiles(true), 16, 34));
        bar.Children.Add(IB("\uE80A", L("Insert table", "إدراج جدول"), InsertTable, 16, 34));
        bar.Children.Add(IB("\uE8E6", L("Clear formatting", "مسح التنسيق"), () => { editor.Selection.ClearAllProperties(); editor.Focus(); }, 16, 34));
        bar.Children.Add(IB("\uE8AB", L("Switch text direction", "تبديل اتجاه النص"), () =>
        {
            var dir = editor.Document.FlowDirection == FlowDirection.LeftToRight ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            editor.Document.FlowDirection = dir;
            editor.Document.TextAlignment = dir == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left;
            Changed();
            editor.Focus();
        }, 15, 33));
        return bar;
    }
    void SetFormat(DependencyProperty property, object value)
    {
        editor.Focus();
        editor.Selection.ApplyPropertyValue(property, value);
        Changed();
    }
    void InsertLink()
    {
        var s = new Sheet(this, L("Insert link", "إدراج رابط"));
        var text = Box(editor.Selection.Text);
        var address = Box("https://", ltr: true);
        s.Add(Field(L("Text to display", "النص المعروض"), text), Field(L("Web address", "عنوان الويب"), address));
        Uri? link = null;
        s.Submit = () =>
        {
            if (!SafeContent.Link(address.Text, out link))
            {
                s.Warn(L("Enter a valid public HTTPS address.", "أدخل عنوان HTTPS عامًا صالحًا."));
                return Task.FromResult(false);
            }
            return Task.FromResult(true);
        };
        if (s.ShowDialog() != true || link == null)
            return;
        Dialogs.Guard(this, () =>
        {
            var selection = editor.Selection;
            selection.Text = "";
            var point = editor.CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
            var anchor = RichMail.Anchor(link, this);
            anchor.Inlines.Add(new Run(text.Text.Trim().Length == 0 ? link.AbsoluteUri : text.Text));
            var paragraph = point.Paragraph;
            if (paragraph == null)
                throw new FormatException();
            var inline = paragraph.Inlines.FirstOrDefault(x => x.ContentStart.CompareTo(point) >= 0);
            if (inline == null)
                paragraph.Inlines.Add(anchor);
            else
                paragraph.Inlines.InsertBefore(inline, anchor);
            editor.CaretPosition = anchor.ElementEnd;
            editor.Focus();
            Changed();
        });
    }
    void InsertTable()
    {
        var s = new Sheet(this, L("Insert table", "إدراج جدول"), 345, L("Insert", "إدراج"));
        var rows = Choice(Enumerable.Range(1, 20).Select(n => n.ToString()), 2);
        var cols = Choice(Enumerable.Range(1, 10).Select(n => n.ToString()), 2);
        s.Add(Field(L("Rows", "الصفوف"), rows), Field(L("Columns", "الأعمدة"), cols));
        if (s.ShowDialog() == true)
            PlaceTable(rows.SelectedIndex + 1, cols.SelectedIndex + 1);
    }
    internal void PlaceTable(int r, int c)
    {
        var table = RichMail.NewTable(r, c);
        var p = editor.CaretPosition.Paragraph;
        var root = editor.Document.Blocks;
        if (p != null && root.Contains(p))
            root.InsertAfter(p, table);
        else
            root.Add(table);
        if (root.LastBlock == table)
            root.Add(RichMail.Para(""));
        editor.CaretPosition = table.RowGroups[0].Rows[0].Cells[0].ContentStart.GetInsertionPosition(LogicalDirection.Forward);
        editor.Focus();
        Changed();
    }
    void InsertText(string text)
    {
        editor.Focus();
        var cursor = editor.Selection;
        cursor.Text = text;
        editor.CaretPosition = cursor.End;
        Changed();
    }
    internal Control[] Signatures()
    {
        var list = prefs.Signatures.Where(s => s.Account == data.Account || s.Account == Ids.All).Select(s => (Control)Item(s.Name, () => InsertText("\n" + s.Text))).ToList();
        if (list.Count > 0)
            list.Add(new Separator());
        list.Add(Item(L("Manage signatures", "إدارة التواقيع"), () => main.EditSettings("signatures"), SettingsIcon));
        return list.ToArray();
    }
    void ChangeSignature()
    {
        var sig = (prefs.Signatures.FirstOrDefault(s => s.Account == data.Account && s.Default) ?? prefs.Signatures.FirstOrDefault(s => s.Account == Ids.All && s.Default))?.Text ?? "";
        if (previousSignature == sig)
            return;
        if (previousSignature.Length > 0 && editor.Document.Blocks.FirstOrDefault(x => x.Tag is string tag && tag == "signature") is { } tracked)
            editor.Document.Blocks.Remove(tracked);
        previousSignature = sig;
        if (sig.Length == 0)
            return;
        var marker = RichMail.Para("\n" + sig + "\n");
        marker.Tag = "signature";
        if (editor.Document.Blocks.FirstBlock is { } first)
            editor.Document.Blocks.InsertAfter(first, marker);
        else
            editor.Document.Blocks.Add(marker);
    }
    internal Control[] Templates()
    {
        var list = prefs.Templates.Select(t => (Control)Item(t.Name, () => InsertText(t.Text))).ToList();
        if (list.Count > 0)
            list.Add(new Separator());
        list.Add(Item(L("Save text as template", "حفظ النص كقالب"), () =>
        {
            var text = RichMail.Text(editor.Document);
            if (string.IsNullOrWhiteSpace(text))
                return;
            var name = Dialogs.Ask(this, L("New template", "قالب جديد"), L("Name", "الاسم"));
            if (name != null)
            {
                prefs.Templates.Add(new Snippet(Ids.New(), name, text));
                db.Save(prefs);
            }
        }, "\uE74E", !string.IsNullOrWhiteSpace(RichMail.Text(editor.Document))));
        list.Add(Item(L("Manage templates", "إدارة القوالب"), () => main.EditSettings("templates"), SettingsIcon));
        return list.ToArray();
    }
    void PickFiles(bool inline)
    {
        var dialog = new OpenFileDialog { Multiselect = true, CheckFileExists = true, Filter = inline ? "PNG, JPG, GIF|*.png;*.jpg;*.jpeg;*.gif" : "All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true)
            AddFiles(dialog.FileNames, inline);
    }
    internal void AddFiles(string[] paths, bool inline)
    {
        Dialogs.Guard(this, () =>
        {
            foreach (string path in paths)
            {
                var entry = new FileInfo(FileSafety.RequireLocal(path));
                if (!entry.Exists || (entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new UserProblem(L("Choose a regular file.", "اختر ملفًا عاديًا."));
                if (entry.Length + data.Files.Sum(f => (long)f.Data.Length) > FileSafety.MaxCompose)
                    throw new UserProblem(L("Attachments cannot exceed 25 MB combined.", "يجب ألّا تتجاوز المرفقات معًا ٢٥ ميغابايت."));
                var bytes = File.ReadAllBytes(entry.FullName);
                if (FileSafety.Blocked(entry.Name, bytes))
                    throw new UserProblem(L("This attachment type is blocked.", "نوع المرفق هذا محظور."));
                var file = new FilePart(entry.Name, MimeTypes.GetMimeType(entry.Name), bytes, inline ? Ids.New() + "@lockedin.local" : "", inline);
                if (inline)
                {
                    var bitmap = FileSafety.Decode(bytes) ?? throw new UserProblem(L("Choose a PNG, JPEG or GIF under 10 MB and 16 megapixels.", "اختر صورة PNG أو JPEG أو GIF أقل من ١٠ ميغابايت و١٦ ميغابكسل."));
                    var picture = RichMail.InlinePicture(file, bitmap);
                    var at = editor.CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
                    var paragraph = at.Paragraph;
                    if (paragraph == null)
                    {
                        paragraph = RichMail.Para("");
                        editor.Document.Blocks.Add(paragraph);
                    }
                    paragraph.Inlines.Add(picture);
                    editor.CaretPosition = picture.ElementEnd;
                }
                data.Files.Add(file);
                Changed();
                RenderFiles();
            }
        });
    }
    void RenderFiles()
    {
        files.Children.Clear();
        foreach (var file in data.Files.Where(x => !x.Inline))
        {
            var text = Btn(Clean(file.Name, 27) + " · " + file.Size, () => MainWindow.PreviewFile(this, file), Attach);
            text.Hint(file.Name);
            files.Children.Add(Card(H(text, IB(Cross, L("Remove attachment", "إزالة المرفق"), () => { data.Files.Remove(file); RenderFiles(); Changed(); }, 11, 29)), 5).Space(2, 1, 5, 4));
        }
    }
}
