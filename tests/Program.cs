using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    static int passed;
    internal static string Root = Path.Combine(Path.GetTempPath(), "LockedIn.Tests-" + Guid.NewGuid().ToString("N"));
    static void Check(bool ok, string title)
    {
        if (!ok)
            throw new InvalidOperationException(title);
        Console.WriteLine($"PASS {++passed,3}  {title}");
    }
    [STAThread]
    static int Main(string[] args)
    {
        bool managed = args.Contains("--managed");
        AppContext.SetSwitch("LockedIn.ManagedOnly", managed);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(Root);
        try
        {
            var app = new App { TestHost = true };
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // A background suite uses direct control events and synthetic
            // input. Don't deliver desktop keystrokes to a test composition.
            System.Windows.Input.InputManager.Current.PreProcessInput += (_, e) =>
            {
                if (e.StagingItem.Input is System.Windows.Input.KeyEventArgs or System.Windows.Input.TextCompositionEventArgs)
                    e.Cancel();
            };
            Ui.ApplyTheme(new Preferences { Theme = Theme.Light, Arabic = false });
            bool fallback = managed || args.Contains("--expect-fallback");
            Check(RustCore.Enabled != fallback, fallback ? "Managed fallback active" : "Verified Rust library loaded and ABI matched");
            if (args is ["--verify-update" or "--rehearse-upgrade", var release])
            {
                using var offline = new OfflineTraffic();
                Task.Run(() => CheckPublishedUpdate(release, args[0] == "--rehearse-upgrade")).GetAwaiter().GetResult();
                Check(offline.Attempts == 0, "packaging checks do not contact GitHub");
                return 0;
            }
            if (args is ["--check-live-feed" or "--verify-live-update"])
            {
                Task.Run(() => LiveUpdateCheck(args[0] == "--verify-live-update")).GetAwaiter().GetResult();
                return 0;
            }
            if (args is ["--hosted-google-probe"])
            {
                Task.Run(HostedGoogleProbe).GetAwaiter().GetResult();
                return 0;
            }
            if (args.Contains("--favorites"))
            {
                using var offline = new OfflineTraffic();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                FavoritesTests();
                Check(offline.Attempts == 0, "renaming Favorites is local and leaves every provider untouched");
                return 0;
            }
            if (args.Contains("--reader-stress"))
            {
                using var offline = new OfflineTraffic();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                ReadTimerChecks();
                NewsletterTests(stress: true);
                Check(offline.Attempts == 0, "read timing and repeated newsletter navigation stay offline");
                return 0;
            }
            if (args.Contains("--update-and-scroll"))
            {
                using var offline = new OfflineTraffic();
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                UpdatePanelTests();
                BulkChecks();
                Check(offline.Attempts == 0, "updates and scrolling exercised without a live mail connection");
                return 0;
            }
            if (args.Contains("--action-layout"))
            {
                using var offline = new OfflineTraffic();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                ActionLayoutTests();
                Check(offline.Attempts == 0, "inline actions and spacing tests use no real network");
                return 0;
            }
            if (args.Contains("--reader-controls"))
            {
                using var offline = new OfflineTraffic();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                ReaderControls(args.Contains("--stress-cards"));
                Check(offline.Attempts == 0, "profiles and message actions stay offline");
                return 0;
            }
            if (args.Contains("--reader-layout"))
            {
                using var offline = new OfflineTraffic();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                ReaderLayoutTests();
                ReadTimerChecks();
                Check(offline.Attempts == 0, "header selection, color modes, compact rows and read timing stay offline");
                return 0;
            }
            if (args.Contains("--newsletter"))
            {
                using var offline = new OfflineTraffic();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                NewsletterTests();
                Check(offline.Attempts == 0, "newsletter preview uses only the synthetic image host");
                return 0;
            }
            if (args is ["--check-published-icon", var publicIcon])
            {
                CheckPublishedIcon(publicIcon);
                return 0;
            }
            if (args.Contains("--profile-inbox") || args.Contains("--profile-idle") || args.Contains("--profile-pictures") || args.Contains("--profile-newsletter"))
            {
                using var offline = new OfflineTraffic();
                bool extended = args.Contains("--extended-idle");
                ProfileInbox(args.Contains("--profile-idle"), extended || args.Contains("--real-delay"), args.Contains("--profile-pictures"),
                    args.Contains("--profile-newsletter"), extended || args.Contains("--focus-cycle"), extended);
                Check(offline.Attempts == 0, "synthetic inbox profiling stays offline");
                return 0;
            }
            if (args.Contains("--profile-layout"))
            {
                using var offline = new OfflineTraffic();
                ProfileLayout();
                Check(offline.Attempts == 0, "mail layout measurement uses no network");
                return 0;
            }
            if (args.Contains("--profile-mail"))
            {
                ProfileMail();
                return 0;
            }
            if (args.Contains("--profile-only"))
            {
                Profile();
                return 0;
            }
            CoreParity();
            if (args.Contains("--core-only"))
                return 0;
            using (var offline = new OfflineTraffic())
            {
                Task.Run(UpdateChecks).GetAwaiter().GetResult();
                Check(offline.Attempts == 0, "update fixtures never access the network");
            }
            if (args.Contains("--updates-only")) return 0;
            using (var offline = new OfflineTraffic())
            {
                Task.Run(CacheWindowTests).GetAwaiter().GetResult();
                Check(offline.Attempts == 0, "cache, history and paging fixtures never contact a live service");
            }
            if (args.Contains("--cache-only")) return 0;
            VaultTests();
            using (var probes = new OfflineTraffic())
            {
                MailTests();
                InboxDataChecks();
                Check(probes.Attempts == 0, "MIME and remote image tests made no managed DNS or socket connection attempts");
            }
            ImportTests();
            TransportTests();
            OrganizerTests();
            if (args.Contains("--load"))
                LoadTests();
            if (args.Contains("--ui"))
            {
                using var probes = new OfflineTraffic();
                VisualTests();
                Check(probes.Attempts == 0, "offline WPF session made no managed DNS or socket connection attempts");
            }
            if (args.Contains("--ui") || args.Contains("--browser"))
                BrowserTests();
            Console.WriteLine($"{passed} checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            if (Application.Current != null)
                foreach (Window w in Application.Current.Windows.Cast<Window>().Reverse().ToList())
                {
                    try
                    {
                        w.Close();
                    }
                    catch (Exception) { /* Preserve the first test failure. */ }
                }
            if (Root.StartsWith(Path.Combine(Path.GetTempPath(), "LockedIn.Tests-"), StringComparison.OrdinalIgnoreCase))
                try
                {
                    Directory.Delete(Root, true);
                }
                catch (IOException) { Console.Error.WriteLine("Temporary profile still in use."); }
        }
    }
    sealed class OfflineTraffic : System.Diagnostics.Tracing.EventListener
    {
        internal int Attempts;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name is "System.Net.NameResolution" or "System.Net.Sockets")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Informational);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs item)
        {
            if (item.EventName is "ResolutionStart" or "ConnectStart")
                Interlocked.Increment(ref Attempts);
        }
    }
    static partial void MailTests();
    static partial void TransportTests();
    static partial void OrganizerTests();
    static partial void LoadTests();
    static partial void VisualTests();
    static void VaultTests()
    {
        string dir = Path.Combine(Root, "vault"), marker = "PrivateMarker52be6dec", secret = "ExamplePassword5a8";
        int blocked = 0;
        foreach (var path in new[] { @"\\example.invalid\share\test.txt", @"C:\fake.txt:stream", @"\\?\C:\test.txt", "file.txt" })
        {
            try
            {
                FileSafety.RequireLocal(path);
            }
            catch (UserProblem) { blocked++; }
        }
        Check(blocked == 4, "UNC, device, alternate stream and relative input paths rejected");
        var a = new Account { Email = "tester@example.invalid", Provider = Provider.Imap };
        var m = new Letter { Account = a.Id, Address = "chef@example.invalid", Sender = "Rana", Subject = marker, Remote = "5", RemoteFolder = "INBOX", HasFiles = true, Thread = "t", Date = DateTimeOffset.Now.AddHours(-1) };
        using (var db = new Vault(dir))
        {
            Console.WriteLine(db.Engine);
            db.SaveAccount(a, new Credentials(secret));
            Check(db.Secrets(a.Id).Password == secret && db.Accounts()[0].Email == a.Email, "DPAPI credentials and account config round-trip");
            db.Store(m, "table lunch القائمة", Encoding.UTF8.GetBytes(marker));
            var n = m with
            {
                Id = 0,
                Remote = "7",
                Date = DateTimeOffset.Now,
                Subject = "Re: lunch",
                Read = true
            };
            db.Store(n, "reply", null);
            Check(db.List(new(Threads: true)) is [{ GroupSize: 2, Subject: "Re: lunch" }], "threading includes only one account");
            Check(db.List(new(Search: "from:chef subject:Private has:attachment is:unread body:القائ")).Single().Id == m.Id, "FTS prefix, sender, subject, Arabic, files, unread");
            Check(db.List(new(Search: "' OR 1=1--")).Count == 0 && db.List(new()).Count == 2, "parameterized search handles query syntax");
            Check(db.Addresses("Ran").Single() == m.Address, "recent sender lookup");
            Check(db.Counts()[(Ids.All, Folders.Inbox)] == 1, "unified unread counts");
            db.Modify(m.Id, Change.Read, "1");
            db.Modify(m.Id, Change.Read, "0");
            db.Modify(m.Id, Change.Move, Folders.Archive);
            Check(db.PendingFor(a.Id).Count == 2 && db.LetterById(m.Id)?.Folder == Folders.Archive, "optimistic offline changes coalesce");
            db.RemoteState(m.Id, true, false, Folders.Inbox);
            Check(db.LetterById(m.Id) is { Read: false, Folder: Folders.Archive }, "stale sync cannot override pending changes");
            foreach (var p in db.PendingFor(a.Id))
                db.Complete(p);
            db.SetLocal(m.Id, "snooze", Words.Now + 100);
            Check(db.List(new(Folder: Folders.Snoozed)).Count == 1 && db.Wake(Words.Now + 101).Count == 1, "snooze and wake");
            try
            {
                db.Atomic(() => { db.Modify(m.Id, Change.Flag, "1"); throw new InvalidOperationException(); });
            }
            catch (InvalidOperationException) { }
            Check(!db.LetterById(m.Id)!.Flag && !db.PendingFor(m.Id), "multiple changes roll back together");
            var outbox = new Letter { Account = a.Id, Folder = Folders.Outbox, Delivery = Delivery.Waiting, Due = Words.Now - 1 };
            db.Store(outbox, "draft", null, new Composition { Subject = "draft" });
            Check(!db.Claim(outbox.Id, "another-account"), "stale delivery worker cannot claim a draft queued for a different account");
            Check(db.HasDue() && db.Claim(outbox.Id, a.Id) && !db.Claim(outbox.Id, a.Id) && !db.CancelSend(outbox.Id), "one atomic outbox claim");
            db.Save(new Preferences { Density = Density.Roomy });
            db.BackupPreferences(Path.Combine(Root, "backup.lockedin"), db.LoadPreferences());
            Check(db.ReadBackup(Path.Combine(Root, "backup.lockedin")).Density == Density.Roomy, "protected settings backup and restore");
        }
        var data = File.ReadAllBytes(Path.Combine(dir, "mail.db"));
        Check(!data.AsSpan().StartsWith("SQLite format"u8) && data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(marker)) < 0 && data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) < 0, "encrypted database has no plaintext header, marker or password");
        using (var db = new Vault(dir))
        {
            Check(db.Raw(m.Id)!.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(marker)) && db.Secrets(a.Id).Password == secret, "encrypted restart preserves MIME and credentials");
            var held = db.List(new(Folder: Folders.Outbox)).Single();
            Check(held.Delivery == Delivery.Review && !db.HasDue() && db.CancelSend(held.Id) && db.Draft(held.Id)?.Subject == "draft", "interrupted submission held on restart and recovered to Drafts");
            Check(db.ClearCache() == 2 && db.Draft(held.Id) != null, "cache clearing preserves unsent work");
        }
    }
}
