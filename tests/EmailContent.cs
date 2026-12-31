using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MimeKit;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void EmbeddedContentTests()
    {
        var png = Landscape(280, 104, Colors.PowderBlue, Colors.LightSeaGreen);
        var data = "data:image/png;base64," + Convert.ToBase64String(png);
        var account = new Account { Email = "reader@example.invalid" };
        var document = new Composition
        {
            Account = account.Id, From = account.Address, To = "reader2@example.invalid", Subject = "Illustrations",
            Html = "<body bgcolor='#abc'><div style='font-size:0px'>" +
                "<a href='https://store.example.invalid'><img src='cid:%3Cpicture%40mail.invalid%3E' alt='CID' width='112'></a>" +
                "<img src='https://assets.example.invalid/media/banner.png' data-src='https://assets.example.invalid/unused.png' alt='Located' width='112'>" +
                "<img src='" + data + "' alt='Embedded' width='112'></div>" +
                "<div style=\"padding:12px;background-color:#15405a;background-image:url('cid:picture%40mail.invalid');background-position:right top;background-size:cover;height:100px\">" +
                "<p style='color:#ffffff;text-align:center'>Offline illustrations</p></div></body>",
            Files = [new FilePart("picture.png", "image/png", png, "picture@mail.invalid", true),
                new FilePart("banner.png", "image/png", png, "cover@mail.invalid", true)]
        };
        using var mime = MailCodec.Build(document, account);
        var second = mime.BodyParts.Single(x => x.ContentId == "cover@mail.invalid");
        second.ContentId = null;
        second.ContentLocation = new Uri("https://assets.example.invalid/media/banner.png");
        var raw = MailCodec.Bytes(mime);
        var parsed = MailCodec.Parse(raw, forReader: true);
        var nodes = Flat(parsed.Body.Nodes).ToList();
        Check(parsed.Body.Pictures.Count == 0 && nodes.Count(x => x.Tag == "img") == 3 && parsed.Body.Embedded?.Count == 1 &&
            nodes.Any(x => x.Layout?.Backdrop is { External: false, Key: "picture@mail.invalid" }) && parsed.Files.Count(x => x.Inline) == 2,
            "escaped Content-ID, local Content-Location, base64 and a reused CID background resolve without external requests");
        Check(!parsed.Body.Text.Contains("data:") && !parsed.Body.Text.Contains("http") &&
            !MailCodec.Respond(parsed, account, 1, true).Plain.Contains("assets.example.invalid") &&
            MailCodec.Parse(raw, false).Body.Embedded == null, "image sources stay out of indexed mail and quoted text");
        var graphics = new ReaderGraphics(parsed.Body, parsed.Files, false);
        var owner = new Window { Width = 460, Height = 375, Background = Brushes.White };
        var viewer = new RichTextBox(RichMail.Reader(owner, parsed.Body, graphics))
        {
            IsReadOnly = true, IsDocumentEnabled = true, IsUndoEnabled = false,
            Template = (ControlTemplate)Application.Current.FindResource("MessageBodyChrome"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        graphics.Attach(viewer);
        owner.Content = viewer;
        Invisible(owner);
        Capture(viewer, "embedded");
        Check(Controls<Image>(viewer).Count(i => i.IsVisible && i.Source is BitmapSource { IsFrozen: true }) == 3 &&
            graphics.Missing == 0 && graphics.Targets.Count == 0 && CountPixels("embedded", 0xb0e0e6) > 6500,
            "offline WPF preview displays three local images and the local graphic behind text");
        Check(viewer.Document.Blocks.OfType<Section>().SelectMany(x => x.Blocks.OfType<Section>())
            .Any(x => x.Background is ImageBrush { ImageSource: DrawingImage { IsFrozen: true }, AlignmentX: AlignmentX.Right,
                AlignmentY: AlignmentY.Top, Stretch: Stretch.UniformToFill }),
            "a bright local backdrop behind white text keeps its alignment and gains a contrast overlay");
        owner.Close();
        Pump();
        var junk = new ReaderGraphics(parsed.Body, parsed.Files, true);
        var junkOwner = new Window();
        _ = RichMail.Reader(junkOwner, parsed.Body, junk);
        Check(junk.Targets.Count == 0 && junk.RemainingPixels == 3_200_000, "Junk suppresses embedded graphics without decoding them");
        junkOwner.Close();

        const string privacy = """
            <html><head>
            <style>
            @import 'https://assets.example.invalid/ignore.css';
            .hidden { display: none !important; }
            td.hero {background:#124 url(https://assets.example.invalid/hero.jpg) center/cover}
            .unused {background:url(https://assets.example.invalid/unused.png)}
            [data-secret] {background:url(https://assets.example.invalid/disallowed.png)}
            @media (min-width:1px) {.mobile {background:url(https://assets.example.invalid/mobile.png)}}
            </style>
            </head>
            <body bgcolor="#eee">
            <div class="hidden"><img src="https://assets.example.invalid/hidden.png"></div>
            <div style="max-height:0 !important"><img src="https://assets.example.invalid/preheader.png"></div>
            <div style="width:1px;background-image:url(https://assets.example.invalid/one.png)"></div>
            <div style="visibility:hidden;background-image:url(https://assets.example.invalid/hidden2.png)"></div>
            <div style="background-image:url(https://assets.example.invalid/blank.png)"><span>  </span></div>
            <span style="background-image:url(https://assets.example.invalid/no-content.png);height:400px"></span>
            <div style="height:.5px;background-image:url(https://assets.example.invalid/sliver.png)">X</div>
            <p style="background-size:url(https://assets.example.invalid/invalid.png)">Visible</p>
            <p style="background-image:url(https://assets.example.invalid/overridden.png); background:#123">Text</p>
            <img style="opacity:0%" src="https://assets.example.invalid/invisible.png">
            <div class="mobile" data-secret="a">Visible</div>
            <table><tr><td class="hero" style="font-size:0px;line-height:0">
                Invisible words
                <a href="javascript:void(0)"><img src="//assets.example.invalid/hero.jpg" alt="Legitimate"></a>
                <span style="font-size:12px">Visible words</span>
            </td></tr></table>
            <img src="data:image/svg+xml;base64,PHN2ZyAvPg==">
            <img src="data:image/png;base64,PGh0bWw+PGhlYWQ+PC9oZWFkPjwvaHRtbD4=">
            <img src="file:///C:/test/local.png">
            <img width="1" height="1" src="https://assets.example.invalid/t.gif">
            <img src="https://assets.example.invalid/tracking/picture.png">
            <img src="http://assets.example.invalid/cleartext.jpg">
            <img src="https://127.0.0.1/x">
            <img src="https://lan.internal/x">
            <img src="https://example.invalid:8000/hi.jpg">
            <img src="https://assets.example.invalid/x.svg">
            <iframe src="https://assets.example.invalid/embed"></iframe>
            <svg><image href="https://assets.example.invalid/vector.png"/></svg>
            </body></html>
            """;
        var safe = MailCodec.Parse(Message("Safety", html: privacy), forReader: true);
        Check(safe.Body.Pictures.Count == 1 && safe.Body.Pictures.Single().AbsolutePath == "/hero.jpg" &&
            safe.Body.Embedded!.Count == 0 && safe.Body.DisabledLinks == 1 && safe.Body.Text.Contains("Visible words") &&
            !safe.Body.Text.Contains("Invisible words") && Flat(safe.Body.Nodes).Single(x => x.Tag == "td").Layout?.Fill == "#112244",
            "simple style rules work inside spacing cells without loading hidden, unused, active, conditional, insecure or private sources");
        var strips = MailCodec.Parse(Message("Strips", html: """
            <body>
            <div style="height:90px;background-image:url('https://assets.example.invalid/spring(1).png')"></div>
            <div style="background:linear-gradient(to right, #024 0%, #abcdef 100%);padding:12px 16px">Welcome</div>
            <div style="background-image:linear-gradient(#036,#048); background-image:none">Text</div>
            </body>
            """), forReader: true);
        var stripNodes = Flat(strips.Body.Nodes).Where(n => n.Tag == "div").ToArray();
        Check(strips.Body.Pictures.Single().AbsolutePath == "/spring(1).png" &&
            stripNodes[0].Layout is { Height: 90, Backdrop.External: true } &&
            stripNodes[1].Layout?.Gradient == ("#002244", "#abcdef", 0d) && !stripNodes[2].Layout!.Painted,
            "a sized empty graphic strip, a quoted image URL, a linear gradient and a style reset are preserved");
        var stripWindow = new Window();
        var stripGraphics = new ReaderGraphics(strips.Body, strips.Files, false);
        var stripView = RichMail.Reader(stripWindow, strips.Body, stripGraphics);
        Check(stripGraphics.Targets.Count == 1 && stripView.Blocks.OfType<Section>().Any(x =>
            x.Background is LinearGradientBrush { IsFrozen: true, GradientStops.Count: 2 } && x.Padding.Top == 12 && x.Padding.Right == 16),
            "the WPF reader paints both gradient stops with the declared insets and reserves a separate remote strip");
        stripWindow.Close();
        var images = string.Concat(Enumerable.Range(0, 200).Select(i => $"<img src='https://assets.example.invalid/{i}.jpg'>"));
        var bounded = MailCodec.Parse(Message("Bounded", html: images), forReader: true);
        Check(bounded.Body.Pictures.Count == RemotePictures.MaxImages && bounded.Body.BlockedImages == 200 - RemotePictures.MaxImages,
            "picture count remains capped on very long newsletters");
        string signed = "https://assets.example.invalid/hero.jpg?value=" + new string('a', 2500);
        var longUrl = MailCodec.Parse(Message("Link", html: $"<img src='{signed}'><img src='{signed}{new string('b', 6100)}'>"), forReader:true);
        Check(longUrl.Body.Pictures.Count == 1 && !SafeContent.Link(signed, out _), "long image URLs have their own upper bound and cannot change external link policy");
        Check(FileSafety.Decode(png, 140, external: true, maxPixels: 3000) is { } scaled &&
            scaled.PixelWidth * scaled.PixelHeight <= 3000 && FileSafety.Decode(png, 1, external: true, maxPixels: 0) == null,
            "limited pixel space downscales an image within the available budget");
        Check(FileSafety.Decode("<html>active payload</html>"u8.ToArray(), 200, true) == null &&
            FileSafety.Decode(Landscape(1, 16, Colors.Transparent, Colors.Transparent), 150, true) == null,
            "declared raster content still requires a valid non-tiny image");
        PictureResponseTests(png);
        WebPPictureTests();
    }

    static void WebPPictureTests()
    {
        // Solid swatches produced from RGB (23, 111, 165) with image-webp
        // 0.2.5. The right half of the transparent swatches has alpha 82.
        const string badge = "UklGRpgAAABXRUJQVlA4TIsAAAAvH8ADAM1VICICHogEAAAAAIABAAAAAAAAAAAAAAAAgAEAAAAAAAAAAAAAAAAAAAAAAAAABHggAQAAAAAA5x8AAAAAAAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAA4IEEAAAAAACcfwAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABA5Ic+AA==";
        const string alpha = "UklGRsIAAABXRUJQVlA4TLYAAAAvH8ADEM1VICICHsgmAAAAAIABAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAACcMADCQAAAAAAOP8AAAAAAAAAAAAAAAAAAAAAAAAAAIAAAAAAAAAAAAAAAA8kAAAAAADg/AMAAAAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPJAAAAAAAIDzDwAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAADIDR5CbQ==";
        const string lossy = "UklGRj4AAABXRUJQVlA4IDIAAAAQAQCdASogABAAD/gOAAAPBAD++NAL//3Bx//cHH/9wcfvW///f6r/+/1X/9/qv9oQAA==";
        const string lossyAlpha = "UklGRpAAAABXRUJQVlA4WAoAAAAQAAAAHwAADwAAQUxQSDcAAAABzVUgIgIeiCAAAAAAgAAAAAAAAAAAAAAYAAAAAAAAAAAAAAAAAAAAAAAAAAAAAwYwEBFZK94GAFZQOCAyAAAAEAEAnQEqIAAQAA/4DgAADwQA/vjQC//9wcf/3Bx//cHH71v//3+q//v9V//f6r/aEAA=";
        const string small = "UklGRhwAAABXRUJQVlA4TBAAAAAvAAAAAM1VICICfStqbSIB";
        bool advertised = false;
        using var transport = new HttpClient(new Simulated((request, _) =>
        {
            advertised = request.Headers.Accept.Any(a => a.MediaType == "image/webp");
            var response = ReplyBytes(Convert.FromBase64String(badge));
            response.Content.Headers.ContentType = new("image/webp");
            return response;
        }));
        var bytes = RemotePictures.Fetch(new Uri("https://static.example.invalid/photo.webp"), 1024, default,
            transport).GetAwaiter().GetResult();
        Check(advertised == RustCore.Enabled && bytes != null && FileSafety.ImageType(bytes),
            "requests advertise WebP only when the bundled decoder is available");
        if (!RustCore.Enabled) return;
        foreach (var value in new[] { badge, alpha, lossy, lossyAlpha })
        {
            bool transparent = value == alpha || value == lossyAlpha;
            var bitmap = FileSafety.Decode(Convert.FromBase64String(value), 32, true, maxPixels: 128);
            var pixels = new byte[16 * 8 * 4];
            bitmap?.CopyPixels(pixels, 16 * 4, 0);
            Check(bitmap is { IsFrozen: true, PixelWidth: 16, PixelHeight: 8 } && pixels[3] == 255 &&
                pixels[^1] == (transparent ? 82 : 255) && Math.Abs(pixels[0]-165) < 16 &&
                Math.Abs(pixels[1]-111) < 16 && Math.Abs(pixels[2]-23) < 16,
                "bounded WebP preview preserves " + (transparent ? "transparency" : "opaque pixels") +
                (value == lossy || value == lossyAlpha ? " with lossy VP8" : " with lossless VP8L"));
        }
        Check(FileSafety.Decode(Convert.FromBase64String(small), external: true) == null &&
            FileSafety.Decode(bytes![..^1], external: true) == null && RustCore.WebPPixels(bytes!, 10000, 10000) == null,
            "WebP rejects tiny remote images, truncation and over-budget output");
        var body = MailCodec.Parse(Message("Swatches", html:
            $"<div style='height:80px;background-image:url(data:image/webp;base64,{badge})'></div>" +
            $"<img width='64' src='data:image/webp;base64,{alpha}' alt='Swatch'>"), forReader: true);
        var graphics = new ReaderGraphics(body.Body, body.Files, false);
        var owner = new Window { Width = 420, Height = 280 };
        var viewer = new RichTextBox(RichMail.Reader(owner, body.Body, graphics)) { IsReadOnly = true };
        graphics.Attach(viewer);
        owner.Content = viewer;
        Invisible(owner);
        Capture(viewer, "webp-swatches");
        Check(graphics.Missing == 0 && graphics.Targets.Count == 0 && CountPixels("webp-swatches", 0x176fa5) > 14_000 &&
            Controls<Image>(viewer).Any(i => i.IsVisible && i.ToolTip is "Swatch" && i.ActualWidth >= 63),
            "WebP background and inline art paint native WPF pixels without a Windows codec or network traffic");
        owner.Close();
        Pump();
    }

    static void PictureResponseTests(byte[] png)
    {
        var uri = new Uri("https://assets.example.invalid/header");
        (int Hits, byte[]? Data) Redirect(string location)
        {
            int hits = 0;
            using var client = new HttpClient(new Simulated((request, _) =>
            {
                if (++hits == 1)
                    return new HttpResponseMessage(HttpStatusCode.Redirect)
                    { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };
                if (request.Headers.Authorization != null || request.Headers.Referrer != null || request.Headers.Contains("Cookie"))
                    throw new InvalidOperationException();
                var response = ReplyBytes(png);
                response.Content.Headers.ContentType = new("application/octet-stream");
                return response;
            }));
            var bytes = RemotePictures.Fetch(uri, RemotePictures.MaxBytes, default, client).GetAwaiter().GetResult();
            return (hits, bytes);
        }
        var redirected = Redirect("/images/header.png");
        Check(redirected.Hits == 2 && redirected.Data!.AsSpan().SequenceEqual(png) && FileSafety.Decode(redirected.Data!, external:true) != null,
            "safe same-host relative redirects and binary CDN replies pass signature and dimension checks");
        Check(new[] { "https://other.example.invalid/ad", "http://assets.example.invalid/unsafe", "https://127.0.0.1/",
            "//assets.example.invalid:8443/content", "/pixel.gif", "/unsafe.svg", "/header" }.All(x => Redirect(x) is (1, null)),
            "rejected redirect destinations receive zero follow-up requests");
        int hops = 0;
        using var cycle = new HttpClient(new Simulated((_, _) => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
        { Headers = { Location = new Uri("/change" + ++hops, UriKind.Relative) } }));
        Check(RemotePictures.Fetch(uri, 8192, default, cycle).GetAwaiter().GetResult() == null && hops == 3,
            "even valid HTTPS destinations stop after two same-origin redirects");
        using var tooLarge = new HttpClient(new Simulated((_, _) => ReplyBytes(png)));
        Check(RemotePictures.Fetch(uri, 32, default, tooLarge).GetAwaiter().GetResult() == null,
            "the remaining message byte budget applies before accepting an image response");
        using var unsupported = new HttpClient(new Simulated((_, _) =>
        {
            var response = ReplyBytes(png);
            response.Content.Headers.ContentType = new("image/svg+xml");
            return response;
        }));
        Check(RemotePictures.Fetch(uri, RemotePictures.MaxBytes, default, unsupported).GetAwaiter().GetResult() == null,
            "a document or active media type is never passed to the raster decoder");
    }
}
