# Verification record

The [plain-text test run](Test-results.txt) records 264 passing checks for the 1.5.1 preview on Windows 10 x64, including the optional public PST fixture and the 100,000-item case. A check is an assertion and may cover only one part of a feature. The WPF tests use real controls rendered in off-screen windows. The primary profile, personal accounts, production servers, contacts, Start menu and startup registration were left untouched.

Six additional Rust unit tests passed. A separate forced C# fallback run with **--managed --ui** passed 261 checks, including the optional archive fixture and excluding the database load exercise and two native-only checks. These suites overlap. See [Rust implementation, safety and benchmarks](Rust.md) for comparison methodology and [raw measurements](Benchmark.txt).

## Reproduce

Use the [build instructions](../README.md) on a Windows desktop with a working DPAPI user profile. Run **.\Build.ps1 -Audit -LoadTest**. The harness creates random test directories under the temporary directory and captures synthetic screenshots under artifacts/previews. The source archive excludes the external fixture. Without it, one check is explicitly skipped. Without -LoadTest, the database load check is omitted. The 100,000-UID IMAP equivalence check still runs.

Optional fixture for the PST reader is the [Apache Tika testPST.pst sample](https://github.com/apache/tika/blob/main/tika-parsers/tika-parsers-standard/tika-parsers-standard-modules/tika-parser-microsoft-module/src/test/resources/test-documents/testPST.pst). The importer test looks for .tools/Apache-test.pst with SHA-256 F2A6B1D2CAD00F574E3D1C1211C4B1C854D6526CAEA77213ADC3DA92B7813AE3. The run imported seven messages with zero skipped and verified the original digest afterward. No external fixture is needed to build the client.

## Evidence and boundaries

- MailKit communicated with controlled local TLS peers. An untrusted self-signed certificate was rejected before login. Positive tests pin that temporary certificate in the test harness alone. No OS trust settings were changed. SMTP tests inspect STARTTLS ordering, authentication, envelope recipients, Bcc removal and delivery notification options. IMAP tests cover flags, UID handling with and without UIDPLUS, invalid MIME and moves. POP exercises UIDL and retention.
- The sign-in tests select a provider or enter an address and press Continue in a WPF modal window. An unconfigured provider displays a short availability message. Normal sign-in doesn’t open registration or password forms. They verify the login hint, failure on a mismatched identity, custom domain selection and opening the connected Inbox. A local HTTP client stands in for the browser and returns a code over the temporary loopback socket. In-memory provider responses exercise the PKCE exchange, verified address, saved credentials, duplicate and error paths. The harness also checks cancellation, invalid callback parameters, idle preconnections, offline behavior, missing mail permissions, Google Personal mode isolation, Microsoft personal-only clients, persistence and reconnect identity mismatch. Token tests cover concurrent and stale refreshes, rotation, revocation, 401 invalidation and protection against automatically replaying a rejected send. Official sign-in, automatic browser tab closure, foreground activation and live grants remain manual checks.
- Microsoft and Google HTTP requests were processed by in-memory handlers. Tests cover selected OAuth, delta, history, inventory recovery, permissions failure, MIME send, large uploads, automatic replies and calendars. They do not demonstrate real consent, account compatibility, server acceptance, remote Bcc handling or end delivery.
- WPF tests cover the empty profile and synthetic messages, selection, folders, reading panes, densities, keyboard paths, Arabic direction, calendar modes, contacts, drafts, queued mail, undo, rules and settings pages. Page rendering does not verify every button or Windows integration.
- The personal Gmail flow was checked with local TLS mail servers that stand in for IMAP and SMTP. Tests verify the fixed server names and ports, the official Google link, grouped app passwords, rejection of incomplete passwords and unrelated domains, and cancellation without saving. No live Gmail account or app password was used. Tests for unconfigured providers are conditional on the build’s included IDs.
- Isolated Windows builds with synthetic public IDs exercised Microsoft alone, Google alone and both together. All three passed their exact provider-set and installer checks. The two-provider build also passed **-RequireBrowserSignIn** and **--verify-provider-ids**. Clean profiles used their bundled IDs directly with simulated providers. The source ZIPs contained none of those IDs. The private preview checked **--verify-provider-set=google** and **--verify-google-mailbox**. The test count depends on the configured providers.
- The separate **LockedIn.exe --self-test** starts a hidden WPF host with a temporary encrypted profile, exercises resources and reads the data after reopening. **LockedInSetup.exe --verify** exercises temporary installation, shortcuts, launching the embedded client, forced rollback, reinstallation, modified-marker refusal and removal with preservation of unrelated files. Both return zero for success. These paths bypass ordinary registration and live installation.

Tests for private Google setup use generated sample credentials and separate Windows profiles. They cover cancellation, rejecting invalid input, avoiding duplicate credentials, clearing unused setup, rollback after a failed save, returning to the Inbox, encrypted restart, token renewal and account removal. A separate configuration check with no account, cookies or real grant reached the Google account selection redirect. Both token requests with intentionally invalid values required a client secret. That check does not establish successful live sign-in.

The 1.5.1 [Microsoft distribution](Microsoft.md) uses a registered public client for personal and organizational accounts. The export matched the eight supported delegated permissions. The validator accepted all eight combinations of optional features and rejected 22 invalid configurations. A fresh test profile exercised both mail-only sign-in and calendar opt-in. A missing calendar grant left the account unsaved. These tests used a real desktop app ID with simulated token and Graph responses.

In a separate check, Microsoft received the public client ID, an ephemeral localhost redirect, PKCE and `prompt=none` without cookies or an account. Personal and organizational endpoints returned the expected sign-in requirement. The common endpoint returned a redirect page with the original state, local callback and interaction requirement for both mail and mail plus calendar. These checks stop before consent or token exchange. Personal and external Microsoft 365 mailboxes still need live testing.

The separate publisher form self-test checks the layout and rejects a credentials document pasted into the public-ID input. It uses no real registration, browser session or provider API.

## Load measurements

The test writes 100,000 short synthetic MIME records with three-message conversations in batches of 500. The encrypted file was 86,712,320 bytes. In this recorded run insertion took 11.615 seconds and reopening took 24 ms. Query durations are medians of five samples on the development PC, rounded down to integer milliseconds. These observations are specific to this machine and workload.

| Local operation | Median | Slowest sample |
|---|---:|---:|
| Inbox, first 150 | <1 ms | <1 ms |
| Threaded inbox | <1 ms | 2 ms |
| Page at offset 99,850 | 2 ms | 7 ms |
| English and Arabic indexed search | 4 ms | 6 ms |
| Unified unread counts | 4 ms | 12 ms |

The database integrity check passed. This is a local database workload. Real mail may be larger, carry attachments and more labels, and take much longer to synchronize. The recorded working set is for the whole test process. No claims are made about idle RAM, real provider throughput or sustained production operation.

## Manual acceptance still required

Use controlled mailboxes and an isolated Windows profile. Verify provider registration and sign-in, send/reply to a test account including Bcc, reconcile flags and shared folders on a second client, revoke access, reconnect after sleep, and compare recurring invitations and cancellations in the provider UI. Verify physical DPI changes, keyboard-only navigation, screen readers, notifications, audio, print, Windows startup, installation and upgrade. Keep original data and verify backups before any destructive test.
