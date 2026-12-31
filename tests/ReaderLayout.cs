using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace LockedIn.Tests;

internal static partial class Program
{
    // Artificial job bulletin with nested presentation tables, links around
    // blocks, tightly sized icon columns, an action row and small badges.
    static string JobDigest()
    {
        const string link = "https://careers.example.invalid/roles";
        const string art = "https://art.example.invalid/";
        const string css = "display:inline-block;text-decoration:none;color:#0a66c2";
        static string Nest(string data, int count)
        {
            while (count-- > 0) data = "<table width='100%'><tr><td>" + data + "</td></tr></table>";
            return data;
        }
        static string Badge(string name, string color) => $"""
            <table style="display:inline-block"><tr><td style="background:#f5f7f9;padding:4px;display:inline-block;margin-right:4px;margin-top:4px;border-radius:4px">
              <table width="100%"><tr><td style="width:8px;padding-right:4px"><img width="16" height="16" src="{art}{color}.png" alt="Icon"></td>
              <td><p style="font-size:12px;line-height:1.25;color:#666666;margin:0">{name}</p></td></tr></table>
            </td></tr></table>
            """;
        static string Job(string role, string company, string logo, string badges)
        {
            var details = $"""
                <table width="100%"><tr><td style="padding:0">
                  <a style="{css};font-size:16px;font-weight:600;line-height:1.25" href="{link}">{role}</a>
                </td></tr><tr><td><p style="font-size:12px;color:#1f1f1f;margin:0;margin-top:4px;line-height:1.25">{company}</p></td></tr>
                <tr><td><table width="100%"><tr><td style="font-size:0;text-align:left">{badges}</td></tr></table></td></tr></table>
                """;
            var row = $"""
                <table width="100%"><tr>
                  <td style="width:48px;padding-right:8px"><a href="{link}" style="{css}"><img width="48" height="48" style="border-radius:2px" src="{art}{logo}.png" alt="{logo}"></a></td>
                  <td><a href="{link}" style="{css}">{details}</a></td>
                </tr></table>
                """;
            return "<tr><td style='padding-top:24px'>" + Nest(row, 2) + "</td></tr>";
        }
        static string Action(string name, string bg, string fg, string url)
        {
            var control = $"""
                <a href="{url}" style="{css}"><table align="left"><tr>
                  <td style="text-align:center;color:{fg};background:{bg};border:1px solid {bg};border-radius:24px;padding:12px 24px;font-size:16px;font-weight:600">
                    <a style="{css}" href="{url}"><span style="color:{fg}">{name}</span></a>
                  </td>
                </tr></table></a>
                """;
            return Nest(control, 1);
        }
        return $"""
            <html><body style="margin:0;padding-top:8px;background:#f3f2f0">
            <table width="512" align="center" style="max-width:512px"><tr><td>
            <table width="100%" bgcolor="#ffffff">
              <tr><td style="padding:24px"><table width="100%"><tr><td align="left" style="color:#0a66c2;font-size:20px;font-weight:bold">Fieldwork</td>
              <td align="right" style="color:#666666;font-size:12px">NEW OPENINGS</td></tr></table></td></tr>
              <tr><td style="padding:0 24px 24px"><div><table width="100%" style="line-height:1.25">
                <tr><td><h1 style="font-size:14px;line-height:1.5;margin:0;font-weight:400"><a href="{link}" style="{css};color:#282828">Hello Alex,<br>
                  <strong>North Bay</strong> is hiring a <strong>Product Designer</strong>. Here are the latest opportunities matching your alert for <strong>Product Design</strong>.</a></h1></td></tr>
                {Job("Product Designer", "North Bay · Remote", "Harbor", Badge("Hiring now", "orange") + Badge("Quick apply", "blue"))}
                {Job("Design Systems Specialist", "Studio West · Hybrid", "Summit", Badge("Quick apply", "blue"))}
                <tr><td style="padding-top:24px;text-align:left"><table><tr>
                  <td>{Action("View roles", "#0a66c2", "#ffffff", link)}</td>
                  <td style="padding-left:8px">{Action("Manage alerts", "transparent", "#0a66c2", link + "/alerts")}</td>
                </tr></table></td></tr>
                <tr><td style="padding-top:24px"><hr></td></tr>
                <tr><td style="padding-top:14px;text-align:center"><img style="border-radius:9999px" alt="Portrait" width="128" height="128" src="{art}portrait.png"></td></tr>
                <tr><td style="padding-top:12px;text-align:center;font-size:20px">Keep your portfolio up to date.</td></tr>
                <tr><td style="padding-top:16px"><span><table align="center"><tr>
                  <td style="color:#424242;border:1px solid #424242;border-radius:24px;padding:7px 16px;font-size:14px;font-weight:600">
                    <a href="javascript:void(0)"><span>Portfolio tips</span></a>
                  </td>
                </tr></table></span></td></tr>
              </table></div></td></tr>
              <tr><td bgcolor="#f3f2f0" align="center" style="padding:24px"><h2 style="color:#114951;font-size:20px;font-weight:500;margin:0">Find your next role</h2></td></tr>
            </table></td></tr></table></body></html>
            """;
    }

    static IEnumerable<T> Elements<T>(FlowDocument doc) where T : TextElement
    {
        for (var p = doc.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
            if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                p.GetAdjacentElement(LogicalDirection.Forward) is T el) yield return el;
    }

    static void ReaderLayoutTests()
    {
        string dir = Path.Combine(Root, "reader-layout");
        string markup = JobDigest();
        const string headers = "Authentication-Results: mx.google.com; dmarc=pass header.from=example.invalid\r\nCc: Team <team@example.invalid>, Reviewer <reviewer@example.invalid>\r\n";
        var raw = Message("New roles in design", "jobs", markup, headers);
        var parsed = MailCodec.Parse(raw, forReader: true);
        var shapes = Flat(ReaderLayout.Prepare(parsed.Body.Nodes)).ToArray();
        Check(!parsed.Body.Truncated && parsed.Body.Text.Contains("Hiring now") && shapes.Count(n => n.Tag == "label" && n.Children?.Count == 2) == 3,
            "deep presentation tables retain small icons and badge labels inside a zero-size text wrapper");
        Check(shapes.Count(n => n.Tag == "label" && n.Children?.Count == 1) == 3 &&
            shapes.Single(n => n.Tag == "label" && n.Children![^1].Value == "Portfolio tips").Value == "",
            "a disabled destination retains its visual label without becoming a clickable link");
        var tooDeep = string.Concat(Enumerable.Repeat("<div>", 100)) + "Nested" + string.Concat(Enumerable.Repeat("</div>", 100));
        Check(MailCodec.Parse(Message("Guard", html:tooDeep), forReader:true).Body.Truncated, "excessive layout depth is still bounded");
        var account = new Account { Email = "reader@example.invalid", Provider = Provider.Google };
        using (var db = new Vault(dir))
        {
            db.Save(new Preferences { Theme = Theme.Dark, Width = 1500, Height = 1080, Arabic = false, Threads = false });
            db.SaveAccount(account, new Credentials());
            db.Store(parsed.Summary with { Account = account.Id, Remote = "job1", Read = false }, parsed.Body.Text, raw);
            var other = Message("Next bulletin", "next", markup, headers);
            db.Store(MailCodec.Parse(other).Summary with { Account = account.Id, Remote = "job2", Date = DateTimeOffset.Now.AddHours(-1), Read = false }, parsed.Body.Text, other);
        }
        var assets = new Dictionary<string,byte[]> {
            ["/Harbor.png"] = Landscape(96,96,Colors.CornflowerBlue,Colors.SteelBlue),
            ["/Summit.png"] = Landscape(96,96,Colors.Coral,Colors.IndianRed),
            ["/portrait.png"] = Landscape(256,256,Colors.PeachPuff,Colors.CadetBlue),
            ["/orange.png"] = Landscape(32,32,Colors.Gold,Colors.Orange),
            ["/blue.png"] = Landscape(32,32,Colors.SteelBlue,Colors.DodgerBlue)
        };
        int requests = 0;
        using var http = new HttpClient(new Simulated((request, _) =>
        {
            System.Threading.Interlocked.Increment(ref requests);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(assets[request.RequestUri!.AbsolutePath]) };
            response.Content.Headers.ContentType = new("image/png");
            return response;
        }));
        var w = Invisible(new MainWindow(dir, true) { PictureFixture = http, SimulatedReadingFocus = true });
        Await(w.CurrentQuery);
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
        Await(w.CurrentPictures);
        Await(Task.Delay(220));
        var viewer = Controls<RichTextBox>(w).Single(b => b.IsReadOnly);
        var doc = viewer.Document;
        Capture((FrameworkElement)w.Content, "reader-jobs");
        Capture(viewer, "reader-jobs-body");
        var content = Named<Button>(w, "Show content");
        Check(content.IsVisible && content.ActualWidth > 90 && requests == 5 && w.Selected!.Read &&
            !Controls<TextBlock>(w).Any(t => t.Text.Contains("Preview shortened")), "automatic loading leaves a visible Show content control and no false shortening notice");
        TextBox Address(string name) => Controls<TextBox>(w).Single(b => b.Name == name);
        var from = Address("ReaderFrom");
        var to = Address("ReaderTo");
        var cc = Address("ReaderCc");
        Check(new[] { from, to, cc }.All(b => b.IsReadOnly && b.IsVisible && b.IsEnabled && b.Focusable && b.BorderThickness == default &&
            b.Cursor == System.Windows.Input.Cursors.IBeam && ReferenceEquals(b.Template, w.FindResource("ReaderAddress"))),
            "From, To and Cc are focusable, borderless selectable text, independent of the details dialog");
        Check(MainWindow.SelectAddress(from, 2) && from.SelectedText == "sender@example.invalid" &&
            MainWindow.SelectAddress(to, to.Text.IndexOf('@')) && to.SelectedText == "tester@example.invalid" &&
            MainWindow.SelectAddress(cc, cc.Text.LastIndexOf('@')) && cc.SelectedText == "reviewer@example.invalid" &&
            !MainWindow.SelectAddress(to, -1) && !MainWindow.SelectAddress(to, to.Text.Length), "double-click selects one address without brackets, names or neighboring recipients");
        to.Select(to.Text.IndexOf('@') + 1, 7);
        Check(to.SelectedText == "example" && w.SelectedCount == 1 &&
            System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, to), "the native Copy command is enabled for a partial address selection");
        static string? CopyPreview(TextBox field)
        {
            string? result = null;
            void CaptureCopy(object sender, DataObjectCopyingEventArgs args)
            {
                args.CancelCommand(); // Keep the user's actual clipboard intact.
                result = args.DataObject.GetData(DataFormats.UnicodeText) as string;
            }
            DataObject.AddCopyingHandler(field, CaptureCopy);
            try { ApplicationCommands.Copy.Execute(null, field); }
            finally { DataObject.RemoveCopyingHandler(field, CaptureCopy); }
            return result;
        }
        Check(CopyPreview(to) == "example" && CopyPreview(from) == "sender@example.invalid" &&
            CopyPreview(cc) == "reviewer@example.invalid", "native WPF Copy produces exactly the marked text on each line and is cancelled before clipboard access");
        to.SelectAll();
        Check(to.SelectedText == to.Text && w.SelectedCount == 1 && new[] { from, to, cc }.All(b =>
            MainWindow.TextOwnsShortcut(b, true, Key.A) && MainWindow.TextOwnsShortcut(b, true, Key.C) &&
            MainWindow.TextOwnsShortcut(b, false, Key.Delete) && MainWindow.TextOwnsShortcut(b, false, Key.Back)) &&
            !MainWindow.TextOwnsShortcut(w.messages, true, Key.A), "header fields own Ctrl+A, Ctrl+C, Delete and Backspace while the inbox keeps its own select-all shortcut");
        to.Select(0, 0);
        var intro = Elements<Paragraph>(doc).First(p => new TextRange(p.ContentStart, p.ContentEnd).Text.Contains("Hello Alex"));
        Check(intro.TextAlignment == TextAlignment.Left && intro.FontSize == 14 && intro.FontWeight == FontWeights.Normal &&
            intro.LineHeight == 21 && Elements<Hyperlink>(doc).All(l => l.TextDecorations == null || l.TextDecorations.Count == 0),
            "explicit heading size, weight, leading and link decoration override defaults inside centered tables");
        var logos = Controls<Image>(viewer).Where(i => i.ToolTip is "Harbor" or "Summit").ToArray();
        var title = Elements<Run>(doc).First(r => r.Text.Trim() == "Product Designer" && r.FontSize == 16);
        double offset = title.ContentStart.GetCharacterRect(LogicalDirection.Forward).Left - logos[0].TranslatePoint(new Point(), viewer).X;
        Console.WriteLine($"GEOMETRY heading={intro.FontSize} logo={logos[0].ActualWidth:F1} title-offset={offset:F1} active={requests}");
        Check(offset is >= 55 and <= 57 && logos.Length == 2 && logos.All(i => i.ActualWidth is >= 47 and <= 48) &&
            Elements<Table>(doc).Count(t => t.Columns.Count == 2 && t.Columns[0].Width.IsAbsolute && t.Columns[0].Width.Value == 56) == 2,
            "two logo columns reserve 48 pixels plus an 8-pixel gap and leave the remaining row for text");
        var portrait = Controls<Image>(viewer).Single(i => i.ToolTip is "Portrait");
        Check(portrait.Clip is RectangleGeometry { RadiusX: 64, RadiusY: 64 } && Controls<Image>(viewer).Count(i => i.ToolTip is "Icon" && i.IsVisible) == 3,
            "a circular photo clips to its image bounds and all three badge icons render");
        var buttons = Controls<Button>(viewer).Where(b => b.Content is Border && ReferenceEquals(b.Template, w.FindResource("ReaderAction"))).ToArray();
        Check(buttons.Length == 5 && buttons.All(b => b.ToolTip is string url && SafeContent.Link(url, out _)) &&
            buttons.All(b => AutomationProperties.GetName(b) != "Portfolio tips"), "only the validated buttons and badge links are interactive");
        foreach (var action in buttons.Where(b => b.Content is Border { CornerRadius.TopLeft: 24 }))
        {
            bool prompted = false;
            w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                var prompt = w.OwnedWindows.OfType<Sheet>().LastOrDefault();
                if (prompt == null) return;
                try
                {
                    prompted = prompt.Title == "Open an external website?" &&
                        Controls<TextBox>(prompt).Any(t => t.IsReadOnly && t.Text == action.ToolTip as string);
                }
                finally { prompt.Close(); }
            }));
            Press(action);
            Check(prompted, "the rounded action opens a confirmation with the validated URL and cancelling keeps the browser closed");
        }
        var introLink = Elements<Hyperlink>(doc).First(l => l.FontSize == 14 && new TextRange(l.ContentStart, l.ContentEnd).Text.Contains("Hello Alex"));
        Check(introLink.Foreground is SolidColorBrush { Color.R: >= 230, Color.G: >= 230, Color.B: >= 230 },
            "neutral body text retains a light foreground on an adapted dark sheet");
        Press(content);
        var toggle = Named<Button>(w, "Use original colors");
        Check(toggle.IsVisible && Named<Button>(w, "Hide external content").IsVisible, "Show content opens display options on verified mail");
        Press(toggle);
        Capture(viewer, "reader-jobs-light");
        Check(CountPixels("reader-jobs-light", 0xffffff) > 30000 && CountPixels("reader-jobs-body", 0x282828) > 30000 &&
            CountPixels("reader-jobs-body", 0xffffff) < 12000 && requests == 5, "switching between original and dark paper colors preserves every downloaded picture");
        Press(Named<Button>(w, "Use dark colors"));
        Press(Named<Button>(w, "Hide external content"));
        Check(logos.All(i => !i.IsVisible) && content.IsVisible && requests == 5, "hide content is temporary and leaves the per-message action in view");
        Press(content);
        Check(logos.All(i => i.IsVisible) && requests == 5 && content.IsVisible, "Show content restores the current pictures without new requests");
        viewer.ScrollToEnd();
        Pump();
        Capture((FrameworkElement)w.Content, "reader-jobs-footer");
        viewer.ScrollToHome();
        Pump();
        w.Width = 1090;
        Await(Task.Delay(280));
        Await(w.CurrentReading);
        Capture(viewer, "reader-jobs-narrow");
        Check(logos.All(i => i.ActualWidth >= 47) && viewer.ActualWidth < 510 && viewer.ExtentWidth <= viewer.ViewportWidth + 2 &&
            requests == 5 && buttons.All(b => b.ActualWidth > 0), "narrow panes preserve the logo widths and reflow the card text without another request");
        using var delayed = new DelayedPicture();
        using var slow = new HttpClient(delayed);
        w.PictureFixture = slow;
        w.messages.SelectedIndex = 1;
        Await(w.CurrentReading);
        Await(delayed.Start.Task);
        var pending = w.CurrentPictures;
        Check(w.Selected!.Read && w.vault.LetterById(w.Selected.Id)!.Read && !pending.IsCompleted && Named<Button>(w, "Show content").IsVisible,
            "an unfinished image request cannot delay read status or hide Show content");
        w.messages.UnselectAll();
        Await(pending);
        w.PictureFixture = http;
        Ui.ApplyTheme(new Preferences { Arabic = true, Theme = Theme.Dark });
        var pop = new Window { Width = 490, Height = 770, FlowDirection = FlowDirection.RightToLeft };
        pop.Content = w.Reader(pop, parsed, true);
        Invisible(pop);
        var show = Named<Button>(pop, "إظهار المحتوى");
        Check(show.IsVisible && show.ActualWidth > 75 && requests == 5 &&
            Controls<TextBox>(pop).Count(b => b.IsReadOnly && b.Name is "ReaderFrom" or "ReaderTo" or "ReaderCc" &&
                b.FlowDirection == FlowDirection.LeftToRight) == 3,
            "a narrow Arabic pop-out keeps Show content visible and email addresses selectable left to right");
        Press(show);
        Await(w.CurrentPictures);
        Check(show.IsVisible && requests == 10 && Controls<Image>(pop).Any(i => i.ToolTip is "Summit" && i.IsVisible),
            "single-use content loading in a pop-out preserves the header action");
        Capture((FrameworkElement)pop.Content, "reader-popout-ar");
        pop.Close();
        w.Close();
        Pump();
        Ui.ApplyTheme(new Preferences { Arabic = false, Theme = Theme.Light });
    }
}

