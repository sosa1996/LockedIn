using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Controls;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    static partial void AdditionalWindows(string dir)
    {
        using (var db = new Vault(dir))
            db.Save(new Preferences { Arabic = false, Width = 1250, Height = 760, Theme = Theme.Light, Offline = true, ReadDelay = -1 });
        var main = Invisible(new MainWindow(dir, true));
        Await(main.CurrentQuery);
        var a = main.accounts[0];
        var first = Invisible(main.CreateAccountDialog(main, null));
        Capture((FrameworkElement)first.Content, "add-account");
        first.Close();
        var google = Invisible(main.ClientSetup(main, Provider.Google));
        Capture((FrameworkElement)google.Content, "setup-google");
        google.Close();
        var microsoft = Invisible(main.ClientSetup(main, Provider.Microsoft));
        Capture((FrameworkElement)microsoft.Content, "setup-microsoft");
        microsoft.Close();
        var server = Invisible(main.CreateAccountDialog(main, a));
        Capture((FrameworkElement)server.Content, "configure");
        server.Close();
        string note = Path.Combine(Root, "report.txt");
        File.WriteAllText(note, "attachment content");
        string icon = Path.GetFullPath("src/Assets/LockedIn.png");
        var d = new Composition { Account = a.Id, From = a.Address, To = "sara@example.invalid", Subject = "Project notes", Plain = "Hi Sara,\r\nA quick summary is attached." };
        var editor = Invisible(new ComposeWindow(main, d, 0));
        var p = editor.editor.Document.Blocks.FirstBlock!;
        new TextRange(p.ContentStart, p.ContentEnd).ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
        editor.editor.CaretPosition = editor.editor.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        editor.PlaceTable(2, 3);
        editor.AddFiles([note], false);
        editor.AddFiles([icon], true);
        editor.Persist();
        Pump();
        long draft = editor.DraftId;
        var stored = main.vault.Draft(draft)!;
        Check(draft != 0 && stored.Html.Contains("<table") && stored.Html.Contains("font-weight:bold") && stored.Html.Contains("cid:") && stored.Files.Count == 2, "composer creates formatted protected draft with table, regular and inline files");
        Capture((FrameworkElement)editor.Content, "compose");
        editor.Close();
        Pump();
        var reopened = Invisible(new ComposeWindow(main, stored, draft));
        reopened.Collect();
        Check(stored.Html.Contains("<table") && stored.Html.Contains("font-weight:bold") && stored.Html.Contains("cid:") && stored.To == d.To && stored.Subject == d.Subject, "editor reopens formatted draft with recipients and inline CID");
        reopened.Queue(null);
        Pump();
        Check(main.vault.LetterById(draft) is { Delivery: Delivery.Waiting, Folder: Folders.Outbox } && main.vault.Draft(draft)?.Files.Count == 2, "composer queues offline without submitting");
        main.CancelOutbox(draft);
        Await(main.CurrentQuery);
        Check(main.vault.LetterById(draft)?.Folder == Folders.Drafts, "Undo restores the offline draft");
        var safe = SafeContent.Parse("""<p><a href="https://example.invalid">site</a></p><img src="https://tracker.invalid/x"><iframe></iframe>""");
        var document = RichMail.Render(main, safe, []);
        var link = ((Paragraph)document.Blocks.FirstBlock!).Inlines.OfType<Hyperlink>().Single();
        Check(link.NavigateUri == null && (string)link.Tag == "https://example.invalid/" && document.Blocks.Count == 1, "native document has no auto-navigation URI or remote image object");
        var plain = RichMail.Render(main, SafeContent.Plain("Read https://example.org/abc. Ignore http://unsafe.invalid and https://127.0.0.1."), []);
        var plainLink = ((Paragraph)plain.Blocks.FirstBlock!).Inlines.OfType<Hyperlink>().Single();
        Check(plainLink.NavigateUri == null && (string)plainLink.Tag == "https://example.org/abc", "plaintext HTTPS uses the same confirmation path");
        Check(MainWindow.Document("Help.Account-setup-ar.txt").Contains("التطبيق") &&
            MainWindow.Document("Notices.Components.txt").Contains("OpenMcdf") &&
            MainWindow.Document("Notices.WPF-ThirdParty.txt").Length > 1000, "offline Arabic setup and third-party notices embedded");
        OtherViews(main);
        main.Close();
        Pump();
    }
    static partial void OtherViews(MainWindow main);
}
