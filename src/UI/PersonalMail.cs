using System.Diagnostics;

namespace LockedIn;

public sealed partial class MainWindow
{
    internal static bool PersonalGmail(string address) =>
        ProviderOptions.AddressValid(address) &&
        (address.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase) ||
         address.EndsWith("@googlemail.com", StringComparison.OrdinalIgnoreCase));

    // Only available by explicit choice under Advanced provider settings.
    // Credentials are never sent to a user-supplied host or to a web page.
    internal Sheet GmailSetup(Window owner, string address, Action<string>? launch = null)
    {
        var sheet = new Sheet(owner, L("Connect Gmail", "ربط Gmail"), 480, L("Connect", "اتصال"));
        var email = Box(address, ltr: true);
        email.MaxLength = 320;
        var password = new PasswordBox
        {
            MinHeight = 36,
            MaxLength = 32,
            FlowDirection = FlowDirection.LeftToRight
        };
        var progress = Note("");
        var open = Outline(L("Open Google App Passwords", "فتح كلمات مرور التطبيقات في Google"), () =>
        {
            try
            {
                CheckOnline();
                const string page = "https://myaccount.google.com/apppasswords";
                if (launch == null)
                    Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
                else
                    launch(page);
            }
            catch (Exception ex) { sheet.Warn(Problems.Describe(ex)); }
        }, "\uE8A7");
        open.Name = "GoogleAppPasswords";
        sheet.Add(Note(L("This copy can connect personal Gmail for mail only. Your Google account must allow app passwords and have 2-Step Verification turned on.",
                "يمكن لهذا الإصدار ربط Gmail الشخصي للبريد فقط. يجب أن يسمح حساب Google بكلمات مرور التطبيقات وأن يكون التحقق بخطوتين مفعّلًا.")),
            Field(L("Gmail address", "عنوان Gmail"), email),
            Txt(L("1. Create an app password", "١. أنشئ كلمة مرور للتطبيق"), 15, "Text", true, true).Space(0, 9, 0, 0),
            Note(L("Sign in on Google’s site with this address. Name the app LockedIn and copy the generated password.",
                "سجّل الدخول بهذا العنوان على موقع Google. سمِّ التطبيق LockedIn وانسخ كلمة المرور التي أنشأها Google.")),
            open,
            Txt(L("2. Return here and paste it", "٢. عُد إلى هنا والصقها"), 15, "Text", true, true).Space(0, 18, 0, 0),
            Field(L("16-character app password", "كلمة مرور التطبيق المكوّنة من ١٦ حرفًا"), password),
            Txt(L("Never enter your regular Google password here.", "لا تُدخل كلمة مرور حساب Google العادية هنا."), 13, "Muted", false, true), progress);
        sheet.Loaded += (_, _) =>
        {
            if (email.Text.Length == 0)
                email.Focus();
            else
                open.Focus();
        };
        sheet.Submit = async () =>
        {
            try
            {
                CheckOnline();
                var mailbox = GmailMailbox(email.Text.Trim());
                if (accounts.Any(x => x.Address.Equals(mailbox.Email, StringComparison.OrdinalIgnoreCase)))
                    throw new UserProblem(L("That mailbox is already connected.", "صندوق البريد متصل بالفعل."));
                var credentials = GmailAppPassword(password.Password);
                progress.Text = L("Checking incoming and outgoing mail…", "جارٍ التحقق من البريد الوارد والصادر…");
                await using var connection = new ProtocolMail(new SyncBatch(vault, mailbox, prefs.Copy()), credentials);
                await connection.Verify(sheet.Cancelled.Token);
                SaveConnection(sheet, mailbox, credentials);
                return true;
            }
            catch (MailKit.Security.AuthenticationException)
            {
                throw new UserProblem(L("Google rejected the app password. Check the Gmail address and generate a new app password for LockedIn.",
                    "رفض Google كلمة مرور التطبيق. تحقق من عنوان Gmail وأنشئ كلمة مرور تطبيق جديدة لـ LockedIn."));
            }
            finally
            {
                progress.Text = "";
                password.Clear();
            }
        };
        sheet.Closed += (_, _) => password.Clear();
        return sheet;
    }

    internal static Account GmailMailbox(string address)
    {
        if (!PersonalGmail(address))
            throw new UserProblem(L("Enter a personal Gmail address.", "أدخل عنوان Gmail شخصيًا."));
        return new Account
        {
            Provider = Provider.Imap,
            Email = address,
            User = address,
            SmtpUser = address,
            InHost = "imap.gmail.com",
            InPort = 993,
            InStartTls = false,
            OutHost = "smtp.gmail.com",
            OutPort = 587,
            OutStartTls = true
        };
    }
    internal static Credentials GmailAppPassword(string input)
    {
        var value = input.Replace(" ", "");
        if (value.Length != 16 || value.Any(c => !char.IsAsciiLetterOrDigit(c)))
            throw new UserProblem(L("Use the 16 characters Google generated for LockedIn. Spaces are optional.",
                "استخدم الأحرف الستة عشر التي أنشأها Google لتطبيق LockedIn. يمكنك ترك المسافات أو حذفها."));
        return new Credentials(Password: value);
    }
}
