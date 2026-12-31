using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;

namespace LockedIn.Tests;

internal static partial class Program
{
    // A synthetic, image-led newsletter with common email table scaffolding.
    // The picture elements intentionally sit inside zero-size text wrappers.
    const string NewsletterMarkup = """
        <html><head><style>
        .billboard { background: #18305a url('//media.example.invalid/night.png') center / cover no-repeat; }
        .title { font-size: 22px; font-weight: bold; color: #fff; }
        .hidden { display: none !important; }
        </style></head><body bgcolor="#E9EFF7">
        <div style="display:none;max-height:0;overflow:hidden">Preheader</div>
        <table width="100%" cellspacing="0" cellpadding="0" border="0" role="presentation"><tr><td align="center">
        <table width="600" style="width:100%;max-width:600px" cellspacing="0" cellpadding="0" border="0" bgcolor="#ffffff">
        <tr><td align="center" style="font-size:0;line-height:0;padding:0">
          <a href="https://news.example.invalid/"><img width="600" alt="Hills" style="width:100%;max-width:600px;height:auto;display:block" src="https://media.example.invalid/hills.png"></a>
        </td></tr>
        <tr><td class="billboard" height="110" align="center"><p class="title">Explore the valley</p></td></tr>
        <tr><td align="center" style="font-size:0px;line-height:0px;">
           <table width="100%" cellpadding="0" cellspacing="0" border="0"><tr>
           <td style="font-size:0px" align="center"><img width="200" alt="Sunset" src="//media.example.invalid/sunset.png"></td>
           <td style="font-size:0px" align="center"><img width="200" alt="Sunrise" data-src="https://media.example.invalid/sunrise.png"></td>
           <td style="font-size:0px" align="center"><img width="200" alt="Lake" srcset="https://media.example.invalid/lake.png 1x, https://media.example.invalid/lake-big.png 2x"></td>
           </tr></table>
        </td></tr>
        <tr><td style="padding:14px;color:rgb(31, 50, 76);text-align:center;font-size:16px"><b>Was this edition helpful?</b></td></tr>
        <tr><td align="center" style="font-size:0px;line-height:0" height="38" background="https://media.example.invalid/night.png">&nbsp;</td></tr>
        <tr><td class="hidden">Hidden preview</td></tr>
        <tr><td bgcolor="#182543" style="padding:12px;text-align:center;color:white">FIELD NOTES</td></tr>
        </table></td></tr></table></body></html>
        """;

    static byte[] Landscape(int width, int height, Color sky, Color hills)
    {
        var picture = new DrawingVisual();
        using (var dc = picture.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(sky), null, new Rect(0, 0, width, height));
            dc.DrawEllipse(Brushes.LightYellow, null, new Point(width * .70, height * .34), height * .18, height * .18);
            dc.DrawEllipse(new SolidColorBrush(hills), null, new Point(width * .18, height * 1.18), width * .68, height * .65);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(18, 52, 72)), null, new Point(width * .84, height * 1.28), width * .72, height * .61);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        return stream.ToArray();
    }

    static void NewsletterTests(bool stress = false)
    {
        var dir = Path.Combine(Root, "newsletter");
        var message = Message("دليل الرحلات الشتوية", "winter", NewsletterMarkup);
        var parsed = MailCodec.Parse(message, forReader: true);
        var account = new Account { Email = "reader@example.invalid", Provider = Provider.Microsoft };
        const string verifiedHeaders = "Authentication-Results: spf=pass; dmarc=pass action=none header.from=example.invalid;compauth=pass reason=100\r\n";
        var verified = Message("Newsletter", "verified", NewsletterMarkup, verifiedHeaders);
        var unsafeMail = Message("Unverified", "suspicious", NewsletterMarkup, verifiedHeaders + "X-MS-Exchange-Organization-SCL: 7\r\n");
        using (var db = new Vault(dir))
        {
            db.Save(new Preferences { Theme = Theme.Dark, Width = 1440, Height = 920, Arabic = false, ReadDelay = -1 });
            db.SaveAccount(account, new Credentials());
            db.Store(parsed.Summary with { Account = account.Id, Remote = "winter" }, parsed.Body.Text, message);
            db.Store(MailCodec.Parse(verified).Summary with { Account = account.Id, Remote = "trusted", Date = DateTimeOffset.Now.AddMinutes(-10) }, parsed.Body.Text, verified);
            db.Store(MailCodec.Parse(unsafeMail).Summary with { Account = account.Id, Remote = "flagged", Date = DateTimeOffset.Now.AddMinutes(-20) }, parsed.Body.Text, unsafeMail);
        }
        var pictures = new System.Collections.Generic.Dictionary<string, byte[]>
        {
            ["/hills.png"] = Landscape(1200, 300, Color.FromRgb(255, 185, 112), Colors.CadetBlue),
            ["/night.png"] = Landscape(600, 120, Color.FromRgb(36, 67, 123), Colors.DarkSlateBlue),
            ["/sunset.png"] = Landscape(400, 208, Colors.LightSalmon, Colors.IndianRed),
            ["/sunrise.png"] = Landscape(400, 208, Colors.PeachPuff, Colors.DarkGoldenrod),
            ["/lake.png"] = Landscape(400, 208, Colors.PowderBlue, Colors.CadetBlue)
        };
        int hits = 0, unavailable = 0;
        using var client = new HttpClient(new Simulated((request, _) =>
        {
            System.Threading.Interlocked.Increment(ref hits);
            if (request.RequestUri!.AbsolutePath == "/lake.png" && System.Threading.Interlocked.Exchange(ref unavailable, 0) == 1)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (request.RequestUri!.Host != "media.example.invalid" || !pictures.TryGetValue(request.RequestUri.AbsolutePath, out var payload))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            response.Content.Headers.ContentType = new("image/png");
            return response;
        }));
        var window = Invisible(new MainWindow(dir, true) { PictureFixture = client });
        Await(window.CurrentQuery);
        window.messages.SelectedIndex = 0;
        Await(window.CurrentReading);
        Pump();
        var reader = Controls<RichTextBox>(window).Single(x => x.IsReadOnly);
        // The page has its own entrance fade in addition to the mail click
        // transition. Sample exact color values only once it has finished.
        var until = System.Diagnostics.Stopwatch.StartNew();
        for (DependencyObject? element = reader; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is not UIElement visual) continue;
            while (visual.Opacity < 1 && until.ElapsedMilliseconds < 2000)
                Await(System.Threading.Tasks.Task.Delay(16));
        }
        Capture((FrameworkElement)window.Content, "newsletter-hidden");
        var show = Controls<Button>(window).SingleOrDefault(x => x.Name == "LoadExternalPictures");
        Check(hits == 0 && show is { IsVisible: true, IsEnabled: true } && show.ActualWidth > 0 &&
            AutomationProperties.GetName(show) == "Show content" && !parsed.Body.Text.Contains("Hidden preview") && !parsed.Body.Text.Contains("Preheader"),
            "untrusted picture newsletter provides Show content above the body before any network request");
        Press(show!);
        Await(window.CurrentPictures);
        Capture((FrameworkElement)window.Content, "newsletter");
        Capture(reader, "newsletter-body");
        Check(hits == 5 && parsed.Body.Pictures.Count == 5 && Controls<Image>(reader).Count(x => x.Source is BitmapSource) == 4,
            "ordinary, lazy, alternate and protocol-relative images load with both background placements in five requests");
        var wide = Controls<Image>(reader).Single(x => x.ToolTip is "Hills");
        Check(wide.ActualWidth is >= 550 and <= 601 && Math.Abs(wide.ActualWidth / wide.ActualHeight - 4) < .05 &&
            Controls<Image>(reader).Where(i => i != wide).All(i => i.ActualWidth is >= 175 and <= 201 && i.ActualHeight is >= 85 and <= 108),
            "the linked banner and three thumbnails retain aspect ratios and fit their columns");
        Check(CountPixels("newsletter", 0xffb970) > 18000 && CountPixels("newsletter", 0x24437b) > 15000 &&
            CountPixels("newsletter", 0x182543) > 16000 && CountPixels("newsletter-hidden", 0x24437b) == 0 &&
            CountPixels("newsletter-hidden", 0x18305a) > 18000, "actual WPF pixels show the banner, CSS background, legacy graphic strip and fallback colors");
        Press(show!);
        Press(Named<Button>(window, "Hide external content"));
        Capture((FrameworkElement)window.Content, "newsletter-paused");
        Check(hits == 5 && CountPixels("newsletter-paused", 0x24437b) == 0 &&
            CountPixels("newsletter-paused", 0xffb970) == 0 && CountPixels("newsletter-paused", 0x18305a) > 18000,
            "hiding content restores the fallback background as well as hiding the inline banner");
        Press(show!);
        Capture((FrameworkElement)window.Content, "newsletter-restored");
        Check(hits == 5 && CountPixels("newsletter-restored", 0x24437b) > 15000 &&
            CountPixels("newsletter-restored", 0xffb970) > 18000,
            "Show content restores both kinds of images locally without repeating the downloads");
        window.Width = 1140;
        Await(System.Threading.Tasks.Task.Delay(270));
        Await(window.CurrentReading);
        Capture((FrameworkElement)window.Content, "newsletter-narrow");
        Check(wide.ActualWidth < 530 && wide.ActualWidth > 190 && Math.Abs(wide.ActualWidth / wide.ActualHeight - 4) < .1 &&
            hits == 5 && CountPixels("newsletter-narrow", 0xffb970) > 4000,
            "narrowing the live reading pane resizes the artwork without another download");
        void Open(int index)
        {
            window.messages.SelectedIndex = index;
            Await(window.CurrentReading);
            Pump();
            Await(window.CurrentPictures);
            Pump();
        }
        Open(1);
        Check(hits == 10 && window.prefs.Safe.Count == 0 && window.vault.LoadPreferences().Safe.Count == 0 &&
            Named<Button>(window, "Show content").IsVisible &&
            Controls<Image>(window).Any(x => x.ToolTip is "Hills" && x.Source is BitmapSource),
            "verified Microsoft mail shows all content on first open without adding any permanent trust record");
        Open(2);
        Check(hits == 10 && Named<Button>(window, "Show content").IsVisible, "a provider warning prevents loading even for the same authenticated address");
        unavailable = 1;
        Press(Named<Button>(window, "Show content"));
        Await(window.CurrentPictures);
        Check(hits == 15 && Named<Button>(window, "Try again").IsVisible && Controls<Image>(window).Count(i => i.IsVisible && i.ToolTip is "Sunset" or "Sunrise") == 2,
            "a partial failure keeps other pictures visible and offers an explicit retry");
        Press(Named<Button>(window, "Try again"));
        Await(window.CurrentPictures);
        Check(hits == 16 && Named<Button>(window, "Show content").IsVisible && !Named<Button>(window, "Try again").IsVisible &&
            Controls<Image>(window).Any(i => i.ToolTip is "Lake" && i.IsVisible), "retry requests only the failed picture");
        if (stress)
        {
            const int iterations = 60;
            var previews = new WeakReference[iterations];
            var photos = new WeakReference[iterations];
            int before = hits;
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            void ReadOnce(int i)
            {
                Open(1);
                var preview = Controls<RichTextBox>(window).Single(r => r.IsReadOnly);
                var banner = Controls<Image>(preview).Single(x => x.ToolTip is "Hills");
                if (!banner.IsVisible || banner.Source is not BitmapSource) throw new InvalidOperationException("Missing banner.");
                previews[i] = new WeakReference(preview);
                photos[i] = new WeakReference(banner.Source);
                Open(2);
                if (!Named<Button>(window, "Show content").IsVisible) throw new InvalidOperationException("Missing content choice.");
            }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < iterations; ++i) ReadOnce(i);
            Check(hits - before == iterations * 5, "60 verified and 60 flagged previews use exactly five requests per verified message");
            Console.WriteLine($"STRESS navigation_ms={timer.ElapsedMilliseconds} loads={hits - before}");
            // This is a reachability test. Forced collections here are separate
            // from the wall-clock idle and allocation measurements.
            for (int pass = 0; pass < 6; ++pass)
            {
                Await(System.Threading.Tasks.Task.Delay(260));
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Pump();
                if (previews.All(p => !p.IsAlive) && photos.All(p => !p.IsAlive)) break;
            }
            Console.WriteLine($"STRESS retained_previews={previews.Count(p => p.IsAlive)} retained_banners={photos.Count(p => p.IsAlive)}");
            Check(previews.All(p => !p.IsAlive) && photos.All(p => !p.IsAlive),
                "all 60 detached readers and banner bitmaps can be collected");
        }
        int prior = hits;
        window.prefs.Offline = true;
        Open(1);
        Check(hits == prior && Named<Button>(window, "Show content").IsVisible &&
            Controls<TextBlock>(window).Any(t => t.Text.Contains("working offline")), "offline newsletter explains why downloads are unavailable");
        Press(Named<Button>(window, "Show content"));
        Check(hits == prior && Named<Button>(window, "View as text").IsVisible && !Named<Button>(window, "Hide external content").IsVisible,
            "offline Show content opens local options without starting any downloads");
        window.Close();
        Pump();
        Ui.ApplyTheme(new Preferences { Theme = Theme.Light, Arabic = false });
        EmbeddedContentTests();
    }

    // Check rasterized output. A non-null WPF Image.Source can still be clipped
    // or covered by a wrapping table, especially in a narrow reading pane.
    static int CountPixels(string name, int rgb)
    {
        using var file = File.OpenRead(Path.Combine("artifacts", "previews", name + ".png"));
        var image = new PngBitmapDecoder(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        var pixels = new int[image.PixelWidth * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels.Count(px => (uint)px >> 24 == 255 && (px & 0xffffff) == rgb);
    }
}
