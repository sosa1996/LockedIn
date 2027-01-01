using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;
using System.Threading.Tasks;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    static void Await(Task task)
    {
        var start = DateTime.UtcNow;
        while (!task.IsCompleted && DateTime.UtcNow - start < TimeSpan.FromSeconds(20))
        {
            Pump();
            Thread.Sleep(4);
        }
        if (!task.IsCompleted)
            throw new TimeoutException("test window");
        task.GetAwaiter().GetResult();
        Pump();
    }
    static void Capture(FrameworkElement target, string name)
    {
        Pump();
        target.UpdateLayout();
        Pump();
        var w = (int)Math.Ceiling(target.ActualWidth);
        var h = (int)Math.Ceiling(target.ActualHeight);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        if (target.FlowDirection == FlowDirection.RightToLeft)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, w, 0));
                dc.DrawRectangle(new VisualBrush(target), null, new Rect(0, 0, w, h));
                dc.Pop();
            }
            bmp.Render(visual);
        }
        else
            bmp.Render(target);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory("artifacts/previews");
        using var s = File.Create("artifacts/previews/" + name + ".png");
        enc.Save(s);
    }
    static T Invisible<T>(T w) where T : Window
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -20000;
        w.Top = -20000;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Show();
        Pump();
        return w;
    }
    static partial void VisualTests()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var dir = Path.Combine(Root, "visual");
        using (var db = new Vault(dir))
            db.Save(new Preferences { Arabic = false, Width = 1340, Height = 810, Theme = Theme.Light, Offline = false, ReadDelay = -1 });
        var w = Invisible(new MainWindow(dir, true));
        Await(w.CurrentQuery);
        Check(Application.Current.Windows.Count == 1 && !Ui.Dark && w.rows.Count == 0 && w.accounts.Count == 0, "fresh profile contains no mail or accounts");
        Capture((FrameworkElement)w.Content, "first-run");
        var a = new Account { Email = "olivia@example.invalid", Display = "Olivia Bennett", Provider = Provider.Imap };
        w.vault.SaveAccount(a, new Credentials("test"));
        w.vault.Atomic(() =>
        {
            string[] names = ["Mira Patel", "Jamal Brooks", "Nadia Ahmed", "Cameron Li", "Sofia Reyes", "Daniel Park", "Mina Lee", "Hugo Brooks", "Noah Turner"];
            string[] titles = ["Design review · Friday", "Q4 budget notes", "Lunch on Wednesday?", "Updated research plan", "Travel itinerary", "Product workshop", "Re: Studio booking", "Project launch timeline", "New contact details"];
            string[] previews = ["Here’s our agenda for the design review.", "The revised budget is ready for review.",
                "How about the café next to the gallery?", "I added the interviews from Tuesday.",
                "Your train leaves at 9 on Thursday.", "Bring a sketch and a question to share.",
                "The studio is booked for next week.", "Our launch date is confirmed.", "Here’s my new work number."];
            const string agenda = """
                <p>Hi Olivia,</p>
                <p>Here’s our agenda for Friday’s design review. Bring one idea you’d like us to try in the next round.</p>
                <table width="100%" cellspacing="0" cellpadding="0" style="background-color:#eaf4ff;border-radius:12px">
                <tr><td style="padding:18px 22px 4px;color:#145fa8;font-size:13px"><strong>DESIGN REVIEW</strong></td></tr>
                <tr><td style="padding:2px 22px 5px;font-size:21px;color:#153454"><strong>Friday · 10:00 – 10:45 AM</strong></td></tr>
                <tr><td style="padding:0 22px 18px;color:#365678">Studio 2 · North building</td></tr></table>
                <p><strong>On the agenda</strong></p>
                <ul><li>Walk through the new layouts</li><li>Review feedback from the pilot</li><li>Choose two ideas to test next week</li></ul>
                <p>Thanks,<br>Mira</p>
                """;
            for (int i = 0; i < 216; i++)
            {
                var m = new Letter
                {
                    Account = a.Id,
                    Sender = names[i % 9],
                    Subject = titles[i % 9],
                    Address = names[i % 9].Split(' ')[0].ToLowerInvariant() + "@example.invalid",
                    Date = DateTimeOffset.Now.AddMinutes(-7 - i * 54),
                    Read = i % 3 == 1,
                    HasFiles = i % 3 == 2,
                    Flag = i % 5 == 4,
                    Pin = i == 0,
                    Other = i % 10 == 9,
                    Preview = previews[i % previews.Length],
                    Category = i % 6 == 3 ? "Blue" : ""
                };
                var body = i % 9 == 0 ? agenda : $"<p>Hi Olivia,</p><p>{m.Preview}</p><p>{m.Sender}</p>";
                var eml = $"From: {m.Sender} <{m.Address}>\r\nTo: Olivia <olivia@example.invalid>\r\nSubject: {m.Subject}\r\nDate: {m.Date:R}\r\nContent-Type: text/html; charset=utf-8\r\n\r\n{body}";
                w.vault.Store(m, m.Preview, System.Text.Encoding.UTF8.GetBytes(eml));
            }
        });
        w.accounts = w.vault.Accounts();
        w.OpenFolder(a.Id, Folders.Inbox);
        Await(w.CurrentQuery);
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
        Check(w.rows.Count == 150 && VirtualizingPanel.GetIsVirtualizing(w.messages) && w.messages.ItemContainerGenerator.ContainerFromIndex(149) == null, "paged virtualized message list");
        Capture((FrameworkElement)w.Content, "inbox");
        InboxControls(w);
        MailControls(w, a);
        var listBefore = w.messages;
        w.OpenFolder(a.Id, Folders.Inbox);
        Await(w.CurrentQuery);
        Check(ReferenceEquals(listBefore, w.messages) && w.SelectedCount == 0 && w.selectAll.IsChecked == false &&
            w.selectAll.IsEnabled, "folder navigation reuses the virtualized list and resets both selection controls");
        w.messages.SelectedIndex = 1;
        var picked = w.rows[1];
        w.MoveSelected(Folders.Archive);
        Await(w.CurrentQuery);
        Check(w.vault.LetterById(picked.Id)?.Folder == Folders.Archive, "UI selection and archive command");
        w.RunSearch("from:mira");
        Await(w.CurrentQuery);
        Check(w.rows.Count > 0 && w.rows.All(m => m.Sender == "Mira Patel"), "UI search routes across folders");
        w.Close();
        Pump();
        var arabicDir = Path.Combine(Root, "visual-ar");
        using (var db = new Vault(arabicDir))
        {
            db.Save(new Preferences { Arabic = true, Width = 1340, Height = 810, Theme = Theme.Dark, ReadDelay = -1 });
            var account = new Account { Email = "lina@example.invalid", Display = "لينا سالم", Provider = Provider.Imap };
            db.SaveAccount(account, new Credentials("test"));
            (string Name, string Subject, string Text)[] samples =
            [
                ("سارة حسن", "لقاء فريق التصميم", "نلتقي يوم الخميس لمراجعة التصاميم الجديدة."),
                ("خالد ناصر", "خطة الأسبوع المقبل", "أرفقت جدول العمل بعد التعديل."),
                ("مها علي", "دعوة لحضور المعرض", "يسعدنا حضورك في حفل الافتتاح."),
                ("يوسف سالم", "حجز قاعة الاجتماعات", "تم تأكيد حجز القاعة في الطابق الثاني."),
                ("أمل سعد", "نتائج الاستبيان", "هذه أهم النقاط التي ذكرها المشاركون."),
                ("عمر سامي", "موعد ورشة التصوير", "نبدأ في التاسعة صباح السبت."),
                ("نورة سعيد", "مقترحات للعدد القادم", "إليك أفكار فريق التحرير لهذا الشهر."),
                ("زياد محمد", "صور الافتتاح", "اخترت مجموعة من الصور للنشرة.")
            ];
            const string invitation = """
                <div dir="rtl" style="text-align:right">
                <p>مرحبًا لينا،</p>
                <p>نلتقي يوم الخميس لمراجعة التصاميم الجديدة واختيار النسخة التي سنعرضها على الفريق.</p>
                <table width="100%" cellpadding="0" cellspacing="0" style="background-color:#154c50;color:#f4ffff">
                <tr><td align="right" style="padding:18px 22px 4px;font-size:20px"><strong>الخميس من العاشرة إلى الحادية عشرة صباحًا</strong></td></tr>
                <tr><td align="right" style="padding:4px 22px 18px">قاعة النخيل · الطابق الثاني</td></tr></table>
                <p><strong>محاور اللقاء</strong></p><p>١. عرض التصاميم الجديدة</p>
                <p>٢. مناقشة نتائج تجربة المستخدمين</p><p>٣. اختيار التصميم النهائي</p>
                <p>إلى اللقاء،<br>سارة</p></div>
                """;
            for (int i = 0; i < samples.Length; i++)
            {
                var (name, subject, text) = samples[i];
                var letter = new Letter
                {
                    Account = account.Id, Sender = name, Address = $"studio{i + 1}@example.invalid", Subject = subject,
                    Date = DateTimeOffset.Now.AddMinutes(-5 - 50 * i), Preview = text, Pin = i == 0,
                    Read = i % 3 != 1, HasFiles = i == 1, Flag = i == 4
                };
                string html = i == 0 ? invitation : $"<p dir='rtl'>{text}</p>";
                var raw = $"From: {letter.Address}\r\nTo: {account.Email}\r\nSubject: {subject}\r\nContent-Type: text/html; charset=utf-8\r\n\r\n{html}";
                db.Store(letter, text, System.Text.Encoding.UTF8.GetBytes(raw));
            }
        }
        var ar = Invisible(new MainWindow(arabicDir, true));
        Await(ar.CurrentQuery);
        ar.messages.SelectedIndex = 0;
        Await(ar.CurrentReading);
        Check(ar.rows.Count == 8 && ar.rows[0].Subject == "لقاء فريق التصميم", "Arabic inbox opens a right-to-left message");
        var rtl = Controls<RichTextBox>(ar).Single(x => x.IsReadOnly).Document;
        var paragraphs = Elements<System.Windows.Documents.Paragraph>(rtl).ToArray();
        Check(rtl.FlowDirection == FlowDirection.RightToLeft && paragraphs.Length >= 8 &&
            paragraphs.All(p => p.TextAlignment == TextAlignment.Left) &&
            RichMail.Html(rtl).Contains("text-align:right"), "Arabic paragraphs and table cells align to the right and preserve CSS alignment on export");
        Capture((FrameworkElement)ar.Content, "arabic");
        ar.SelectLoaded();
        Pump();
        Capture((FrameworkElement)ar.Content, "selection-rtl");
        Check(ar.selectAll.IsChecked == true && ar.Selection.Length == ar.rows.Count, "RTL selection state mirrors the loaded rows");
        ar.messages.UnselectAll();
        Check(ar.FlowDirection == FlowDirection.RightToLeft && Ui.Dark, "RTL and dark mode applied");
        var picker = Invisible(ar.CreateAccountDialog(ar, null));
        Capture((FrameworkElement)picker.Content, "add-account-ar");
        picker.Close();
        var gmail = Invisible(ar.GmailSetup(ar, ""));
        Capture((FrameworkElement)gmail.Content, "personal-gmail-ar");
        gmail.Close();
        ar.Close();
        Pump();
        Ui.ApplyTheme(new Preferences { Arabic = false, Theme = Theme.Light });
        AdditionalWindows(dir);
        BulkChecks();
        ReadTimerChecks();
        PictureTests();
        NewsletterTests();
        ReaderLayoutTests();
        ReaderControls();
        ActionLayoutTests();
        FavoritesTests();
    }
    static partial void AdditionalWindows(string dir);
}
