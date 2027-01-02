# LockedIn for Windows

## Start on Windows

Use a Windows x64 PC.
Download the installer or the portable ZIP from [LockedIn releases](https://github.com/sosa1996/LockedIn/releases/latest).
Close other LockedIn windows before installing.

**Installer**
Run **LockedIn.Installer.exe** from your Windows account to install the app and add shortcuts.

**Portable**
Extract **LockedIn.Portable.zip** into a writable folder and run **LockedIn.exe**.

The Windows executables do not carry an Authenticode signature.
Windows may show a warning.
Check that you downloaded the file from the official release and compare its SHA256 digest with the one on GitHub.
Keep Windows protections enabled.

## Add an account

Choose **Add account** and pick Microsoft or Google.
You can leave the address blank and select a mailbox in your browser.
Review the permissions, then return to LockedIn to see your inbox.
Mail and your primary calendar sync by default.
If you allow mail alone, the inbox still opens.
To change calendar access or set up automatic replies, open **Settings → Accounts**, choose the account menu and select **Settings and reconnect**.

Google may show a warning or restrict access while Gmail permissions remain unverified.
[Google explains the access limits here](https://support.google.com/cloud/answer/15549945).
The [privacy policy](https://lockedin-mail-desktop.vercel.app/privacy) explains how the hosted Google connection works.
Mail and events sync directly with your provider.
Your organization may require administrator approval.

For IMAP, SMTP or POP, choose **Other email accounts**.
See the [English instructions](Account-setup.txt) or [دليل إعداد الحساب](Account-setup-ar.txt).
To try LockedIn offline, press **Ctrl+O** to import trusted EML, MSG or compatible PST files.
Use **People → Import CSV** to import contacts and **Settings → Language** to switch to Arabic.

## Everyday controls

Click a sender’s name, address or initials, or a recipient on the **To** or **Cc** line. The [contact card](contact-card.png) shows local contact information and up to three other messages from that address in the current mailbox. Choose **Messages** to browse older mail, or **With files** to see messages with attachments. Open an item in a separate window without losing your place. Press **Esc** to dismiss the card. [See the narrow Arabic layout](contact-card-ar.png).

The subject line holds the response controls. The purple arrows are **Reply** and **Reply all**. The blue arrow is **Forward**. Hover for names and shortcuts. [View a notification](notification.png) and [a rewards newsletter](rewards.png) with native buttons, borders and spacing.

The active reader marks an eligible message read as soon as its preview opens. Pictures can finish loading afterward. Choose a delay or manual marking in **Settings → Mail → Layout → Mark as read**. Press **Ctrl+U** to keep the current message unread. The previous two-second default changes to immediate on upgrade, including profiles that had explicitly selected two seconds. Choose two seconds again to keep that delay.

Drag across the sender, To or Cc line to select text, or double-click an address to select it. Press **Ctrl+C** to copy. **Ctrl+A** in an address field selects that field. The **More actions** menu still includes **Message details**.

Use the checkbox above the list or **Ctrl+A** to select the loaded rows. [View the selection controls](selection.png). **Select all matching messages** includes matching mail on other pages and within conversations on this PC. Check the count before applying an action. New arrivals after that selection are excluded. **Esc** clears a multiple selection.

**Favorites** show the [account address under each duplicate name](favorites.png). The combined Inbox says **All accounts**. Right-click a shortcut and choose **Rename favorite**, or focus it and press **F2**. Your [custom name](favorites-renamed.png) stays on this PC and the folder keeps its original name. Right-click and choose **Reset name** to restore automatic naming.

**Show content** stays above the [formatted message](reader-jobs.png), including in a [pop-out window](reader-popout-ar.png). Verified Microsoft and Gmail messages can load eligible [pictures and backgrounds](newsletter.png) automatically. For [hidden content](newsletter-hidden.png), click once to download eligible pictures. **Try again** requests only failed pictures. When content is visible, use the arrow to hide external pictures, restore the original colors on supported dark-mode messages, or view text. Showing pictures again in the same preview reuses the downloaded images.

Image hosts can see your IP address and when you open mail. In **Settings → Privacy → Data and privacy**, you can limit automatic pictures to your Safe Senders list or turn them off. See [picture safeguards](Security.md#untrusted-mail) and [idle memory tests](Performance.md).

| Action | Shortcut or location |
|---|---|
| Switch between Mail, Calendar, People and Tasks | Ctrl+1 through Ctrl+4 |
| New item, search, manual sync | Ctrl+N, Ctrl+E, F9 |
| Reply, reply all, forward | Ctrl+R, Ctrl+Shift+R, Ctrl+F |
| Mark read or unread, archive, delete | Ctrl+Q, Ctrl+U, Backspace, Delete |
| Save EML, print, select loaded items | Ctrl+S, Ctrl+P, Ctrl+A in the mail list |
| Save draft, send | Ctrl+S or Ctrl+Enter in the editor |
| Check a message's state | Outbox and the bell in the title bar |
| Find specific mail | Try **from:alex has:attachment is:unread**, **subject:"budget review"** or **after:2026-01-01** |

### Reading mail offline

LockedIn downloads the last six months of Microsoft, Gmail and IMAP mail in batches.
The first messages appear while the rest are syncing.
Search covers messages already saved on this PC.
Attachments included in downloaded messages are available offline too.

For older messages, open a folder while online, sort by newest and scroll down.
You can also select **Load older mail** when you reach the end of a short folder.
Previously downloaded mail stays available as it ages.
POP keeps its existing download behavior.
You can see the size of the encrypted cache in **Settings → General → Storage and offline**.

If a change fails, open the bell to inspect pending edits.
Stopping retries affects the listed edits for that account and leaves any changes already applied by the server in place.

**Keep LockedIn running** for reminders, automatic sync, scheduled messages and undo send. Minimizing to the tray is optional. If a send was interrupted, check the provider's Sent Items before requeueing. A server may have accepted the message before the connection broke.

## Data, updates and uninstall

- Portable means the binary needs no installation. Both versions share the Windows user's encrypted profile at **%LOCALAPPDATA%\LockedIn\Profile**. Mail does not travel with the EXE. Keep the database and profile key together. Windows DPAPI binds the key to this user context.
- **Settings → General → Storage and offline** backs up preferences, signatures, rules and templates for the same Windows profile.
  Account credentials, contacts and mail are excluded.
  Export irreplaceable messages, calendar entries and contacts before removing an account.
  Explicit EML, CSV and ICS exports are plaintext.
  Clearing the cache discards local annotations on downloaded mail.
- The installer targets **%LOCALAPPDATA%\Programs\LockedIn**. Use Windows Installed apps or the included Uninstall.exe to remove the installed files. It retains your mail profile. For a portable copy, turn off Start with Windows and close the application before removing its program files.

### Automatic updates

Automatic updates are on by default for both Windows downloads.
LockedIn checks GitHub once every 24 hours while online, including at launch or resume if a check is due.
New stable versions download in the background and install after you exit.
Minimizing the app keeps it running.
The portable version replaces only **LockedIn.exe** in its existing folder.
Your accounts, drafts, mail and settings stay in the same profile.

Version 1.0.2 upgrades the local mail cache the first time it opens.
Use 1.0.2 or later with that profile once it has been upgraded.

Open **Settings → Info** and select **Check for updates** to check immediately.
If a newer version is available, the button changes to **Update**.
Select it to download the update and install it when you exit.
To update only when you choose, clear **Update LockedIn automatically** and select **Save**.
This stops automatic checks and cancels any automatic update waiting to install.
Canceling an update postpones the next automatic check for a day.
For a private distribution, **Update source** lets you select a local folder containing **LockedInSetup.exe** and its signed **lockedin-update.json**.
This replaces GitHub checks and works offline.

If the panel only offers a release folder, [download the updated build](https://github.com/sosa1996/LockedIn/releases/latest) once.
Close the old version and run the new installer, or extract the portable ZIP into your portable folder.
The app can then update itself.

## Build from the source archive or Git

Use Windows x64, PowerShell 7.4 or newer, a [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), a stable Windows x64 Rust toolchain (1.85 or newer) with its linker, and the standard Windows .NET Framework 4.x compiler. This build used SDK 10.0.405 and Rust 1.101.0 GNU. If Rust is unavailable, run **.\scripts\GetRust.ps1** once to download the hash-checked Windows GNU toolchain to this checkout only. Run in the source root with access to NuGet.org. The optional **-Audit** step also queries OSV with the names and versions of three public Rust packages. A local SDK in .tools\dotnet takes precedence. Run as a normal signed-in user so DPAPI and WPF work.

~~~powershell
.\Build.ps1 -Audit -LoadTest
~~~

This builds the Rust library offline from the included sources, runs its unit tests, restores locked .NET dependencies, builds the app and tests, audits packages, runs isolated checks including 100,000 messages, publishes a self-contained executable with file-backed assemblies, builds and verifies Setup, and generates both ZIPs and checksums in **artifacts\Release**. The EXE may extract runtime components to a per-user temporary directory. **-CompileOnly** skips tests and packaging. **-NoRestore** reuses an existing self-contained restore that includes the ReadyToRun build tools. Rebuilds can differ in timestamps, toolchain, runtime and signatures. Use the checksum file from the same build.

Use **-MicrosoftManifest** with the Microsoft Graph-format Entra manifest to validate the registration and package Microsoft sign-in independently of Google. Use **-RequireBrowserSignIn** to require the Microsoft ID, a separate hosted Google ID and the sign-in service hostname. This produces a versioned folder under **artifacts** and checks both sign-in paths inside the executable. The [publisher instructions](Publisher.md) describe how to enable both providers without asking users to register their own apps. Source builds contain no publisher IDs by default.

**-SignUpdate** uses the Windows-protected publishing key.
The private key is excluded from source control and all archives.
For a separate distribution, generate a different key in a fresh checkout with **.\scripts\ReleaseKey.ps1 -ReplacePublicKey** and use your own release location.
Keep the original key for all future updates to the same distribution.
See [publishing a signed release](Publisher.md#publish-a-signed-update) for versioning and packaging.
Add new project files explicitly to SourceFiles.txt.

### Verify an existing release

From a trusted checkout matching the build, run the following in PowerShell with the path to the release folder. The check reads the SHA-256 list and compares both ZIPs with the checkout and packaged EXE without running the app. If update metadata is present, it verifies the installer signature using the public key in the checkout. Add **-RequireSigned** to require that metadata. The ordinary source build creates unsigned artifacts.

~~~powershell
.\scripts\VerifyRelease.ps1 -Release .\artifacts\Release
~~~

## Project guide

[Architecture and provider requirements](Design.md) · [Feature comparison](Comparison.md) · [Security review](Security.md) · [Dependency notices](Notices/Components.txt) · [Tests](Tests.md) · [Checklist](Checklist.md) · [Engineering log](Progress.md) · [Rust performance report](Rust.md) · [Inbox performance](Performance.md)

The app is independent of Microsoft. Each bundled third-party component retains its own license. No additional distribution license for the original project code has been selected.
