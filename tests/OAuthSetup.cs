using System;
using System.IO;
using System.Linq;
using System.Net.Http;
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
    static void ActivateProvider(Provider provider, bool personal = false)
    {
        bool google = provider == Provider.Google;
        string label = personal ? "Google Personal" : provider.ToString();
        var dir = Path.Combine(Root, "activate-" + label);
        using (var db = new Vault(dir))
            db.Save(new Preferences { Arabic = false, Offline = false, Theme = Theme.Light });
        var main = Invisible(new MainWindow(dir, true));
        Await(main.CurrentQuery);
        var id = google ? "12345-desktop.apps.googleusercontent.com" : Guid.NewGuid().ToString();
        var address = google ? "local-test@gmail.com" : "local-test@outlook.com";
        var file = Path.Combine(dir, "desktop.json");
        if (google)
            File.WriteAllText(file, """
                {"installed":{"client_id":"12345-desktop.apps.googleusercontent.com","client_secret":"local-secret","auth_uri":"https://wrong.invalid"}}
                """);
        string scenario = "deny";
        bool safe = true;
        var handler = new Simulated((r, data) =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/token"))
            {
                var fields = HttpUtility.ParseQueryString(data);
                safe &= fields["client_id"] == id && fields["client_secret"] == (google ? "local-secret" : null) &&
                    r.RequestUri.Host == (google ? "oauth2.googleapis.com" : "login.microsoftonline.com") &&
                    (google || r.RequestUri.AbsolutePath == "/consumers/oauth2/v2.0/token");
                return ReplyJson(new { access_token = "local-test", refresh_token = scenario, token_type = "Bearer", expires_in = 3600 });
            }
            var signedIn = scenario == "wrong" ? "wrong@example.invalid" : address;
            if (google)
                return ReplyJson(new { emailAddress = signedIn });
            if (r.RequestUri.AbsolutePath.EndsWith("/me"))
                return ReplyJson(new { id = "consumer-test", mail = signedIn });
            return ReplyJson(new { id = "inbox" });
        });
        using var http = new HttpClient(handler);
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
        Task<HttpResponseMessage>? response = null;
        int portals = 0;
        void Visit(string url)
        {
            if (url == "https://console.cloud.google.com/auth/overview/personal") { portals |= 1; return; }
            if (url == "https://console.cloud.google.com/apis/library/gmail.googleapis.com") { portals |= 2; return; }
            var auth = new Uri(url);
            var fields = HttpUtility.ParseQueryString(auth.Query);
            var redirect = new Uri(fields["redirect_uri"]!);
            if (!redirect.IsLoopback || redirect.Scheme != "http" || !auth.IsDefaultPort ||
                auth.Host != (google ? "accounts.google.com" : "login.microsoftonline.com"))
                throw new InvalidOperationException();
            safe &= (google || auth.AbsolutePath == "/consumers/oauth2/v2.0/authorize") && fields["login_hint"] == address && fields["client_id"] == id && !url.Contains("local-secret") &&
                (DesktopClient.Local(main.vault, provider) == null) == (scenario is "deny" or "ok");
            response = browser.GetAsync(redirect + "?state=" + fields["state"] + (scenario == "deny" ? "&error=access_denied" : "&code=test"));
        }
        bool Run(Sheet form, Action? begin)
        {
            response = null;
            form.WindowStartupLocation = WindowStartupLocation.Manual;
            form.ShowActivated = false;
            form.ShowInTaskbar = false;
            form.Left = form.Top = -20000;
            if (begin != null)
                form.ContentRendered += (_, _) => begin();
            var until = DateTime.UtcNow.AddSeconds(12);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (form.Error.IsVisible || DateTime.UtcNow > until)
                    form.Close();
            };
            timer.Start();
            bool result = main.ShowConnection(main, form);
            timer.Stop();
            if (response == null)
                throw new InvalidOperationException("No local browser callback for " + provider + " " + scenario);
            Await(response);
            using var page = response.Result;
            return result == page.IsSuccessStatusCode && result == (scenario is "ok" or "again") && safe;
        }
        bool First()
        {
            var form = main.ClientSetup(main, provider, new Account { Provider = provider }, address, Visit, http, () => file);
            return Run(form, () =>
            {
                var input = Controls<TextBox>(form.Body).Single(t => t.Name == "DesktopClientId");
                if (google)
                {
                    var mode = Controls<ComboBox>(form.Body).Single(b => b.Name == "GoogleAudience");
                    safe &= mode.SelectedIndex == 0 && !input.IsVisible;
                    if (personal)
                    {
                        Controls<Button>(form.Body).Single(b => b.Name == "GooglePersonalMode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Controls<Button>(form.Body).Single(b => b.Name == "EnableGmailApi").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        safe &= portals == 3;
                    }
                    else
                        mode.SelectedIndex = 1;
                }
                if (scenario == "deny")
                    Capture((FrameworkElement)form.Content, personal ? "google-personal-oauth" : "activate-" + provider.ToString().ToLowerInvariant());
                if (google)
                    Controls<Button>(form.Body).Single(b => b.Name == "ImportDesktopClient").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                {
                    input.Text = id;
                    Controls<CheckBox>(form.Body).Single(b => b.Name == "MicrosoftPersonalOnly").IsChecked = true;
                }
                safe &= input.Text == id && !Controls<TextBlock>(form.Body).Any(t => t.Text.Contains("local-secret"));
                form.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
        }
        Check(First() && handler.Requests.Count == 0 && DesktopClient.Local(main.vault, provider) == null &&
            main.vault.Accounts().Count == 0, label + " first-time OAuth denial saves neither client nor mailbox");
        scenario = "ok";
        var expected = new DesktopClient(id, google ? "local-secret" : "", !google);
        Check(First() && DesktopClient.Local(main.vault, provider) == (personal ? null : expected) &&
            main.vault.Accounts().Single().PersonalOAuth == personal && main.vault.Accounts().Single().MicrosoftPersonalOnly == !google &&
            main.vault.Accounts().Single().Email == address && main.folder == Folders.Inbox &&
            DesktopClient.Local(main.vault, google ? Provider.Microsoft : Provider.Google) == null,
            label + " first connection saves the selected grant and verified mailbox in one transaction");
        var account = main.vault.Accounts().Single();
        if (personal)
        {
            Check(DesktopClient.Find(main.vault, provider) == null && DesktopClient.Find(main.vault, provider, account) == expected,
                "Personal mode credentials are available only for the verified Google mailbox");
            var other = new DesktopClient("123-other.apps.googleusercontent.com");
            other.Save(main.vault, Provider.Google);
            Check(DesktopClient.Find(main.vault, provider) == other && DesktopClient.Find(main.vault, provider, account) == expected,
                "a separate Google registration can coexist without changing the Personal mode mailbox");
        }
        scenario = "wrong";
        Check(Run(main.ReconnectDialog(main, account, Visit, http), null) &&
            main.vault.Secrets(account.Id).Refresh == "ok", label + " a mismatched reauthorization leaves the original grant intact");
        scenario = "again";
        Check(Run(main.ReconnectDialog(main, account, Visit, http), null) &&
            main.vault.Secrets(account.Id).Refresh == "again" && main.vault.Accounts().Single().Id == account.Id &&
            main.prefs.DefaultAccount == account.Id && main.account == account.Id, label + " sign in again updates the same mailbox and opens Inbox");
        main.Close();
        Pump();
    }
}
