# Publishing LockedIn

## Publish a signed update

On the publisher PC, choose the next three-part version and run this from the repository root.

~~~powershell
.\scripts\PrepareRelease.ps1 -Version 1.0.2
~~~

The command updates Windows and Rust together, builds both sign-in providers, runs the tests and signs the installer metadata using the original Windows-protected key.
It verifies the finished downloads locally.
It does not upload files or change Git tags.

Commit the reviewed changes and tag that commit with the same version.
Create a draft release in [sosa1996/LockedIn](https://github.com/sosa1996/LockedIn/releases).
Attach both **LockedIn.Installer.exe** and **LockedIn.Portable.zip** from **artifacts/GitHub/1.0.2** before publishing it as the latest stable release.
Use the matching folder and tag for each later version.
Keep both files unchanged because the ZIP contains the signed record for the installer.
GitHub generates the two source archives.

Installed and portable copies check for a strictly higher version.
Replacing files under the same tag does not trigger a new download.
Keep **.local/release.key** private and available to this Windows user for each release.

To rehearse an upgrade, keep a copy of the previous signed build’s entire test output folder.
Run its **LockedIn.Tests.exe --rehearse-upgrade** with the path of the new **artifacts/GitHub/1.0.2** folder.
It verifies the new files offline using the previous build’s public key.
After publishing, run the new test host with **--verify-live-update** to check the public downloads without launching the installer.

## Browser sign-in

Register each provider once using a publisher account you control. Each person signs in on their provider’s website. The standard Windows release uses a [hosted service](Security.md#hosted-google-sign-in) for Google token exchange and renewal. Mail, events and all Microsoft requests go straight to the providers.

The ordinary **Add account** dialog never asks for app IDs, credentials files or developer settings. If the selected service is missing from the build and this PC has no registration for it, the dialog says it is unavailable. Before shipping a two-provider distribution, use the strict build below and complete live tests for both providers.

## Local and Microsoft build options

From the source root on Windows, run this with PowerShell 7.4 or later.

```powershell
pwsh -NoProfile -STA -File .\scripts\ConfigurePublisher.ps1
```

The form configures direct registrations. For a hosted Google distribution use the command line instructions below. Supply the public ID for each provider you have registered and choose **Save and build**. You can start with one provider. If you have previously saved an ID, leave it in place or supply a replacement. The tool validates the IDs, saves the ignored files described below and runs the release checks. It refreshes the local executables and archives without installing, publishing or signing the update manifest. To sign a distribution, use the [release instructions](Guide.md#build-from-the-source-archive-or-git). To test the form without reading or writing registrations, append **-SelfTest**.

## Microsoft

For a Microsoft-only release, follow [Register Microsoft sign-in for LockedIn](Microsoft.md). The form's **Build from Microsoft manifest** option checks the app's declared audience, desktop redirect and delegated permissions. It ignores local Google configuration and does not publish anything.

1. You need an Entra directory where you can register applications. In [Microsoft Entra](https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade), open App registrations and create a registration for LockedIn. For the common endpoint select accounts in any organizational directory and personal Microsoft accounts. If the portal shows **No directories found**, an eligible Microsoft Entra directory is required before registration. Choosing a personal-account audience does not remove this prerequisite.
2. In Authentication add the mobile and desktop platform. Register `http://localhost` as a desktop redirect. LockedIn binds to a temporary local port. No web client secret is needed.
3. Declare the [eight delegated Microsoft Graph permissions](Microsoft.md#register-once) for the full feature set. New accounts request User.Read, Mail.ReadWrite, Mail.Send, offline_access and Calendars.ReadWrite by default. Shared mailbox operations use Mail.ReadWrite.Shared and Mail.Send.Shared. Automatic replies request MailboxSettings.ReadWrite only when enabled.
4. Save just the public **Application (client) ID** from Overview in `.local/Microsoft.id` as one line. A tenant ID or object ID will not work.

See [register an app](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app) and [authorization code flow](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow).

## Google

1. Choose a project in [Google Cloud](https://console.cloud.google.com/projectcreate) for distribution. Use an External audience for public sign-in. Personal mode accepts only its creator. Enable the [Gmail API](https://console.cloud.google.com/apis/library/gmail.googleapis.com). Enable the Calendar API if offering calendar sync.
2. Set up Google Auth Platform branding, support email and audience. Add controlled test accounts when in Testing. [External projects in Testing](https://developers.google.com/identity/protocols/oauth2#expiration) issue Gmail refresh tokens for seven days. Declare gmail.modify for mail. New accounts also request calendar.events.owned for [events on calendars the user owns](https://developers.google.com/workspace/calendar/api/auth) by default. Declare gmail.settings.basic for automatic replies, which require a separate permission. Public distribution with [restricted Gmail scopes](https://developers.google.com/workspace/gmail/api/auth/scopes) requires Google verification.
3. In [Clients](https://console.cloud.google.com/auth/clients), create a dedicated **Desktop app** registration for the hosted distribution. Use a different client from any personal or legacy connection. The desktop flow uses a temporary IPv4 loopback address and S256 PKCE.
4. Save only the public client ID ending in `.apps.googleusercontent.com` to `.local/Google.hosted.id`. The matching secret belongs in the hosting provider's sensitive production settings. Never add it to Windows build files, a repository, request logs or downloads.

### Deploy the sign-in service

Use the files in [signin](../signin) as the root of a dedicated Vercel project. Choose a stable HTTPS hostname under your control. Check the homepage, privacy policy, support links, domain ownership and Google consent screen before enabling sign-in. Add your own Search Console verification tag to the deployed home page if needed. Never reassign a hostname that shipped in an app.

| Production variable | Value |
|---|---|
| `LOCKEDIN_HOST` | The lowercase hostname alone, also saved to `.local/Google.host` |
| `GOOGLE_CLIENT_ID` | The public Desktop ID matching `.local/Google.hosted.id` |
| `GOOGLE_CLIENT_SECRET` | The corresponding credential, stored as a sensitive production variable |

Keep the Vercel environment variables for system metadata enabled. The service only accepts the configured production origin. Disable body and header logging in any monitoring integrations. Deploy after changing the configuration.

Run these commands from the repository root with Node.js 24. The second command makes live requests with deliberately invalid grants and compares the public registration fingerprint. It never signs in or accesses a mailbox.

```powershell
node --test tests/google-service.test.mjs
node scripts/TestGoogleService.mjs
```

After compiling with `-RequireBrowserSignIn`, run the same invalid-grant check through the actual Windows client.

```powershell
.\tests\bin\Release\net10.0-windows\win-x64\LockedIn.Tests.exe --hosted-google-probe
```

See [Google desktop OAuth](https://developers.google.com/identity/protocols/oauth2/native-app) and [Gmail scopes](https://developers.google.com/workspace/gmail/api/auth/scopes).

## Prepare one Windows PC for Google

This legacy build option is for a publisher keeping a separate, private Google registration on one Windows profile. Skip it for hosted builds.

1. Place the public desktop client ID in `.local/Google.id`. Create `.local/Google.mailbox` containing only the word `required`. Both files are ignored. The release will contain the public ID and a flag. A strict public build refuses this option.
2. For the combined preview, keep the verified Microsoft public ID in `.local/Microsoft.id`. Run `.\Build.ps1 -GooglePreview -Audit -LoadTest`. This writes to `artifacts/Release-1.7.3-Google` and leaves the existing Microsoft preview intact. Close LockedIn, then run `.\artifacts\Release-1.7.3-Google\LockedIn.exe --setup-google` as the intended Windows user. The configuration window does not open mail or start synchronization. Use **Open the Google desktop client** to reach the matching registration.
3. In [Google Cloud Clients](https://console.cloud.google.com/auth/clients), use the matching desktop registration. If Google no longer shows the original credential, see [Google’s instructions for adding a secret](https://support.google.com/cloud/answer/15549257?hl=en). Enter the desktop client secret directly into the masked field. Never enter your email password. Avoid a clipboard shared with other devices. Choose **Save on this PC**. There is no need to download a JSON file.
4. Open LockedIn normally. Choose **Add account → Sign in with Google** and use an account allowed by the testing audience. After the first successful sign-in, only that mailbox uses the credential. When rotating it, choose **Settings → Accounts → Advanced provider settings → Update Google app credentials**.
5. Before the first connection choose **Remove unused Google setup** in Advanced provider settings to delete the prepared value. After connecting, remove the mailbox from this device to delete it. A canceled sign-in keeps the original protected setup for retry. Removing the local credential leaves the Google Cloud registration intact.

You can also connect directly with **Settings → Accounts → Advanced provider settings → Google app owner setup**. The direct path never saves a setup value. A copy of the installer alone cannot activate the private registration on another computer. The `--verify-google-mailbox` check verifies the app's mode without opening the user profile.

## Public Google sign-in readiness

Google's [audience settings](https://support.google.com/cloud/answer/15549945) determine who can grant access. Moving to production removes the list of invited testers. Google can continue to restrict access or show a warning until verification is complete.

Before offering Google to everyone, use a separate production project and the publisher's verified domain. Prepare a public homepage identifying LockedIn and its support contact, a privacy policy, and the consent screen. Follow Google's [brand verification](https://developers.google.com/identity/protocols/oauth2/production-readiness/brand-verification) and [restricted-scope verification](https://developers.google.com/identity/protocols/oauth2/production-readiness/restricted-scope-verification). Record the following flows with controlled accounts, omitting credentials, authorization codes, browser return URLs and private mail.

| Requested permission | Purpose to demonstrate | Where to verify it |
|---|---|---|
| gmail.modify | Download, search and read mail locally, mark read or unread, change labels, move to Trash, reply and send. A read-only permission cannot perform these changes. | Add an account, review the Gmail consent, then exercise a message in both clients. |
| calendar.events.owned | Synchronize and edit the user's primary calendar. | Sign in with calendar permission, then create and edit an event. Test mail alone if the provider allows separate grants. |
| gmail.settings.basic | Optional vacation response changes. LockedIn uses the vacation settings endpoint. | Turn automatic replies on and back off, then check the setting at Google. |

These are the [Gmail permissions](https://developers.google.com/workspace/gmail/api/auth/scopes) and [Calendar permissions](https://developers.google.com/workspace/calendar/api/auth) implemented by the app. Explain the local encrypted cache, hosted processing of codes and tokens, direct mail and calendar requests, credential removal, user exports and the separate [external picture policy](Security.md#untrusted-mail). Have the owner review the accuracy of all disclosures, including whether any additional security assessment applies, before submitting.

Use a controlled mailbox to check initial consent and later renewal. Also test a second mailbox, disconnection and reauthorization. An invalid-grant probe checks service configuration only. Review the [security assessment requirements](https://developers.google.com/identity/protocols/oauth2/production-readiness/restricted-scope-verification) with the owner before seeking unrestricted access.

## Build and verify

Create the checkout's ignored `.local` folder if needed. Never place registration downloads, secrets or tokens under a source directory. The two public IDs will be visible in the executable and in build intermediates. The source archive excludes the configuration.

```powershell
.\Build.ps1 -RequireBrowserSignIn -Audit -LoadTest
```

The switch requires both IDs and the hosted hostname. The output folder is named `artifacts/Release-<version>-Hosted`. Build.ps1 validates the file formats, checks the exact set of providers in the packaged executable and runs `--verify-provider-ids` for a strict build. An ordinary build supports one or neither registration. The four possible sets are checked with `--verify-provider-set=none`, `--verify-provider-set=microsoft`, `--verify-provider-set=google` or `--verify-provider-set=both`. These checks cannot prove who controls an ID, whether consent was approved or whether a mailbox is licensed.

On a clean Windows profile, use a test mailbox for each service. Enter its address and choose Continue. Verify the provider domain, consent screen, mailbox address, Inbox and initial sync. Restart to check persistence. Confirm refresh after the access token expires. Revoke access and reconnect. Also check denied consent, switching identities, browser cancellation and organizational restrictions before distributing the build.

## Options for a private Windows profile

Under **Settings > Accounts > Advanced provider settings**, an administrator can supply a Microsoft application ID or import a Google Desktop app JSON. Select **Personal accounts only** for a Microsoft registration with that audience. LockedIn will use Microsoft’s [consumers authority](https://learn.microsoft.com/en-us/entra/identity-platform/msal-client-application-configuration) for that registration. For the standard publisher build select the audience supporting both work and personal accounts.

Hosted builds use their dedicated registration for new Google mailboxes. Existing direct connections stay on their original client during reconnect and renewal. Removing a local override leaves existing mailbox credentials intact. LockedIn protects saved credentials with Windows DPAPI and the encrypted profile.

### Google Personal mode

For a single Google account, choose **Google Personal mode** in Advanced provider settings. Keep **Only my Google account** selected.

1. Choose [Set up with Google](https://console.cloud.google.com/auth/overview/personal) and choose **Desktop app**. Review the terms and download the JSON when Google issues the client. Store the file privately.
2. Enable [Gmail API](https://console.cloud.google.com/apis/library/gmail.googleapis.com) for that same project. If you enable calendar sync, enable the Calendar API too.
3. Import the file into LockedIn and choose **Sign in**. Use the Google account that created the client. Finish consent in your browser.

[Google’s Personal mode](https://support.google.com/cloud/answer/15544987?hl=en) is limited to its creator and cannot be converted to a public project. The app stores the grant with that one mailbox only. New accounts and general overrides never inherit its registration. Use **Replace registration** in Advanced provider settings if the owner recreates the client. For an app intended for multiple people, create a separate External project. Never distribute a Personal mode ID or downloaded JSON.
