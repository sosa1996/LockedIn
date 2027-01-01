namespace LockedIn;

public sealed partial class MainWindow
{
    internal Sheet AccountDetails(Window owner, Account? existing, string initialAddress = "")
    {
        var a = existing == null ? new Account { Provider = Provider.Imap, Email = initialAddress } : existing with { };
        if (existing == null && initialAddress != "")
            ProviderOptions.Preset(a);
        var type = Choice([L("Microsoft · Outlook, Hotmail, Microsoft 365","Microsoft · ‏Outlook وHotmail وMicrosoft 365"),"Google · Gmail",
            L("IMAP and SMTP","IMAP وSMTP"),L("POP3 and SMTP","POP3 وSMTP")], (int)a.Provider);
        var address = Box(a.Email, ltr: true);
        var display = Box(a.Display);
        bool adding = existing == null;
        address.IsReadOnly = !adding;
        type.IsEnabled = adding;
        var sheet = new Sheet(owner, adding ? AddAccountText : L("Manage account", "إدارة الحساب"), 575, L("Connect", "اتصال"));
        var shared = Box(a.Shared, ltr: true);
        shared.IsReadOnly = !adding;
        var aliases = Box(string.Join(", ", a.Aliases), ltr: true);
        var syncCal = Tick(L("Sync the primary calendar and allow event changes", "مزامنة التقويم الأساسي والسماح بتغييرات الأحداث"), a.SyncCalendar);
        var vacation = Tick(L("Allow managing automatic replies", "السماح بإدارة الردود التلقائية"), a.VacationPermission);
        var oauthHelp = Note("");
        var sharedField = Field(L("Shared mailbox address (optional)", "عنوان صندوق البريد المشترك (اختياري)"), shared);
        var oauth = V(oauthHelp, sharedField, syncCal, vacation,
            Btn(L("Account setup guide", "دليل إعداد الحساب"), () => AccountGuide(sheet), "\uE897", false, "AccentText"));
        var username = Box(a.User, ltr: true);
        var host = Box(a.InHost, ltr: true);
        var inPort = Box(a.InPort.ToString(), ltr: true);
        var outgoing = Box(a.OutHost, ltr: true);
        var outPort = Box(a.OutPort.ToString(), ltr: true);
        var outUser = Box(a.SmtpUser, ltr: true);
        var password = new PasswordBox { MinHeight = 34, FlowDirection = FlowDirection.LeftToRight };
        var smtpPassword = new PasswordBox { MinHeight = 34, FlowDirection = FlowDirection.LeftToRight };
        string[] options = ["TLS", "STARTTLS"];
        var incomingTls = Choice(options, a.InStartTls ? 1 : 0);
        var outgoingTls = Choice(options, a.OutStartTls ? 1 : 0);
        var conn = Cols(-2, 8, 80, 8, 135);
        Field(L("Incoming server", "خادم البريد الوارد"), host).Pos(conn);
        Field(L("Port", "المنفذ"), inPort).Pos(conn, 2);
        Field(L("Encryption", "التشفير"), incomingTls).Pos(conn, 4);
        var smtp = Cols(-2, 8, 80, 8, 135);
        Field(L("SMTP server", "خادم SMTP"), outgoing).Pos(smtp);
        Field(L("Port", "المنفذ"), outPort).Pos(smtp, 2);
        Field(L("Encryption", "التشفير"), outgoingTls).Pos(smtp, 4);
        var note = Note("");
        var pass = V(note, conn, Field(L("Username", "اسم المستخدم"), username),
            Field(L("App password or server password", "كلمة مرور التطبيق أو الخادم"), password),
            smtp, Field(L("SMTP username", "اسم مستخدم SMTP"), outUser),
            Field(L("Separate SMTP password (optional)", "كلمة مرور SMTP منفصلة (اختياري)"), smtpPassword),
            Note(L("Verify both hostnames. If SMTP password is blank, the incoming password is also sent to the specified SMTP server over TLS.",
                "تحقق من اسمي الخادمين. إذا تركت كلمة مرور SMTP فارغة، فسيتم إرسال كلمة مرور الوارد أيضًا إلى خادم SMTP المحدد عبر TLS.")));
        var status = Note("");
        var nameGrid = Cols(-2, 12, -2);
        Field(L("Email address", "عنوان البريد الإلكتروني"), address).Pos(nameGrid);
        Field(L("Display name", "اسم العرض"), display).Pos(nameGrid, 2);
        sheet.Add(nameGrid, Field(L("Provider", "المزوّد"), type), oauth, pass,
            Field(L("Authorized send-as aliases, separated by commas", "عناوين إرسال بديلة مصرح بها، مفصولة بفواصل"), aliases), status);
        void Update()
        {
            bool isGoogle = type.SelectedIndex == 1, cloud = type.SelectedIndex < 2;
            bool personal = shared.Text.Trim() == "";
            oauth.ShowIf(cloud);
            pass.ShowIf(!cloud);
            sharedField.ShowIf(!isGoogle);
            syncCal.ShowIf(!adding && personal);
            vacation.ShowIf(personal);
            oauthHelp.Text = isGoogle ? L("Sign in at accounts.google.com in your browser.", "سجّل الدخول عبر accounts.google.com في متصفحك.") :
                L("Sign in through Microsoft. For a shared mailbox, enter your own address above.", "سجّل الدخول عبر Microsoft. لصندوق مشترك أدخل عنوانك الأساسي في الأعلى.");
            note.Text = (type.SelectedIndex == 3 ? L("POP downloads Inbox mail and leaves originals on the server. Folders and flags stay local. ", "يقوم POP بتنزيل الوارد وترك الأصل في الخادم. تبقى المجلدات والعلامات محلية. ") : "") +
                L("Yahoo and iCloud normally require an app-specific password. Both servers will be checked before saving.",
                    "يتطلب Yahoo وiCloud عادةً كلمة مرور خاصة بالتطبيق. سيتم التحقق من الخادمين قبل الحفظ.");
            sheet.Accept.Content = Txt(cloud ? L("Sign in", "تسجيل الدخول") : L("Connect", "اتصال"), 14, null, true);
        }
        bool choosing = false;
        type.SelectionChanged += (_, _) =>
        {
            if (!choosing && type.SelectedIndex >= 2)
            {
                bool pop = type.SelectedIndex == 3;
                inPort.Text = pop ? "995" : "993";
                incomingTls.SelectedIndex = 0;
                if (host.Text.StartsWith(pop ? "imap." : "pop.", StringComparison.OrdinalIgnoreCase))
                    host.Text = (pop ? "pop." : "imap.") + host.Text[(host.Text.IndexOf('.') + 1)..];
            }
            Update();
        };
        shared.TextChanged += (_, _) => Update();
        string prior = a.Email;
        void Detect()
        {
            if (!adding || address.Text.Trim() == prior || !ProviderOptions.AddressValid(address.Text.Trim()))
                return;
            prior = address.Text.Trim();
            var guess = new Account { Email = prior };
            ProviderOptions.Preset(guess);
            choosing = true;
            type.SelectedIndex = (int)guess.Provider;
            choosing = false;
            username.Text = guess.User;
            outUser.Text = guess.SmtpUser;
            host.Text = guess.InHost;
            outgoing.Text = guess.OutHost;
            inPort.Text = guess.InPort.ToString();
            outPort.Text = guess.OutPort.ToString();
            incomingTls.SelectedIndex = guess.InStartTls ? 1 : 0;
            outgoingTls.SelectedIndex = guess.OutStartTls ? 1 : 0;
            password.Clear();
            smtpPassword.Clear();
            Update();
        }
        address.LostKeyboardFocus += (_, _) => Detect();
        Update();
        sheet.Loaded += (_, _) => { if (adding) address.Focus(); };
        sheet.Submit = async () =>
        {
            Detect();
            CheckOnline();
            if (syncer.Busy(a.Id))
                throw new UserProblem(L("This account is syncing. Try again when the sync finishes.", "الحساب قيد المزامنة. حاول مجددًا عند الانتهاء."));
            a.Provider = (Provider)type.SelectedIndex;
            a.Email = address.Text.Trim();
            a.Display = Clean(display.Text, 128);
            a.Enabled = true;
            a.Shared = a.Provider == Provider.Microsoft ? shared.Text.Trim() : "";
            a.SyncCalendar = !adding && a.OAuth && a.Shared == "" && syncCal.IsChecked == true;
            a.VacationPermission = a.OAuth && a.Shared == "" && vacation.IsChecked == true;
            a.Aliases = aliases.Text.Split([',', ';', '،'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            a.User = username.Text.Trim();
            a.SmtpUser = outUser.Text.Trim();
            a.InHost = host.Text.Trim();
            a.OutHost = outgoing.Text.Trim();
            a.InPort = int.TryParse(inPort.Text, out int ip) ? ip : 0;
            a.OutPort = int.TryParse(outPort.Text, out int op) ? op : 0;
            a.InStartTls = incomingTls.SelectedIndex == 1;
            a.OutStartTls = outgoingTls.SelectedIndex == 1;
            if (accounts.Any(x => x.Id != a.Id && x.Address.Equals(a.Address, StringComparison.OrdinalIgnoreCase)))
                throw new UserProblem(L("That mailbox is already connected.", "صندوق البريد متصل بالفعل."));
            try
            {
                if (a.OAuth)
                {
                    if (!ProviderOptions.AddressValid(a.Email))
                        throw new UserProblem(L("Enter your primary email address.", "أدخل عنوان بريدك الإلكتروني الأساسي."));
                    var client = DesktopClient.Require(vault, a.Provider, existing);
                    status.Text = L("Complete sign-in in your browser…", "أكمل تسجيل الدخول في المتصفح…");
                    await ConnectInBrowser(sheet, a, client);
                }
                else
                {
                    var credentials = new Credentials(password.Password, OutPassword: smtpPassword.Password);
                    ProviderOptions.Validate(a, credentials, true);
                    status.Text = L("Checking servers…", "جارٍ التحقق من الخادمين…");
                    await using var client = new ProtocolMail(new SyncBatch(vault, a, prefs.Copy()), credentials);
                    await client.Verify(sheet.Cancelled.Token);
                    SaveConnection(sheet, a, credentials);
                }
                return true;
            }
            finally { status.Text = ""; password.Clear(); smtpPassword.Clear(); }
        };
        sheet.Closed += (_, _) => { password.Clear(); smtpPassword.Clear(); };
        sheet.Tag = a;
        return sheet;
    }
    partial void AccountEditor(Account? existing)
    {
        var owner = Application.Current.Windows.OfType<Window>().LastOrDefault(w => w.IsActive) ?? this;
        ShowConnection(owner, CreateAccountDialog(owner, existing));
    }
    internal bool ShowConnection(Window owner, Sheet sheet)
    {
        var previous = accounts;
        if (sheet.ShowDialog() == true)
        {
            var connected = (Account)sheet.Tag;
            OpenFolder(connected.Id, Folders.Inbox);
            if (!TestMode)
                owner.Activate();
            bool mailOnly = connected.OAuth && connected.Shared.Length == 0 && prefs.RemoteCalendar &&
                !connected.SyncCalendar && !previous.Any(x => x.Id == connected.Id);
            Toast(mailOnly ? L("Mail connected. Calendar sync is off. You can enable it in Settings → Accounts.",
                "تم ربط البريد فقط. يمكنك تفعيل مزامنة التقويم من الإعدادات ثم الحسابات.") :
                L("Connected ", "تم ربط ") + connected.Address);
            if (running)
                nextFull = 0;
            else
                SyncNow();
            return true;
        }
        return false;
    }
}
