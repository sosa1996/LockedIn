# LockedIn

A standalone, ad-free mail client for Windows x64 with an encrypted local mailbox, calendar, contacts, tasks, and an English or Arabic interface. Built with a C# WPF interface on .NET 10 and a bundled Rust library for message text and IMAP inventory processing. Outlook and Office are unnecessary.

**Version 1.5.1 · Preview for evaluation.** No live mailbox was connected during testing. Before using this as your primary client, test with a secondary mailbox and keep your existing client and backups available. The [comparison and limitations](docs/Comparison.md) and [verification record](docs/Tests.md) identify the gaps.

The [Rust migration and benchmarks](docs/Rust.md) cover the changed processing paths, native loading and managed fallback. The mail interface uses WPF and the existing encrypted profile. No Rust installation is needed to run the application.

![LockedIn inbox in the light theme](docs/inbox.png)

The screenshot shows synthetic messages in the isolated test host. A new profile opens empty. [View the Arabic dark theme](docs/arabic.png).

## Start on Windows

1. Choose one of the files in the release directory. For the portable version, extract **LockedIn-win-x64.zip** into a folder and run **LockedIn.exe**. The same single executable runs by itself. For shortcuts and an installed copy, run **LockedInSetup.exe** as your normal Windows user. Close other LockedIn windows first.
2. Check the file's SHA-256 against **SHA256SUMS.txt** from the trusted build. For example, run the following in PowerShell in the release folder.

~~~powershell
Get-FileHash .\LockedIn.exe -Algorithm SHA256
Get-FileHash .\LockedInSetup.exe -Algorithm SHA256
~~~

3. The Windows executables do not carry an Authenticode signature. Windows may show a warning. Verify the source and digest first. Do not disable Windows protections. The signed update manifest serves a separate purpose.
4. Open **Add account**. In the Microsoft build, check **Also sync my calendar** if you want calendar access, then choose **Sign in with Microsoft**. You can leave the address blank. Choose your account in the browser and review access. LockedIn opens the verified Inbox. Builds with Google enabled also offer **Sign in with Google**. See the [English guide](docs/Account-setup.txt) or [دليل إعداد الحساب](docs/Account-setup-ar.txt).
5. You can start without a connection. Press **Ctrl+O** to import trusted EML, MSG or compatible PST files. Use **People → Import CSV** for UTF-8 comma-separated contacts. Use **Settings → Language** for Arabic. The calendar, contacts and tasks can all be used locally.

### Sign-in availability

For a Microsoft distribution, register LockedIn once for both personal accounts and accounts in any Entra directory. The [publisher walkthrough](docs/Microsoft.md) covers the required directory, permissions, verification and build. People installing the configured copy choose **Sign in with Microsoft**. Their organization may require administrator approval.

The publisher must [enable each provider](docs/Publisher.md) before distributing the app. An unconfigured build cannot start live sign-in for that service. The normal sign-in dialog never asks users to create a developer account, supply a client ID or import credentials. People managing their own app can opt into Google Personal mode or use a local registration in **Settings > Accounts > Advanced provider settings**. The separate Gmail app-password option there is for mail only. Choose **Other email accounts** for IMAP, SMTP and POP.

For a **Google connection prepared on this PC**, choose **Add account → Sign in with Google**. After the browser returns, the verified mailbox is the only account that can use the saved app credential. Remove the mailbox to delete it. Before the first connection, choose **Settings → Accounts → Remove unused Google setup** to discard it. Copying the app to another computer does not transfer your configuration.

## Everyday controls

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

Search runs across cached folders in the selected account. The initial sync brings mail in batches. Wait for older items to arrive before relying on search. If a change fails, open the bell to inspect pending edits. Stopping retries affects the listed edits for that account. It does not reverse an operation the server already applied.

**Keep LockedIn running** for reminders, automatic sync, scheduled messages and undo send. Minimizing to the tray is optional. If a send was interrupted, check the provider's Sent Items before requeueing. A server may have accepted the message before the connection broke.

## Data, updates and uninstall

- Portable means the binary needs no installation. Both versions share the Windows user's encrypted profile at **%LOCALAPPDATA%\LockedIn\Profile**. Mail does not travel with the EXE. Keep the database and profile key together. Windows DPAPI binds the key to this user context.
- Settings → Storage backs up preferences, signatures, rules and templates for the same Windows profile. Account credentials, contacts and mail are excluded. Export irreplaceable messages, calendar entries and contacts before removing an account. Explicit EML, CSV and ICS exports are plaintext. Clearing the cache discards local annotations on downloaded mail.
- The installer targets **%LOCALAPPDATA%\Programs\LockedIn**. Use Windows Installed apps or the included Uninstall.exe to remove the installed files. It retains your mail profile. For a portable copy, turn off Start with Windows and close the application before removing its program files.
- Application updates are off by default. In Settings, choose a folder on a fixed local drive containing a newer **LockedInSetup.exe** and matching **lockedin-update.json**. Check manually, or enable daily checks on installed copies. The app checks the manifest signature and file hash and stages verified updates for exit. There is no public update service.

## Build from the source archive or Git

Use Windows x64, PowerShell 7.4 or newer, a [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), a stable Windows x64 Rust toolchain (1.85 or newer) with its linker, and the standard Windows .NET Framework 4.x compiler. This build used SDK 10.0.405 and Rust 1.101.0 GNU. If Rust is unavailable, run **.\scripts\GetRust.ps1** once to download the hash-checked Windows GNU toolchain to this checkout only. Run in the source root with access to NuGet.org. A local SDK in .tools\dotnet takes precedence. Run as a normal signed-in user so DPAPI and WPF work.

~~~powershell
.\Build.ps1 -Audit -LoadTest
~~~

This builds the Rust library offline, runs its unit tests, restores locked .NET dependencies, builds the app and tests, audits packages, runs isolated checks including 100,000 messages, publishes the compressed self-contained executable, builds and verifies Setup, and generates both ZIPs and checksums in **artifacts\Release**. The EXE may extract runtime components to a per-user temporary directory. **-CompileOnly** skips tests and packaging. **-NoRestore** reuses an existing self-contained restore. Rebuilds can differ in timestamps, toolchain, runtime and signatures. Use the checksum file from the same build.

Use **-MicrosoftManifest** with the Microsoft Graph-format Entra manifest to validate the registration and package Microsoft sign-in independently of Google. Use **-RequireBrowserSignIn** to require both public app IDs and check them inside the final executable. The [publisher instructions](docs/Publisher.md) describe how to enable both providers without asking users to register their own apps. Source builds contain no publisher IDs by default.

**-SignUpdate** is optional and only works with the original Windows-protected publishing key. The private key is excluded from source control and all archives. To start a separate distribution from a fresh copy, run **.\scripts\ReleaseKey.ps1 -ReplacePublicKey** before its first build, protect the resulting .local directory, and build with **-SignUpdate**. Existing clients will not trust that new key. Increment the three-part version in Directory.Build.props for future updates. Add new project files explicitly to SourceFiles.txt.

## Project guide

[Architecture and provider requirements](docs/Design.md) · [Feature comparison](docs/Comparison.md) · [Security review](docs/Security.md) · [Dependency notices](docs/Notices/Components.txt) · [Tests](docs/Tests.md) · [Checklist](docs/Checklist.md) · [Engineering log](docs/Progress.md) · [Rust performance report](docs/Rust.md)

The app is independent of Microsoft. Each bundled third-party component retains its own license. No additional distribution license for the original project code has been selected.
