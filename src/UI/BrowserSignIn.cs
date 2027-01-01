namespace LockedIn;

public sealed partial class MainWindow
{
    internal Sheet CreateAccountDialog(Window owner, Account? existing, Action<string>? launch = null, HttpClient? transport = null)
    {
        if (existing != null)
            return AccountDetails(owner, existing);
        var sheet = new Sheet(owner, AddAccountText, 438, L("Continue", "متابعة"));
        var email = Box(ltr: true);
        email.MaxLength = 320;
        email.MinHeight = 39;
        email.FontSize = 16;
        email.Name = "EmailAddress";
        bool hasMicrosoft = DesktopClient.Available(vault, Provider.Microsoft, accounts);
        bool hasGoogle = DesktopClient.Available(vault, Provider.Google, accounts);
        bool microsoftOnly = hasMicrosoft && !hasGoogle;
        bool hasProviders = hasMicrosoft || hasGoogle;
        var info = Note(!hasProviders ? L("Enter your email address to get started.", "أدخل عنوان بريدك الإلكتروني للبدء.") :
            prefs.RemoteCalendar ? L("Sign in to sync your mail and calendar.", "سجّل الدخول لمزامنة بريدك وتقويمك.") : microsoftOnly
            ? L("Use your Outlook, Hotmail, Live or Microsoft 365 account.", "استخدم حساب Outlook أو Hotmail أو Live أو Microsoft 365.")
            : L("Sign in with your email provider in your browser.", "سجّل الدخول عبر موقع مزوّد بريدك في المتصفح."));
        info.TextAlignment = TextAlignment.Center;
        var hero = new Viewbox { Height = 74, Child = Envelope(), HorizontalAlignment = HorizontalAlignment.Center };
        var providers = V();
        var prompt = Txt("", 15, "Text", true, true).Space(0, 3, 0, 8).ShowIf(false);
        prompt.TextAlignment = TextAlignment.Center;
        var divider = Cols(-2, -1, -2);
        Line().Pos(divider);
        Txt(L("or", "أو"), 13, "Muted").Space(12, 0, 12, 0).Pos(divider, 1);
        Line().Pos(divider, 2);
        divider.ShowIf(hasProviders);
        sheet.Buttons.Children.Remove(sheet.Accept);
        sheet.Accept.MinHeight = 38;
        var form = V(divider.Space(0, 8, 0, 4), Field(L("Email address", "عنوان البريد الإلكتروني"), email),
            sheet.Accept.Space(0, 3, 0, 2));
        var status = Txt("", 17, "Text", true, true);
        var pending = BrowserProgress(status);
        var options = V(hero, info, prompt, providers, form);
        sheet.Add(options, pending);
        sheet.Loaded += (_, _) =>
        {
            if (hasProviders)
                providers.Children[0].Focus();
            else
                email.Focus();
        };
        email.TextChanged += (_, _) =>
        {
            sheet.Error.ShowIf(false);
            prompt.ShowIf(false);
            info.ShowIf(true);
        };

        async Task<bool> Connect(Provider? choice)
        {
            var address = email.Text.Trim();
            if ((address != "" || choice == null) && !ProviderOptions.AddressValid(address))
                throw new UserProblem(L("Enter an email address, such as alex@example.com.", "أدخل عنوان بريد إلكتروني مثل alex@example.com."));
            if (choice != Provider.Imap && address != "" && accounts.Any(x => x.Address.Equals(address, StringComparison.OrdinalIgnoreCase)))
                throw new UserProblem(L("This mailbox is already in LockedIn. You can reconnect it from Settings → Accounts.", "هذا الحساب موجود بالفعل. يمكنك إعادة ربطه من الإعدادات ثم الحسابات."));
            CheckOnline();
            if (choice == null)
            {
                var guess = new Account { Email = address };
                ProviderOptions.Preset(guess);
                if (guess.OAuth)
                    choice = guess.Provider;
                else if (guess.InHost is "imap.mail.yahoo.com" or "imap.mail.me.com")
                    choice = Provider.Imap;
                else
                {
                    prompt.Text = L("Who provides your email?", "من هو مزوّد بريدك الإلكتروني؟");
                    info.ShowIf(false);
                    prompt.ShowIf(true);
                    if (hasProviders) providers.Children[0].Focus();
                    else return FinishWith(sheet, AccountDetails(sheet, null, address));
                    return false;
                }
            }
            if (choice == Provider.Imap)
                return FinishWith(sheet, AccountDetails(sheet, null, address));
            var account = new Account { Provider = choice.Value };
            var client = DesktopClient.Require(vault, account.Provider);
            status.Text = BrowserStatus(account.Provider);
            options.ShowIf(false);
            pending.ShowIf(true);
            sheet.Dismiss.Focus();
            try
            {
                await ConnectInBrowser(sheet, account, client, launch, transport, address);
                return true;
            }
            finally
            {
                if (sheet.IsVisible)
                {
                    pending.ShowIf(false);
                    options.ShowIf(true);
                }
            }
        }

        Provider? chosen = null;
        sheet.Submit = () => Connect(chosen);
        async void SelectProvider(Provider provider)
        {
            if (sheet.Busy)
                return;
            chosen = provider;
            try { await sheet.Commit(); }
            finally { chosen = null; }
        }
        void ProviderButton(Provider provider, string label, string services)
        {
            bool google = provider == Provider.Google;
            var button = Outline(label, () => SelectProvider(provider)).Hint(services);
            button.Name = provider + "SignIn";
            button.Named(label);
            button.Background = Solid("#F2F2F2");
            button.BorderBrush = Solid("#D6D6D6");
            button.Foreground = Solid("#1F1F1F");
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(2, 1, 2, 1);
            var row = Cols(40, -2, 40);
            var icon = new Image
            {
                Source = new BitmapImage(new Uri($"pack://application:,,,/LockedIn;component/Assets/{provider}SignIn.png")),
                Width = google ? 40 : 19, Height = google ? 40 : 19,
                FlowDirection = FlowDirection.LeftToRight,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            icon.Pos(row);
            var text = Txt(label, 15, null, true, true);
            text.TextAlignment = TextAlignment.Center;
            text.Pos(row, 1);
            button.Content = row;
            button.MinHeight = 44;
            providers.Children.Add(button.Space(0, 4, 0, 4));
        }
        if (hasMicrosoft)
            ProviderButton(Provider.Microsoft, L("Sign in with Microsoft", "تسجيل الدخول باستخدام Microsoft"), "Outlook, Hotmail, Live, Microsoft 365");
        if (hasGoogle)
            ProviderButton(Provider.Google, L("Sign in with Google", "تسجيل الدخول باستخدام Google"), "Gmail, Google Workspace");
        if (hasGoogle && DesktopClient.HostedGoogle)
        {
            var disclosure = Note(L("LockedIn’s sign-in service handles Google tokens. Mail and events sync directly with Google. ",
                "تعالج خدمة تسجيل الدخول في LockedIn رموز Google. يُزامَن البريد والتقويم مباشرةً مع Google. "));
            var privacy = RichMail.Anchor(new Uri("https://" + DesktopClient.GoogleSignInHost + "/privacy"), sheet);
            privacy.Inlines.Add(L("Privacy policy", "سياسة الخصوصية"));
            disclosure.Inlines.Add(privacy);
            providers.Children.Add(disclosure.Space(0, 5, 0, 1));
        }
        var manual = Btn(L("Other email accounts", "حسابات بريد أخرى"), () => SelectProvider(Provider.Imap), "", false, "AccentText");
        manual.Name = "AdvancedSetup";
        options.Children.Add(manual.Space(0, 10, 0, 4));
        return sheet;
    }

    internal Sheet ReconnectDialog(Window owner, Account a, Action<string>? launch = null, HttpClient? transport = null)
    {
        var sheet = new Sheet(owner, L("Sign in again", "تسجيل الدخول مجددًا"), 458, L("Try again", "حاول مجددًا"));
        var pending = BrowserProgress(Txt(BrowserStatus(a.Provider), 17, "Text", true, true));
        sheet.Add(Txt(a.Address, 15, "Text", true, true).Space(0, 2, 0, 10), pending);
        sheet.Submit = async () =>
        {
            if (!vault.HasAccount(a.Id))
                return false;
            pending.ShowIf(true);
            sheet.Accept.ShowIf(false);
            sheet.Dismiss.Focus();
            try
            {
                var client = DesktopClient.Require(vault, a.Provider, a);
                await ConnectInBrowser(sheet, a, client, launch, transport);
                return true;
            }
            finally
            {
                if (sheet.IsVisible)
                {
                    pending.ShowIf(false);
                    sheet.Accept.ShowIf(true);
                }
            }
        };
        // The user explicitly chose Sign in again. Background sync never opens UI.
        sheet.ContentRendered += async (_, _) => await sheet.Commit();
        return sheet;
    }

    static bool FinishWith(Sheet owner, Sheet dialog)
    {
        if (dialog.ShowDialog() != true)
            return false;
        owner.Tag = dialog.Tag;
        return true;
    }

    static string BrowserStatus(Provider provider) => L("Finish signing in at ", "أكمل تسجيل الدخول عبر ") +
        (provider == Provider.Google ? "accounts.google.com" : "login.microsoftonline.com");

    static StackPanel BrowserProgress(TextBlock status)
    {
        return V(new Viewbox { Height = 102, Child = Envelope() }, status.Space(0, 12, 0, 12),
            new ProgressBar { IsIndeterminate = true, Height = 4 },
            Note(L("Choose your account and review access in your browser. Your inbox will open here.",
                "اختر حسابك وراجع الأذونات في المتصفح. سيُفتح صندوق الوارد هنا.")).Space(0, 16, 0, 24)).ShowIf(false);
    }

    void CheckOnline()
    {
        if (prefs.Offline)
            throw new UserProblem(L("Turn off Work offline to sign in.", "أوقف وضع العمل دون اتصال لتسجيل الدخول."));
    }

    async Task ConnectInBrowser(Sheet sheet, Account a, DesktopClient client, Action<string>? launch = null, HttpClient? transport = null, string hint = "", bool rememberClient = false)
    {
        CheckOnline();
        bool mailboxOnly = a.Provider == Provider.Google && DesktopClient.IsMailboxClient(client.Id);
        if (mailboxOnly)
            vault.RequireLocalGoogleStorage();
        // Offer calendar access on first connection only. Reconnects honor the
        // existing account setting, including a previous mail-only consent.
        bool calendarByDefault = a.OAuth && a.Shared.Length == 0 && prefs.RemoteCalendar && !vault.HasAccount(a.Id);
        a = a with
        {
            ClientId = client.Id,
            SyncCalendar = calendarByDefault || a.SyncCalendar,
            PersonalOAuth = a.PersonalOAuth || mailboxOnly,
            MicrosoftPersonalOnly = a.Provider == Provider.Microsoft && client.MicrosoftPersonalOnly
        };
        var token = sheet.Cancelled.Token;
        try
        {
            await OAuth.SignIn(a, new Credentials(ClientSecret: client.Secret), token, result =>
                Dispatcher.Invoke(() =>
                {
                    SaveConnection(sheet, a, result.Secrets, result, rememberClient ? client : null);
                    sheet.Dismiss.IsEnabled = false;
                }), launch, transport, hint, calendarByDefault);
        }
        finally
        {
            if (sheet.IsVisible && !TestMode)
            {
                if (WindowState == WindowState.Minimized)
                    WindowState = WindowState.Normal;
                if (sheet.WindowState == WindowState.Minimized)
                    sheet.WindowState = WindowState.Normal;
                sheet.Activate();
            }
        }
    }

    void SaveConnection(Sheet sheet, Account a, Credentials credentials, OAuth.Verified? verified = null, DesktopClient? registration = null)
    {
        sheet.Cancelled.Token.ThrowIfCancellationRequested();
        CheckOnline();
        if (syncer.Busy(a.Id))
            throw new UserProblem(L("This account is syncing. Try again shortly.", "الحساب قيد المزامنة. حاول مجددًا بعد قليل."));
        if (vault.Accounts().Any(x => x.Id != a.Id &&
            (x.Address.Equals(a.Address, StringComparison.OrdinalIgnoreCase) ||
             a.Provider == Provider.Microsoft && x.Provider == Provider.Microsoft &&
             a.MicrosoftUserId.Length > 0 && a.MicrosoftUserId == x.MicrosoftUserId && a.Shared.Length == 0 && x.Shared.Length == 0)))
            throw new UserProblem(L("That mailbox is already connected. Use Settings → Accounts to reconnect it.", "هذا الحساب متصل بالفعل. أعد ربطه من الإعدادات ثم الحسابات."));
        if (a.Provider == Provider.Google && DesktopClient.IsMailboxClient(a.ClientId) &&
            (!a.PersonalOAuth || registration != null || credentials.ClientSecret.Length == 0 ||
             vault.Accounts().Any(x => x.Id != a.Id && x.Provider == Provider.Google && x.ClientId == a.ClientId)))
            throw new UserProblem(L("This Google connection is limited to one mailbox. Manage it in Settings → Accounts.",
                "يقتصر اتصال Google هذا على صندوق بريد واحد. يمكنك إدارته من الإعدادات ثم الحسابات."));
        var updated = prefs.Copy();
        if (updated.DefaultAccount.Length == 0)
            updated.DefaultAccount = a.Id;
        vault.Atomic(() =>
        {
            registration?.Save(vault, a.Provider);
            if (a.Provider == Provider.Google && DesktopClient.IsMailboxClient(a.ClientId) &&
                DesktopClient.PreparedGoogle(vault) is { } prepared)
            {
                if (prepared.Secret != credentials.ClientSecret)
                    throw new UserProblem(L("Google setup changed. Start sign-in again.", "تغيّر إعداد Google. ابدأ تسجيل الدخول مجددًا."));
                DesktopClient.ClearGoogleSetup(vault);
            }
            vault.SaveAccount(a, credentials);
            vault.Remove("status", a.Id);
            vault.Save(updated);
        });
        if (verified != null)
            syncer.Connected(verified);
        prefs.DefaultAccount = updated.DefaultAccount;
        accounts = vault.Accounts();
        sheet.Tag = a;
    }
}
