using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace LockedIn.Tests;

internal static partial class Program
{
    // Opt-in integration check, separate from the offline test suites. Compare
    // a copy from a pinned public source commit against the embedded icon.
    static void CheckPublishedIcon(string url)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(url,
            @"\Ahttps://raw\.githubusercontent\.com/[A-Za-z0-9_-]+/LockedIn/[a-f0-9]{40}/src/Assets/LockedIn\.png\z"))
            throw new ArgumentException("Use the public LockedIn icon URL at an exact source commit.");
        using var icon = Application.GetResourceStream(new Uri("pack://application:,,,/LockedIn;component/Assets/LockedIn.png")).Stream;
        using var local = new MemoryStream();
        icon.CopyTo(local);
        var fetched = RemotePictures.Fetch(new Uri(url), RemotePictures.MaxBytes, default).GetAwaiter().GetResult();
        Check(fetched != null && fetched.AsSpan().SequenceEqual(local.ToArray()) &&
            FileSafety.Decode(fetched, 560, external: true) is { IsFrozen: true },
            "public HTTPS picture passed address and TLS checks, matched the embedded image and decoded");
    }

    static void PictureTests()
    {
        var dir = Path.Combine(Root, "picture-tests");
        var user = new Account { Email = "recipient@example.invalid", Provider = Provider.Google };
        const string result = "mx.google.com; dmarc=pass (p=reject) header.from=example.invalid; spf=pass";
        const string html = "<p>Here is your update.</p><img src='https://media.example.invalid/cover.png' alt='Cover'>" +
            "<img src='https://media.example.invalid/cover.png' alt='Badge'><img width='1' src='https://media.example.invalid/t.png'>" +
            "<img style='opacity: 0' src='https://media.example.invalid/hidden.png'><img src='https://media.example.invalid/pixel.gif'>" +
            "<img src='http://media.example.invalid/http.jpg'><img src='https://127.0.0.1/local'><img src='https://machine.local/image'>" +
            "<div style='height:1px'><img src='https://media.example.invalid/small.png'></div><img src='https://media.example.invalid/active.svg'>";
        var bytes = Message("Weekly update", "trusted", html, "Authentication-Results: " + result + "\r\n");
        var data = MailCodec.Parse(bytes, forReader: true);
        Check(data.Body.Pictures.Count == 1 && Flat(data.Body.Nodes).Count(n => n.Tag == "picture") == 2 &&
            !data.Body.Text.Contains("https") && MailCodec.Parse(bytes, false).Body.Pictures.Count == 0,
            "only reader retains HTTPS pictures, suppressing known beacons, hidden images, scripts and local destinations");
        Check(new[] { "127.0.0.1", "10.1.2.3", "192.168.1.12", "100.64.2.2", "169.254.169.254", "172.17.2.2", "224.1.1.1", "198.18.0.1",
                "0.1.2.3", "::1", "::ffff:10.0.0.1", "fd00::1", "fe80::1", "2001:db8::2", "2002::1" }
            .All(v => !RemotePictures.PublicAddress(IPAddress.Parse(v))) &&
            RemotePictures.PublicAddress(IPAddress.Parse("8.8.8.8")) && RemotePictures.PublicAddress(IPAddress.Parse("2606:4700:4700::1111")),
            "picture network policy rejects private, loopback, link-local, tunneled and non-routable addresses");
        var prefs = new Preferences { Theme = Theme.Light, Arabic = false, ReadDelay = -1 };
        Check(!RemotePictures.Trusted(prefs, data, Provider.Google), "imported mail cannot use a copied authentication header to load content");
        data = data with { Summary = data.Summary with { Remote = "message" } };
        Check(RemotePictures.Trusted(prefs, data, Provider.Google) &&
            !RemotePictures.Trusted(prefs, data with { Authentication = null }, Provider.Google),
            "verified mail shows pictures by default while unverified mail requires an explicit choice");
        var flagged = MailCodec.Parse(Message("Warning", "warning", html, "Authentication-Results: " + result +
            "\r\nX-Forefront-Antispam-Report: SCL:5;CAT:PHSH;\r\n"), forReader: true);
        Check(!RemotePictures.Trusted(prefs, flagged with { Summary = data.Summary }, Provider.Google) &&
            !RemotePictures.Aligned("dmarc=pass header.from=example.invalid; compauth=fail; compauth=pass", data.Summary.Address, Provider.Microsoft) &&
            !RemotePictures.Aligned(result + "; header.from=elsewhere.invalid", data.Summary.Address, Provider.Google),
            "a spam warning, conflicting composite results or duplicate domain keeps automatic content off");
        var extraReply = MailCodec.Parse(Message("Multiple recipients", "multiple", html, "Authentication-Results: " + result +
            "\r\nReply-To: sender@example.invalid, other@elsewhere.invalid\r\n"), forReader: true);
        var laterWarning = MailCodec.Parse(Message("Filtered", "filtered", html, "Authentication-Results: " + result +
            "\r\nX-Spam-Flag: No\r\nX-Spam-Flag: Yes\r\n"), forReader: true);
        Check(!RemotePictures.Trusted(prefs, extraReply with { Summary = data.Summary }, Provider.Google) &&
            !RemotePictures.Trusted(prefs, laterWarning with { Summary = data.Summary }, Provider.Google),
            "a second mismatched reply address or a later provider warning keeps external content hidden");
        prefs.ListedPicturesOnly = true;
        Check(!RemotePictures.Trusted(prefs, data, Provider.Google), "the optional listed-only policy requires a Safe Senders match");
        prefs.Safe.Add("@example.invalid");
        Check(RemotePictures.Trusted(prefs, data, Provider.Google) &&
            RemotePictures.Aligned("spf=pass; dmarc=pass action=none header.from=example.invalid;compauth=pass", data.Summary.Address, Provider.Microsoft) &&
            !RemotePictures.Trusted(prefs, data with { SenderMismatch = true }, Provider.Google) &&
            !RemotePictures.Trusted(prefs, data with { Authentication = "mx.google.com; dmarc=pass header.from=other.invalid" }, Provider.Google) &&
            !RemotePictures.Trusted(prefs, data with { Authentication = "mx.google.com; dmarc=fail header.from=example.invalid" }, Provider.Google) &&
            !RemotePictures.Trusted(prefs, data, Provider.Imap), "the Safe Senders list alone cannot bypass provider authentication");
        Check(!RemotePictures.Aligned(result, data.Summary.Address, Provider.Microsoft) &&
            !RemotePictures.Aligned(result + "; dmarc=fail header.from=example.invalid", data.Summary.Address, Provider.Google) &&
            !RemotePictures.Aligned("mail.example.invalid; dmarc=pass header.from=example.invalid", data.Summary.Address, Provider.Google),
            "conflicting results or an unrelated reporting server cannot turn on automatic pictures");
        prefs.Block.Add(data.Summary.Address);
        Check(!RemotePictures.MayRequest(prefs, data.Summary), "a sender block prevents external pictures");
        prefs.Block.Clear();
        Check(!RemotePictures.MayRequest(prefs, data.Summary with { Folder = Folders.Junk }) &&
            !RemotePictures.MayRequest(new Preferences { Offline = true }, data.Summary), "offline and junk stay network silent");
        prefs.Safe.Clear();
        using (var db = new Vault(dir))
        {
            db.Save(prefs);
            db.SaveAccount(user, new Credentials());
            db.Store(data.Summary with { Account = user.Id, Remote = "message" }, data.Body.Text, bytes);
            var other = Message("Another message");
            db.Store(MailCodec.Parse(other).Summary with { Account = user.Id, Date = DateTimeOffset.Now.AddDays(-3) }, "Test", other);
        }
        using var icon = Application.GetResourceStream(new Uri("pack://application:,,,/LockedIn;component/Assets/LockedIn.png")).Stream;
        using var content = new MemoryStream();
        icon.CopyTo(content);
        var png = content.ToArray();
        bool clean = true;
        int calls = 0;
        using var handler = new Simulated((request, body) =>
        {
            calls++;
            clean &= request.RequestUri!.AbsoluteUri == "https://media.example.invalid/cover.png" && request.Method == HttpMethod.Get &&
                request.Headers.Authorization == null && !request.Headers.Contains("Cookie") && request.Headers.Referrer == null && body == "";
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            return response;
        });
        using var test = new HttpClient(handler);
        var window = Invisible(new MainWindow(dir, true) { PictureFixture = test });
        Await(window.CurrentQuery);
        void Pick(int index)
        {
            window.messages.SelectedIndex = index;
            Await(window.CurrentReading);
            Pump();
            Await(window.CurrentPictures);
            Pump();
        }
        Pick(0);
        var once = Controls<Button>(window).Single(x => x.Name == "LoadExternalPictures");
        Check(once.IsVisible && calls == 0, "untrusted mail shows the per-message choice without fetching pictures");
        Press(once);
        Await(window.CurrentPictures);
        Check(clean && calls == 1 && window.prefs.Safe.Count == 0 &&
            Controls<Image>(window).Count(x => x.IsVisible && x.ToolTip is "Cover" or "Badge" && x.Source is BitmapSource) == 2,
            "show once renders both image positions via a single anonymous request without persisting trust");
        Pick(1);
        window.prefs.Safe.Add("sender@example.invalid");
        Pick(0);
        Check(calls == 2 && clean && Named<Button>(window, "Show content").IsVisible &&
            !Controls<TextBlock>(window).Any(t => t.IsVisible && t.Text == "External content is hidden."),
            "verified Safe Sender keeps Show content available after automatically loading pictures");
        Capture((FrameworkElement)window.Content, "trusted-pictures");
        window.vault.Modify(window.rows[1].Id, Change.Flag, "1");
        window.Reload(window.Selected!.Id);
        Await(window.CurrentQuery);
        Await(window.CurrentReading);
        Await(window.CurrentPictures);
        Check(calls == 2 && window.rows[1].Flag && Controls<Image>(window).Any(x => x.ToolTip is "Cover" && x.Source != null),
            "an unrelated mailbox change updates the list without reloading the reader or requesting pictures again");
        Pick(1);
        window.prefs.SafePictures = false;
        Pick(0);
        Check(calls == 2 && Controls<Button>(window).Any(x => x.IsVisible && x.Name == "LoadExternalPictures"),
            "turning off automatic pictures restores the manual choice");
        Pick(1);
        window.prefs.SafePictures = true;
        using var delayed = new DelayedPicture();
        using var slow = new HttpClient(delayed);
        window.PictureFixture = slow;
        window.messages.SelectedIndex = 0;
        Await(window.CurrentReading);
        Await(delayed.Start.Task);
        var pending = window.CurrentPictures;
        Pick(1);
        Await(pending);
        Check(delayed.Cancelled && !Controls<Image>(window).Any(x => x.ToolTip is "Cover" or "Badge"), "switching messages cancels a slow picture and never inserts it into another mail");
        window.PictureFixture = test;
        window.vault.Run("UPDATE letters SET addr=@0 WHERE remote='message'", "changed@example.invalid");
        window.prefs.Safe.Add("changed@example.invalid");
        window.Reload();
        Await(window.CurrentQuery);
        Pick(0);
        Check(calls == 2 && Controls<Button>(window).Any(x => x.IsVisible && x.Name == "LoadExternalPictures") &&
            !Controls<Button>(window).Any(x => x.IsVisible && x.Name == "TrustPictureSender"),
            "different sender addresses in the cache and message force a manual picture choice");
        window.Close();
        Pump();
        using var redirect = new HttpClient(new Simulated((_, _) => new HttpResponseMessage(HttpStatusCode.Redirect)
        { Headers = { Location = new Uri("https://other.example.invalid/img.png") } }));
        Check(RemotePictures.Fetch(data.Body.Pictures.Single(), 2000, default, redirect).GetAwaiter().GetResult() == null,
            "a cross-host redirect is rejected by the reader");
    }

    sealed class DelayedPicture : HttpMessageHandler
    {
        public readonly TaskCompletionSource Start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Start.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            throw new InvalidOperationException();
        }
    }
}
