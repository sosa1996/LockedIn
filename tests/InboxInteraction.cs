using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void InboxControls(MainWindow w)
    {
        var db = w.vault;
        var mail = w.Selected!;
        var viewer = Controls<RichTextBox>(w).First(r => r.IsReadOnly);
        Check(ReferenceEquals(viewer.Template, w.FindResource("MessageBodyChrome")) &&
            viewer.Template.Triggers.Count == 0 && viewer.Selection.IsEmpty,
            "the open message has no hover trigger, edit chrome or automatic text selection");
        var folders = w.folderScroll;
        w.Reload(mail.Id);
        Await(w.CurrentQuery);
        Await(w.CurrentReading);
        Check(ReferenceEquals(folders, w.folderScroll) && Controls<RichTextBox>(w).Contains(viewer),
            "unchanged sync refresh keeps reader, folder pane and scroll controls");
        w.prefs.ReadDelay = 0;
        Check(!w.MarkViewed(false) && !db.LetterById(mail.Id)!.Read,
            "an inactive preview cannot mark a message as read");
        Check(w.MarkViewed(true) && w.Selected?.Id == mail.Id && w.Selected.Read &&
            db.LetterById(mail.Id)!.Read && !w.MarkViewed(true) && Controls<RichTextBox>(w).Contains(viewer),
            "foreground read updates one row and the database once without replacing the open reader");
        Press(Named<Button>(w, "Read / Unread"));
        Await(w.CurrentQuery);
        Await(w.CurrentReading);
        Check(!w.MarkViewed(true) && !db.LetterById(mail.Id)!.Read && Controls<RichTextBox>(w).Contains(viewer),
            "manual unread survives the pending timer without recreating the message");
        w.messages.SelectedIndex = 2;
        w.AnimateMail = true;
        w.messages.SelectedIndex = 3;
        var id = w.Selected!.Id;
        Check(!w.MarkViewed(true), "rapid selection cannot mark an item before its preview finishes");
        Await(w.CurrentReading);
        var row = (ListBoxItem)w.messages.ItemContainerGenerator.ContainerFromIndex(3);
        Check((row.RenderTransform is TranslateTransform) == SystemParameters.ClientAreaAnimation &&
            Controls<Grid>(w).Any(grid => grid.RenderTransform is TranslateTransform) == SystemParameters.ClientAreaAnimation,
            "mail click starts a row and reader transition when Windows animations are enabled");
        w.AnimateMail = false;
        Check(w.MarkViewed(true) && db.LetterById(id)!.Read && !db.LetterById(w.rows[2].Id)!.Read,
            "only the most recently opened mail is marked after rapid clicks");
        w.prefs.ReadDelay = -1;
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
        Check(!w.MarkViewed(true) && w.selectAll.IsChecked == null && !db.LetterById(mail.Id)!.Read,
            "disabled automatic marking is respected and single selection shows a mixed checkbox");
        Check(!w.MarkPopOutViewed(mail.Id), "manual read mode also applies to a separate message window");
        w.selectAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump();
        Check(ReferenceEquals(w.selectAll.Style, w.FindResource("InboxCheck")) &&
            (w.selectAll.RenderTransform is ScaleTransform) == SystemParameters.ClientAreaAnimation,
            "select-all uses the styled checkbox and follows the Windows motion preference");
        Check(w.selectAll.IsChecked == true && w.Selection.Length == w.rows.Count &&
            !w.MarkViewed(true), "header checkbox selects loaded mail and suppresses preview marking");
        Capture((FrameworkElement)w.Content, "selection");
        w.SelectLoaded();
        Check(w.Selection.Length == w.rows.Count, "repeating Ctrl+A keeps the selection");
        Await(w.SelectMatching());
        Check(w.SelectedCount == db.Value<long>("SELECT COUNT(*) FROM letters WHERE folder='Inbox' AND other=0") &&
            w.SelectedCount > 150 && w.rows.Count == 150, "select matching mail spans pages while preserving Focused and virtualization");
        Capture((FrameworkElement)w.Content, "selection-all");
        w.selectAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump();
        Check(w.selectAll.IsChecked == false && w.Selection.Length == 0, "clicking the checked header clears selection");
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
    }

    static void ReadTimerChecks()
    {
        string dir = Path.Combine(Root, "read-timer");
        using (var db = new Vault(dir))
        {
            Check(db.LoadPreferences().ReadDelay == 0, "fresh profiles default to immediate read marking");
            db.Put("profile", "ui", new { ReadDelay = 2 });
            Check(db.LoadPreferences().ReadDelay == 0, "the former serialized two-second default upgrades to immediate");
            db.Put("profile", "ui", new { ReadDelay = -1 });
            Check(db.LoadPreferences().ReadDelay == -1, "a legacy manual read setting is preserved");
            db.Put("profile", "ui", new { ReadDelay = 5 });
            Check(db.LoadPreferences().ReadDelay == 5, "a longer legacy delay is preserved");
            db.Save(new Preferences { ReadDelay = 2 });
            Check(db.LoadPreferences().ReadDelay == 2, "choosing a two-second delay again is respected on reload");
            db.Save(new Preferences { Offline = true, Arabic = false, ReadDelay = 1, Threads = false });
            for (int i = 0; i < 3; i++)
                db.Store(new Letter { Account = Ids.Local, Subject = "Timer " + i, Read = false }, "", Message("Timer " + i));
        }
        var w = Invisible(new MainWindow(dir, true) { SimulatedReadingFocus = true });
        Await(w.CurrentQuery);
        bool Seen(int index) => w.vault.LetterById(w.rows[index].Id)!.Read;
        static void WaitUntil(Func<bool> condition)
        {
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && limit.ElapsedMilliseconds < 3500) Await(System.Threading.Tasks.Task.Delay(20));
        }
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
        Await(System.Threading.Tasks.Task.Delay(150));
        Check(!Seen(0), "the actual one-second read timer respects the configured delay");
        w.messages.SelectedIndex = 1;
        Await(w.CurrentReading);
        w.SimulatedReadingFocus = false;
        Await(System.Threading.Tasks.Task.Delay(1150));
        Check(!Seen(0) && !Seen(1), "changing mail cancels the earlier timeout and an inactive preview stays unread");
        w.SimulatedReadingFocus = true;
        var start = System.Diagnostics.Stopwatch.StartNew();
        w.ScheduleSeen();
        WaitUntil(() => w.Selected?.Read == true);
        Check(start.ElapsedMilliseconds >= 900 && Seen(1) && !Seen(0) && !Seen(2),
            "resuming the reader restarts the delay and marks only the displayed item");
        w.prefs.ReadDelay = 0;
        w.messages.SelectedIndex = 2;
        Await(w.CurrentReading);
        Check(Seen(2) && w.Selected?.Read == true && !Seen(0), "immediate read mode updates storage and the row before the preview task finishes");
        w.Close();
        Pump();
    }

    static void BulkChecks()
    {
        ServerScrollChecks();
        DeepRefreshChecks();
        string dir = Path.Combine(Root, "bulk");
        using (var db = new Vault(dir))
        {
            db.Save(new Preferences { Offline = true, Arabic = false, Theme = Theme.Light });
            db.Atomic(() =>
            {
                for (int i = 0; i < 240; i++)
                    db.Store(new Letter { Subject = i < 210 ? "Review " + i : "Other",
                        Account = Ids.Local, Thread = "conversation-" + i, Read = false }, "", Message("Thread"));
            });
        }
        var w = Invisible(new MainWindow(dir, true));
        Await(w.CurrentQuery);
        w.RunSearch("Review");
        Await(w.CurrentQuery);
        w.messages.SelectedIndex = 2;
        Await(w.CurrentReading);
        w.Reload(w.Selected!.Id);
        w.messages.SelectedIndex = 9;
        long latest = w.Selected!.Id;
        Await(w.CurrentQuery);
        Await(w.CurrentReading);
        Check(w.Selected?.Id == latest, "a slow refresh cannot reverse the latest mail click");
        var scroll = Controls<ScrollViewer>(w.messages).First();
        Check(w.rows.Count == 150 && scroll.ScrollableHeight > 0, "only the first page is built at startup");
        scroll.ScrollToBottom();
        Pump();
        Await(w.CurrentQuery);
        Check(w.rows.Count == 210 && w.rows.DistinctBy(x => x.Id).Count() == 210 &&
            w.Selected?.Id == latest && scroll.VerticalOffset > 0,
            "scrolling appends the next search page once, preserving the viewport and selection");
        w.messages.SelectedIndex = 172;
        long pageTwo = w.Selected!.Id;
        Await(w.CurrentReading);
        w.Reload(pageTwo);
        Await(w.CurrentQuery);
        Check(w.rows.Count == 210 && w.Selected?.Id == pageTwo, "refresh keeps an open message beyond the first page selected");
        w.Reload();
        Await(w.CurrentQuery);
        w.SelectLoaded();
        Await(w.SelectMatching());
        Check(w.SelectedCount == 210, "bulk selection respects the active search");
        var newer = w.vault.Store(new Letter { Subject = "Review later", Account = Ids.Local }, "", Message("Newer"));
        Press(Named<Button>(w, "Mark read"));
        Await(w.BulkOperation);
        Await(w.CurrentQuery);
        Check(w.SelectedCount == 0 && w.selectAll.IsEnabled && w.vault.Value<long>("SELECT COUNT(*) FROM letters WHERE seen=1") == 210 &&
            w.vault.LetterById(newer)?.Read == false, "bulk read affects the snapshot only, excluding later deliveries and unrelated messages");
        w.RunSearch("is:unread");
        Await(w.CurrentQuery);
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
        long opened = w.Selected!.Id, popped = w.rows[1].Id;
        Check(w.MarkPopOutViewed(popped), "opening mail separately records only that message");
        Await(w.CurrentQuery);
        Await(w.CurrentReading);
        Check(w.Selected?.Id == opened && w.rows.All(row => row.Id != popped) && w.MarkViewed(true),
            "a separate window does not steal selection and read results leave an unread search");
        Await(w.CurrentQuery);
        Check(w.rows.All(row => row.Id != opened) && w.SelectedCount == 0, "automatic read updates an is:unread search immediately");
        w.RunSearch("is:read");
        Await(w.CurrentQuery);
        w.SelectLoaded();
        Await(w.SelectMatching());
        Press(Named<Button>(w, "Mark unread"));
        Await(w.BulkOperation);
        Await(w.CurrentQuery);
        Check(w.rows.Count == 0 && w.vault.Value<long>("SELECT COUNT(*) FROM letters WHERE seen=1") == 0,
            "a selection of read messages offers Mark unread across all matching pages");
        w.Close();
        Pump();
    }

    static void ServerScrollChecks()
    {
        string dir = Path.Combine(Root, "history-scroll");
        var account = new Account { Email = "local@example.invalid", Provider = Provider.Google };
        var last = DateTimeOffset.UtcNow.AddMonths(-5);
        using (var db = new Vault(dir))
        {
            db.Save(new Preferences { Offline = false, ReadDelay = -1, Focused = false, Arabic = false });
            db.SaveAccount(account, new());
            db.Atomic(() =>
            {
                for (int i = 0; i < 60; i++)
                    db.Store(new Letter { Account = account.Id, Subject = "Row " + i, Date = last.AddMinutes(59 - i) },
                        "body", Message("Test"));
            });
        }
        int calls = 0;
        int shortRequests = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MainWindow w = null!;
        async Task<SyncResult?> Older(Account a, string folder, long before, CancellationToken token)
        {
            if (folder == Folders.Sent)
            {
                Interlocked.Increment(ref shortRequests);
                w.vault.Store(new Letter { Account = a.Id, Folder = folder, Subject = "Earlier reply", Date = last.AddMonths(-2) },
                    "body", Message("Earlier reply"));
                MailCache.Save(w.vault, a.Id, folder, new(before, Done: true));
                return new(a.Id, 1, 0, false, [], Words.Now);
            }
            if (a.Id != account.Id || folder != Folders.Inbox || before > last.ToUnixTimeSeconds() + 1)
                throw new InvalidOperationException("Invalid older mail request");
            int n = Interlocked.Increment(ref calls);
            if (n == 1) return new(a.Id, 0, 0, true, [], Words.Now);
            if (n == 2)
            {
                w.vault.Store(new Letter { Account = a.Id, Subject = "Previous mail", Date = last.AddMonths(-2) },
                    "body", Message("Earlier"));
                return new(a.Id, 1, 0, true, [], Words.Now);
            }
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cancelled.TrySetResult(); }
            return null;
        }
        w = Invisible(new MainWindow(dir, true) { HistoryReader = Older });
        try
        {
            Await(w.CurrentQuery);
            w.OpenFolder(account.Id, Folders.Inbox);
            Await(w.CurrentQuery);
            w.messages.SelectedIndex = 2;
            Await(w.CurrentReading);
            long opened = w.Selected!.Id;
            var view = Controls<ScrollViewer>(w.messages).First();
            view.ScrollToBottom();
            Pump();
            Await(w.CurrentQuery);
            Check(calls == 2 && w.rows.Count == 61 && w.rows[^1].Subject == "Previous mail" &&
                w.Selected?.Id == opened && view.VerticalOffset > 0,
                "a scroll reaches server history, skips an overlapping page and keeps the open message");
            Press(Named<Button>(w, "Load older mail"));
            Await(started.Task);
            var pending = w.CurrentQuery;
            w.OpenFolder(account.Id, Folders.Sent);
            Await(cancelled.Task);
            Await(pending);
            Await(w.CurrentQuery);
            Check(calls == 3 && w.rows.Count == 0 && Named<Button>(w, "Load older mail").IsEnabled,
                "changing folders cancels the older page without leaving the next folder busy");
            w.vault.Store(new Letter { Account = account.Id, Folder = Folders.Sent, Subject = "Recent reply" },
                "body", Message("Recent reply"));
            w.Reload();
            Await(w.CurrentQuery);
            w.messages.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Await(w.CurrentQuery);
            Check(shortRequests == 1 && w.rows.Count == 2 && w.rows[1].Subject == "Earlier reply",
                "scrolling down loads an older page even in a folder shorter than the viewport");
            w.prefs.Offline = true;
            w.OpenFolder(account.Id, Folders.Inbox);
            Await(w.CurrentQuery);
            Controls<ScrollViewer>(w.messages).First().ScrollToBottom();
            Pump();
            Check(calls == 3 && w.rows.Count == 61, "offline scrolling reuses the saved page without any provider call");
        }
        finally { w.Close(); Pump(); }
    }

    static void DeepRefreshChecks()
    {
        var dir = Path.Combine(Root, "deep-refresh");
        using (var db = new Vault(dir))
        {
            db.Save(new Preferences { Offline = true, ReadDelay = -1, Threads = false, Focused = false });
            var time = DateTimeOffset.UtcNow;
            var body = Message("Offline");
            db.Atomic(() =>
            {
                for (int i = 0; i < 2100; i++)
                    db.Store(new Letter { Date = time.AddMinutes(-i), Subject = "Message " + i }, "mail", body);
            });
        }
        var w = Invisible(new MainWindow(dir, true));
        try
        {
            Await(w.CurrentQuery);
            for (int i = 1; i < 14; i++) { w.Reload(more: true); Await(w.CurrentQuery); }
            Check(w.rows.Count == 2100 && w.rows.DistinctBy(m => m.Id).Count() == 2100,
                "scrolling through 2,100 letters loads each one exactly once");
            w.messages.SelectedIndex = 2099;
            Await(w.CurrentReading);
            long id = w.Selected!.Id;
            w.vault.Store(new Letter { Date = DateTimeOffset.UtcNow.AddMinutes(1), Subject = "New mail" }, "", Message("New"));
            w.Reload(id);
            Await(w.CurrentQuery);
            Check(w.Selected?.Id == id && w.rows.Count == 2101 && w.rows[0].Subject == "New mail",
                "mail arriving above a deep selection does not displace the open letter on refresh");
        }
        finally { w.Close(); Pump(); }
    }

    static void InboxDataChecks()
    {
        using (var db = new Vault(Path.Combine(Root, "selection-queue")))
        {
            var imap = new Account { Email = "a@example.invalid", Provider = Provider.Imap };
            var gmail = new Account { Email = "b@example.invalid", Provider = Provider.Google };
            var pop = new Account { Email = "c@example.invalid", Provider = Provider.Pop };
            foreach (var account in new[] { imap, gmail, pop }) db.SaveAccount(account, new Credentials());
            long Add(string account, string remote, string folder = "") => db.Store(
                new Letter { Account = account, Remote = remote, RemoteFolder = folder }, "", Message("Test"));
            long a = Add(imap.Id, "", "Inbox"), b = Add(gmail.Id, "remote"), c = Add(pop.Id, "pop"), d = Add(Ids.Local, "");
            db.Modify(a, Change.Flag, "1");
            db.MarkSelection([a, b, c, d, d], true);
            Check(db.PendingFor(imap.Id).Count == 2 && db.PendingFor(gmail.Id).Count == 1 &&
                db.PendingFor(pop.Id).Count == 0 && db.PendingFor(Ids.Local).Count == 0 &&
                db.Value<long>("SELECT COUNT(*) FROM letters WHERE seen=1") == 4,
                "bulk read updates local and POP mail locally, queues Gmail and IMAP, and preserves a pending flag");
            db.MarkSelection([a, b, c, d], false);
            Check(db.PendingFor(imap.Id).Count == 2 && db.PendingFor(gmail.Id).Single().Value == "0" &&
                db.Value<long>("SELECT COUNT(*) FROM letters WHERE seen=1") == 0, "bulk unread coalesces earlier pending reads");
            Check(Throws<InvalidOperationException>(() => db.Atomic(() =>
            {
                db.MarkSelection([a, b], true);
                throw new InvalidOperationException();
            })) && !db.LetterById(a)!.Read && db.PendingFor(gmail.Id).Single().Value == "0",
                "transaction rollback preserves both bulk state and the delivery queue");
        }
        byte[] bytes = Enumerable.Range(0, 77777).Select(i => (byte)i).ToArray();
        using var source = new MemoryStream(bytes);
        var known = Network.ReadBounded(source, bytes.Length, bytes.Length, () => new UserProblem("limit"), default).GetAwaiter().GetResult();
        Check(bytes.AsSpan().SequenceEqual(known), "known size download fills one exact buffer");
        using var unknown = new Fragmented(bytes);
        var result = Network.ReadBounded(unknown, null, bytes.Length, () => new UserProblem("limit"), default).GetAwaiter().GetResult();
        Check(bytes.AsSpan().SequenceEqual(result), "short, chunked network reads preserve every byte through the exact limit");
        using var tooBig = new Fragmented(bytes);
        Check(Throws<UserProblem>(() => Network.ReadBounded(tooBig, null, bytes.Length - 1, () => new UserProblem("limit"), default).GetAwaiter().GetResult()),
            "chunked response exceeding the limit by one byte is rejected");
        using var shortBody = new MemoryStream(bytes);
        Check(Throws<EndOfStreamException>(() => Network.ReadBounded(shortBody, bytes.Length + 1, bytes.Length + 1,
            () => new UserProblem("limit"), default).GetAwaiter().GetResult()), "truncated response is never stored as a complete message");
        var escaped = GoogleMail.ParseResponse("{\"raw\":\"\\u002d_8=\",\"extra\":{\"nested\":[1]},\"labelIds\":[\"INBOX\"],\"threadId\":\"abc\"}"u8);
        Check(escaped.Mime.AsSpan().SequenceEqual(new byte[] { 251, 255 }) && escaped.Labels.Contains("INBOX") && escaped.Thread == "abc",
            "Google padded and JSON-escaped base64url messages decode correctly");
        Check(Throws<JsonException>(() => GoogleMail.ParseResponse("{\"raw\":\"YQ\",\"raw\":\"Yg\"}"u8)) &&
            Throws<JsonException>(() => GoogleMail.ParseResponse("{\"labelIds\":[42]}"u8)) &&
            Throws<JsonException>(() => GoogleMail.ParseResponse("{}true"u8)),
            "duplicate payloads, malformed labels and trailing JSON are rejected");
        var raw = Encoding.ASCII.GetBytes("From: sender@example.invalid\r\nTo: recipient@example.invalid\r\nSubject: Files\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=bb\r\n\r\n--bb\r\nContent-Type: text/plain\r\n\r\nHi\r\n--bb\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=report.bin\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
            new string('A', 360000) + "\r\n--bb\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=offer.exe\r\nContent-Transfer-Encoding: base64\r\n\r\nTVp4\r\n--bb--\r\n");
        var preview = MailCodec.Parse(raw, forReader: true);
        var loaded = MailCodec.Parse(raw);
        var lazy = MailCodec.ReadAttachment(raw, preview.Deferred[0]);
        Check(preview.Files.Count == 0 && preview.Deferred.Count == 2 && preview.Summary.HasFiles &&
            lazy.Data.AsSpan().SequenceEqual(loaded.Files[0].Data) && lazy.Data.Length == 270000,
            "large attachment bytes are loaded only on demand and match the original");
        var unsafePart = MailCodec.ReadAttachment(raw, preview.Deferred[1]);
        Check(FileSafety.Blocked(unsafePart.Name, unsafePart.Data), "blocked attachments are still blocked on demand");
        Check(Throws<FormatException>(() => MailCodec.ReadAttachment(raw, preview.Deferred[0] with { Index = preview.Deferred[1].Index })),
            "attachment identity is checked after reopening the message");
        Check(Throws<InvalidOperationException>(() => MailCodec.Respond(preview, null, 3, true)) &&
            MailCodec.Respond(loaded, null, 3, true).Files.Single().Data.Length == lazy.Data.Length,
            "forwarding reloads original attachments and excludes unsafe content");
    }

    sealed class Fragmented(byte[] source) : MemoryStream(source)
    {
        public override bool CanSeek => false;
        public override System.Threading.Tasks.ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(241, buffer.Length)], ct);
    }
}
