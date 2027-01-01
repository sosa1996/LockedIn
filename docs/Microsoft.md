# Microsoft sign-in for everyone using LockedIn

One publisher registers the Windows app. People using the resulting installer choose **Add account → Sign in with Microsoft**, sign in on Microsoft's website and approve access. The browser returns to LockedIn and the verified Inbox opens. Each Windows profile has its own protected mailbox credentials.

## What the publisher needs

Use a Microsoft Entra workforce directory where you can register applications. A personal Outlook address alone may show **No directories found** in the [Azure portal](https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade). [Microsoft's registration guide](https://learn.microsoft.com/en-us/graph/auth-register-app-v2) points new publishers without a directory to a [free Azure account](https://azure.microsoft.com/en-us/pricing/purchase-options/azure-account). If eligible, complete the identity and billing checks yourself with Microsoft. Check the offer and terms before signing up. LockedIn runs directly on Windows and needs no hosted sign-in service.

For broad organizational use, plan [publisher verification](https://learn.microsoft.com/en-us/entra/identity-platform/publisher-verification-overview) before creating the registration. Use a work or school identity in the publishing directory. Microsoft says applications registered with a personal Microsoft identity cannot be publisher verified. Verification also requires an eligible verified partner account and a publisher domain. Some organizations still require administrator approval or restrict third-party mail clients.

## Register once

1. In [App registrations](https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade), choose the publisher directory. Look for an existing LockedIn registration before creating one.
2. For a new app select **New registration**, name it **LockedIn**, and select **Any Entra ID tenant + personal Microsoft accounts**. This includes personal Outlook.com, Hotmail, Live and MSN mailboxes and eligible work or school Microsoft 365 mailboxes in the global Microsoft cloud.
3. In **Authentication**, add **Mobile and desktop applications**. Use `http://localhost` as the only redirect. The browser uses an ephemeral port. Leave implicit grants and fallback public client flows disabled. Use no web redirect, certificates or client secrets.
4. Under **API permissions**, select **Microsoft Graph → Delegated permissions**. For all features, declare the eight entries below. Leave application permissions and directory-wide consent unused. The four basic mail scopes alone remain supported for existing registrations.
5. Review the consent screen and branding. Supply the publisher's actual support, privacy and terms links before public distribution. In **Manifest**, download the Microsoft Graph-format JSON. Keep the export outside the repository or in the ignored `.local` folder.

| Delegated permission | Purpose |
|---|---|
| User.Read | Match the signed-in identity with the mailbox |
| Mail.ReadWrite | Read mail, save drafts, organize and sync changes |
| Mail.Send | Send messages the user composes |
| offline_access | Renew the session without a new browser prompt every hour |
| Calendars.ReadWrite | Primary calendar sync and event changes by default |
| MailboxSettings.ReadWrite | Optional management of automatic replies |
| Mail.ReadWrite.Shared | Read and organize a shared mailbox the user can already access |
| Mail.Send.Shared | Send through a shared mailbox with existing delegation |

New personal and organizational mailboxes request the first four permissions and Calendars.ReadWrite by default. Keeping only the mail grant leaves calendar sync off. Automatic replies require a separate opt-in under **Settings → Accounts → Settings and reconnect**. A shared mailbox uses the two shared scopes in place of the two standard mail scopes. Declare both shared scopes together. LockedIn does not request access to shared calendars or other users' directories. An organization can require additional approval. See [Graph permissions](https://learn.microsoft.com/en-us/graph/permissions-reference) and [desktop redirects](https://learn.microsoft.com/en-us/entra/identity-platform/reply-url#localhost-exceptions).

The [Graph creation template](../scripts/Microsoft.application.json) describes the same application for publishers using Microsoft's [create application API](https://learn.microsoft.com/en-us/graph/api/application-post-applications). It contains no issued ID. Never create a second registration just to rebuild the app.

## Build and verify

In the source checkout, run `pwsh -NoProfile -STA -File .\scripts\ConfigurePublisher.ps1`. Choose **Build from Microsoft manifest** and select the export. The equivalent release command is below.

~~~powershell
.\Build.ps1 -MicrosoftManifest .\.local\LockedIn.json -Audit -LoadTest
~~~

This checks the manifest's application ID, audience, API version, desktop redirect and delegated permissions. It rejects the example template, credentials and overprivileged registrations. Only the public app ID and a distribution flag are passed to the compiler. Local Google configuration is excluded. The release is under `artifacts\Release`. Use the existing signing process for updates.

The checks validate the supplied metadata. They cannot prove ownership, the current cloud configuration or successful user consent. Test the actual release with a personal Outlook mailbox and a Microsoft 365 mailbox from another directory. Check the permission prompt, account identity, Inbox, restart, token renewal, declined consent and disconnect. If Microsoft asks for organization approval, follow its administrator process. A Microsoft sign-in without a usable Outlook or Exchange Online mailbox cannot receive mail in LockedIn.

## What users see

**Sign in with Microsoft** goes directly to the system browser. No Azure subscription, client ID or app password is required of the user. Typing an address is optional. For a custom domain, choose Microsoft when prompted. LockedIn can match the email address, user principal name or SMTP alias that Microsoft reports. It opens the primary mailbox and remembers its Graph identity for reconnects. Only verified accounts are saved.
