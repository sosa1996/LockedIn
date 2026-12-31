# Engineering log

Keep the verified test descriptions in the tests project as the source of truth. Test data lives in isolated temporary profiles. No actual account sign-in or external sending is authorized for tests.

## 2026-12-27 UTC

* 20:40–20:44. Read brief, reviewed official Outlook and API materials, prepared comparison checklist, security design and permission map. No attached screenshots found. Verified the .NET 10.0.405 Windows SDK ZIP with Microsoft's SHA-512 and extracted to a project-local tools folder.
* 20:45–20:55. Added WPF controls, bilingual model, original icon, encrypted SQLite3MC vault, FTS5 queries and durable outbound states. Sixteen initial tests passed using DPAPI CurrentUser.
* 20:55–21:03. Built the rail, ribbon, folders, list, account controls and search. Rendered isolated WPF windows in both directions. Fixed a dropdown ownership error and isolated the WPF test host from ordinary startup.
* 21:03–21:15. Implemented native-browser PKCE, Microsoft Graph, Gmail, TLS IMAP/POP3/SMTP, local MIME parsing and validation, inbox routing and sync scheduler. Verified the Microsoft and Google request paths against in-memory HTTP handlers only.
* 21:15–21:22. Added reading, composing, draft restore, inline and ordinary attachments, table formatting, signatures, templates, file handling, print and EML export. UI tests exercise offline queueing and undo.
* 21:22–21:24. Imported a synthetic Outlook MSG, EML and seven messages from the Apache Tika testPST.pst archive. Rechecked source SHA-256 after reading. Archive fixture is optional, under .tools and excluded from delivery.

## 2026-12-28 UTC

* Added calendar views, local recurrence and ICS, contacts and groups, task lists, reminders and My Day. Implemented optional primary-calendar endpoints and invitation responses with organizer checks and conditional updates. Simulated provider responses only.
* Added the settings sections, local account guides, tray and startup integration, backup, cache controls, and opt-in signed updates from a local folder. Protected the private publisher key with DPAPI and excluded it from the source.
* Exercised MailKit against TLS loopback servers. Found and fixed an SMTP Bcc header disclosure in the explicit formatting path. Tested malformed IMAP skipping, delayed UID reconciliation and retention on POP. Added large-file send paths and identity checks.
* Improved Graph and Gmail cursor recovery, secondary Gmail labels and conflict isolation for offline edits. Added pending-edit review and stale-review protection. Closed callback ambiguity and restricted file inputs before metadata access.
* Added UTF-8 CSV import and export in People, virtualized its list, and tested duplicate suppression, group membership, Arabic text and spreadsheet-sensitive data.
* Audited locked NuGet dependencies and runtime packs, copied upstream notices and embedded user guides. Built the Windows installer with an isolated verification path that does not change the user's installation.
* Recorded a 170-check pass with synthetic WPF data, local TLS servers, in-memory provider responses and 100,000 short messages. Adjusting the secondary label join brought median unread counts from 40 ms to 4 ms on this test. Detailed measurements and remaining live tests are in Tests.md.
* Release verification passed. The EXE self-test ran in 995 ms and isolated installer verification in 2,195 ms. The portable ZIP passed after extraction. A separate locked restore and rebuild from the source ZIP passed 168 checks without the external PST or load fixture. The final archive refresh updates the documents only.
* Preserved 1.0 as the reference implementation. In 1.1, kept the WPF controls, database schema and provider permissions intact. Added a Rust library for header, preview and message text cleanup and IMAP folder inventory. Checked the DLL digest and ABI at load time and retained C# fallback paths.
* Benchmarked both implementations, compared results across UTF-16 and large UID inventories, and tested fallback with missing and corrupt payloads. See Rust.md for the recorded results.
* In 1.2, added browser sign-in from a provider picker. Verified account discovery and storage through simulated Microsoft and Google endpoints and a real loopback redirect. Updated both setup guides. Live consent requires provider registrations.
* In 1.3, added email-first sign-in, provider selection for custom domains, a check for mismatched accounts and automatic return to the connected Inbox. The publisher setup tool validates desktop IDs before a build. Live consent and token renewal still require registered apps and controlled accounts.
* Version 1.3.1 adds guided, mail-only personal Gmail setup for eligible users when Google sign-in is unavailable. Confirmed both IMAP and SMTP login checks against local TLS servers. Microsoft personal accounts still require a registered Microsoft app.
* Version 1.4 moves registration behind advanced settings. Add account now leads with Microsoft and Google sign-in, then an optional address. Added private Google Personal mode, support for Microsoft personal-only registrations, validation of returned permissions and safer recovery after revocation. Tested real local browser callbacks with simulated provider responses. Public distribution still requires publisher registrations and live verification.

## 2026-12-29 UTC

* In 1.4.1, verified the Google desktop authorization redirect without a signed-in browser. The token endpoint required a client credential for exchange and refresh when tested with intentionally invalid code and token values. No real grant or mailbox was used.
* Added Windows-protected setup for one Google mailbox. Exercised denial, a failed database transaction, identity checks, credential transfer, refresh and disconnect in temporary profiles. No private credential is in the app package or source. Microsoft registration still requires access to an Entra directory.
* In 1.5, added a Microsoft-only build from a validated Entra application manifest. It uses the common authority for personal and organizational accounts and excludes local Google setup. Added checks for account reassignment, sign-in aliases, enterprise restrictions and missing mailboxes. The packaging test uses synthetic registration data. A real Microsoft registration and live acceptance tests are still required.
* In 1.5.1, registered the desktop client for personal and organizational accounts, validated its eight delegated Microsoft Graph scopes and checked the Microsoft return addresses without signing in. Users can opt into primary calendar sync when adding a Microsoft account. Live mailbox acceptance and publisher verification remain open.
* The 1.6.0 Google preview keeps the existing Microsoft registration. It adds a guided Google client link and optional primary calendar sync for both providers. Gmail and Calendar are enabled in the test project. Account chooser checks used no cookies or real grants. The Windows tests exercise adding and disconnecting a Gmail account alongside an existing Microsoft mailbox.

## 2026-12-30 UTC

* The 1.7.0 preview reuses the virtualized message list, retains the open message through unrelated refreshes and updates read status after displaying the selected item. Added motion-aware click feedback, a stable reading surface and a second selection action for cached matches across pages. Large read operations use a snapshot of IDs and one database transaction.
* Restricted automatic external pictures to authenticated mail from the Safe Senders list. Added per-message control, a privacy switch, a separate bounded transport and simulated cancellation and rendering tests. Moved provider configuration out of the ordinary account picker. The test Google registration remains local to the prepared Windows profile.
* Reduced attachment and Gmail response copies. Tuned application packaging and idle cache release. See the [performance record](Performance.md) for scope, observations and reproducible measurements. Live sign-in, mailbox synchronization, device-specific rendering and public Google approval require separate acceptance.

### 1.7.1 preview

* Fixed newsletter cells that lost images when a template set the text size to zero. The reader preserves supported backgrounds and removes generated borders from layout tables. Large off-screen photos use smaller previews and regain detail on scroll.
* Verified Gmail and Microsoft messages can show pictures without maintaining a list. Other eligible messages offer **Show content**. Settings can require a Safe Senders entry or turn off automatic loading. The reader checks each message independently.
* Added a bundled still WebP decoder and checked the native and fallback paths. The Rust build verifies a locked, local copy of the dependencies.
* Repeated names in Favorites now show the account. Rename and reset operate on the shortcut stored on this PC. Tests cover restart, nested folders, separate message counts and Arabic layout.
* Expanded the [Windows tests](Tests.md) to cover visible newsletter pixels, partial downloads, timed draft saves, signatures, file drop and privacy settings.

### 1.7.2 preview

* Kept **Show content** in the header after loading. Readers can hide and restore external content locally, switch supported dark-mode messages back to the original colors, or view the text.
* Made sender and recipient fields selectable. Double-click an address to select it and press Ctrl+C to copy it.
* Changed the two-second default to immediate marking once the active preview is available. The former profile format did not distinguish a chosen two-second wait from the default. Select two seconds again in Settings if preferred.
* Preserved deep table layouts, small icon columns, badge text, heading sizes, line spacing, link decoration and rounded artwork in the [native reader](reader-jobs.png). Link confirmation and resource limits still apply.
* Repeated the [Windows checks](Tests.md) and [idle measurements](Performance.md) with temporary profiles.

### 1.7.3 preview

* Placed one set of vector arrows beside the subject in the reading pane and pop-out. The two purple arrows reply, and the blue arrow forwards.
* Added a [contact card](contact-card.png) to sender and recipient fields. The card displays three recent messages, with more mail and attachment filters available in the same mailbox. Drag selection, double-click selection and copying still work.
* Restored link padding, corner radii, borders and table spacing in the [notification](notification.png) and [rewards newsletter](rewards.png) fixtures. Where eligible, old image references can use an HTTPS upgrade.
* Reduced background memory use and measured the cost of resuming a message. See [Windows memory measurements](Performance.md) for resident memory, private commit and test limitations.
