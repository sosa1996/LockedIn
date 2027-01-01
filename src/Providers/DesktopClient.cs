using System.Reflection;
using static LockedIn.Network;

namespace LockedIn;

// Only the two client fields are imported. Endpoints and redirect addresses are
// always chosen by LockedIn. Never load an arbitrary web or service-account key.
internal sealed record DesktopClient(string Id, string Secret = "", bool MicrosoftPersonalOnly = false)
{
    public override string ToString() => nameof(DesktopClient);
    internal static DesktopClient ReadGoogle(Stream file)
    {
        if (file.Length is < 1 or > 65536)
            throw new UserProblem(L("Choose a small Google Desktop app JSON file.", "اختر ملف JSON صغيرًا لتطبيق Google لسطح المكتب."));
        using var json = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 10, AllowDuplicateProperties = false });
        var installed = json.RootElement.Obj("installed");
        if (installed.ValueKind != JsonValueKind.Object || json.RootElement.Obj("web").ValueKind != JsonValueKind.Undefined ||
            json.RootElement.Obj("private_key").ValueKind != JsonValueKind.Undefined)
            throw new UserProblem(L("Choose the JSON file for a Google Desktop app.", "اختر ملف JSON لتطبيق Google من نوع سطح المكتب."));
        var id = installed.Str("client_id");
        ProviderOptions.ValidateClient(Provider.Google, id);
        string secret = installed.Str("client_secret");
        if (secret.Length > 512 || secret.Any(char.IsControl))
            throw new FormatException();
        return new(id, secret);
    }

    internal static readonly bool MicrosoftDistribution = typeof(DesktopClient).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a.Key == "MicrosoftDistribution" && a.Value == "true");
    internal static readonly bool GoogleMailboxOnly = typeof(DesktopClient).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a.Key == "GoogleMailboxOnly" && a.Value == "true");
    internal static readonly string? GoogleSignInHost = typeof(DesktopClient).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(a => a.Key == "GoogleSignInHost")?.Value;
    internal static bool HostedGoogle => GoogleSignInHost != null && ValidHost(GoogleSignInHost) &&
        !GoogleMailboxOnly && !MicrosoftDistribution && Bundled(Provider.Google) != null;
    internal static bool ValidHost(string host) => host.Length <= 253 &&
        Regex.IsMatch(host, @"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    internal static bool UsesService(Account a) => a.Provider == Provider.Google && !a.PersonalOAuth &&
        HostedGoogle && a.ClientId == Bundled(Provider.Google)!.Id;

    internal static bool IsMailboxClient(string id) =>
        GoogleMailboxOnly && Bundled(Provider.Google)?.Id == id;

    internal void Save(Vault db, Provider provider)
    {
        ProviderOptions.ValidateClient(provider, Id);
        if (provider == Provider.Google && IsMailboxClient(Id))
            throw new UserProblem(L("Use Google app owner setup in Advanced provider settings to keep this registration with one mailbox.",
                "استخدم إعداد مالك تطبيق Google في إعدادات المزوّد المتقدمة لحفظ التسجيل مع صندوق بريد واحد فقط."));
        db.SaveProtected("oauth-client", provider.ToString(), this);
    }
    internal static DesktopClient? Bundled(Provider provider)
    {
        string? id = typeof(DesktopClient).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(x => x.Key == provider + "DesktopId")?.Value;
        if (string.IsNullOrWhiteSpace(id))
            return null;
        ProviderOptions.ValidateClient(provider, id);
        return new DesktopClient(id);
    }

    internal static DesktopClient? Local(Vault db, Provider provider) =>
        db.ReadProtected<DesktopClient>("oauth-client", provider.ToString());

    // A publisher may prepare this PC before the person adding the mailbox signs in.
    // Keep a single DPAPI-protected value, never a downloadable credentials file.
    const string Setup = "google-once";
    internal static bool HasGoogleSetup(Vault db) =>
        db.Value<long>("SELECT 1 FROM kv WHERE kind=@0 AND id='Google'", Setup) == 1;

    // Merely showing the account picker must not unlock any mailbox credentials.
    internal static bool Available(Vault db, Provider provider, IEnumerable<Account> accounts)
    {
        bool google = provider == Provider.Google;
        if (google && GoogleMailboxOnly ? HasGoogleSetup(db) : Bundled(provider) != null)
            return true;
        return db.Value<long>("SELECT 1 FROM kv WHERE kind='oauth-client' AND id=@0", provider.ToString()) == 1 ||
            accounts.Any(a => a.Provider == provider && !a.PersonalOAuth && (!google || !IsMailboxClient(a.ClientId)));
    }
    internal static void ClearGoogleSetup(Vault db) => db.Remove(Setup, "Google");
    internal static DesktopClient? PreparedGoogle(Vault db)
    {
        if (!GoogleMailboxOnly || db.ReadProtected<DesktopClient>(Setup, "Google") is not { } client ||
            !IsMailboxClient(client.Id) || !OwnerFormat(client.Secret))
            return null;
        return client;
    }

    internal static bool OwnerFormat(string secret) => secret.Length is >= 20 and <= 512 &&
        secret.StartsWith("GOCSPX-", StringComparison.Ordinal) &&
        secret.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal void PrepareGoogle(Vault db)
    {
        db.RequireLocalGoogleStorage();
        if (!IsMailboxClient(Id) || !OwnerFormat(Secret))
            throw new UserProblem(L("Use the desktop client secret shown by Google Cloud.",
                "استخدم المفتاح السرّي لعميل سطح المكتب الذي تعرضه Google Cloud."));
        db.Atomic(() =>
        {
            if (HasGoogleSetup(db) || db.Accounts().Any(a => a.Provider == Provider.Google && a.ClientId == Id))
                throw new UserProblem(L("Google is already configured. Manage it in Settings → Accounts.",
                    "تم إعداد Google بالفعل. يمكنك إدارته من الإعدادات ثم الحسابات."));
            db.SaveProtected(Setup, "Google", this);
            if (PreparedGoogle(db) != this)
                throw new System.Security.Cryptography.CryptographicException();
        });
    }

    internal static DesktopClient Require(Vault db, Provider provider, Account? reconnect = null) =>
        (provider == Provider.Google && reconnect == null ? PreparedGoogle(db) : null) ??
        Find(db, provider, reconnect) ?? throw new UserProblem(provider == Provider.Google
            ? GoogleMailboxOnly
                ? db.Accounts().Any(a => a.Provider == Provider.Google && IsMailboxClient(a.ClientId))
                    ? L("Google is already connected on this PC. Manage your Gmail account in Settings → Accounts.",
                        "حساب Google متصل بالفعل على هذا الجهاز. يمكنك إدارة حساب Gmail من الإعدادات ثم الحسابات.")
                    : L("Google sign-in isn’t ready on this PC yet. Contact the person who set up LockedIn.",
                        "تسجيل الدخول باستخدام Google غير متاح على هذا الجهاز بعد. تواصل مع من أعدّ LockedIn.")
                : L("Google sign-in isn’t available in this version of LockedIn.",
                    "تسجيل الدخول عبر Google غير متاح في هذا الإصدار.")
            : L("Microsoft sign-in isn’t available in this version of LockedIn.",
                "تسجيل الدخول عبر Microsoft غير متاح في هذا الإصدار."));

    internal static DesktopClient? Find(Vault db, Provider provider, Account? reconnect = null)
    {
        // A private desktop credential belongs only to its original mailbox.
        // A different local registration cannot replace it on reconnect.
        bool google = provider == Provider.Google;
        if (google && reconnect != null && (reconnect.PersonalOAuth || IsMailboxClient(reconnect.ClientId)))
            return new(reconnect.ClientId, db.Secrets(reconnect.Id).ClientSecret);
        // A new Gmail account always uses the public registration. Keep existing
        // local registrations and their credentials isolated on reconnect.
        if (google && HostedGoogle)
            return reconnect == null || UsesService(reconnect) ? Bundled(Provider.Google) :
                new(reconnect.ClientId, db.Secrets(reconnect.Id).ClientSecret);
        var saved = Local(db, provider);
        if (saved != null && (!google || !IsMailboxClient(saved.Id)))
            return saved;
        if (reconnect == null && (!google || !GoogleMailboxOnly) && Bundled(provider) is { } publisher)
            return publisher;
        var prior = reconnect ?? db.Accounts().FirstOrDefault(a => a.Provider == provider && !a.PersonalOAuth &&
            (!google || !IsMailboxClient(a.ClientId)));
        return prior == null ? null : new(prior.ClientId, provider == Provider.Google ? db.Secrets(prior.Id).ClientSecret : "", prior.MicrosoftPersonalOnly);
    }
}
