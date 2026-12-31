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
using System.Threading.Tasks;
using HeaderEntry = LockedIn.MainWindow.ProfileAddress;
using AddressField = LockedIn.MainWindow.AddressField;

namespace LockedIn.Tests;

internal static partial class Program
{
    sealed class ProfileWindow : Window
    {
        internal void LoseFocus() => OnDeactivated(EventArgs.Empty);
    }

    static void ReaderControls(bool stress = false)
    {
        const string people = "\"Lee, Dana\" <first@example.invalid>, \"Lee, Dana\" <second@example.invalid>, ثالث <three@example.invalid>";
        Check(HeaderEntry.At(people, 3) is { Name: "Lee, Dana", Email: "first@example.invalid" } &&
            HeaderEntry.At(people, people.LastIndexOf("Dana", StringComparison.Ordinal))?.Email == "second@example.invalid" &&
            HeaderEntry.At(people, people.LastIndexOf('@'))?.Email == "three@example.invalid",
            "quoted commas, duplicate names and mixed-direction text resolve to the clicked mailbox");
        Check(HeaderEntry.At(people, people.IndexOf(">,", StringComparison.Ordinal)+1) == null &&
            HeaderEntry.At("A: first@example.invalid, last@example.invalid;", 2) == null &&
            HeaderEntry.At("A: first@example.invalid, last@example.invalid;", 32)?.Email == "last@example.invalid" &&
            HeaderEntry.At("bad@", 1) == null && HeaderEntry.At(people, -1) == null &&
            HeaderEntry.At("Really <other@example.invalid", 3) == null,
            "punctuation, truncated names and malformed addresses never open a neighboring profile");
        const string headers = "Cc: \"Lee, Dana\" <first@example.invalid>, \"Lee, Dana\" <second@example.invalid>\r\n";
        var raw = Message("Project handoff", "people", "<p>See the brief and the latest draft.</p>", headers);
        var parsed = MailCodec.Parse(raw, forReader: true);
        var account = new Account { Email = "tester@example.invalid", Provider = Provider.Google };
        var contact = new Person { Name = "Maya Kim", Email = "Sender@example.invalid", Organization = "Northwind Studio",
            Phone = "+1 202 555 0132", Notes = "Private notes" };
        var prior = new long[13];
        string dir = Path.Combine(Root, "reader-controls");
        using (var db = new Vault(dir))
        {
            db.Save(new Preferences { Theme = Theme.Dark, Width = 1330, Height = 840, Arabic = false, Threads = false, Offline = true });
            db.SaveAccount(account, new Credentials());
            db.Store(parsed.Summary with { Account = account.Id, Remote = "people", Read = true }, parsed.Body.Text, raw);
            for (int i = 0; i < prior.Length; ++i)
            {
                string subjectLine = i switch
                {
                    0 => "Review the timeline", 1 => "Studio notes", 2 => "New illustrations",
                    _ => "Weekly notes " + (i + 1)
                };
                string note = i switch
                {
                    0 => "We can bring the photo shoot forward by a day. Does Thursday work?",
                    1 => "The latest proofs are ready for a final review.",
                    2 => "I’ve added the three new sketches to the shared brief.",
                    _ => "A short summary of this week’s design review."
                };
                var earlier = Message(subjectLine, "earlier" + i, "<p>" + note + "</p>");
                prior[i] = db.Store(MailCodec.Parse(earlier).Summary with { Address = "SENDER@example.invalid",
                    Account = account.Id, Folder = Folders.Archive, Remote = "earlier" + i, HasFiles = i % 4 == 1,
                    // Two equal dates span the first page boundary. The later
                    // primary key must sort first even after the next query.
                    Date = parsed.Summary.Date.AddHours(i == 10 ? -10 : -i-1), Read = false }, note, earlier);
            }
            (prior[9], prior[10]) = (prior[10], prior[9]);
            foreach (string folder in new[] { Folders.Junk, Folders.Drafts, Folders.Outbox, Folders.Trash })
                db.Store(parsed.Summary with { Folder = folder, Account = account.Id, Read = true }, "", raw);
            db.Store(parsed.Summary with { Account = Ids.Local, Folder = Folders.Archive }, "", raw);
            db.Store(parsed.Summary with { Address = "sender-extra@example.invalid", Account = account.Id, Folder = Folders.Archive }, "", raw);
            db.Put("person", contact.Id, contact);
            db.Put("person", "group", new Person { Name = "Distribution", Email = "second@example.invalid", Members = [account.Email] });
            Check(db.ContactFor("sender@example.invalid")?.Name == contact.Name && db.ContactFor("second@example.invalid") == null,
                "local lookup is case insensitive, excludes groups and returns the matched contact");
        }
        var w = Invisible(new MainWindow(dir, true) { SimulatedReadingFocus = true });
        Await(w.CurrentQuery);
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
        Await(Task.Delay(230));
        // Off-screen windows can defer materializing a ScrollViewer's new
        // content past ApplicationIdle. Finish layout before querying its tree.
        static void ClickButton(Button button)
        {
            var window = Window.GetWindow(button);
            Press(button);
            window?.UpdateLayout();
            Pump();
        }
        Button Find(string id) => Controls<Button>(w).Single(b => b.Name == id);
        AddressField Field(string id) => Controls<AddressField>(w).Single(b => b.Name == id);
        bool CardOpen() => Controls<Border>(w).Any(b => b.Name == "ReaderContactCard");
        var arrows = new[] { Find("SubjectReply"), Find("SubjectReplyAll"), Find("SubjectForward") };
        var strokes = arrows.Select(b => (System.Windows.Shapes.Path)b.Content).ToArray();
        Check(Controls<Button>(w).Count(b => AutomationProperties.GetName(b) is "Reply" or "Reply all" or "Forward") == 3 &&
            arrows.All(b => b.IsVisible && b.ActualWidth >= 32 && b.ActualHeight >= 30 && AutomationProperties.GetAcceleratorKey(b).StartsWith("Ctrl+")) &&
            strokes.Select(p => p.Data.ToString()).Distinct().Count() == 3 &&
            strokes[0].Stroke.ToString() == strokes[1].Stroke.ToString() && strokes[1].Stroke.ToString() != strokes[2].Stroke.ToString(),
            "one subject toolbar has three distinct vector arrows with two reply colors matched and a contrasting forward");
        var subject = Controls<TextBlock>(w).First(t => t.Text == "Project handoff" && t.FontSize == 19);
        Check(arrows.All(b => Math.Abs(b.TranslatePoint(new Point(0, b.ActualHeight/2), w).Y -
            subject.TranslatePoint(new Point(0,subject.ActualHeight/2),w).Y) < 6), "reply arrows are aligned with the message subject");
        ClickButton(Find("ReaderAvatar"));
        Check(CardOpen() && Field("ProfileEmail").Text == "sender@example.invalid" && Field("ProfilePhone").Text == contact.Phone &&
            Controls<TextBlock>(w).Any(t => t.Text == contact.Organization) && Controls<TextBlock>(w).All(t => t.Text != contact.Notes) &&
            AutomationProperties.GetName(Find("EditProfile")) == "Edit contact", "clicking the avatar opens local contact details without exposing private notes");
        Capture((FrameworkElement)w.Content, "contact-card");
        long[] History() => Controls<Button>(w).Where(b => b.Name == "ProfileMessage").Select(b => (long)b.Tag).ToArray();
        Check(History().SequenceEqual(prior.Take(3)) && Controls<TextBlock>(w).Any(t => t.Text.Contains("latest proofs")),
            "overview shows three newest summaries from this mailbox and address, omitting the current, junk, deleted and unsent messages");
        ClickButton(Find("MoreProfileMessages"));
        Check(History().SequenceEqual(prior.Take(10)), "Show more messages opens a bounded page of contact history");
        ClickButton(Find("OlderProfileMessages"));
        Check(History().SequenceEqual(prior.Skip(10)), "older messages continue across equal timestamps without skipping or repeating mail");
        ClickButton(Find("NewerProfileMessages"));
        Check(History().SequenceEqual(prior.Take(10)), "newer messages restore the preceding page");
        ClickButton(Find("ProfileFiles"));
        Check(History().SequenceEqual(new[] { prior[1], prior[5], prior[10] }) && prior.All(id => !w.vault.LetterById(id)!.Read),
            "the attachment filter and opening a card leave every other message unread");
        ClickButton(Find("ProfileOverview"));
        string? copied = null;
        var email = Field("ProfileEmail");
        DataObject.AddCopyingHandler(email, (_, e) =>
        {
            e.CancelCommand();
            copied = e.DataObject.GetData(DataFormats.UnicodeText) as string;
        });
        ClickButton(Find("CopyProfileEmail"));
        Check(copied == "sender@example.invalid", "card copy uses the full bare email and the test intercepts clipboard access");
        static void KeyPress(FrameworkElement target, Key key)
        {
            var evt = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, Environment.TickCount, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            var window = Window.GetWindow(target);
            target.RaiseEvent(evt);
            Pump();
            window?.UpdateLayout();
            Pump();
        }
        KeyPress(Find("ComposeProfile"), Key.Escape);
        Check(!CardOpen() && w.SelectedCount == 1, "Escape dismisses the card and preserves the open message");
        static Point At(AddressField field, int index)
        {
            var rect = field.GetRectFromCharacterIndex(index);
            return new Point(rect.Left + 1, rect.Top + rect.Height/2);
        }
        static void Click(AddressField field, int index)
        {
            var p = At(field, index);
            field.Select(index, 0);
            field.BeginClick(p, true);
            field.EndClick(p, true);
        }
        static void SettleClick(Window owner)
        {
            Await(Task.Delay(System.Windows.Forms.SystemInformation.DoubleClickTime + 150));
            owner.UpdateLayout();
            Pump();
        }
        var cc = Field("ReaderCc");
        Click(cc, cc.Text.LastIndexOf("Dana", StringComparison.Ordinal));
        SettleClick(w);
        Check(CardOpen() && Field("ProfileEmail").Text == "second@example.invalid" && AutomationProperties.GetName(Find("EditProfile")) == "Add to contacts",
            "a single click selects the correct display name in a multi-address Cc field");
        Check(History().Length == 0 && Controls<TextBlock>(w).Any(t => t.Text.StartsWith("No other messages", StringComparison.Ordinal)) &&
            !Controls<Button>(w).Any(b => b.Name is "ProfileFiles" or "MoreProfileMessages"),
            "an unknown recipient has a clear empty history with no unrelated messages");
        KeyPress(Find("ComposeProfile"), Key.Escape);
        var to = Field("ReaderTo");
        to.CaretIndex = to.Text.IndexOf('@');
        Pump();
        w.SimulatedModifiers = ModifierKeys.Control;
        KeyPress(to, Key.Enter);
        Check(!CardOpen() && w.OwnedWindows.Count == 0, "modified Enter on an address leaves the message and profile closed");
        w.SimulatedModifiers = ModifierKeys.None;
        KeyPress(to, Key.Enter);
        Check(CardOpen() && Field("ProfileEmail").Text == account.Email && Controls<TextBlock>(w).Any(t => t.Text == "Your account"),
            "Enter on a To address opens the account profile without launching a composer");
        KeyPress(Find("ComposeProfile"), Key.Escape);
        var from = Field("ReaderFrom");
        var here = At(from, 2);
        from.BeginClick(here, true);
        from.MoveClick(new Point(here.X + 44,here.Y));
        from.Select(0,6);
        from.EndClick(here, true);
        SettleClick(w);
        Check(!CardOpen() && from.SelectedText == "sender", "dragging over an address retains selection and never opens a card");
        Click(from, 4);
        from.BeginClick(here, false);
        MainWindow.SelectAddress(from, 2);
        from.EndClick(here, false);
        SettleClick(w);
        Check(!CardOpen() && from.SelectedText == from.Text, "a second click cancels the pending profile and keeps full-address selection");
        Click(Field("ReaderSenderName"), 1);
        SettleClick(w);
        Check(CardOpen() && Field("ProfileEmail").Text == from.Text, "clicking a sender name opens the same local card");
        ClickButton(Controls<Button>(w).First(b => b.Name == "ProfileMessage"));
        for (int n = 0; n < 80 && w.OwnedWindows.Count == 0; n++) Await(Task.Delay(25));
        var previous = w.OwnedWindows.OfType<Window>().Single();
        Check(!CardOpen() && previous.Title == "Review the timeline" &&
            Controls<Button>(previous).Count(b => b.Name.StartsWith("Subject", StringComparison.Ordinal)) == 3 &&
            w.Selected?.Subject == "Project handoff", "a history tile opens the correct pop-out with a single action set and keeps the original selection");
        previous.Close();
        ClickButton(Find("ReaderAvatar"));
        var stale = Controls<Button>(w).First(b => b.Name == "ProfileMessage");
        w.vault.Modify(prior[0], Change.Move, Folders.Junk, queue: false);
        ClickButton(stale);
        Await(Task.Delay(100));
        Check(!CardOpen() && w.OwnedWindows.Count == 0 && !w.vault.LetterById(prior[0])!.Read,
            "a message moved to Junk after opening the card stays closed and unread");
        w.vault.Modify(prior[0], Change.Move, Folders.Archive, queue: false);
        ClickButton(Find("ReaderAvatar"));
        ClickButton(Find("ComposeProfile"));
        var compose = w.OwnedWindows.OfType<ComposeWindow>().Single();
        Check(compose.to.Text.Contains("sender@example.invalid") && !CardOpen(), "New mail from the profile addresses the intended local draft without sending");
        compose.Close();
        foreach (var arrow in arrows)
        {
            ClickButton(arrow);
            var reply = w.OwnedWindows.OfType<ComposeWindow>().Single();
            Check(arrow.Name switch
            {
                "SubjectReply" => reply.to.Text.Contains("sender@example.invalid") && reply.cc.Text == "",
                "SubjectReplyAll" => reply.to.Text.Contains("sender@example.invalid") && reply.cc.Text.Contains("second@example.invalid"),
                "SubjectForward" => reply.to.Text == "" && reply.cc.Text == "" && reply.bcc.Text == "" &&
                    reply.subject.Text == "Fw: Project handoff",
                _ => false
            }, arrow.Name + " opens the expected unsent composition");
            reply.Close();
        }
        if (stress)
        {
            var references = new WeakReference[60];
            for (int i = 0; i < references.Length; ++i)
            {
                ClickButton(Find("ReaderAvatar"));
                references[i] = new WeakReference(Controls<Border>(w).Single(b => b.Name == "ReaderContactCard"));
                if (i % 2 == 0) ClickButton(Find("MoreProfileMessages"));
                if (i % 3 == 0) ClickButton(Find("ProfileFiles"));
                KeyPress(Find("ProfileOverview"), Key.Escape);
            }
            Await(Task.Delay(250));
            for (int i = 0; i < 3; ++i)
            {
                Pump();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            Console.WriteLine($"STRESS retained_cards={references.Count(r => r.IsAlive)}");
            Check(references.All(r => !r.IsAlive), "closing sixty contact cards releases all their visual trees");
        }
        ClickButton(Find("ReaderAvatar"));
        w.messages.UnselectAll();
        Pump();
        Check(!CardOpen() && w.OwnedWindows.Count == 0, "clearing the message drops the card and its host event handlers");
        w.messages.SelectedIndex = 0;
        Await(w.CurrentReading);
        Click(Field("ReaderFrom"), 1);
        w.messages.UnselectAll();
        SettleClick(w);
        Check(!CardOpen() && w.SelectedCount == 0, "leaving a message before a single click settles cancels its profile");

        var current = w.vault.Existing(account.Id, "", "people")!;
        Ui.ApplyTheme(new Preferences { Arabic = true, Theme = Theme.Light });
        var pop = new ProfileWindow { Width = 450, Height = 675, FlowDirection = FlowDirection.RightToLeft, Background = Ui.B("Canvas") };
        pop.Content = w.Reader(pop, parsed with { Summary = current, SenderMismatch = true, ReplyTo = "alternate@example.invalid" }, true);
        Invisible(pop);
        var sender = Controls<AddressField>(pop).Single(f => f.Name == "ReaderFrom");
        Click(sender, 2);
        SettleClick(pop);
        var profile = Controls<Border>(pop).Single(b => b.Name == "ReaderContactCard");
        var relative = profile.TranslatePoint(new Point(), (FrameworkElement)pop.Content);
        Check(profile.FlowDirection == FlowDirection.RightToLeft && profile.ReadLocalValue(FrameworkElement.FlowDirectionProperty)
                is FlowDirection.RightToLeft && Controls<AddressField>(profile).All(f => f.FlowDirection == FlowDirection.LeftToRight) &&
                relative.Y >= sender.TranslatePoint(new Point(0, sender.ActualHeight), (FrameworkElement)pop.Content).Y,
            "the RTL card keeps the sender visible and phone numbers and addresses left to right");
        Check(Controls<AddressField>(profile).Single(b => b.Name == "ProfileEmail").Text == "sender@example.invalid" &&
            Controls<Button>(profile).Count(b => b.Name == "ProfileMessage") == 3 &&
            Controls<TextBlock>(profile).Any(t => t.Text.Contains("عنوان الرد")) &&
            relative.X >= 0 && relative.X + profile.ActualWidth <= ((FrameworkElement)pop.Content).ActualWidth &&
            relative.Y >= 0 && relative.Y + profile.ActualHeight <= ((FrameworkElement)pop.Content).ActualHeight,
            "a light Arabic pop-out keeps the sender card in bounds and separate from a mismatched reply address");
        Capture((FrameworkElement)pop.Content, "contact-card-ar");
        w.SimulatedReadingFocus = false;
        pop.LoseFocus();
        Pump();
        Check(!Controls<Border>(pop).Any(b => b.Name == "ReaderContactCard"), "switching away from the reader dismisses its profile");
        w.SimulatedReadingFocus = true;
        Click(sender, 2);
        w.SimulatedReadingFocus = false;
        pop.LoseFocus();
        SettleClick(pop);
        Check(!Controls<Border>(pop).Any(b => b.Name == "ReaderContactCard"), "deactivation also cancels a pending single click");
        foreach (var folder in new[] { Folders.Drafts, Folders.Outbox })
        {
            pop.Content = w.Reader(pop, parsed with { Summary = current with { Folder = folder } }, true);
            Pump();
            Check(!Controls<Button>(pop).Any(b => b.Name.StartsWith("Subject", StringComparison.Ordinal)),
                "no response arrows on " + folder);
        }
        pop.Close();
        w.Close();
        Pump();
        Ui.ApplyTheme(new Preferences { Arabic = false, Theme = Theme.Light });
    }
}
