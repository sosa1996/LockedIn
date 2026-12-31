using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Automation;

namespace LockedIn.Tests;

internal static partial class Program
{
    // Synthetic notifications using different ways to size a link. No real
    // URLs, private HTML or images are needed to exercise the native reader.
    static void ActionLayoutTests()
    {
        const string alert = """
            <html><head><style>
              p {font-size:16px;line-height:1.5;margin:0;color:#171717}
              a {color:#0067d6;text-decoration:none}
              .primary {background:#000;color:#fff;border-radius:8px;display:inline-block;
                padding:12px 20px;text-align:center;font-size:16px;font-weight:500}
            </style></head><body bgcolor="#ffffff">
            <table width="100%" bgcolor="#ffffff"><tr><td align="center" style="padding:32px 16px">
              <table width="100%" style="max-width:600px"><tr><td bgcolor="#ffffff"><div style="text-align:left">
                <div style="margin-bottom:48px"><strong style="font-size:21px">Evergreen</strong></div>
                <table width="100%"><tr><td style="padding:8px 4px">
                  <p style="margin-bottom:16px"><strong>A new project is ready to review</strong></p>
                  <p>Your team has uploaded the first set of drawings. Open the new collection to review the files or
                  <a href="https://design.example.invalid/overview">see what changed</a> in the latest update.</p>
                </td></tr></table>
                <table width="100%" style="margin:32px 0"><tr><td style="padding:8px 4px">
                  <table><tr><td><a class="primary" href="https://design.example.invalid/review">Open project</a></td></tr></table>
                </td></tr></table>
                <table width="100%"><tr><td style="padding:8px 4px">
                  <p style="margin-bottom:16px"><strong>Reviewing drawings</strong></p>
                  <p>Compare revisions side by side in the <a href="https://design.example.invalid/guide">drawing viewer</a>.</p>
                </td></tr></table>
                <hr style="margin:44px 0 32px">
                <p style="font-size:14px;color:#7d7d7d">You receive these updates because you joined this project.</p>
              </div></td></tr></table>
            </td></tr></table></body></html>
            """;
        const string rewards = """
            <html><body style="margin:0;background:#fafafa">
            <table width="520" bgcolor="#ffffff"><tr><td align="center" style="padding:16px">
              <div style="color:#8529cd;font-weight:bold;font-size:28px">Everyday</div>
            </td></tr>
            <tr><td><img src="https://art.example.invalid/spacer.gif" width="520" height="15" alt=""></td></tr>
            <tr><td><table width="520"><tr>
              <td><img src="http://art.example.invalid/space.gif" width="20" height="50" alt=""></td>
              <td width="480" align="center"><table width="480">
                <tr><td align="left" style="font-size:22px;font-weight:bold">Points earned</td>
                    <td align="right" style="font-size:22px">350</td></tr>
                <tr><td colspan="2"><img src="http://art.example.invalid/space.gif" width="50" height="20" alt=""></td></tr>
                <tr><td align="left" style="font-size:22px;font-weight:bold">New balance</td>
                    <td align="right" style="font-size:22px">1,250</td></tr>
                <tr><td colspan="2"><img src="https://art.example.invalid/spacer.gif" width="480" height="40"></td></tr>
                <tr><td colspan="2" align="center" style="font-size:22px;line-height:32px">You can use your points on your next order.</td></tr>
                <tr><td colspan="2"><img src="https://art.example.invalid/spacer.gif" width="1" height="25"></td></tr>
                <tr><td colspan="2" align="center"><table width="400"><tr><td align="center" style="line-height:0">
                  <div style="text-align:center"><a href="https://shop.example.invalid/balance"
                    style="background-color:#8529cd;color:white;display:inline-block;border-radius:35px;text-align:center;
                    font-size:24px;font-weight:bold;line-height:70px">&nbsp;&nbsp;&nbsp;&nbsp;View balance&nbsp;&nbsp;&nbsp;&nbsp;</a></div>
                </td></tr></table></td></tr>
                <tr><td colspan="2"><img src="http://art.example.invalid/space.gif" width="480" height="40"></td></tr>
              </table></td>
              <td><img src="http://art.example.invalid/space.gif" width="20" height="50" alt=""></td>
            </tr></table></td></tr>
            <tr><td bgcolor="#fafafa" align="center" style="padding:20px;font-size:23px">Find a new favorite</td></tr>
            <tr><td bgcolor="#fafafa" align="center"><a href="https://shop.example.invalid/illustration">
              <img width="245" alt="Featured collection" src="http://art.example.invalid/collection.png"></a></td></tr>
            <tr><td bgcolor="#fafafa" align="center" style="padding:20px">
              <a href="https://shop.example.invalid/catalog" style="display:inline-block;border-radius:35px;
              line-height:70px;font-size:24px;color:#fff;background:#8529cd;font-weight:bold;text-align:center">&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;All collections&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;</a>
            </td></tr>
            </table><img width="1" height="1" src="https://art.example.invalid/collect.gif"></body></html>
            """;
        var first = MailCodec.Parse(Message("Project update", html:alert), forReader:true);
        var second = MailCodec.Parse(Message("Rewards update", html:rewards), forReader:true);
        var layout = Flat(ReaderLayout.Prepare(second.Body.Nodes)).ToArray();
        Check(layout.Count(n => n.Tag == "td" && n.Layout is { Height: > 0 } && n.Children?.Count == 0) == 7 &&
            layout.Count(n => n.Tag == "label" && n.Layout?.Radius == 35) == 2 &&
            second.Body.Pictures.Single().AbsoluteUri == "https://art.example.invalid/collection.png" && second.Body.UnsupportedPictures == 0,
            "spacer and tracking images create no downloads while visible product artwork has only an HTTPS candidate");
        const string restricted = """
            <a href="javascript:void(0)" style="display:inline-block;background:#012345;color:white;border-radius:10px;padding:10px">Disabled</a>
            <a href="https://example.invalid/normal">Ordinary link</a>
            <a href="https://example.invalid/valid" style="display:inline-block;background:linear-gradient(45deg,#004466,#440066);border-radius:24px;padding:8px 14px"><strong>Continue</strong></a>
            <a href="https://example.invalid/notes"><span style="display:inline-block;padding:8px 14px;background-color:#00284d;color:#fff;border-radius:16px"><strong>Read</strong> notes</span></a>
            <a href="https://example.invalid/valid"><img width="80" src="http://127.0.0.1/image.png"><img width="75" src="http://a.invalid/tracking/asset.png">
              <img width="250" src="http://user@a.invalid/bad.jpg"><img width="200" src="http://a.invalid:9999/bad.jpg">
              <img width="300" src="http://host.internal/test.jpg"><img width="600" height="1" src="http://a.invalid/hidden.png">
              <img width="400" src="http://media.example.invalid/active.svg"></a>
            <img width="200" src="http://assets.example.invalid/unlinked.png">
            """;
        var safe = MailCodec.Parse(Message("Examples", html:restricted), forReader:true);
        var clean = Flat(ReaderLayout.Prepare(safe.Body.Nodes)).ToArray();
        Check(safe.Body.Pictures.Count == 0 && clean.Single(n => n.Tag == "label" && n.Value == "").Children![0].Value == "Disabled" &&
            clean.Single(n => n.Tag == "label" && n.Value.EndsWith("/valid")).Layout?.Gradient != null && clean.Any(n => n.Tag == "a" && n.Value.EndsWith("/normal")),
            "gradient and disabled captions keep their appearance without elevating blocked links or private and tracking sources");
        const string many = "<a href='https://example.invalid/summary' style='background:#056;border-radius:12px;padding:6px'>View</a>";
        var limited = MailCodec.Parse(Message("Budget", html: string.Concat(Enumerable.Repeat(many, 230))), forReader:true);
        var remaining = Flat(ReaderLayout.Prepare(limited.Body.Nodes)).ToList();
        Check(remaining.Count(n => n.Tag == "label") == 128 && remaining.Count(n => n.Tag == "a") == 102 &&
            remaining.Count(n => n.Tag == "#" && n.Value == "View") == 230, "oversized button groups stay bounded and retain the remaining links and text");

        int requests = 0;
        var art = Landscape(490,150,Colors.Coral,Colors.PeachPuff);
        using var client = new HttpClient(new Simulated((request, _) =>
        {
            if (request.RequestUri?.AbsoluteUri != "https://art.example.invalid/collection.png")
                throw new InvalidOperationException();
            System.Threading.Interlocked.Increment(ref requests);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(art) };
            response.Content.Headers.ContentType = new("image/png");
            return response;
        }));
        string dir = Path.Combine(Root, "mail-actions");
        using (var db = new Vault(dir)) db.Save(new Preferences { Arabic = false, Theme = Theme.Dark, Threads = false });
        var w = Invisible(new MainWindow(dir, true) { PictureFixture = client });
        Await(w.CurrentQuery);
        var pop = new Window { Width = 940, Height = 900, UseLayoutRounding = true, Background = Ui.B("Canvas") };
        pop.Content = w.Reader(pop, first, true);
        Invisible(pop);
        var button = Named<Button>(pop,"Open project");
        var viewer = Controls<RichTextBox>(pop).Single();
        Check(button.Content is Border
            {
                CornerRadius.TopLeft:8, Padding: { Left:20, Right:20, Top:12, Bottom:12 },
                Background:SolidColorBrush { Color.R:0, Color.G:0, Color.B:0 }
            } && button.ActualHeight is >= 42 and <= 48 && button.ActualWidth > 114 &&
            button.ToolTip is "https://design.example.invalid/review",
            "a black action retains its curved corners, symmetric padding, usable height and confirmed HTTPS target");
        var divider = Elements<Paragraph>(viewer.Document).Single(p => p.BorderThickness.Top == 1);
        Check(divider.Margin.Top == 44 && divider.Margin.Bottom == 32 &&
            Elements<Table>(viewer.Document).Any(t => t.Margin.Top == 32 && t.Margin.Bottom == 32),
            "notification table and divider spacing survive nested containers");
        Capture((FrameworkElement)pop.Content, "notification");
        Press(Named<Button>(pop, "Show content"));
        Press(Named<Button>(pop, "Use original colors"));
        Check(button.IsVisible && button.ActualHeight > 40 && requests == 0, "changing paper colors never shrinks the button or fetches remote resources");
        pop.Content = w.Reader(pop, second, true);
        Pump();
        var balance = Named<Button>(pop,"View balance");
        var catalog = Named<Button>(pop,"All collections");
        Check(requests == 0 && new[]{balance,catalog}.All(b => Math.Abs(b.ActualHeight - 70) < 1 &&
            b.Content is Border { CornerRadius.TopLeft:35, Background:SolidColorBrush { Color.R:133, Color.G:41, Color.B:205 } })
            && catalog.ActualWidth > balance.ActualWidth && balance.ActualWidth > 160,
            "manual-load rewards mail shows both rounded actions before downloading and preserves deliberate space on each side");
        Press(Named<Button>(pop,"Show content"));
        Await(w.CurrentPictures);
        Await(Task.Delay(130));
        viewer = Controls<RichTextBox>(pop).Single();
        var inline = Controls<Image>(viewer).Single(i => i.ToolTip is "Featured collection");
        Check(inline.IsVisible && inline.ActualWidth >= 240 && requests == 1 &&
            !Controls<TextBlock>(pop).Any(t => t.Text.Contains("unavailable") && t.IsVisible),
            "Show content loads one eligible image using the secure version only and suppresses false spacer errors");
        Capture((FrameworkElement)pop.Content, "rewards");
        double center = balance.TranslatePoint(new Point(balance.ActualWidth/2,0), viewer).X;
        Check(Math.Abs(center - viewer.ActualWidth/2) < 26, "the text alignment of the containing cell positions the whole action");
        pop.Width = 390;
        Await(Task.Delay(150));
        Check(viewer.ExtentWidth <= viewer.ViewportWidth + 2 && catalog.ActualWidth < viewer.ActualWidth - 30 &&
            balance.ActualHeight >= 69 && requests == 1, "rounded links fit narrow views without repeated requests or horizontal scrolling");
        Capture((FrameworkElement)pop.Content, "rewards-narrow");
        var sentence = Elements<Run>(viewer.Document).Single(x => x.Text.Contains("your next order"));
        var firstLine = sentence.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        var lastLine = sentence.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
        double top = balance.TranslatePoint(new Point(), viewer).Y;
        Check(lastLine.Top >= firstLine.Top + 25 && top - lastLine.Bottom >= 19 &&
            lastLine.Right <= viewer.ViewportWidth + 2 && lastLine.Left > 0,
            "the last line of wrapped text fits in the viewport and clears the following action");
        Check(Grid.GetRow(Controls<TextBlock>(pop).Single(t => t.Name == "ReaderDate")) == 1 &&
            Controls<TextBox>(pop).Single(t => t.Name == "ReaderTo").LineCount == 1,
            "the timestamp moves below the recipient on narrow windows without breaking the email address");
        pop.Content = w.Reader(pop,safe,true);
        Pump();
        Check(!Controls<Button>(pop).Any(b => AutomationProperties.GetName(b)=="Disabled") &&
            Named<Button>(pop,"Continue").Content is Border { Background:LinearGradientBrush },
            "a filtered target stays inert and a valid gradient button remains styled");
        var multi = Named<Button>(pop,"Read notes");
        Check(multi.ToolTip is "https://example.invalid/notes" && multi.Content is Border
            { CornerRadius.TopLeft:16, Child:TextBlock { Inlines.FirstInline.FontWeight:var weight } } && weight == FontWeights.Bold,
            "one full button preserves separately styled text runs and the parent link");
        pop.Close();
        w.Close();
        Pump();
        Ui.ApplyTheme(new Preferences { Arabic = false, Theme = Theme.Light });
    }
}
