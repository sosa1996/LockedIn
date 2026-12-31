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
        ComposeWorkflow(main, a, note);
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
    static void ComposeWorkflow(MainWindow main, Account account, string file)
    {
        var prefs = main.prefs;
        var second = new Account { Email = "other@example.invalid", Provider = Provider.Google };
        var signatures = prefs.Signatures;
        var templates = prefs.Templates;
        var accounts = main.accounts;
        main.accounts = [..accounts, second];
        prefs.Signatures = [new Snippet("1", "Personal", "Personal closing", account.Id, true),
            new Snippet("2", "Team", "Team closing", second.Id, true), new Snippet("3", "Short", "With thanks", Ids.All)];
        prefs.Templates = [new Snippet("1", "Intro", "A short note مرحبًا")];
        try
        {
            var draft = new Composition { Account = account.Id, From = account.Address, Subject = "Autosaved", To = "demo@example.invalid" };
            var compose = Invisible(new ComposeWindow(main, draft, 0));
            string Body() => RichMail.Text(compose.editor.Document);
            Check(Body().Contains("Personal closing") && !Body().Contains("Team closing") && compose.DraftId == 0,
                "new mail uses only the selected account's default signature and starts without a stored draft");
            var from = Named<ComboBox>(compose, "From");
            from.SelectedItem = second.Address;
            Pump();
            Check(Body().Contains("Team closing") && !Body().Contains("Personal closing") && draft.Account == second.Id,
                "switching sender replaces the automatically inserted signature");
            from.SelectedItem = account.Address;
            Pump();
            var content = compose.editor.Document;
            compose.editor.CaretPosition = content.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
            static void Use(Control[] options, string name)
            {
                var item = options.OfType<MenuItem>().Single(i => i.Header.ToString() == name);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                Pump();
            }
            Use(compose.Templates(), "Intro");
            Use(compose.Signatures(), "Short");
            Check(Body().Contains("A short note مرحبًا") && Body().Contains("With thanks") &&
                Body().Split("Personal closing").Length == 2 && !Body().Contains("Team closing"),
                "a bilingual template and manual signature coexist with one default signature");
            compose.ReceiveDrop(new DataObject(DataFormats.Text, "unrelated text"));
            Check(draft.Files.Count == 0, "non-file drag data cannot insert an attachment");
            compose.ReceiveDrop(new DataObject(DataFormats.FileDrop, new[] {file}));
            Check(draft.Files.Count == 1 && !draft.Files[0].Inline &&
                draft.Files.Single().Data.AsSpan().SequenceEqual(File.ReadAllBytes(file)),
                "Windows file-drop data attaches the expected bytes");
            compose.subject.Text = "Saved after a pause";
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (compose.DraftId == 0 && started.ElapsedMilliseconds < 6000)
                Await(System.Threading.Tasks.Task.Delay(50));
            long id = compose.DraftId;
            Check(id != 0 && main.vault.Draft(id) is { Subject: "Saved after a pause", Files.Count: 1 } saved &&
                saved.Plain.Contains("مرحبًا") && saved.Account == account.Id,
                "real two-second autosave persists sender, attachment, template and signature without a Save click");
            Press(Named<Button>(compose, "Remove attachment"));
            compose.subject.Text = "Final edit before closing";
            compose.Close();
            Pump();
            var final = main.vault.Draft(id)!;
            Check(final.Subject == "Final edit before closing" && final.Files.Count == 0 && main.vault.LetterById(id)?.Folder == Folders.Drafts,
                "closing before the next autosave preserves the latest edit and attachment removal in the same draft");
            var restored = Invisible(new ComposeWindow(main, final, id));
            Check(RichMail.Text(restored.editor.Document).Split("Personal closing").Length == 2 && restored.subject.Text == final.Subject,
                "reopened formatted draft keeps one signature without inserting a second copy");
            restored.Close();
            Pump();
        }
        finally
        {
            main.accounts = accounts;
            prefs.Signatures = signatures;
            prefs.Templates = templates;
        }
    }
    static partial void OtherViews(MainWindow main);
}
