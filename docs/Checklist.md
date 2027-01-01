# LockedIn development checklist

Started before implementation on 27 December 2026. Updated 30 December 2026 UTC. A checked entry records a specific test or review. Unchecked entries include implemented features that still need validation. See [test output](Test-results.txt), [comparison](Comparison.md) and [security review](Security.md).

## Baseline

- [x] Read the supplied brief and check for screenshot references. The initial brief included no screenshots. A later reader example guided the newsletter tests.
- [x] Review Microsoft's Windows feature comparison, layout guidance and keyboard references.
- [x] Record architecture, provider prerequisites and security boundaries in [Design.md](Design.md).

## 1. Desktop

- [x] Render original WPF desktop shell, icon, ribbon tabs, folders, favorites, account and unified views in isolated profiles.
- [x] Test empty first run, scrolling retention, Focused and Other, avatars, paging, bulk selection and collapse.
- [x] Exercise right, bottom and disabled reading panes in cozy, compact and roomy settings.
- [x] Render light English, dark Arabic RTL and narrow My Day views. Change language and theme from settings.
- [ ] Verify every shortcut and context menu, animations, splitter persistence, screen readers, system theme changes and accent contrast.
- [ ] Validate mixed-DPI, multi-monitor window restoration and Windows 11 with physical displays. Obtain reference screenshots if available.

## 2. Accounts

- [x] Test Microsoft, Yahoo and iCloud presets, minimum scope selections, OAuth loopback rejection and simulated Google token renewal.
- [x] Test Microsoft Graph MIME, moves, delta pagination, concurrent new arrivals and expired snapshot recovery in memory.
- [x] Test Gmail MIME, history, multiple labels, moves and expired inventory recovery in memory.
- [x] Exercise IMAP, POP3, SMTP and STARTTLS against local TLS peers, including an invalid certificate.
- [ ] Verify live Outlook.com, Hotmail, Live, Microsoft 365, Exchange Online, Gmail, Yahoo, iCloud and custom servers.
- [ ] Verify shared mailbox delegation, authorized alias delivery, automatic reconnect after long sleep, sync interval and revoked tokens.

## 3. Mail

- [x] Test MIME creation, aliases, reply and reply-all privacy, forwarding, HTML, files, receipt requests and SMTP envelope versus Bcc headers.
- [x] Test composition, tables, inline CID images, draft reopening, future delivery state, undo and offline queue behavior.
- [x] Exercise Graph large attachment and Gmail upload request formats, origin restrictions and unexpected offsets with mock services.
- [x] Exercise thread grouping, classification, safe and blocked senders, first-match rules, read, flag, unpin, snooze, move and bulk archive.
- [x] Test attachment safety, remote-image blocking, marked file replacement, EML byte retention, MSG fields and a seven-message PST import.
- [x] Check the delayed and immediate read timers with simulated window focus, local favorite renaming, composer templates and timed autosave.
- [ ] Verify physical drag and drop, printing, foreground handoff, category controls and nested folder creation on live providers.
- [ ] Verify live scheduled delivery, receipts, shared sending, automatic replies, remote provider drafts, duplicate Sent behavior and notifications. Full provider draft editing remains unsupported.
- [ ] Expand archive compatibility and malicious input testing. MSG and PST writing and OST are outside this release.

## 4. Offline data

- [x] Test DPAPI, encrypted restart and absence of plaintext test markers, parameterized bilingual FTS, suggestions, reminders and backup.
- [x] Test interrupted sends, reservation by account, offline edit coalescing, rollback, stale review rejection and independent pending changes.
- [x] Verify virtualization and page boundaries, 100,000 synthetic items, deep queries, indexed search, counts and database integrity.
- [ ] Measure large attachments, real account backfill, RAM and CPU over extended use, disk-full conditions and concurrent failure recovery.

## 5. Organizer

- [x] Render day, workweek, week and month views and save a local event. Test DST, basic recurrence, ICS invitation and response.
- [x] Simulate Microsoft and Google primary calendar pull, create, response, versioned edits, stale rejection and organizer cancellation.
- [x] Save contacts, expand groups, round-trip CSV with Arabic, import common provider headers and skip duplicates.
- [x] Create a task with My Day and test recurring task progression.
- [ ] Validate live calendars, Teams provisioning, invitations, notifications and time zone transitions in provider clients.
- [ ] Verify every autocomplete and task list command. Contacts and tasks currently stay local.

## 6. Settings

- [x] Open 18 settings pages, including accounts, vacation, signatures, appearance, notifications, language, keys, storage, startup, layout, compose, templates, rules, categories, junk, calendar, contacts and privacy.
- [x] Save a sorting rule, restore protected preferences, clear eligible cache without deleting unsent drafts.
- [x] Verify update default off, altered digest/version rejection and wrong-signer rejection.
- [ ] Test Windows startup, tray, system sounds, real staged upgrade, update rollback and interactive uninstall under an isolated OS account.

## 7. Security and performance

- [x] Review code paths, dependencies and notices. Run NuGet advisory query and archive signature verification.
- [x] Test passive content reconstruction, link rejection and retention of legitimate newsletters.
- [x] Observe zero instrumented managed socket or DNS attempts in synthetic offline WPF and MIME sessions.
- [ ] Independent review, whole-system traffic capture, hostile file stress testing, provider security review and long-running diagnostics.

## 8. Rust integration

- [x] Benchmark the existing C# implementation and compare complete MIME parsing and isolated text and inventory loops.
- [x] Migrate text cleanup, preview generation and IMAP inventory to an offline-built Rust library. Preserve the C# interface and SQLite schema.
- [x] Check native arguments, all UTF-16 code units, multilingual text, parallel calls and a 100,000-UID snapshot against the original algorithms.
- [x] Run Rust unit tests, the WPF suite in both modes, the standalone EXE with its bundled DLL, and missing and corrupt DLL fallback checks.
- [x] Verify lossless and lossy WebP, transparency, constrained resizing, visible WPF pixels, malformed input rejection and offline dependency checks.
- [ ] Measure wall-clock synchronization and resource use against large live IMAP accounts.

## 9. Browser sign-in

- [x] Add Microsoft and Google provider buttons, discover the authenticated mailbox, and keep manual account setup available.
- [x] Test English and Arabic layouts, real loopback callbacks with simulated provider responses, cancellation, declined access, missing profiles and duplicate accounts.
- [x] Test sign-in by email and Continue, mismatched identities, custom domain selection and returning to the correct Inbox.
- [x] Keep registration, secrets and app passwords out of the normal provider buttons. Exercise dedicated Google Personal mode and the Microsoft consumers authority in advanced settings.
- [x] Verify ordinary sign-in on a clean profile with synthetic publisher IDs. Confirm cancellation never creates an account.
- [x] Check incomplete grants, denial, token rotation, concurrent refresh, stale sessions and recovery after revocation.
- [x] Check opt-in personal Gmail app-password setup, fixed endpoints, input validation and both TLS mail logins with synthetic test data.
- [x] Test protected Google desktop setup, verification in the browser, rollback, renewal and local removal with synthetic credentials.
- [x] Simulate adding and removing Gmail without changing an existing Microsoft identity, token, calendar or default account.
- [x] Confirm the registered Google client reaches account selection for mail and all optional combinations without using a mailbox.
- [x] Validate a Microsoft Graph-format manifest and reject unsupported audiences, unsafe redirects and application permissions.
- [x] Check the registered public client, eight delegated scopes and local return addresses for personal and organizational sign-in without using an account.
- [x] Test automatic calendar access for new Microsoft and Google mailboxes, declined calendar consent and an existing global preference to sync mail only.
- [x] Simulate a Microsoft-only installation, Graph identity matching, SMTP aliases, work sign-in names and unavailable or restricted mailboxes.
- [ ] Confirm the publisher registration can be used by a personal account and by a Microsoft 365 account in another directory.
- [ ] Verify the complete live flow in both provider consoles with controlled test mailboxes.

## 10. Delivery

- [x] Build and exercise the standalone x64 host and installer isolation checks on Windows 10.
- [x] Document installation, account setup, security findings, comparison, tested behavior, licensing and gaps.
- [x] Verify the signed update manifest and all five SHA-256 entries, check both ZIPs and build from independently extracted source.
- [ ] Complete interactive acceptance tests before replacing a primary mail client.

## 11. Reading, selection and memory

- [x] Verify the three subject arrows and their unsent compositions, including Drafts and Outbox exclusions.
- [x] Check sender, To and Cc profiles, exact mailbox history, attachment filtering, paging across equal dates, stale items and release of closed cards.
- [x] Compare padded action links, outlines, spacer rows and large button radii in narrow and wide native previews.

- [x] Cover rapid preview changes, manual unread, inactive windows, updated inbox counts, single selection and multi-selection with off-screen WPF controls.
- [x] Exercise selection across cached pages and search results, including a message delivered after selecting all matches.
- [x] Check automatic and manual picture loads, authentication and sender mismatch, cancellation, deduplication and private-address filtering with simulated hosts.
- [x] Render zero-font newsletter cells, gradients, background artwork, local MIME images and alternate sources. Check actual output pixels and resize the reading pane.
- [x] Verify address selection and native copy data without changing the system clipboard. Keep mail shortcuts out of focused address fields.
- [x] Verify the active preview marks read while pictures are pending. Check migration of the two-second default and preservation of manual and custom settings.
- [x] Inspect deep job alert layouts, left-aligned headings, badge icons, corner clipping, action confirmations and original colors in dark mode.
- [x] Verify the one-message Show content action, partial retry, warning headers and saved privacy choices in English and Arabic.
- [x] Exercise duplicate Favorites, nested folders, renaming, cancellation, restart, reset and removal. Verify folder names, account selection and counts.
- [x] Test signature replacement, templates, file drop, timed autosave, closing with a pending edit and reopening the same draft.
- [ ] Compare large image-led newsletters on more devices and test hosts which require an enterprise proxy.
- [x] Compare inbox allocations and measure private working set, total working set and private commit in separate packaged test processes.
- [ ] Confirm smoothness on multiple physical displays and compare a long live synchronization session with the [isolated workload](Performance.md).
- [ ] Verify ordinary Google browser access with a production-approved client before any public Google distribution.
