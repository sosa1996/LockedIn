# Verification record

## Windows 1.0.2

The 606 Windows checks include a 100,000-message encrypted inbox and a migration from the 1.0.1 cache.
The tests compare message bytes after compression, exercise overlapping pages and switch folders while mail is loading.
Scrolling tests cover folders shorter than the window and an open message deep in a 2,100-message folder when new mail arrives.
Microsoft and Google use simulated responses and IMAP uses a local TLS server.

The update tests cover default settings, saved opt-outs, launch and resume throttling, manual checks and canceling a download in progress.
Both English and Arabic views use isolated profiles.
See the [timings and memory measurements](Performance.md).

## Windows 1.0.1

The Windows and Rust versions now match the public release number.
The update tests cover signed downloads, offline mode, cancellation, altered files, version comparisons and the English and Arabic settings pages.
The packaged application verifies its own update settings and publisher key without opening a mailbox.

An isolated rehearsal used the previous public installer, the refreshed 1.0.1 build and a test 1.0.2 with a disposable signing key.
The installer migrated the old numbering scheme, preserved an unrelated file and refused a downgrade.
The portable updater waited for the running process to exit, replaced the executable and passed its self-test.
The 1.0.1 test client verified and staged the next release from a simulated GitHub feed without connecting to GitHub.

## Previous internal Windows build 1.7.4

The Google service tests use synthetic requests, signed device proofs, simulated provider responses and test credentials.
The live [service check](../scripts/TestGoogleService.mjs) verified the client fingerprint and cache policy.
Google rejected the deliberately invalid authorization code and refresh token as expected.
This does not verify successful consent or renewal for a live mailbox.

The off-screen account picker tests cover default calendar permission, mail-only consent, disabled calendar sync and separate keys for different Google mailboxes.
The inbox and calendar screenshots use synthetic profiles.
Run the [hosted build checks](Publisher.md#build-and-verify) for this configuration.

## Earlier Windows build 1.7.3

The [plain-text test run](Test-results.txt) records 489 passing checks for the 1.7.3 combined preview on Windows x64, including the optional public PST fixture and the 100,000-item case. A check is an assertion and may cover only one part of a feature. The WPF tests use real controls rendered in off-screen windows. The automated suite uses temporary profiles and leaves personal accounts, production mail services, contacts, the Start menu and startup registration untouched.

Nine additional Rust unit tests passed, including still-image scaling and transparency. The C# fallback passed 481 checks with **--managed --ui --load**, including the archive and database workload. The native-only checks and six Rust WebP assertions are omitted in managed mode. Each of two isolated copies, one without the native library and one with an invalid placeholder, also passed the six core fallback checks. These suites overlap. See [Rust implementation, safety and benchmarks](Rust.md) for comparison methodology and [raw measurements](Benchmark.txt).

## Reproduce

Use the [build instructions](Guide.md#build-from-the-source-archive-or-git) on a Windows desktop with a working DPAPI user profile. Run **.\Build.ps1 -Audit -LoadTest**. The harness creates random test directories under the temporary directory and captures synthetic screenshots under artifacts/previews. The source archive excludes the external fixture. Without it, one check is explicitly skipped. Without -LoadTest, the database load check is omitted. The 100,000-UID IMAP equivalence check still runs.

Optional fixture for the PST reader is the [Apache Tika testPST.pst sample](https://github.com/apache/tika/blob/main/tika-parsers/tika-parsers-standard/tika-parsers-standard-modules/tika-parser-microsoft-module/src/test/resources/test-documents/testPST.pst). The importer test looks for .tools/Apache-test.pst with SHA-256 F2A6B1D2CAD00F574E3D1C1211C4B1C854D6526CAEA77213ADC3DA92B7813AE3. The run imported seven messages with zero skipped and verified the original digest afterward. No external fixture is needed to build the client.

The focused test switches below run in temporary profiles. Run them on the compiled **LockedIn.Tests.exe**. The overall checks overlap with the normal UI suite.

| Switch | Exercise |
|---|---|
| **--favorites** | Duplicate names across accounts, nested paths, modal Save, alias restart, reset and removal in English and Arabic |
| **--reader-controls --stress-cards** | Sender and recipient profiles, paging, attachment filters, one set of subject actions and a 60-card retention check |
| **--action-layout** | Inline buttons, borders, wrapped lines, spacers, gradients and HTTPS picture handling in synthetic notifications |
| **--reader-layout** | Selectable addresses, copy payloads, read timing, linked cards, theme changes and a narrow Arabic pop-out |
| **--newsletter** | Reader rendering, contrast and safe network behavior with injected images |
| **--reader-stress** | Real read-delay timer with simulated focus and 120 preview changes followed by a reachability check |
| **--managed --newsletter** | Picture negotiation when Rust is unavailable |
| **--profile-newsletter --extended-idle** | Five minutes unfocused, five minutes minimized and a check that the selected message returns |
| **--profile-newsletter --real-delay --focus-cycle** | A long mixed-format newsletter in the [standalone profiling host](Performance.md) |

## Evidence and boundaries

- The [contact card](contact-card.png) uses an exact sender address in the current mailbox. Tests include two recipients with the same display name, a quoted comma, a group, a different account, equal timestamps across pages, empty history, a file filter, a message moved to Junk after opening the card and a mismatched reply address. The [Arabic card](contact-card-ar.png) also checks text direction and bounds. Opening another message preserves the current inbox selection. Reply, Reply all, Forward and New mail are checked with unsent compositions. Twelve separate stress runs released all 60 monitored card trees per process. The test host isolates live keyboard input and simulates focus changes.
- The [project notification](notification.png) and [rewards newsletter](rewards.png) use synthetic mail. Tests exercise link surfaces, corner radii, padding, divider margins, table gaps, inline gradients, a narrow wrapped sentence, the transition to the recipient’s second row, and a legacy linked image with an eligible HTTPS upgrade. A 230-link fixture keeps full controls for the first 128 and accessible links for the remainder. Blocked destinations stay inert.

- The real Windows read timer runs with simulated window focus. Tests check delayed marking, focus loss during the wait, reactivation and immediate marking against the encrypted store. The inbox suite changes selection while messages are being parsed, checks manual unread and delayed marking, tests a pop-out's read action and verifies that changes update unread search results. It checks the WPF motion preference, body template, selection across pages, RTL rendering, preservation of the current preview and a later arrival excluded from a bulk update.
- The [synthetic job bulletin](reader-jobs.png) includes two fixed-width logos, three small badges, block-level links and outlined buttons. Checks compare the heading size, title offset, color changes, and the [narrow Arabic pop-out](reader-popout-ar.png). Both active buttons opened a confirmation and were cancelled. Copy tests intercept the native WPF data object before it reaches the clipboard. A pending picture response does not delay marking the displayed message as read. A separate 35-check run exercised this path with managed processing.
- Picture tests use injected responses for on-demand and automatic loading. They cover a Safe Senders match, provider checks, mismatched addresses, duplicate sources, rejected network ranges, redirects and cancellation. In a separate opt-in integration run, the production image transport loaded the project's own PNG from a pinned public source commit over HTTPS. Its bytes matched the embedded icon and the image decoder succeeded. No links from real messages were used. That network check is excluded from the automated release suite.

- [Newsletter screenshots](newsletter.png) and the [hidden state](newsletter-hidden.png) use generated content. Pixel assertions check inline pictures, gradients, contrast overlays, legacy backgrounds, zero-size text wrappers, table spacing and narrow reading panes. Tests cover local Content-ID, Content-Location, base64, WebP, lazy links and retry of a single failed image. A separate 50-check stress run made 300 simulated image requests for 60 verified messages and zero automatic requests for 60 flagged messages. All 60 monitored readers and 60 banner bitmaps became collectible after leaving their previews. This test forces collections to check ownership. The timed idle tests use ordinary application housekeeping.
- [Duplicate Favorites](favorites.png) stay distinct across accounts, child folders and the combined mailbox. [Renaming a shortcut](favorites-renamed.png) survives reopening the encrypted profile, leaves the folder name untouched and queues no provider writes. Tests also cover invalid names, cancel, alias collisions, reset, removal and RTL.
- The composer tests switch sender signatures, insert a bilingual template, supply a Windows file-drop data object, wait for the two-second autosave and close before the next save. They check the persisted draft, attachment removal and absence of a duplicate signature after reopening.
- The release verifier checks artifact digests, ZIP contents and signed installer metadata. Separate synthetic folders tested missing metadata, duplicate and missing entries, changed content and a bad checksum.
- MailKit communicated with controlled local TLS peers. An untrusted self-signed certificate was rejected before login. Positive tests pin that temporary certificate in the test harness alone. No OS trust settings were changed. SMTP tests inspect STARTTLS ordering, authentication, envelope recipients, Bcc removal and delivery notification options. IMAP tests cover flags, UID handling with and without UIDPLUS, invalid MIME and moves. POP exercises UIDL and retention.
- The sign-in tests select a provider or enter an address and press Continue in a WPF modal window. Unavailable providers are omitted. Typing an address for an unavailable service displays a short availability message. Normal sign-in doesn’t open registration or password forms. They verify the login hint, failure on a mismatched identity, custom domain selection and opening the connected Inbox. A local HTTP client stands in for the browser and returns a code over the temporary loopback socket. In-memory provider responses exercise the PKCE exchange, verified address, saved credentials, duplicate and error paths. The harness also checks cancellation, invalid callback parameters, idle preconnections, offline behavior, missing mail permissions, Google Personal mode isolation, Microsoft personal-only clients, persistence and reconnect identity mismatch. Token tests cover concurrent and stale refreshes, rotation, revocation, 401 invalidation and protection against automatically replaying a rejected send. Official sign-in, automatic browser tab closure, foreground activation and live grants remain manual checks.
- Microsoft and Google HTTP requests were processed by in-memory handlers. Tests cover selected OAuth, delta, history, inventory recovery, permissions failure, MIME send, large uploads, automatic replies and calendars. They do not demonstrate real consent, account compatibility, server acceptance, remote Bcc handling or end delivery.
- WPF tests cover the empty profile and synthetic messages, selection, folders, reading panes, densities, keyboard paths, Arabic direction, calendar modes, contacts, drafts, queued mail, undo, rules and settings pages. Page rendering does not verify every button or Windows integration.
- The personal Gmail flow was checked with local TLS mail servers that stand in for IMAP and SMTP. Tests verify the fixed server names and ports, the official Google link, grouped app passwords, rejection of incomplete passwords and unrelated domains, and cancellation without saving. No live Gmail account or app password was used. Tests for unconfigured providers are conditional on the build’s included IDs.
- Across four additional **--ui** builds with synthetic registrations, the Microsoft-only build passed 472 checks, the dual public configuration passed 461, the Google-only build passed 463, and the unregistered build passed 471. Provider responses were simulated. These configurations exercise different account-picker branches. The packaged preview is checked with **--verify-provider-set=both** and **--verify-google-mailbox**. The source ZIP omits both publisher registrations. Counts across configurations overlap.
- The separate **LockedIn.exe --self-test** starts a hidden WPF host with a temporary encrypted profile, checks the Rust text, IMAP and WebP paths, exercises embedded resources and reads the data after reopening. **LockedInSetup.exe --verify** exercises temporary installation, shortcuts, launching the embedded client, forced rollback, reinstallation, modified-marker refusal and removal with preservation of unrelated files. Both return zero for success. These paths bypass ordinary registration and live installation.

Tests for private Google setup use generated sample credentials and separate Windows profiles. They cover cancellation, rejecting invalid input, avoiding duplicate credentials, clearing unused setup, rollback after a failed save, returning to the Inbox, encrypted restart, token renewal and account removal. A separate configuration check with no account, cookies or real grant reached the Google account selection redirect. Both token requests with intentionally invalid values required a client secret. That check does not establish successful live sign-in.

In the combined preview, a synthetic Microsoft account stayed intact through a declined Google grant, rollback, successful setup and disconnection. Its default status, identity, saved refresh token and calendar preference were preserved. Google redirected all four combinations of mail, owned calendar events and automatic replies to account selection in separate tests without authentication. These checks do not exercise an actual user grant or live mail sync.

The 1.5.1 [Microsoft distribution](Microsoft.md) uses a registered public client for personal and organizational accounts. The export matched the eight supported delegated permissions. The validator accepted all eight combinations of optional features and rejected 22 invalid configurations. A fresh test profile exercised both mail-only sign-in and calendar opt-in. A missing calendar grant left the account unsaved. These tests used a real desktop app ID with simulated token and Graph responses.

In a separate check, Microsoft received the public client ID, an ephemeral localhost redirect, PKCE and `prompt=none` without cookies or an account. Personal and organizational endpoints returned the expected sign-in requirement. The common endpoint returned a redirect page with the original state, local callback and interaction requirement for both mail and mail plus calendar. These checks stop before consent or token exchange. The owner reported successful Microsoft sign-in on the earlier 1.5.1 release. Fresh live acceptance of the 1.7.3 package and external Microsoft 365 tenants is still pending.

The separate publisher form self-test checks the layout and rejects a credentials document pasted into the public-ID input. It uses no real registration, browser session or provider API.

## Load measurements

The test writes 100,000 short synthetic MIME records with three-message conversations in batches of 500. The encrypted file was 92,237,824 bytes. In this recorded run insertion took 13.770 seconds and reopening took 24 ms. Query durations are medians of five samples on the development PC, rounded down to integer milliseconds. These observations are specific to this machine and workload.

| Local operation | Median | Slowest sample |
|---|---:|---:|
| Inbox, first 150 | <1 ms | <1 ms |
| Four recent sender summaries | <1 ms | 1 ms |
| Threaded inbox | <1 ms | 2 ms |
| Page at offset 99,850 | 2 ms | 7 ms |
| English and Arabic indexed search | 4 ms | 6 ms |
| Unified unread counts | 4 ms | 12 ms |

The database integrity check passed. Selecting 100,000 messages including grouped matches took 90 ms. Marking the selection read took 331 ms. Half of the messages were already read. The test process peaked at 249,409,536 bytes of total working set by the load sample. Other tests ran in parallel. Separate [memory measurements](Performance.md) cover browsing, attachments, pictures and a long newsletter. Larger messages, labels and network sync can change these results.

## Manual acceptance still required

Use controlled mailboxes and an isolated Windows profile. Verify provider registration and sign-in, send/reply to a test account including Bcc, reconcile flags and shared folders on a second client, revoke access, reconnect after sleep, and compare recurring invitations and cancellations in the provider UI. Verify physical DPI changes, keyboard-only navigation, screen readers, notifications, audio, print, Windows startup, installation and upgrade. Keep original data and verify backups before any destructive test.
