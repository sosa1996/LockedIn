using MimeKit;

namespace LockedIn;

public static class ProviderOptions
{
    public static void Preset(Account a)
    {
        string d = a.Email.Trim().Split('@').Last().ToLowerInvariant();
        a.User = a.SmtpUser = a.Email.Trim();
        a.InPort = 993;
        a.OutPort = 587;
        a.InStartTls = false;
        a.OutStartTls = true;
        if (d is "outlook.com" or "hotmail.com" or "msn.com" or "live.com" or "outlook.sa" or "hotmail.co.uk" or "outlook.co.uk"
            or "live.co.uk" or "live.ca" or "hotmail.ca" or "outlook.de" or "hotmail.de" or "live.de" or "outlook.fr" or "hotmail.fr" or "live.fr"
            or "outlook.it" or "hotmail.it" or "live.it" or "outlook.es" or "hotmail.es" or "outlook.jp" or "hotmail.co.jp"
            || d.EndsWith(".onmicrosoft.com", StringComparison.Ordinal))
        {
            a.Provider = Provider.Microsoft;
            a.InHost = "outlook.office365.com";
            a.OutHost = "smtp-mail.outlook.com";
            return;
        }
        if (d is "gmail.com" or "googlemail.com")
        {
            a.Provider = Provider.Google;
            a.InHost = "imap.gmail.com";
            a.OutHost = "smtp.gmail.com";
            return;
        }
        a.Provider = Provider.Imap;
        if (d is "me.com" or "mac.com" or "icloud.com")
        {
            a.InHost = "imap.mail.me.com";
            a.OutHost = "smtp.mail.me.com";
            a.User = a.Email.Split('@')[0];
            return;
        }
        if (d is "yahoo.com" or "yahoo.co.uk" or "ymail.com" or "rocketmail.com" or "yahoo.fr" or "yahoo.de")
        {
            a.InHost = "imap.mail.yahoo.com";
            a.OutHost = "smtp.mail.yahoo.com";
            a.OutPort = 465;
            a.OutStartTls = false;
            return;
        }
        a.InHost = "imap." + d;
        a.OutHost = "smtp." + d;
    }
    public static bool AddressValid(string s) => !string.IsNullOrWhiteSpace(s) && !s.Any(x => char.IsControl(x) || IsDirectionControl(x)) &&
        s.Length < 320 && MailboxAddress.TryParse(s, out var m) && s.Trim() == m.Address && m.Address.Contains('@') && !m.Address.EndsWith('@');
    public static bool HostValid(string host) => host.Length is > 0 and < 254 && !host.Any(x => char.IsWhiteSpace(x) || char.IsControl(x) || x is '/' or '\\' or '@' or '?' or '#') &&
        Uri.CheckHostName(host) != UriHostNameType.Unknown;
    internal static void ValidateClient(Provider provider, string id)
    {
        if (provider == Provider.Microsoft && Guid.TryParseExact(id, "D", out var guid) && guid != Guid.Empty)
            return;
        if (provider == Provider.Google && id.Length < 300 && Regex.IsMatch(id, @"\A[a-zA-Z0-9_-]+\.apps\.googleusercontent\.com\z"))
            return;
        throw new UserProblem(provider == Provider.Google
            ? L("Import the Desktop app JSON or enter a Google desktop client ID.", "استورد ملف JSON لتطبيق سطح المكتب أو أدخل معرّف عميل Google لسطح المكتب.")
            : L("Enter the Microsoft application (client) ID.", "أدخل معرّف تطبيق Microsoft (العميل)."));
    }
    public static void Validate(Account a, Credentials c, bool connect)
    {
        if (!AddressValid(a.Email) || a.Aliases.Any(x => !AddressValid(x)) || (a.Shared.Length > 0 && (!AddressValid(a.Shared) || a.Provider != Provider.Microsoft)))
            throw new UserProblem(L("Enter a valid email address for each identity.", "أدخل عنوان بريد إلكتروني صالحًا لكل هوية."));
        if (a.OAuth)
        {
            ValidateClient(a.Provider, a.ClientId);
            return;
        }
        if (!HostValid(a.InHost) || !HostValid(a.OutHost) || a.InPort is < 1 or > 65535 || a.OutPort is < 1 or > 65535)
            throw new UserProblem(L("Enter valid server names and ports.", "أدخل أسماء خوادم ومنافذ صالحة."));
        if (string.IsNullOrWhiteSpace(a.User) || string.IsNullOrWhiteSpace(a.SmtpUser) || connect && string.IsNullOrEmpty(c.Password))
            throw new UserProblem(L("Enter the server username and password.", "أدخل اسم المستخدم وكلمة المرور للخادم."));
    }
    internal const string GoogleOwnedEvents = "https://www.googleapis.com/auth/calendar.events.owned";
    internal const string GoogleVacation = "https://www.googleapis.com/auth/gmail.settings.basic";

    public static string Scope(Account a)
    {
        if (a.Provider == Provider.Google)
        {
            var list = new List<string> { "https://www.googleapis.com/auth/gmail.modify" };
            if (a.SyncCalendar)
                list.Add(GoogleOwnedEvents);
            if (a.VacationPermission)
                list.Add(GoogleVacation);
            return string.Join(" ", list);
        }
        var scopes = new List<string> { "offline_access", "User.Read" };
        if (a.Shared.Length > 0)
            scopes.AddRange(["Mail.ReadWrite.Shared", "Mail.Send.Shared"]);
        else
            scopes.AddRange(["Mail.ReadWrite", "Mail.Send"]);
        if (a.SyncCalendar)
            scopes.Add("Calendars.ReadWrite");
        if (a.VacationPermission)
            scopes.Add("MailboxSettings.ReadWrite");
        return string.Join(" ", scopes);
    }
}
