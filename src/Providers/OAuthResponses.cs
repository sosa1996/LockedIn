using static LockedIn.Network;

namespace LockedIn;

// Only these locally authored messages may reach the UI or sync history. A
// provider description can contain a login hint, code, token or a diagnostic URL.
internal sealed class ReconnectRequired(string message) : UserProblem(message);

public static partial class OAuth
{
    static readonly JsonSerializerOptions TokenJson = new() { MaxDepth = 12, AllowDuplicateProperties = false };

    static UserProblem AccessProblem(Provider provider, string error, bool renewal)
    {
        string text = error switch
        {
            "invalid_client" or "unauthorized_client" or "redirect_uri_mismatch" or "invalid_request" =>
                provider == Provider.Google
                    ? L("Google couldn’t sign you in to this version of LockedIn. Check for an update and try again.",
                        "تعذّر على Google تسجيل دخولك إلى هذا الإصدار من LockedIn. تحقق من التحديثات وحاول مجددًا.")
                    : L("Microsoft couldn’t sign you in to this version of LockedIn. Check for an update and try again.",
                        "تعذّر على Microsoft تسجيل دخولك إلى هذا الإصدار من LockedIn. تحقق من التحديثات وحاول مجددًا."),
            "invalid_grant" when renewal =>
                L("Access expired or was revoked. Sign in again to resume syncing.", "انتهت صلاحية الوصول أو تم إلغاؤه. سجّل الدخول مجددًا لاستئناف المزامنة."),
            "invalid_grant" =>
                L("This sign-in has expired. Start again and use the newest browser tab.", "انتهت صلاحية تسجيل الدخول. ابدأ مجددًا واستخدم أحدث علامة تبويب."),
            "client_user_mismatch" =>
                L("Choose the Google account you used to set up LockedIn.", "اختر حساب Google الذي استخدمته لإعداد LockedIn."),
            "access_denied" when provider == Provider.Microsoft =>
                L("Microsoft didn’t grant access. You can try again. A work or school account may need administrator approval.",
                    "لم تمنح Microsoft إذن الوصول. يمكنك المحاولة مجددًا. قد يتطلب حساب العمل أو الدراسة موافقة المسؤول."),
            "consent_required" when provider == Provider.Microsoft =>
                L("Sign in again to allow mail access. If Microsoft requests administrator approval, contact your organization.",
                    "سجّل الدخول مجددًا للسماح بالوصول إلى البريد. إذا طلبت Microsoft موافقة المسؤول، فتواصل مع مؤسستك."),
            "access_denied" =>
                L("Access was declined. To try again, choose the intended account and allow mail access.", "رُفض الوصول. للمحاولة مجددًا اختر الحساب المطلوب واسمح بالوصول إلى البريد."),
            "consent_required" or "interaction_required" or "login_required" =>
                L("Sign in again and review the requested permissions.", "سجّل الدخول مجددًا وراجع الأذونات المطلوبة."),
            "invalid_scope" or "admin_policy_enforced" or "org_internal" =>
                L("This account doesn’t allow access to email. Try another account or contact your email administrator.",
                    "هذا الحساب لا يسمح بالوصول إلى البريد. جرّب حسابًا آخر أو تواصل مع مسؤول بريدك."),
            "temporarily_unavailable" or "server_error" =>
                L("The sign-in service is unavailable. Try again later.", "خدمة تسجيل الدخول غير متاحة. حاول لاحقًا."),
            _ => L("The provider could not finish sign-in. Return to LockedIn and try again.", "تعذر على المزوّد إكمال تسجيل الدخول. عُد إلى LockedIn وحاول مجددًا.")
        };
        return renewal && error is "invalid_grant" or "invalid_client" or "unauthorized_client" or "invalid_scope" or
            "access_denied" or "consent_required" or "interaction_required" or "login_required" or "admin_policy_enforced" or "org_internal" or "client_user_mismatch"
            ? new ReconnectRequired(text) : new UserProblem(text);
    }

    static async Task<Exception> TokenFailure(HttpResponseMessage response, Account a, bool renewal, CancellationToken ct)
    {
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            try
            {
                var body = JsonSerializer.Deserialize<JsonElement>(await Read(response, 65536, ct).ConfigureAwait(false), TokenJson);
                if (body.Str("error") is { Length: > 0 } error)
                {
                    if (a.Provider == Provider.Google && DesktopClient.IsMailboxClient(a.ClientId) &&
                        error is "invalid_client" or "unauthorized_client" or "invalid_request")
                        return new ReconnectRequired(L("Google couldn’t verify LockedIn on this PC. Contact the person who set up the app.",
                            "تعذّر على Google التحقق من LockedIn على هذا الجهاز. تواصل مع من أعدّ التطبيق."));
                    return AccessProblem(a.Provider, error, renewal);
                }
            }
            catch (JsonException) { /* A proxy may have returned a non-JSON error page. */ }
        }
        return new ProviderFailure(response.StatusCode, a.Provider + " OAuth", (int)(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0));
    }

    static void CheckGrant(Account a, JsonElement body, bool calendarByDefault)
    {
        // RFC 6749 §5.1 permits omission when the requested and granted scopes
        // are identical. An explicit empty or partial grant is not equivalent.
        if (body.Obj("scope").ValueKind == JsonValueKind.Undefined)
            return;
        bool google = a.Provider == Provider.Google;
        const string graph = "https://graph.microsoft.com/";
        var granted = body.Str("scope").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => !google && s.StartsWith(graph, StringComparison.OrdinalIgnoreCase) ? s[graph.Length..] : s)
            .ToHashSet(google ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (string scope in ProviderOptions.Scope(a).Split(' '))
        {
            // A usable refresh token is checked independently.
            if (scope == "offline_access" || granted.Contains(scope))
                continue;
            // A previously connected calendar may retain the old, broader events
            // grant on refresh. New sign-ins only request calendars the user owns.
            if (google && scope == ProviderOptions.GoogleOwnedEvents &&
                granted.Contains("https://www.googleapis.com/auth/calendar.events"))
                continue;
            // Providers can grant mail alone. Only the new, unsaved account
            // can accept this downgrade. Renewals and explicit settings stay strict.
            if (calendarByDefault && scope is "Calendars.ReadWrite" or ProviderOptions.GoogleOwnedEvents)
            {
                a.SyncCalendar = false;
                continue;
            }
            if (scope is "Calendars.ReadWrite" or "MailboxSettings.ReadWrite" or
                ProviderOptions.GoogleOwnedEvents or ProviderOptions.GoogleVacation)
                throw new ReconnectRequired(L("An optional permission is missing. Allow it, or turn off calendar sync or automatic replies and sign in again.",
                    "هناك إذن اختياري مفقود. امنحه أو عطّل مزامنة التقويم أو الردود التلقائية ثم سجّل الدخول مجددًا."));
            throw new ReconnectRequired(L("Mail access is incomplete. Sign in again and allow access to your mailbox and sending mail.",
                "أذونات البريد غير مكتملة. سجّل الدخول مجددًا واسمح بالوصول إلى بريدك وإرسال الرسائل."));
        }
    }
}
