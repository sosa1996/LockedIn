using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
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
    static void BrowserTests()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var dir = Path.Combine(Root, "browser");
        PersonalMailRoutes();
        GoogleOwnerTests();
        static DesktopClient? PublicClient(Provider p) =>
            p == Provider.Google && DesktopClient.GoogleMailboxOnly ? null : DesktopClient.Bundled(p);
        if (PublicClient(Provider.Google) == null)
            ActivateProvider(Provider.Google, personal: true);
        foreach (var p in new[] { Provider.Google, Provider.Microsoft })
            if (PublicClient(p) == null)
                ActivateProvider(p);
        var ms = new DesktopClient(Guid.NewGuid().ToString());
        var google = DesktopClient.ReadGoogle(new MemoryStream("""
            {"installed":{"client_id":"desktop.apps.googleusercontent.com","client_secret":"desktop-test","token_uri":"https://wrong.invalid"}}
            """u8.ToArray()));
        bool rejected = false;
        try
        {
            DesktopClient.ReadGoogle(new MemoryStream("""{"web":{"client_id":"web.apps.googleusercontent.com"}}"""u8.ToArray()));
        }
        catch (UserProblem) { rejected = true; }
        Check(rejected, "web registrations cannot be imported as Google desktop clients");
        using (var db = new Vault(dir))
        {
            db.Save(new Preferences { Arabic = false, Theme = Theme.Light, Offline = false });
            foreach (var provider in new[] { Provider.Microsoft, Provider.Google })
            {
                var bundled = PublicClient(provider);
                var first = DesktopClient.Find(db, provider);
                Check(first == bundled && (first == null || first.Secret.Length == 0),
                    provider + " clean profile resolves only the publisher's public registration");
            }
            if (DesktopClient.Bundled(Provider.Microsoft) is { } microsoftClient)
                ms = microsoftClient;
            else
                ms.Save(db, Provider.Microsoft);
            if (PublicClient(Provider.Google) is { } googleClient)
                google = googleClient;
            else if (!DesktopClient.MicrosoftDistribution)
                google.Save(db, Provider.Google);
        }
        var main = Invisible(new MainWindow(dir, true));
        Await(main.CurrentQuery);
        Check(DesktopClient.Find(main.vault, Provider.Google) == (DesktopClient.MicrosoftDistribution ? null : google) &&
            DesktopClient.Find(main.vault, Provider.Microsoft) == ms,
            "clean installations resolve publisher IDs and saved local registrations survive a profile restart");
        foreach (var provider in new[] { Provider.Google, Provider.Microsoft })
            Check((DesktopClient.Local(main.vault, provider) == null) == (DesktopClient.MicrosoftDistribution || PublicClient(provider) != null),
                provider + " sign-in uses a bundled ID directly when present, without saving a local override");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
        void Exercise(bool gmail, string scenario, string? typed = null)
        {
            bool calendar = main.prefs.RemoteCalendar;
            var client = gmail ? google : ms;
            var address = typed != null && scenario != "wrong" ? typed : gmail ? "gmail@example.invalid" : "ms@example.invalid";
            string challenge = "", redirect = "";
            bool valid = false;
            bool denied = scenario == "deny";
            bool success = scenario is "ok" or "no-calendar";
            bool cancel = scenario == "cancel";
            bool offline = scenario == "offline";
            var simulated = new Simulated((request, body) =>
            {
                var uri = request.RequestUri!;
                if (uri.AbsolutePath.EndsWith("/token"))
                {
                    var fields = HttpUtility.ParseQueryString(body);
                    bool hosted = gmail && DesktopClient.HostedGoogle;
                    valid &= uri.Host == (hosted ? DesktopClient.GoogleSignInHost : gmail ? "oauth2.googleapis.com" : "login.microsoftonline.com") &&
                        request.Headers.Contains("DPoP") == hosted && (!hosted || uri.AbsolutePath == "/api/google/token") &&
                        fields["code"] == "test-code" && fields["redirect_uri"] == redirect && fields["client_id"] == client.Id &&
                        fields["client_secret"] == (gmail && google.Secret.Length > 0 ? google.Secret : null) &&
                        (gmail || uri.AbsolutePath == "/common/oauth2/v2.0/token" &&
                            fields["scope"] == "offline_access User.Read Mail.ReadWrite Mail.Send" + (calendar ? " Calendars.ReadWrite" : "")) &&
                        Network.B64(SHA256.HashData(Encoding.ASCII.GetBytes(fields["code_verifier"]!))) == challenge;
                    if (scenario == "client")
                        return ReplyJson(new { error = "invalid_client", error_description = "private-server-detail" }, System.Net.HttpStatusCode.BadRequest);
                    return ReplyJson(new
                    {
                        scope = scenario == "partial" ? "User.Read" : gmail ? "https://www.googleapis.com/auth/gmail.modify" +
                            (calendar && scenario != "no-calendar" ? " https://www.googleapis.com/auth/calendar.events.owned" : "") :
                            "User.Read https://graph.microsoft.com/Mail.ReadWrite Mail.Send" +
                            (calendar && scenario != "no-calendar" ? " Calendars.ReadWrite" : ""),
                        access_token = "test-access",
                        token_type = "Bearer",
                        refresh_token = scenario,
                        expires_in = 3600
                    });
                }
                valid &= request.Headers.Authorization?.Parameter == "test-access" &&
                    uri.Host == (gmail ? "gmail.googleapis.com" : "graph.microsoft.com");
                if (scenario == "missing")
                    return ReplyJson(new
                    {
                    });
                if (gmail)
                    return ReplyJson(new
                    {
                        emailAddress = address
                    });
                if (uri.AbsolutePath.EndsWith("/me"))
                    return ReplyJson(new
                    {
                        id = scenario == "missing-id" ? "" : "user-" + address,
                        mail = address,
                        userPrincipalName = "upn@example.invalid",
                        displayName = "Test User"
                    });
                if (scenario is "blocked" or "unlicensed")
                    return ReplyJson(new { error = "hidden" }, scenario == "blocked" ? System.Net.HttpStatusCode.Forbidden : System.Net.HttpStatusCode.NotFound);
                return ReplyJson(new
                {
                    id = scenario == "no-inbox" ? "" : "inbox"
                });
            });
            using var transport = new HttpClient(simulated);
            Task<bool>? returned = null;
            var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> Return(string url)
            {
                await rendered.Task;
                var auth = new Uri(url);
                var query = HttpUtility.ParseQueryString(auth.Query);
                challenge = query["code_challenge"]!;
                redirect = query["redirect_uri"]!;
                var loop = new Uri(redirect);
                if (loop.Scheme != "http" || loop.Host != (gmail ? "127.0.0.1" : "localhost"))
                    throw new InvalidOperationException();
                valid = auth.Scheme == "https" && auth.Host == (gmail ? "accounts.google.com" : "login.microsoftonline.com") &&
                    (gmail ? auth.AbsolutePath == "/o/oauth2/v2/auth" && query["access_type"] == "offline" &&
                        query["scope"] == "https://www.googleapis.com/auth/gmail.modify" +
                            (calendar ? " https://www.googleapis.com/auth/calendar.events.owned" : "")
                        : auth.AbsolutePath == "/common/oauth2/v2.0/authorize" && query["response_mode"] == "query" &&
                        query["scope"] == "offline_access User.Read Mail.ReadWrite Mail.Send" + (calendar ? " Calendars.ReadWrite" : "")) &&
                    query["client_id"] == client.Id && query["login_hint"] == typed && query["client_secret"] == null &&
                    query["code_challenge_method"] == "S256" &&
                    (typed != null ? query["prompt"] == (gmail ? "consent" : null) : query["prompt"]!.Contains("select_account"));
                string state = query["state"]!;
                using var preconnect = new System.Net.Sockets.TcpClient();
                if (success && typed == null)
                    await preconnect.ConnectAsync(System.Net.IPAddress.Loopback, loop.Port);
                using var bogus = await browser.GetAsync(redirect + "?state=bad&code=test-code");
                using var reply = await browser.GetAsync(redirect + "?state=" + state + (denied ? "&error=access_denied" : "&code=test-code"));
                if (success && typed == null)
                {
                    byte[] one = new byte[1];
                    using var wait = new CancellationTokenSource(2000);
                    bool closed = false;
                    try { closed = await preconnect.GetStream().ReadAsync(one, wait.Token) == 0; }
                    catch (IOException) { closed = true; }
                    Check(closed, (gmail ? "Google" : "Microsoft") + " callback completed while a speculative connection was idle and closed that socket");
                }
                string page = await reply.Content.ReadAsStringAsync();
                return !bogus.IsSuccessStatusCode && reply.IsSuccessStatusCode == success &&
                    page.Contains(success ? "You're signed in" : "Sign-in incomplete") && reply.Headers.CacheControl?.NoStore == true &&
                    page.Contains("history.replaceState") && page.Contains("window.close()") == success &&
                    !page.Contains("test-code") && !page.Contains(address) && !page.Contains(state);
            }
            bool opened = false;
            main.prefs.Offline = offline;
            var sheet = main.CreateAccountDialog(main, null, url =>
            {
                opened = true;
                if (!cancel)
                    returned = Return(url);
            }, transport);
            sheet.WindowStartupLocation = WindowStartupLocation.Manual;
            sheet.Left = sheet.Top = -20000;
            sheet.ShowActivated = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            var until = DateTime.UtcNow.AddSeconds(12);
            timer.Tick += (_, _) =>
            {
                if (sheet.Error.IsVisible || (cancel && opened) || DateTime.UtcNow > until)
                    sheet.Close();
            };
            sheet.ContentRendered += (_, _) =>
            {
                var provider = Controls<Button>(sheet.Body).Single(b => b.Name == (gmail ? "GoogleSignIn" : "MicrosoftSignIn"));
                Check(!Controls<CheckBox>(sheet.Body).Any(c => c.IsVisible), "provider picker has no calendar checkbox");
                if (typed != null)
                {
                    Controls<TextBox>(sheet.Body).Single(t => t.Name == "EmailAddress").Text = typed;
                    sheet.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (typed.EndsWith(".invalid"))
                    {
                        Check(!opened && Controls<TextBlock>(sheet.Body).Any(t => t.IsVisible && t.Text == "Who provides your email?"),
                            "custom domains require a provider choice before any browser or network activity");
                        provider.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                }
                else
                    provider.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (success && gmail && sheet.IsVisible && typed == null)
                {
                    Check(Controls<ProgressBar>(sheet.Body).Any(x => x.IsVisible) && sheet.Dismiss.IsEnabled &&
                        !sheet.Accept.IsVisible, "pending sign-in has a visible cancel action and hides the email form");
                    Capture((FrameworkElement)sheet.Content, "signing-in");
                }
                rendered.TrySetResult();
            };
            timer.Start();
            bool added = main.ShowConnection(main, sheet);
            timer.Stop();
            if (returned != null)
                Await(returned);
            Check(added == success && (offline ? !opened : cancel ? opened : returned?.Result == true && valid) &&
                (cancel || offline || denied ? simulated.Requests.Count == 0 :
                    scenario is "partial" or "client" ? simulated.Requests.Count == 1 : simulated.Requests.Count >= 2) &&
                (scenario != "partial" || sheet.Error.Text.Contains("Mail access is incomplete")) &&
                (scenario != "client" || sheet.Error.Text.Contains("Check for an update") && !sheet.Error.Text.Contains("private-server-detail") && !sheet.Error.Text.Contains("client")) &&
                (scenario is not ("no-inbox" or "unlicensed") || sheet.Error.Text.Contains("open this inbox")) &&
                (scenario != "blocked" || sheet.Error.Text.Contains("administrator") && !sheet.Error.Text.Contains("hidden")) &&
                (scenario != "missing-id" || sheet.Error.Text.Contains("verify the same account")) &&
                (gmail || !denied || sheet.Error.Text.Contains("administrator approval")) &&
                (!success || sheet.Tag is Account a && a.Email == address && a.SyncCalendar == (calendar && scenario != "no-calendar") && !a.VacationPermission &&
                    (gmail || a.Display == "Test User" && a.MicrosoftUserId == "user-" + address) &&
                    main.account == a.Id && main.folder == Folders.Inbox && main.page == LockedIn.Page.Mail) &&
                (scenario != "wrong" || sheet.Error.Text.Contains("different address")),
                (gmail ? "Google" : "Microsoft") + (typed == null ? " provider button" : " email and Continue") +
                    (calendar ? " with calendar" : "") + ", browser callback and inbox result (" + scenario + ")");
            main.prefs.Offline = false;
        }
        string? openedPage = null;
        var gmailSetup = Invisible(main.GmailSetup(main, "synthetic@gmail.com", target => openedPage = target));
        Capture((FrameworkElement)gmailSetup.Content, "personal-gmail");
        var link = Controls<Button>(gmailSetup.Body).Single(x => x.Name == "GoogleAppPasswords");
        link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(openedPage == "https://myaccount.google.com/apppasswords" &&
            Controls<TextBox>(gmailSetup.Body).Single().Text == "synthetic@gmail.com",
            "Google App Passwords opens at the official URL without an address or credentials");
        var masked = Controls<PasswordBox>(gmailSetup.Body).Single();
        masked.Password = "incomplete";
        Await(gmailSetup.Commit());
        Check(masked.Password.Length == 0 && gmailSetup.Error.Text.Contains("16 characters") && main.vault.Accounts().Count == 0,
            "incomplete Gmail app passwords are cleared before any connection");
        Controls<TextBox>(gmailSetup.Body).Single().Text = "other@outlook.com";
        masked.Password = "abcd efgh ijkl mnop";
        Await(gmailSetup.Commit());
        Check(masked.Password.Length == 0 && gmailSetup.Error.Text.Contains("personal Gmail") && main.vault.Accounts().Count == 0,
            "Gmail setup rejects unrelated provider addresses before any connection");
        gmailSetup.Close();
        var invalid = Invisible(main.CreateAccountDialog(main, null, _ => throw new InvalidOperationException("unexpected login")));
        Controls<TextBox>(invalid.Body).Single(t => t.Name == "EmailAddress").Text = "no address";
        Await(invalid.Commit());
        Check(invalid.Error.Text.Contains("Enter an email address") && !invalid.Busy && !Controls<PasswordBox>(invalid.Body).Any(),
            "invalid address stays in the form without password or registration prompts");
        invalid.Close();
        var manual = Invisible(main.AccountDetails(main, null, "person@icloud.com"));
        var fields = Controls<TextBox>(manual.Body).Select(t => t.Text).ToArray();
        Check(fields.Contains("person@icloud.com") && fields.Contains("imap.mail.me.com") && fields.Contains("smtp.mail.me.com"),
            "iCloud address and TLS mail hosts are carried into manual setup");
        manual.Close();
        Exercise(false, "offline");
        Exercise(false, "ok");
        if (DesktopClient.MicrosoftDistribution)
        {
            Check(main.vault.Accounts().Single().ClientId == ms.Id &&
                main.vault.Accounts().Single().MicrosoftUserId == "user-ms@example.invalid" &&
                main.vault.Secrets(main.account).ClientSecret.Length == 0 &&
                main.vault.Value<long>("SELECT COUNT(*) FROM kv WHERE kind IN ('oauth-client','google-once')") == 0,
                "Microsoft button completes sign-in on a clean installation without a local registration or app secret");
        }
        Exercise(false, "no-calendar", "calendar-test@outlook.com");
        Check(!main.vault.Accounts().Single(a => a.Email == "calendar-test@outlook.com").SyncCalendar &&
            main.vault.Accounts().Single(a => a.Id == main.prefs.DefaultAccount).SyncCalendar,
            "Microsoft syncs calendars by default and retains verified mail when calendar access is declined");
        // Provision a separate synthetic override only for the subsequent Google regression tests.
        if (DesktopClient.MicrosoftDistribution)
            google.Save(main.vault, Provider.Google);
        Exercise(true, "no-calendar", "calendar-test@gmail.com");
        Exercise(true, "ok");
        Check(!main.vault.Accounts().Single(a => a.Email == "calendar-test@gmail.com").SyncCalendar &&
            main.vault.Accounts().Single(a => a.Email == "gmail@example.invalid").SyncCalendar,
            "Google saves the granted calendar permission independently for each new account");
        main.prefs.RemoteCalendar = false;
        Exercise(true, "ok", "mail-only@gmail.com");
        main.prefs.RemoteCalendar = true;
        Check(!main.vault.Accounts().Single(a => a.Email == "mail-only@gmail.com").SyncCalendar,
            "disabling calendar sync globally also suppresses the calendar consent request");
        Exercise(true, "duplicate");
        Exercise(false, "deny");
        Exercise(true, "missing");
        Exercise(false, "no-inbox");
        Exercise(false, "missing-id");
        Exercise(false, "blocked");
        Exercise(false, "unlicensed");
        Exercise(true, "partial");
        Exercise(false, "partial");
        Exercise(false, "client");
        Exercise(false, "cancel");
        Exercise(true, "ok", "test-mailbox@gmail.com");
        Exercise(false, "ok", "test-mailbox@outlook.com");
        Exercise(false, "ok", "work@example.invalid");
        Exercise(true, "wrong", "mismatch@gmail.com");
        Exercise(false, "wrong", "mismatch@hotmail.com");
        var accounts = main.vault.Accounts();
        if (DesktopClient.HostedGoogle)
        {
            var devices = accounts.Where(a => a.Provider == Provider.Google).Select(a => main.vault.Secrets(a.Id)).ToList();
            Check(devices.Count >= 2 && devices.All(c => c.Device != null && c.ClientSecret.Length == 0) &&
                devices.Select(c => c.Device!.PrivateKey).Distinct().Count() == devices.Count,
                "multiple fresh Google mailboxes get separate Windows-protected device keys without publisher input");
        }
        Check(accounts.Count == 8 &&
            accounts.All(a => main.vault.Secrets(a.Id).Refresh == (a.Email.StartsWith("calendar-test@") ? "no-calendar" : "ok")) &&
            accounts.Single(a => a.Id == main.prefs.DefaultAccount).Provider == Provider.Microsoft,
            "only verified mailboxes saved, duplicates preserve credentials and first account stays default");
        var wrong = accounts.First() with
        {
            Email = "another@example.invalid"
        };
        using var fake = new HttpClient(new Simulated((_, _) => ReplyJson(new { emailAddress = "different@example.invalid", mail = "different@example.invalid" })));
        bool mismatch = false;
        try
        {
            Await(new ApiClient(wrong, "example", fake).CheckIdentity(CancellationToken.None));
        }
        catch (UserProblem) { mismatch = true; }
        Check(mismatch, "reconnect cannot switch to a different identity");
        main.Close();
        Pump();
    }

    static void PersonalMailRoutes()
    {
        using var probes = new OfflineTraffic();
        var dir = Path.Combine(Root, "unregistered");
        using (var db = new Vault(dir))
            db.Save(new Preferences { Arabic = false, Offline = false });
        var home = Invisible(new MainWindow(dir, true));
        Await(home.CurrentQuery);
        bool opened = false;
        var picker = Invisible(home.CreateAccountDialog(home, null, _ => opened = true));
        var address = Controls<TextBox>(picker.Body).Single(t => t.Name == "EmailAddress");
        if (DesktopClient.MicrosoftDistribution || DesktopClient.GoogleMailboxOnly)
        {
            Check((DesktopClient.GoogleMailboxOnly || DesktopClient.Bundled(Provider.Google) == null) &&
                DesktopClient.Find(home.vault, Provider.Microsoft) is { Secret.Length: 0, MicrosoftPersonalOnly: false } &&
                Controls<Button>(picker.Body).Count(b => b.Name == "MicrosoftSignIn" && b.IsVisible) == 1 &&
                !Controls<CheckBox>(picker.Body).Any(b => b.IsVisible) &&
                !Controls<Button>(picker.Body).Any(b => b.Name == "GoogleSignIn") &&
                !Controls<PasswordBox>(picker.Body).Any() && Controls<TextBox>(picker.Body).Count() == 1,
                "a fresh PC offers Microsoft without a disabled Google button or publisher input");
            Capture((FrameworkElement)picker.Content, "microsoft-distribution");
        }
        foreach (var p in new[] { Provider.Google, Provider.Microsoft })
        {
            if (DesktopClient.Bundled(p) != null && !(p == Provider.Google && DesktopClient.GoogleMailboxOnly))
                continue;
            bool gmail = p == Provider.Google;
            address.Text = gmail ? "synthetic@gmail.com" : "synthetic@outlook.com";
            bool extraDialog = false;
            picker.Dispatcher.InvokeAsync(() =>
            {
                foreach (var form in picker.OwnedWindows.OfType<Sheet>().ToList())
                {
                    extraDialog = true;
                    form.Close();
                }
            }, DispatcherPriority.ApplicationIdle);
            Await(picker.Commit());
            if (gmail && (DesktopClient.MicrosoftDistribution || DesktopClient.GoogleMailboxOnly))
            {
                Check(!opened && !extraDialog && picker.Error.IsVisible && picker.Error.Text.Contains("Google") &&
                    !picker.Error.Text.Contains("secret") && !picker.Error.Text.Contains("registration"),
                    "an unavailable Gmail address is never handed to Microsoft");
            }
            string[] terms = ["client ID", "registration", "JSON", "password", "OAuth", "Google Cloud", "Entra"];
            Check(!Controls<Button>(picker.Body).Any(b => b.Name == p + "SignIn") &&
                !extraDialog && !opened && !picker.Busy && picker.Error.IsVisible &&
                picker.Error.Text.Contains(p.ToString()) && !terms.Any(t => picker.Error.Text.Contains(t, StringComparison.OrdinalIgnoreCase)) &&
                !Controls<PasswordBox>(picker.Body).Any() && Controls<TextBox>(picker.Body).All(x => x.Name == "EmailAddress") &&
                home.vault.Accounts().Count == 0 && DesktopClient.Local(home.vault, p) == null,
                p + " ordinary sign-in never asks for app registration, passwords or developer files");
            address.Text = "";
        }
        Check(probes.Attempts == 0, "unregistered account routing does not send an address to an external service");
        picker.Close();
        home.Close();
        Pump();
    }
}
