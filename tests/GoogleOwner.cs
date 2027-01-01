using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void GoogleOwnerTests()
    {
        const string email = "owner@example.invalid";
        var registration = DesktopClient.GoogleMailboxOnly ? DesktopClient.Bundled(Provider.Google)!
            : new DesktopClient("123456-owner.apps.googleusercontent.com");
        var secret = "GOCSPX-" + Guid.NewGuid().ToString("N");
        var root = Path.Combine(Root, "owner");
        using (var db = new Vault(root))
            db.Save(new Preferences { Arabic = false, Offline = false, Theme = Theme.Light });
        var main = Invisible(new MainWindow(root, true));
        Await(main.CurrentQuery);
        bool safe = true, opened = false;
        int attempts = 0, exchanges = 0, renewals = 0;
        string phase = "";
        using var provider = new Simulated((req, body) =>
        {
            var uri = req.RequestUri!;
            safe &= !uri.ToString().Contains(secret) && !req.Headers.ToString().Contains(secret);
            if (uri.AbsoluteUri == "https://oauth2.googleapis.com/token")
            {
                var form = HttpUtility.ParseQueryString(body);
                safe &= req.Method == HttpMethod.Post && form["client_secret"] == secret && form["client_id"] == registration.Id;
                if (form["grant_type"] == "refresh_token")
                {
                    renewals++;
                    safe &= form["refresh_token"] == "verified";
                }
                else
                {
                    exchanges++;
                    safe &= form["code"] == "local-test" && !string.IsNullOrEmpty(form["code_verifier"]);
                }
                if (phase == "refused")
                    return ReplyJson(new { error = "invalid_client", error_description = secret }, HttpStatusCode.BadRequest);
                return ReplyJson(new { access_token = "test-access", token_type = "Bearer", refresh_token = phase, expires_in = 3600 });
            }
            safe &= !body.Contains(secret) && uri.Host == "gmail.googleapis.com" &&
                uri.AbsolutePath.EndsWith("/profile") && req.Headers.Authorization?.Parameter == "test-access";
            return ReplyJson(new { emailAddress = phase == "wrong" ? "different@example.invalid" : email });
        });
        using var transport = new HttpClient(provider);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
        Task<HttpResponseMessage>? reply = null;
        void Visit(string url)
        {
            var request = new Uri(url);
            safe &= !url.Contains(secret) && !url.Contains("client_secret") && request.Scheme == "https" && request.IsDefaultPort;
            if (request.Host == "console.cloud.google.com")
            {
                opened = request.AbsolutePath == "/auth/clients/" + registration.Id &&
                    HttpUtility.ParseQueryString(request.Query)["project"] == registration.Id.Split('-')[0];
                return;
            }
            var q = HttpUtility.ParseQueryString(request.Query);
            var target = new Uri(q["redirect_uri"]!);
            if (request.Host != "accounts.google.com" || target.Host != "127.0.0.1" || target.Scheme != "http")
                throw new InvalidOperationException();
            safe &= q["client_id"] == registration.Id && q["code_challenge_method"] == "S256" &&
                q["scope"] == "https://www.googleapis.com/auth/gmail.modify " + ProviderOptions.GoogleOwnedEvents;
            attempts++;
            if (phase != "cancel")
                reply = http.GetAsync(target + "?state=" + q["state"] + (phase == "deny" ? "&error=access_denied" : "&code=local-test"));
        }

        var invalid = Invisible(main.GoogleOwnerDialog(main, registration, null, Visit, transport));
        Controls<Button>(invalid.Body).Single(x => x.Name == "OpenOwnerGoogle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var input = Controls<PasswordBox>(invalid.Body).Single();
        input.Password = "invalid-value";
        Await(invalid.Commit());
        Check(opened && input.Password.Length == 0 && invalid.Error.IsVisible && attempts == 0 &&
            !Controls<TextBox>(invalid.Body).Any() && !invalid.Error.Text.Contains("invalid-value"),
            "owner setup links to Google, rejects unrelated input and clears the masked field");
        input.Password = secret;
        invalid.Close();
        Check(input.Password.Length == 0 && main.vault.Accounts().Count == 0, "closing owner setup clears an unsubmitted credential");
        if (DesktopClient.GoogleMailboxOnly)
        {
            bool blocked = false;
            try { (registration with { Secret = secret }).Save(main.vault, Provider.Google); }
            catch (UserProblem) { blocked = true; }
            Check(blocked && DesktopClient.Local(main.vault, Provider.Google) == null && DesktopClient.Find(main.vault, Provider.Google) == null,
                "a mailbox-only client cannot be saved or selected as a shared Google registration");
        }

        bool Attempt(string stage, Account? current = null)
        {
            phase = stage;
            reply = null;
            var form = main.GoogleOwnerDialog(main, registration, current, Visit, transport);
            form.WindowStartupLocation = WindowStartupLocation.Manual;
            form.ShowInTaskbar = form.ShowActivated = false;
            form.Left = form.Top = -20000;
            PasswordBox? masked = null;
            form.ContentRendered += (_, _) =>
            {
                masked = Controls<PasswordBox>(form.Body).Single();
                if (stage == "deny")
                    Capture((FrameworkElement)form.Content, "google-owner");
                masked.Password = secret;
                form.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                safe &= masked.Password.Length == 0;
            };
            var end = DateTime.UtcNow.AddSeconds(12);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (form.Error.IsVisible || DateTime.UtcNow > end || stage == "cancel" && form.Busy)
                    form.Close();
            };
            timer.Start();
            var saved = main.ShowConnection(main, form);
            timer.Stop();
            safe &= masked?.Password.Length == 0 && !form.Error.Text.Contains(secret);
            if (stage == "cancel")
                return safe && !saved && reply == null;
            if (reply == null)
                return false;
            Await(reply);
            using var response = reply.Result;
            string page = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return safe && !page.Contains(secret) && !page.Contains(email) &&
                response.IsSuccessStatusCode == saved && saved == (stage == "verified");
        }

        Check(Attempt("cancel") && attempts == 1 && Attempt("deny") && exchanges == 0 &&
            Attempt("refused") && exchanges == 1 && main.vault.Accounts().Count == 0 &&
            main.vault.Value<long>("SELECT COUNT(*) FROM kv WHERE kind IN ('credential','oauth-client')") == 0,
            "cancel, refused consent and rejected Google client leave no account, setup credential or leaked error");
        Check(Attempt("verified") && main.vault.Accounts().Single().Email == email && main.folder == Folders.Inbox,
            "Google owner sign-in verifies the identity over a real loopback callback and opens its Inbox");
        var a = main.vault.Accounts().Single();
        var grant = main.vault.Secrets(a.Id);
        Check(grant.ClientSecret == secret && grant.Refresh == "verified" && a.PersonalOAuth &&
            DesktopClient.Local(main.vault, Provider.Google) == null && DesktopClient.Find(main.vault, Provider.Google)?.Secret != secret &&
            DesktopClient.Find(main.vault, Provider.Google, a)?.Secret == secret &&
            main.vault.Value<long>("SELECT COUNT(*) FROM kv WHERE kind='credential'") == 1 &&
            main.vault.Value<long>("SELECT COUNT(*) FROM kv WHERE instr(data,@0)>0", Encoding.UTF8.GetBytes(secret)) == 0,
            "only the mailbox can resolve its Windows-protected credential and no setup copy exists");
        Check(Attempt("wrong", a) && main.vault.Secrets(a.Id) == grant && main.vault.Accounts().Count == 1,
            "a failed Google connection update keeps the original identity and credential");
        main.Close();
        Pump();
        var database = Path.Combine(root, "mail.db");
        bool encrypted = File.ReadAllBytes(database).AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) < 0;
        using var reopened = new Vault(root);
        phase = "rotated";
        var sessions = new Sessions(reopened, transport);
        var next = sessions.Get(a, CancellationToken.None);
        Await(next);
        Check(safe && encrypted && renewals == 1 && reopened.Secrets(a.Id) == (grant with { Refresh = "rotated" }),
            "reopened Gmail uses the protected credential only at Google's HTTPS token endpoint during renewal");
        reopened.RemoveAccount(a.Id);
        sessions.Forget(a.Id);
        Check(reopened.Value<long>("PRAGMA secure_delete") == 1 && !reopened.HasAccount(a.Id) &&
            reopened.Value<long>("SELECT COUNT(*) FROM kv WHERE kind IN ('credential','oauth-client')") == 0 &&
            DesktopClient.Find(reopened, Provider.Google)?.Secret != secret,
            "disconnect removes the Google credential and refresh token with no profile-wide fallback");
        if (DesktopClient.GoogleMailboxOnly)
        {
            // Independent setup can run before the user opens any mail.
            var prepareDir = Path.Combine(Root, "prepared");
            var microsoftClient = DesktopClient.Bundled(Provider.Microsoft);
            var prior = new Account
            {
                Provider = Provider.Microsoft, Email = "existing-ms@example.invalid",
                MicrosoftUserId = "existing-synthetic-id", ClientId = microsoftClient?.Id ?? Guid.NewGuid().ToString("D"),
                SyncCalendar = true
            };
            var priorGrant = new Credentials(Refresh: "test-microsoft-refresh");
            using (var clean = new Vault(prepareDir, setupOnly: true))
            {
                clean.Save(new Preferences { Arabic = false, Offline = false, Theme = Theme.Light });
                opened = false;
                var canceled = Invisible(MainWindow.PrepareGoogleDialog(clean, Visit));
                Check(!opened, "one-time Google setup does not automatically open a browser");
                Controls<Button>(canceled.Body).Single(x => x.Name == "OpenOwnerGoogle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(opened && safe, "owner link opens only the correct Google desktop registration without a credential");
                var inputBox = Controls<PasswordBox>(canceled.Body).Single();
                inputBox.Password = secret;
                canceled.Close();
                Check(inputBox.Password.Length == 0 && !DesktopClient.HasGoogleSetup(clean),
                    "closing publisher configuration without saving keeps the profile empty");
                var setup = MainWindow.PrepareGoogleDialog(clean);
                setup.WindowStartupLocation = WindowStartupLocation.Manual;
                setup.ShowInTaskbar = setup.ShowActivated = false;
                setup.Left = setup.Top = -20000;
                setup.ContentRendered += (_, _) =>
                {
                    var field = Controls<PasswordBox>(setup.Body).Single();
                    safe &= !setup.Accept.IsEnabled;
                    Capture((FrameworkElement)setup.Content, "google-publisher");
                    field.Password = secret;
                    safe &= setup.Accept.IsEnabled && !Controls<TextBox>(setup.Body).Any();
                    setup.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    safe &= field.Password.Length == 0;
                    if (setup.IsVisible)
                        setup.Close();
                };
                Check(setup.ShowDialog() == true && safe && DesktopClient.HasGoogleSetup(clean) &&
                    DesktopClient.PreparedGoogle(clean) == (registration with { Secret = secret }) &&
                    DesktopClient.Local(clean, Provider.Google) == null && clean.Accounts().Count == 0 &&
                    clean.Value<long>("SELECT COUNT(*) FROM kv WHERE instr(data,@0)>0", Encoding.UTF8.GetBytes(secret)) == 0,
                    "standalone publisher setup prepares a single protected Google value without connecting mail");
                var repeat = Invisible(MainWindow.PrepareGoogleDialog(clean));
                Check(!Controls<PasswordBox>(repeat.Body).Any() && !repeat.Accept.IsVisible,
                    "a second setup cannot silently replace an existing Google credential");
                repeat.Close();
                DesktopClient.ClearGoogleSetup(clean);
                Check(!DesktopClient.HasGoogleSetup(clean) && DesktopClient.PreparedGoogle(clean) == null,
                    "unused Google setup can be removed before the first login");
                (registration with { Secret = secret }).PrepareGoogle(clean);
                clean.SaveAccount(prior, priorGrant);
                var userPrefs = clean.LoadPreferences();
                userPrefs.DefaultAccount = prior.Id;
                clean.Save(userPrefs);
            }
            var app = Invisible(new MainWindow(prepareDir, true));
            Await(app.CurrentQuery);
            bool PriorIntact() => app.vault.Accounts().Single(x => x.Id == prior.Id) is { SyncCalendar: true } old &&
                old.MicrosoftUserId == prior.MicrosoftUserId && old.ClientId == prior.ClientId &&
                app.vault.Secrets(prior.Id) == priorGrant && app.vault.LoadPreferences().DefaultAccount == prior.Id;
            bool Normal(string stage)
            {
                phase = stage;
                reply = null;
                var form = app.CreateAccountDialog(app, null, Visit, transport);
                form.WindowStartupLocation = WindowStartupLocation.Manual;
                form.ShowInTaskbar = form.ShowActivated = false;
                form.Left = form.Top = -20000;
                form.ContentRendered += (_, _) =>
                {
                    safe &= !Controls<PasswordBox>(form.Body).Any() &&
                        Controls<TextBox>(form.Body).All(t => t.Name == "EmailAddress" && t.Text == "");
                    safe &= !Controls<CheckBox>(form.Body).Any(t => t.IsVisible);
                    if (stage == "deny" && microsoftClient != null)
                    {
                        safe &= Controls<Button>(form.Body).Any(b => b.Name == "MicrosoftSignIn" && b.IsVisible);
                        Capture((FrameworkElement)form.Content, "microsoft-google-sign-in");
                    }
                    Controls<Button>(form.Body).Single(b => b.Name == "GoogleSignIn")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                var end = DateTime.UtcNow.AddSeconds(12);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                timer.Tick += (_, _) =>
                {
                    if (form.Error.IsVisible || DateTime.UtcNow > end)
                        form.Close();
                };
                timer.Start();
                var connected = app.ShowConnection(app, form);
                timer.Stop();
                if (reply == null)
                    return false;
                Await(reply);
                using var done = reply.Result;
                return safe && done.IsSuccessStatusCode == connected && connected == (stage == "verified");
            }
            Check(Normal("deny") && app.vault.Accounts().Count == 1 && DesktopClient.HasGoogleSetup(app.vault) &&
                app.vault.Value<long>("SELECT COUNT(*) FROM kv WHERE kind='credential'") == 1 && PriorIntact(),
                "declined Google sign-in preserves Microsoft and keeps the protected setup for retry");
            app.vault.Run("CREATE TEMP TRIGGER reject_test_account BEFORE INSERT ON kv WHEN new.kind='account' BEGIN SELECT RAISE(ABORT,'test-only'); END;");
            Check(Normal("save-failed") && DesktopClient.PreparedGoogle(app.vault)?.Secret == secret && app.vault.Accounts().Count == 1 && PriorIntact(),
                "failed mailbox commit rolls back credential transfer and the browser never reports success");
            app.vault.Run("DROP TRIGGER reject_test_account");
            Check(Normal("verified") && app.vault.Accounts().Single(x => x.Provider == Provider.Google).PersonalOAuth &&
                app.folder == Folders.Inbox && app.account != prior.Id && PriorIntact() &&
                app.vault.Secrets(app.account).ClientSecret == secret && !DesktopClient.HasGoogleSetup(app.vault) &&
                DesktopClient.Local(app.vault, Provider.Google) == null && DesktopClient.Find(app.vault, Provider.Google) == null,
                "one Google button returns to the Inbox and atomically removes the one-time setup value");
            var connectedId = app.account;
            bool alreadyLinked = false;
            try { DesktopClient.Require(app.vault, Provider.Google); }
            catch (UserProblem problem) { alreadyLinked = problem.Message.Contains("already connected"); }
            Check(alreadyLinked, "a second Gmail login cannot reuse the first mailbox's private credential");
            var linkedPicker = Invisible(app.CreateAccountDialog(app, null));
            Check(!Controls<Button>(linkedPicker.Body).Any(b => b.Name == "GoogleSignIn") &&
                !Controls<PasswordBox>(linkedPicker.Body).Any(),
                "the picker never invites users to reuse a mailbox-only Google credential");
            linkedPicker.Close();
            app.vault.RemoveAccount(connectedId);
            Check(!app.vault.HasAccount(connectedId) && !DesktopClient.HasGoogleSetup(app.vault) &&
                app.vault.Value<long>("SELECT COUNT(*) FROM kv WHERE kind IN ('credential','oauth-client')") == 1 && PriorIntact() &&
                Directory.EnumerateFiles(prepareDir).All(f => Path.GetFileName(f) is "mail.db" or "profile.key"),
                "disconnect removes the Google credential and leaves the original Microsoft account, token and default unchanged");
            app.Close();
            Pump();
        }
    }
}
