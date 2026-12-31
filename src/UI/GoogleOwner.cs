using System.Diagnostics;

namespace LockedIn;

public sealed partial class MainWindow
{
    internal Account? OwnerGoogleAccount() => accounts.FirstOrDefault(a =>
        a.Provider == Provider.Google && DesktopClient.IsMailboxClient(a.ClientId));

    static PasswordBox OwnerCredentialField() => new()
    {
        Name = "GoogleOwnerCredential", FlowDirection = FlowDirection.LeftToRight,
        MinHeight = 38, MaxLength = 513, Padding = new Thickness(8, 6, 8, 6)
    };

    static Button GoogleClientLink(Sheet sheet, DesktopClient registration, Action<string>? launch)
    {
        ProviderOptions.ValidateClient(Provider.Google, registration.Id);
        var project = registration.Id.Split('-')[0];
        var url = "https://console.cloud.google.com/auth/clients/" + Uri.EscapeDataString(registration.Id) +
            (project.Length > 0 && project.All(char.IsAsciiDigit) ? "?project=" + project : "");
        var button = Outline(L("Open the Google desktop client", "فتح عميل Google لسطح المكتب"), () =>
        {
            try
            {
                if (launch == null)
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                else
                    launch(url);
            }
            catch (Exception ex) { sheet.Warn(Problems.Describe(ex)); }
        }, "\uE8A7");
        button.Name = "OpenOwnerGoogle";
        return button;
    }

    // Publisher-only configuration window. It never runs the mail service.
    // The next normal Google sign-in moves this value into the verified mailbox.
    internal static Sheet PrepareGoogleDialog(Vault db, Action<string>? launch = null)
    {
        var registration = DesktopClient.Bundled(Provider.Google);
        if (!DesktopClient.GoogleMailboxOnly || registration == null)
            throw new InvalidOperationException();
        var sheet = new Sheet(null, L("LockedIn · Google app owner setup", "LockedIn · إعداد مالك تطبيق Google"), 464,
            L("Save on this PC", "حفظ على هذا الجهاز"));
        if (DesktopClient.HasGoogleSetup(db) || db.Accounts().Any(a => a.Provider == Provider.Google && a.ClientId == registration.Id))
        {
            sheet.Add(Note(L("Google is already configured. Open LockedIn to add or manage your mailbox.",
                "تم إعداد Google بالفعل. افتح LockedIn لإضافة صندوق البريد أو إدارته.")));
            sheet.ReadOnly();
            return sheet;
        }
        var key = OwnerCredentialField();
        sheet.Add(Note(L("For the app owner only. To add your Gmail account, open LockedIn and choose Add account → Sign in with Google.",
                "لمالك التطبيق فقط. لإضافة حساب Gmail، افتح LockedIn واختر إضافة حساب ثم تسجيل الدخول باستخدام Google.")).Space(0, 0, 0, 8),
            GoogleClientLink(sheet, registration, launch).Space(0, 2, 0, 10),
            Note(L("Use the secret for this desktop client. If Google has hidden it and you have no copy, choose Add secret in Google Cloud. You can view a new secret only once.",
                "استخدم المفتاح السرّي لهذا العميل. إذا أخفته Google ولم تحتفظ بنسخة، اختر Add secret في Google Cloud. يظهر المفتاح الجديد مرة واحدة فقط.")).Space(0, 0, 0, 8),
            Field(L("Google desktop client secret", "المفتاح السرّي لعميل سطح المكتب في Google"), key),
            Note(L("Never enter your Gmail password here.", "لا تُدخل كلمة مرور Gmail هنا مطلقًا.")),
            Line().Space(0, 16, 0, 12),
            Note(L("Windows encrypts this value. Only Google’s token service will receive it. Remove it in Settings → Accounts.",
                "يشفّر Windows هذه القيمة. لن تُرسل إلا لخدمة الرموز في Google. يمكنك إزالتها من الإعدادات ثم الحسابات.")),
            Note(L("After saving, open LockedIn and choose Add account → Sign in with Google.",
                "بعد الحفظ، افتح LockedIn واختر إضافة حساب ثم تسجيل الدخول باستخدام Google.")).Space(0, 12, 0, 0));
        sheet.Accept.IsEnabled = false;
        key.PasswordChanged += (_, _) =>
        {
            using var value = key.SecurePassword;
            sheet.Accept.IsEnabled = value.Length is >= 20 and <= 512;
        };
        sheet.Loaded += (_, _) => key.Focus();
        sheet.Closed += (_, _) => key.Clear();
        sheet.Submit = () =>
        {
            try
            {
                (registration with { Secret = key.Password.Trim() }).PrepareGoogle(db);
                return Task.FromResult(true);
            }
            finally { key.Clear(); }
        };
        return sheet;
    }

    // Only a publisher build marked for single-mailbox use offers this separate
    // setup. No staging file, build argument, browser URL or profile-wide copy.
    internal Sheet GoogleOwnerDialog(Window owner, DesktopClient registration, Account? mailbox,
        Action<string>? launch = null, HttpClient? transport = null)
    {
        ProviderOptions.ValidateClient(Provider.Google, registration.Id);
        if (registration.Secret.Length != 0 || mailbox != null &&
            (mailbox.Provider != Provider.Google || mailbox.ClientId != registration.Id))
            throw new InvalidOperationException();
        var sheet = new Sheet(owner,
            mailbox == null ? L("Google app owner setup", "إعداد مالك تطبيق Google") :
                L("Update Google app credentials", "تحديث بيانات اعتماد تطبيق Google"), 480,
            L("Sign in with Google", "تسجيل الدخول باستخدام Google"));
        var key = OwnerCredentialField();
        var open = GoogleClientLink(sheet, registration, url =>
        {
            CheckOnline();
            if (launch == null)
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else
                launch(url);
        });
        var connection = V(
            Note(L("One-time setup for the app owner. Open the LockedIn desktop client in Google Cloud.",
                "إعداد لمرة واحدة لمالك التطبيق. افتح عميل سطح المكتب الخاص بـ LockedIn في Google Cloud.")),
            open.Space(0, 8, 0, 16),
            Field(L("Google desktop client secret", "المفتاح السرّي لعميل سطح المكتب في Google"), key),
            Note(L("Enter the client secret here. Never enter your Gmail password. No file download is needed.",
                "أدخل المفتاح السرّي للعميل هنا. لا تدخل كلمة مرور Gmail مطلقًا. لن تحتاج إلى تنزيل ملف.")),
            Line().Space(0, 16, 0, 12),
            Note(L("Only Google’s token service receives this credential. After sign-in, Windows protects it on this PC until you remove the mailbox.",
                "تتلقّى خدمة الرموز في Google وحدها هذا المفتاح. بعد تسجيل الدخول يحميه Windows على هذا الجهاز حتى تزيل صندوق البريد.")));
        if (mailbox != null)
            connection.Children.Insert(0, Txt(mailbox.Address, 15, "Text", true, true).Space(0, 2, 0, 12));
        var pending = BrowserProgress(Txt(BrowserStatus(Provider.Google), 17, "Text", true, true));
        sheet.Add(connection, pending);
        sheet.Loaded += (_, _) => key.Focus();
        sheet.Closed += (_, _) => key.Clear();
        sheet.Submit = async () =>
        {
            try
            {
                CheckOnline();
                // Only accept the current web console's desktop credential format.
                var secret = key.Password.Trim();
                key.Clear();
                if (!DesktopClient.OwnerFormat(secret))
                    throw new UserProblem(L("Use the desktop client secret shown by Google Cloud.",
                        "استخدم المفتاح السرّي لعميل سطح المكتب الذي تعرضه Google Cloud."));
                if (mailbox != null && !vault.HasAccount(mailbox.Id))
                    throw new UserProblem(L("This mailbox has been removed.", "تمت إزالة صندوق البريد هذا."));
                var account = mailbox == null ? new Account { Provider = Provider.Google, PersonalOAuth = true }
                    : mailbox with { PersonalOAuth = true };
                connection.ShowIf(false);
                pending.ShowIf(true);
                sheet.Accept.ShowIf(false);
                sheet.Dismiss.Focus();
                await ConnectInBrowser(sheet, account, registration with { Secret = secret }, launch, transport);
                return true;
            }
            finally
            {
                key.Clear();
                if (sheet.IsVisible)
                {
                    pending.ShowIf(false);
                    connection.ShowIf(true);
                    sheet.Accept.ShowIf(true);
                }
            }
        };
        return sheet;
    }
}
