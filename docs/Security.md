# LockedIn security and privacy review

Reviewed for the Windows x64 1.5.1 preview, 29 December 2026 UTC. Scope covered the application source, installer, build dependencies and controlled tests. This is an engineering review. It does not establish absence of vulnerabilities, replace an independent assessment or certify production use.

## Network boundaries

| Operation | Destination and controls |
|---|---|
| Offline UI and message display | WPF rendering without a WebView. AngleSharp is used as a parser, with scripting off and no resource loader. No message-controlled network requests. No sponsored entries, remote ads, analytics SDK, tracking identifiers, automatic link checks or developer relay. Legitimate newsletters stay in the mailbox. |
| Microsoft | System browser and token exchange at login.microsoftonline.com. Bearer requests restricted to HTTPS graph.microsoft.com/v1.0. Microsoft large-file sessions permit the returned HTTPS outlook.office.com API attachment session address without forwarding the Graph token. |
| Google | System browser at accounts.google.com, tokens at oauth2.googleapis.com. Data requests restricted to the Gmail API and its send upload on gmail.googleapis.com and primary calendar API on www.googleapis.com. |
| Other accounts | Configured IMAP, SMTP or POP3 hosts. MailKit uses TLS 1.2 or 1.3 with certificate and revocation checks. STARTTLS is mandatory when selected. Do not enter credentials for a server you cannot identify. |
| Explicit link opening | Eligible HTTPS destinations are shown for confirmation and open outside LockedIn. A link can still lead to a malicious, personalized or tracking site. An external site receives the normal browser request. |
| Updates | Opt-in checks of a selected local fixed-drive directory. No update server calls. NuGet restore and advisory checks occur at build time. |

The OAuth implementation follows [native app redirects and PKCE](https://www.rfc-editor.org/rfc/rfc8252) using direct token exchanges. This avoids depending on the [MSAL telemetry configuration](https://learn.microsoft.com/en-us/entra/msal/dotnet/resources/telemetry-overview). A random port is bound exclusively to IPv4 loopback for sign-in. Microsoft’s localhost redirect also listens on IPv6 loopback when available. Each attempt uses new state and a new S256 challenge. The callback validates the path, authority and state, accepts exactly one code or error and closes competing connections. New accounts use the provider's mailbox profile. Microsoft also checks inbox access. Reconnecting requires a matching identity. The loopback browser response shows success only after saving, includes no mailbox information or tokens, and disables caching. A nonce-restricted script clears the query from the current history entry, then asks the browser to close a single-entry tab after success. Some browsers block scripts or leave the tab open. A typed login hint is sent to the chosen provider. The provider profile must match the address, Microsoft user principal name, or a Microsoft-reported SMTP alias. Alias validation does not grant send-as permissions. The app saves Microsoft's Graph user ID in the encrypted profile after Inbox verification and requires the same ID on reconnect. The publisher build can contain public desktop client IDs only. See [publisher setup](Publisher.md). Separate provider setup uses Windows DPAPI inside the encrypted vault. The Google importer ignores endpoint instructions and accepts only installed-client data. Personal mode registrations stay with one mailbox and never become defaults for new sign-ins. Keep downloaded JSON files private. Removing an account does not remove separately saved app settings. HTTPS responses are size limited and do not automatically follow redirects or store cookies. Optional permissions are described in [Design.md](Design.md).

### Google setup for one PC

For a Google desktop client that requires an app credential, the publisher can prepare one Windows profile with `--setup-google`. This separate window runs without the mail service. It accepts masked input and checks the local folder, client ID and credential format. It stores one DPAPI CurrentUser value inside the encrypted database. There is no credential file to package. A normal sign-in uses this value only in a TLS form post to `https://oauth2.googleapis.com/token`. The HTTP handler disables redirects. The browser URL, account data, cloud APIs, build inputs and updates never receive the app credential.

A declined or failed sign-in leaves the original preparation available for retry. Users can discard it in Settings → Accounts. Saving the verified account and removing the prepared value are one database transaction. Subsequent sign-in and token renewal are limited to the same account. Removing the mailbox deletes the encrypted record and the session cache entry. A direct connection through the owner form in Settings skips preparation and saves only after verification.

Database deletion does not revoke the cloud registration, control external backups, or guarantee forensic erasure from hardware. Access to a compromised Windows user session can defeat user-level storage protection. The client must handle plaintext transiently in memory. Managed strings cannot be reliably erased. Avoid placing credentials on a clipboard that syncs between devices.

LockedIn checks returned scopes when supplied and requires a refresh token for new browser connections. Errors use local messages without provider descriptions. Renewal is serialized per account, and a reconnected session supersedes in-flight refreshes. A rejected bearer is invalidated without replaying a write. A rejected refresh grant pauses automatic retries for that mailbox during the session. The app never opens a login window from a background refresh.

The separately selected personal Gmail connection under Advanced provider settings uses an [app password](https://support.google.com/mail/answer/185833). This is a reusable credential. Use one generated for LockedIn, keep it out of chat and revoke it at Google when retiring the connection. The form checks the personal Gmail domain, accepts a 16-character code, clears the masked input after the attempt and uses only [Google’s secure mail endpoints](https://developers.google.com/workspace/gmail/imap/imap-smtp). MailKit verifies both services before the app stores the credential via DPAPI. As with other password-based transports, transient managed strings cannot be reliably wiped.

The app cannot control provider logging, browser history, OS diagnostics, DNS, certificate revocation checks, configured system proxies, folder synchronization utilities, printer queues or Windows notifications. Managed DNS and socket event probes recorded zero attempts during the isolated MIME and offline UI tests. These probes are limited to the test process's instrumented .NET APIs. There was no full OS packet capture or real-account session.

## Sensitive data

- A random 32-byte database secret is wrapped with Windows [DPAPI CurrentUser](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection). Credentials are protected separately inside the database. Account settings, attachments, draft payloads, contacts, calendars, tasks, search index, pending changes and cursors are in that database.
- The repository opens a non-pooled SQLite3 Multiple Ciphers connection and checks the expected [ChaCha20 cipher](https://utelle.github.io/SQLite3MultipleCiphers/docs/ciphers/cipher_chacha20/). Temporary SQLite storage is in memory. Queries bind parameters. Pending delivery reservations and offline changes use transactions. A lost profile key is an error. No automatic destructive reset.
- In-memory credentials, OS paging, crash dumps, compromised Windows profiles, malware running as the same user, backups, screen capture and clipboard data remain risks. Protect the Windows login and disk. DPAPI is not portable across arbitrary machines. Settings backup uses the same Windows protection and excludes mailbox contents and credentials.
- Explicit exports and attachments are ordinary files. Use a trusted, private directory outside synced folders. Cache clearing and uninstall do not securely erase old media. Uninstall preserves the profile. Account removal discards downloaded copies, including POP copies. Revoke grants or app passwords with the provider separately if necessary.

## Untrusted mail

Incoming HTML is rebuilt from an allowlist as native text and formatting. Scripts, frames, forms, style sheets, SVG and remote media are dropped. Embedded CID raster images have compressed size and dimension limits. Huge or deeply nested content is bounded or shortened. The link policy rejects userinfo, raw IPs, loopback names, nonstandard ports, dangerous schemes and directional controls. Domain names are shown in ASCII when converted. A sender's display name, a safe-sender entry or an HTTPS address does not prove identity.

Attachment names, reserved devices, direction controls, risky suffixes, executable signatures and local paths are checked. Exports use a marked staging file and verify Windows Zone.Identifier before writing file contents. Network destinations, alternate streams and redirected directories are rejected. Save to local NTFS. No attachment is automatically executed. These are filters, not a malware scanner. Archives and office documents can hide harmful payloads. No quarantine sandbox, offer of server-side malware scanning, or end-to-end encryption. The complete exported EML and original-source view can contain unsafe material omitted from the reading view. Do not open them in an unsafe viewer.

Import parsers run in-process. Only use MSG and PST from trusted sources. Resource limits reduce risk but cannot prevent every native codec defect, memory spike, filesystem race or parser bug. The older XstReader dependency and highly nested archive formats merit further independent review.

## Findings resolved in development

| Finding | Change and evidence |
|---|---|
| Private recipients could appear in SMTP content with explicit MIME formatting | Hide Bcc and Resent-Bcc headers on SMTP submission. The loopback SMTP test inspects envelope recipients and transmitted bytes. |
| An interrupted send could be duplicated | Claim the queue row for the correct sender before reading it. Post-submission uncertainty and interrupted claims require manual review. Check Sent before retrying. |
| Untrusted navigation or provider continuation | Rebuild native content. Enforce provider API origins before attaching bearer tokens. Reject foreign attachment-session destinations and unexpected offsets. |
| A stale server snapshot could overwrite edits | Keep pending changes through rescan. Preserve original Gmail source labels. Skip dependent operations after failure and check the review snapshot before stopping retries. |
| Dangerous file names or a failed security mark | Reject unsafe names and paths. Stage and verify the download mark before replacement. Enforce EML and CSV export extensions. |
| Callback ambiguity | Limit header sizes and time, validate the single Host header within the header section, reject duplicate codes and verify state. |
| Update tampering | Check RSA-PSS/SHA-256 manifest signature with the embedded public key, reject old versions, verify the installer digest during staging and immediately before launch. |

## Native code review for 1.1

The [Rust processing module](Rust.md) receives text and integer arrays in memory. It has no application-level file access, network, credential handling or configuration. It returns status bytes or a text length. C# remains responsible for every HTML policy, provider call and database mutation. Review the caller's pinned buffers together with the Rust slice preconditions whenever the ABI changes. Before loading, the client checks the DLL against the hash embedded at build time. This protects against a mismatched payload within an otherwise trusted installation. Tests with missing and corrupt DLLs selected the managed fallback. The packaged self-test requires the Rust path to work.

The release toolchain was Rust 1.101.0 for x86_64-pc-windows-gnu. The build checks that Cargo resolves exactly one local package with zero dependencies, and uses locked offline mode. The optional compiler bootstrap pins SHA-256 for rustc, cargo, rust-std and rust-mingw from the [official distribution](https://static.rust-lang.org/dist/2026-12-24/channel-rust-stable.toml). Upstream notices for the standard library and GNU target ship with the application. The NuGet advisory scan does not cover the compiler or Rust standard library.

## Dependency and delivery review

The [component list and licenses](Notices/Components.txt), [package hashes and signature results](Package-verification.txt), project lock files and scripts/Audit.ps1 identify reviewed inputs. The NuGet application graph contained 8 direct and 4 transitive libraries. The scan reported no known advisories at review time. Signature verification also included two self-contained runtime packs. Inventory included embedded native SQLite, SQLite3MC and third-party notices. Package provenance checks cannot establish source correctness or detect every flaw in native code. Recheck with [NuGet Audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) before redistribution and rebuild for supported runtime security fixes.

| Input | Role and remaining exposure |
|---|---|
| MailKit, MimeKit.Core | Untrusted protocol and MIME data. TLS, message size, envelope and encoding tests use controlled peers. |
| AngleSharp | Untrusted HTML parser. Resource loading excluded. Active content and link policies tested. |
| Ical.Net, NodaTime | Calendar parsing and time handling. DST and basic recurrence tested. Complex series need validation. |
| OpenMcdf, XstReader.Api | Local compound-file conversion and read-only PST traversal. Limited fixtures. Upstream licenses, including MPL 2.0 and MS-PL, are included. |
| Microsoft.Data.Sqlite.Core, SQLitePCLRaw.core, SQLite3MC bundle, provider and lib | Encrypted persistence, native interop and indexing. Reopen, marker, transaction, search and integrity checks passed. |
| .NET Core and Windows Desktop runtime packs | Self-contained application runtime. Windows supplies the installer framework, shell, controls, browser, printing and crypto APIs. |

The release manifest signature is distinct from executable signing. These Windows binaries have no Authenticode publisher certificate. The private publishing key stays outside the source and ZIPs. Protect the originating account and obtain the initial application from a trusted source. A digest distributed alongside an attacker-modified executable would provide no authenticity. Setup uses per-user paths and HKCU, checks ownership markers, and preserves unrelated files. No change to Outlook, hosts, system DLLs, Windows Update or other apps' update settings is part of the installer.

**Open validation work** includes live provider policies and revocation, external security review, stress and fuzz testing for hostile formats, Windows 11 and physical multi-monitor validation, and interactive install/update/uninstall on a disposable user profile. See [Checklist.md](Checklist.md).
