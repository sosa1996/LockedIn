using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Buffers.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LockedIn.Tests;

internal static partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryCounters
    {
        public uint Size, Faults;
        public nuint Peak, Working, PeakPaged, Paged, PeakNonPaged, NonPaged, PageFile, PeakPageFile, Private, PrivateWorking;
        public ulong Shared;
    }
    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    static extern bool ReadMemory(IntPtr process, ref MemoryCounters counters, uint size);

    static void MeasureMemory(string state)
    {
        using var p = Process.GetCurrentProcess();
        var m = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
        if (!ReadMemory(p.Handle, ref m, m.Size) || m.PrivateWorking == 0)
        {
            Console.WriteLine("MEM private working set unavailable on this version of Windows");
            return;
        }
        Console.WriteLine(FormattableString.Invariant($"MEM {state} private_working_MiB={m.PrivateWorking / 1048576d:F1} working_MiB={m.Working / 1048576d:F1} private_commit_MiB={m.Private / 1048576d:F1} managed_commit_MiB={GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576d:F1} live_MiB={GC.GetTotalMemory(false) / 1048576d:F1} finalizers={GC.GetGCMemoryInfo().FinalizationPendingCount} full_collections={GC.CollectionCount(GC.MaxGeneration)}"));
    }

    static void ProfileLayout()
    {
        void Step(string name, Action work)
        {
            long start = GC.GetTotalAllocatedBytes(true);
            work();
            long cost = GC.GetTotalAllocatedBytes(true) - start;
            GC.GetTotalMemory(true);
            Console.WriteLine("LAYOUT " + name + " allocation=" + cost + " managed=" + GC.GetTotalMemory(false));
        }
        Step("warm", () => MailCodec.Parse(Message("hello", html:"<p>Hello!</p>")));
        Step("simple", () => MailCodec.Parse(Message("hello", html:"<p>Hello!</p>"), forReader: true));
        Step("auth", () => RemotePictures.Aligned("mx.google.com; dmarc=pass header.from=example.invalid", "sender@example.invalid", Provider.Google));
        Step("style", () => MailCodec.Parse(Message("hello", html:"<td><p style='font-size:14px;background-color:#ff5522'>Test</p></td>"), forReader:true));
        Step("picture", () => MailCodec.Parse(Message("photo", html:"<img src='https://media.example.invalid/artwork.jpg'>"), forReader:true));
        Step("newsletter", () => MailCodec.Parse(Message("digest", html:NewsletterMarkup), forReader:true));
        Step("warm-repeat", () => { for (int i = 0; i < 100; ++i) MailCodec.Parse(Message("digest", html:NewsletterMarkup), forReader:true); });
    }
    // This is a separate, opt-in run. Logging, screen captures and the other
    // tests can change heap residency substantially. Never open a real profile.
    // Pump WPF until the actual operation finishes. Polling with Thread.Sleep
    // can add a whole Windows timer tick to every asynchronous dispatch.
    static void AwaitInbox(Task task)
    {
        if (!task.IsCompleted)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer(DispatcherPriority.Background)
                { Interval = TimeSpan.FromSeconds(20) };
            timeout.Tick += (_, _) => frame.Continue = false;
            timeout.Start();
            try
            {
                _ = task.ContinueWith(_ =>
                {
                    dispatcher.InvokeAsync(() => frame.Continue = false, DispatcherPriority.Background);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            finally { timeout.Stop(); }
            if (!task.IsCompleted) throw new TimeoutException("Inbox benchmark");
        }
        task.GetAwaiter().GetResult();
        Pump();
    }

    static void ProfileInbox(bool idleOnly, bool realDelay, bool pictures, bool newsletter, bool focusCycle, bool extended)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var root = Path.Combine(Root, "mail-bench");
        var user = new Account { Provider = Provider.Google, Email = "tester@example.invalid" };
        var prefs = new Preferences { Offline = true, ReadDelay = -1, Arabic = false, Theme = Theme.Light, Width = 1340, Height = 810 };
        using (var db = new Vault(root))
        {
            db.Save(prefs);
            db.SaveAccount(user, new Credentials());
            db.Atomic(() =>
            {
                for (int i = 0; i < 1800; ++i)
                {
                    var row = new Letter
                    {
                        Subject = "Sprint feedback, item " + i, Address = "sam@example.invalid", Sender = "Sam Park",
                        Account = user.Id, Folder = i % 3 == 1 ? Folders.Archive : Folders.Inbox,
                        Read = i % 5 == 3, Preview = "Here is the next iteration of the document.",
                        Date = DateTimeOffset.UtcNow.AddMinutes(-i), Thread = "thread-" + i
                    };
                    string eml = $"From: Sam <sam@example.invalid>\r\nSubject: {row.Subject}\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>Hello,</p><p>{row.Preview}</p><ul><li>Read the review</li><li>Reply</li></ul>";
                    db.Store(row, row.Preview, Encoding.UTF8.GetBytes(eml));
                }
            });
        }
        using var process = Process.GetCurrentProcess();
        void Phase(string name, int count, Action<int> action)
        {
            // Only the short allocation benchmarks normalize the starting heap.
            // Wall-clock idle observations use the application's own housekeeping.
            if (!realDelay) GC.GetTotalMemory(true);
            var times = new double[count];
            var bytes = GC.GetTotalAllocatedBytes(true);
            for (int i = 0; i < count; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                action(i);
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            long cost = GC.GetTotalAllocatedBytes(true) - bytes;
            Array.Sort(times);
            process.Refresh();
            Console.WriteLine(FormattableString.Invariant(
                $"INBOX {name} n={count} median_ms={times[count / 2]:F2} p95_ms={times[(int)Math.Ceiling(0.95 * count) - 1]:F2} alloc_bytes_per_op={cost / count} working_MiB={process.WorkingSet64 / 1048576.0:F1} private_MiB={process.PrivateMemorySize64 / 1048576.0:F1}"));
        }
        MainWindow w = null!;
        Phase("open", 1, _ =>
        {
            w = Invisible(new MainWindow(root, true) { AnimateMail = realDelay, SimulatedReadingFocus = true });
            if (realDelay) w.StartHousekeeping();
            AwaitInbox(w.CurrentQuery);
            w.OpenFolder(user.Id, Folders.Inbox);
            AwaitInbox(w.CurrentQuery);
            w.messages.SelectedIndex = 0;
            AwaitInbox(w.CurrentReading);
        });
        void Refresh()
        {
            var selected = w.Selected!.Id;
            w.Reload(selected);
            AwaitInbox(w.CurrentQuery);
            AwaitInbox(w.CurrentReading);
            if (w.Selected?.Id != selected) throw new InvalidOperationException("Selection changed on refresh.");
        }
        Refresh();
        Phase("refresh", 18, _ => Refresh());
        Phase("folders", 20, i =>
        {
            w.OpenFolder(user.Id, i % 2 == 0 ? Folders.Archive : Folders.Inbox);
            AwaitInbox(w.CurrentQuery);
            if (w.rows.Count != 150) throw new InvalidOperationException("Folder is incomplete.");
        });
        Phase("read", 24, i =>
        {
            w.messages.SelectedIndex = i;
            w.messages.ScrollIntoView(w.Selected);
            AwaitInbox(w.CurrentReading);
        });
        Phase("fast_selection", 10, i =>
        {
            for (int j = 0; j < 18; ++j) w.messages.SelectedIndex = i * 9 + j;
            AwaitInbox(w.CurrentReading);
        });
        void LargeMessage()
        {
        var mime = Encoding.ASCII.GetBytes("From: Sender <sam@example.invalid>\r\nSubject: Document\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=X\r\n\r\n--X\r\nContent-Type: text/plain\r\n\r\nHello\r\n--X\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=document.bin\r\nContent-Transfer-Encoding: base64\r\n\r\n" + new string('A', 8 * 1024 * 1024) + "\r\n--X--\r\n");
        // Build the mock server response in its exact byte buffer. Using a JSON
        // serializer here leaves a large writer buffer in the test process's pool.
        var prefix = "{\"id\":\"large\",\"labelIds\":[\"INBOX\"],\"threadId\":\"large1\",\"raw\":\""u8;
        var payload = new byte[prefix.Length + Base64Url.GetEncodedLength(mime.Length) + 2];
        prefix.CopyTo(payload);
        Base64Url.EncodeToUtf8(mime, payload.AsSpan(prefix.Length));
        "\"}"u8.CopyTo(payload.AsSpan(payload.Length - 2));
        using var http = new HttpClient(new Simulated((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/labels")) return ReplyJson(new { labels = Array.Empty<string>() });
            if (path.EndsWith("/profile")) return ReplyJson(new { historyId = "2" });
            if (path.EndsWith("/messages")) return ReplyJson(new { messages = new[] { new { id = "large" } } });
            if (path.EndsWith("/messages/large")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            throw new InvalidOperationException("Unexpected route");
        }));
        var batch = new SyncBatch(w.vault, user, prefs);
        var gmail = new GoogleMail(batch, new ApiClient(user, "fixture", http));
        Phase("gmail_8MiB", 1, _ => AwaitInbox(gmail.Pull(CancellationToken.None)));
        var stored = w.vault.Existing(user.Id, "", "large") ?? throw new InvalidOperationException("Missing synthetic attachment.");
        Check(w.vault.Raw(stored.Id)!.AsSpan().SequenceEqual(mime), "large Gmail attachment survives ingestion byte for byte");
        Phase("attachment_read", 3, _ =>
        {
            w.Reload(stored.Id);
            AwaitInbox(w.CurrentQuery);
            AwaitInbox(w.CurrentReading);
            if (w.Selected?.Id != stored.Id) throw new InvalidOperationException("Attachment did not open.");
            w.messages.SelectedIndex = 1;
            AwaitInbox(w.CurrentReading);
        });
        }
        if (!idleOnly) LargeMessage();
        if (pictures || newsletter) ProfilePictures(w, user, newsletter);
        Pump();
        MeasureMemory(newsletter ? "after_newsletter" : pictures ? "after_pictures" : idleOnly ? "after_browsing" : "after_large");
        long clock = Environment.TickCount64;
        static void Rest(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        void LongIdle(string name, int elapsed)
        {
            if (!extended) return;
            var cpu = process.TotalProcessorTime;
            foreach (var seconds in new[] { 60, 120, 180, 300 })
            {
                Rest((seconds - elapsed) * 1000);
                MeasureMemory(name + "_" + seconds);
                elapsed = seconds;
            }
            Console.WriteLine(FormattableString.Invariant($"EXTENDED {name} cpu_ms={(process.TotalProcessorTime - cpu).TotalMilliseconds:F2}"));
        }
        if (realDelay)
        {
            w.SimulatedReadingFocus = focusCycle;
            w.NoteActivity();
            for (int i = 0; i < 3; i++)
            {
                Rest(11000);
                MeasureMemory("quiet_" + (i + 1));
            }
        }
        else AwaitInbox(w.ReclaimIdle(clock + 31000));
        Rest(350);
        MeasureMemory("open_idle");
        if (realDelay)
        {
            var cpu = process.TotalProcessorTime;
            Rest(7000);
            Console.WriteLine(FormattableString.Invariant($"CPU settled_7s_ms={(process.TotalProcessorTime - cpu).TotalMilliseconds:F2}"));
            MeasureMemory("settled");
            if (focusCycle)
            {
                w.SimulatedReadingFocus = false;
                w.NoteActivity();
                Rest(14000);
                MeasureMemory("unfocused");
                Rest(20000);
                MeasureMemory("unfocused_settled");
                LongIdle("unfocused", 34);
            }
        }
        var original = w.Selected?.Id;
        var body = Controls<System.Windows.Controls.RichTextBox>(w).Single(r => r.IsReadOnly);
        double offset = body.VerticalOffset, height = body.ExtentHeight;
        w.WindowState = WindowState.Minimized;
        Rest(realDelay ? 10000 : 350);
        if (!realDelay) AwaitInbox(w.ReclaimIdle(Environment.TickCount64 + 10000));
        MeasureMemory("minimized");
        LongIdle("minimized", 10);
        if (pictures || newsletter)
            Check(Controls<System.Windows.Controls.Image>(body).All(i => i.Source is not BitmapSource source || source.PixelWidth < 260),
                "a minimized message uses compact photos while keeping local compressed data");
        var resumed = Stopwatch.StartNew();
        w.SimulatedReadingFocus = true;
        w.WindowState = WindowState.Normal;
        Pump();
        double firstPaint = resumed.Elapsed.TotalMilliseconds;
        if (pictures || newsletter)
        {
            bool Detailed() => Controls<System.Windows.Controls.Image>(body).Any(i => i.Source is BitmapSource { PixelWidth: > 400 });
            while (!Detailed() && resumed.ElapsedMilliseconds < 4000) Rest(12);
            Check(Detailed() && w.PictureFixture == null && w.prefs.Offline, "restoring the window recovers full detail offline");
        }
        Console.WriteLine(FormattableString.Invariant($"RESUME first_pump_ms={firstPaint:F2} detail_ms={resumed.Elapsed.TotalMilliseconds:F2}"));
        Check(original != null && w.Selected?.Id == original && w.rows.Count == 150 &&
            Math.Abs(offset - body.VerticalOffset) < 2 && Math.Abs(height - body.ExtentHeight) < 2,
            "idle cleanup preserves the reading selection, message height and scroll position");
        w.Close();
        Pump();
    }

    static void ProfilePictures(MainWindow w, Account user, bool newsletter)
    {
        const int width = 960, height = 540;
        byte[] pattern = new byte[width * height * 3];
        for (int i = 0; i < pattern.Length; ++i) pattern[i] = (byte)((i / width + i) % 255);
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, pattern, width * 3);
        using var buffer = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(buffer);
        var png = buffer.ToArray();
        Console.WriteLine("Picture payload bytes=" + png.Length);
        // A generated 960 x 540 lossless landscape. Alternate PNG and WebP in
        // the long newsletter so both decoders run when scrolling either way.
        var webp = newsletter && RustCore.Enabled ? Convert.FromBase64String(
            "UklGRrACAABXRUJQVlA4TKQCAAAvv8OGAM1VICICHkjBFdgAAIAHAAAAAAAAAAAAAAAAAAAAAAAAAABAAAAGAAAAAAAAAACA" +
            "MLP2HzkPhAQFAgAA4PxnAQAAAAAAAAAAAAAAAAAAAAAAAOABAAAAAAAAAAC+6gIAwAORAAAAAAA4/wAAAAAAAGAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAwAAAAARP58of+j/El80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9x" +
            "PUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9x" +
            "PUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9x" +
            "PUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp80f9xPUp8cT7Pe4X4znuF+M57hfjO" +
            "e4X4znsl0cKfmHmF+M68QnxnXiG+M68Q35lXiO/MK8R35hXiO/NKni4+grmvEN+5rxDfua8Q37mvEN+5rxDfua8Q37mvEN+5" +
            "r+Rp4Cua8wrxnfMK8Z3zCvGd8wrxnfMK8Z3zCvGd8wrxnfNKPno8odmvEN/ZrxDf2a8Q39mvEN/ZrxDf2a8Q39mvEN/Zr+Rf" +
            "wxOf9QrxnfUK8Z31CvGd9QrxnfUK8Z31CvGd9QrxnfVKfhURnP8V4jv/K8R3/lfo/+j/6P/o/+j/6P/o/+j/6P/o/+j/6P/o" +
            "/+j/6P/o/+j/6P/o/+j/6P/o/+j/6P/o/+j/6P/o/+j/6P/o/+j/6P/o/+j/uO0A") : null;
        string Suffix(int i) => webp != null && i % 2 == 0 ? "webp" : "png";
        int hits = 0, webpHits = 0;
        using var client = new HttpClient(new Simulated((request, _) =>
        {
            if (request.RequestUri?.Host != "media.example.invalid") throw new InvalidOperationException();
            Interlocked.Increment(ref hits);
            bool alternate = request.RequestUri.AbsolutePath.EndsWith(".webp", StringComparison.Ordinal);
            if (alternate) Interlocked.Increment(ref webpHits);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(alternate ? webp! : png) };
            response.Content.Headers.ContentType = new(alternate ? "image/webp" : "image/png");
            return response;
        }));
        int total = newsletter ? 14 : 6;
        var html = newsletter ? "<body bgcolor='#f4f5fa'><table width='600' cellpadding='0' cellspacing='0' border='0'>" +
            string.Concat(Enumerable.Range(1, total).Select(i =>
                $"<tr><td style='font-size:0;line-height:0' bgcolor='#ffffff'><a href='https://news.example.invalid/{i}'><img width='600' src='https://media.example.invalid/cover-{i}.{Suffix(i)}' alt='Photo {i}'></a></td></tr>")) +
            "<tr><td style='background:#122334 url(https://media.example.invalid/cover-3.png) center/cover;height:50px'>Edition</td></tr></table></body>" :
            string.Concat(Enumerable.Range(1, total).Select(i =>
            $"<p>Photo {i}</p><img src='https://media.example.invalid/cover-{i}.png' alt='Photo {i}'>"));
        var bytes = Message("Pictures", "pictures", html,
            "Authentication-Results: mx.google.com; dmarc=pass header.from=example.invalid\r\n");
        var parsed = MailCodec.Parse(bytes);
        var id = w.vault.Store(parsed.Summary with { Account = user.Id, Remote = "photos", Date = DateTimeOffset.UtcNow.AddMinutes(1) },
            parsed.Body.Text, bytes);
        w.PictureFixture = client;
        // The test window has no live transport. The loopback-free fixture
        // above is the only path to a picture and the offline monitor remains on.
        w.prefs.Offline = false;
        try
        {
            w.Reload(id);
            AwaitInbox(w.CurrentQuery);
            AwaitInbox(w.CurrentReading);
            AwaitInbox(w.CurrentPictures);
            var photos = Controls<System.Windows.Controls.Image>(w)
                .Where(image => image.Source is BitmapSource && image.ToolTip is string t && t.StartsWith("Photo ")).ToArray();
            Check(hits == total && photos.Length == total && photos.Sum(img => ((BitmapSource)img.Source).PixelWidth * ((BitmapSource)img.Source).PixelHeight) <= 3_200_000,
                "picture idle benchmark keeps " + total + " decoded photos in the open reader and respects the pixel budget");
            if (newsletter)
            {
                Check(webpHits == (webp == null ? 0 : 7), "the newsletter includes seven WebP photos when the Rust decoder is present");
                var viewer = Controls<System.Windows.Controls.RichTextBox>(w).Single(r => r.IsReadOnly);
                var first = photos.Single(p => p.ToolTip is "Photo 1");
                var last = photos.Single(p => p.ToolTip is "Photo 14");
                double extent = viewer.ExtentHeight;
                int Width(System.Windows.Controls.Image slot) => ((BitmapSource)slot.Source).PixelWidth;
                void Until(Func<bool> ready)
                {
                    var limit = Stopwatch.StartNew();
                    while (!ready() && limit.ElapsedMilliseconds < 4000) AwaitInbox(System.Threading.Tasks.Task.Delay(20));
                }
                Until(() => Width(last) < 150);
                Check(Width(last) < 150 && Width(first) > 400 && photos.All(p => p.ActualHeight > 0),
                    "a long message starts in full detail with small previews off screen");
                viewer.ScrollToEnd();
                Until(() => Width(last) > 400 && Width(first) < 150);
                Check(Width(last) > 400 && Width(first) < 150 && Math.Abs(viewer.ExtentHeight - extent) < 2 && hits == total,
                    "scrolling restores the last photo at full detail without a network request or layout shift");
                viewer.ScrollToHome();
                Until(() => Width(last) < 150 && Width(first) > 400);
                Check(Width(last) < 150 && Width(first) > 400 && hits == total, "returning to the first photo reuses the cached bytes");
            }
        }
        finally { w.prefs.Offline = true; w.PictureFixture = null; }
    }
}
