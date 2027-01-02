# LockedIn security and privacy review

The initial review covered internal Windows x64 build 1.7.4 on 31 December 2026 UTC.
The update review for public version 1.0.1 on 2 January 2027 covered release discovery, signature verification, staging, installation and the version transition.
These engineering checks do not establish absence of vulnerabilities, replace an independent assessment or certify production use.

## Network boundaries

| Operation | Destination and controls |
|---|---|
| Offline UI and message display | WPF rendering without a WebView. AngleSharp is used as a parser, with scripting off and no resource loader. Offline mode blocks picture requests. There are no sponsored entries, analytics SDKs, tracking identifiers added by the app, automatic link checks or forwarding of mail through a developer service. Legitimate newsletters stay in the mailbox. |
| Microsoft | System browser and token exchange at login.microsoftonline.com. Bearer requests restricted to HTTPS graph.microsoft.com/v1.0. Microsoft large-file sessions permit the returned HTTPS outlook.office.com API attachment session address without forwarding the Graph token. |
| Google | System browser at accounts.google.com. The hosted build exchanges and renews tokens through its fixed sign-in service at lockedin-mail-desktop.vercel.app. Personal registrations exchange directly with oauth2.googleapis.com. Data requests restricted to the Gmail API and its send upload on gmail.googleapis.com and primary calendar API on www.googleapis.com. |
| Other accounts | Configured IMAP, SMTP or POP3 hosts. MailKit uses TLS 1.2 or 1.3 with certificate and revocation checks. STARTTLS is mandatory when selected. Do not enter credentials for a server you cannot identify. |
| Explicit link opening | Eligible HTTPS destinations are shown for confirmation and open outside LockedIn. A link can still lead to a malicious, personalized or tracking site. An external site receives the normal browser request. |
| Updates | Official builds check the public sosa1996/LockedIn release on GitHub daily when online. The separate client sends no account identifiers, cookies or mail credentials. Users can disable checks or select a fixed local folder. |

The OAuth implementation follows [native app redirects and PKCE](https://www.rfc-editor.org/rfc/rfc8252). This avoids depending on the [MSAL telemetry configuration](https://learn.microsoft.com/en-us/entra/msal/dotnet/resources/telemetry-overview). A random port is bound exclusively to IPv4 loopback for sign-in. Microsoft’s localhost redirect also listens on IPv6 loopback when available. Each attempt uses new state and a new S256 challenge. The callback validates the path, authority and state, accepts exactly one code or error and closes competing connections. New accounts use the provider's mailbox profile. Microsoft also checks inbox access. Reconnecting requires a matching identity. The loopback browser response shows success only after saving, includes no mailbox information or tokens, and disables caching. A nonce-restricted script clears the query from the current history entry, then asks the browser to close a single-entry tab after success. Some browsers block scripts or leave the tab open. A typed login hint is sent to the chosen provider. The provider profile must match the address, Microsoft user principal name, or a Microsoft-reported SMTP alias. Alias validation does not grant send-as permissions. The app saves Microsoft's Graph user ID in the encrypted profile after Inbox verification and requires the same ID on reconnect. The publisher build contains public desktop client IDs and the sign-in hostname. See [publisher setup](Publisher.md). Separate provider setup uses Windows DPAPI inside the encrypted vault. The Google importer ignores endpoint instructions and accepts only installed-client data. Personal mode registrations stay with one mailbox and never become defaults for new sign-ins. Keep downloaded JSON files private. Removing an account does not remove separately saved app settings. HTTPS responses are size limited and do not automatically follow redirects or store cookies. Optional permissions are described in [Design.md](Design.md).

### Hosted Google sign-in

The Windows build uses a separate Google Desktop registration.
Its secret stays in sensitive production configuration on Vercel and is sent only to Google's token endpoint.
The desktop app sends an authorization code and PKCE verifier or a refresh token over HTTPS to the fixed service.
Every exchange includes an ES256 proof for Google's token endpoint.
The device keeps a different private key for each connection in its Windows protected credentials.
The service verifies the proof, validates the grant and sends an allowlisted form to Google.
It never receives the private key, browser password, messages or calendar events.
It handles codes and tokens in memory, sets no-store headers and does not log request bodies or pass through provider diagnostics.
Hosting infrastructure can process request metadata.
See the [privacy policy](https://lockedin-mail-desktop.vercel.app/privacy).

A hosted service that handles bearer tokens is a trusted part of the sign-in path.
Proof of possession for renewals does not prevent a compromised service from using a live access token.
Protect the production project, restrict deploy access, review every deployment and keep request bodies, response bodies and authentication headers out of monitoring tools.
Remove the account to delete its local credentials.
Revoke the app in your [Google connections](https://myaccount.google.com/connections) to withdraw access at Google.

### Legacy Google setup for one PC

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

## Local contact cards

A sender profile uses the From mailbox stored with the message. It never swaps in a Reply-To address. A mismatch warning stays on the profile. The card looks up saved details on this PC. The history query uses the selected account and exact case-insensitive sender address, returns summaries in small pages and excludes drafts, queued messages, spam, deleted mail and the current message. Opening a card does not fetch mail, change read state or add the address to Safe Senders. Opening a history item rechecks that it is still eligible. The separate reader then follows the ordinary read and picture preferences.

## Untrusted mail

The reader can fetch HTTPS pictures directly from third-party hosts. This is a privacy exception to ordinary provider traffic. The host receives the IP address, time and the image URL, which can contain a unique identifier. A large image can track opens just as a small one can. Disable automatic pictures under **Settings → Privacy → Data and privacy** to make every eligible load manual.

* Automatic loading is on by default for remote messages from Microsoft and Gmail. The reader requires a single From mailbox matching the cached sender and one matching DMARC pass in the first Authentication-Results field. Gmail must report mx.google.com. Microsoft must also report a composite authentication pass. A sender or reply-address mismatch, a recognized spam warning or conflicting results disable automatic loading. See [Microsoft filtering headers](https://learn.microsoft.com/en-us/defender-office-365/message-headers-eop-mdo) and [Google's authentication guidance](https://support.google.com/mail/answer/180707?hl=en). Header checks depend on the receiving service. They cannot establish that a person, domain or image is safe.
* Each message is assessed independently. No address is added to Safe Senders automatically. The optional **Limit automatic pictures to my Safe Senders list** setting requires a matching address or domain in addition to the verification checks. **Trust sender** asks before saving an address in that mode. Disabling automatic loading keeps eligible downloads manual.
* **Show content** loads eligible hidden resources once in the current view. Once images are visible it opens display options. Hiding and restoring pictures within that preview reuses the existing content. Hiding cannot undo a request already made. Offline and blocked views offer only local display options. **Try again** requests only failed resources, subject to the remaining budget. Blocked senders, offline mode, Junk, Deleted Items, Drafts and Outbox prevent external picture loads. An imported message or generic mail server cannot enable the automatic path. Local Favorites names and display hints never affect trust decisions.
* Some older newsletters declare large linked images with an HTTP address. If no supported source is available, an image directly inside an eligible HTTPS link may use an HTTPS upgrade. The declared width must be at least 64 and the height must be unspecified or at least 64. The original address must have no credentials and use the default port. All normal picture controls still apply. There is no fallback to plaintext HTTP. This rule excludes CSS, spacer images and link destinations.
* A separate image client sends no mailbox authorization, cookies, referrer or trace headers. It checks the public DNS address set before connecting to one of those addresses on port 443, retaining normal host-based TLS checks. At most two redirects are allowed and each must pass the same filters and stay on the original HTTPS host. The client bypasses proxy discovery. Networks requiring a proxy may block pictures. See [OWASP request filtering guidance](https://cheatsheetseries.owasp.org/cheatsheets/Server_Side_Request_Forgery_Prevention_Cheat_Sheet.html).
* A preview accepts up to 80 image placements and 32 distinct remote resources, including backgrounds. Identical URLs share a download. Each response body is limited to 2 MiB. The preview budgets 6 MiB of body data and 3.2 million decoded pixels. External images larger than 8 megapixels or 10,000 pixels on either axis are rejected. The reader checks raster signatures and dimensions for PNG, JPEG, GIF and still WebP. The Rust WebP decoder requires a single frame of at most 4 million pixels with dimensions matching the optional canvas. In managed fallback, WebP support depends on installed Windows codecs. Scripts and active image formats are excluded. The reader suppresses common beacon URLs, tiny or hidden image slots and empty background elements without a visible area. These checks cannot block every form of tracking.
* Leaving the preview cancels outstanding requests. Previously sent requests cannot be recalled. Compressed data for large in-view photos can remain in memory to restore full detail after scrolling. The image client keeps no on-disk picture cache.

Incoming HTML is rebuilt as native WPF text and formatting. The reader accepts a limited set of colors, spacing, gradients, image references and simple selectors. No CSS is passed to a browser. External stylesheets, scripts, frames, forms, SVG, audio and video are ignored. MIME Content-ID, matching Content-Location parts and supported base64 images can be displayed locally. Junk suppresses local graphics. The parser limits HTML to 2,000,000 characters, limits traversal to 18,000 nodes and stops beyond 64 levels of nesting. The bounds allow deeply nested email badges while still shortening excessively large previews. Native action buttons preserve the layout of eligible links and inline tables. The first 128 eligible links can use full controls. Additional links remain text. Both use the normal destination validation and confirmation dialog. A filtered destination cannot be opened by its visual label. The link policy rejects userinfo, raw IPs, loopback names, nonstandard ports, dangerous schemes and directional controls. The reader displays converted domain names in ASCII.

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

## Native code review for 1.7.1

The [Rust processing module](Rust.md) receives text, integer arrays and bounded WebP image data in memory. It has no application-level file access, network, credential handling or configuration. It returns status bytes, a text length or a validated image size and scaled pixel buffer. C# remains responsible for every HTML policy, provider call and database mutation. Review the caller's pinned buffers together with the Rust slice preconditions whenever the ABI changes. Before loading, the client checks the DLL against the hash embedded at build time. This protects against a mismatched payload within an otherwise trusted installation. Tests with missing and corrupt DLLs selected the managed fallback. The packaged self-test requires the Rust path to work.

The release toolchain was Rust 1.101.0 for x86_64-pc-windows-gnu. Cargo uses locked offline mode. The build checks the local package, the three reviewed versions of the WebP dependencies, their source manifests and source-file hashes. The connected build audit submits only those three public package names and versions to the [OSV batch API](https://google.github.io/osv.dev/post-v1-querybatch/). The optional compiler bootstrap pins SHA-256 for rustc, cargo, rust-std and rust-mingw from the [official distribution](https://static.rust-lang.org/dist/2026-12-24/channel-rust-stable.toml). Upstream notices for the standard library and GNU target ship with the application. The NuGet advisory scan does not cover the compiler or Rust standard library.

## Dependency and delivery review

The Windows build restores and verifies the ReadyToRun compiler and associated ASP.NET targeting runtime in addition to the two shipped runtime packs. These are build inputs. The program has no general-purpose web service. Setup decompresses a size-bounded payload into staging, verifies it against the embedded hashes, then performs the existing installation and rollback checks. Verify the signed update metadata or independently trusted checksums before running Setup.

The [component list and licenses](Notices/Components.txt), [package hashes and signature results](Package-verification.txt), project lock files and scripts/Audit.ps1 identify reviewed inputs. The NuGet application graph contained 8 direct and 4 transitive libraries. The scan reported no known advisories at review time. Signature verification covered 16 packages, including four build and runtime packs. The runtime and compiler versions were 10.0.16. Inventory included embedded native SQLite, SQLite3MC and third-party notices. Package provenance checks cannot establish source correctness or detect every flaw in native code. Recheck with [NuGet Audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) before redistribution and rebuild for supported runtime security fixes.

| Input | Role and remaining exposure |
|---|---|
| MailKit, MimeKit.Core | Untrusted protocol and MIME data. TLS, message size, envelope and encoding tests use controlled peers. |
| [image-webp](https://docs.rs/crate/image-webp/0.2.5), byteorder-lite, quick-error | Still WebP decoding in the bundled library. The bridge checks the frame size before decode and caps output at 1.6 million pixels. The [decoder memory setting](https://docs.rs/image-webp/0.2.5/image_webp/struct.WebPDecoder.html#method.set_memory_limit) does not cover all temporary allocations. The decoder runs in the mail process. |
| AngleSharp | Untrusted HTML parser. Resource loading excluded. Active content and link policies tested. |
| Ical.Net, NodaTime | Calendar parsing and time handling. DST and basic recurrence tested. Complex series need validation. |
| OpenMcdf, XstReader.Api | Local compound-file conversion and read-only PST traversal. Limited fixtures. Upstream licenses, including MPL 2.0 and MS-PL, are included. |
| Microsoft.Data.Sqlite.Core, SQLitePCLRaw.core, SQLite3MC bundle, provider and lib | Encrypted persistence, native interop and indexing. Reopen, marker, transaction, search and integrity checks passed. |
| .NET Core and Windows Desktop runtime packs | Self-contained application runtime. Windows supplies the installer framework, shell, controls, browser, printing and crypto APIs. |

The release manifest signature is distinct from executable signing.
These Windows binaries have no Authenticode publisher certificate.
The private publishing key stays outside the source and ZIPs.
Protect the originating account and obtain the initial application from a trusted source.

### Signed Windows updates

LockedIn requests only the public latest release from api.github.com for sosa1996/LockedIn.
GitHub receives ordinary network information such as IP address and request time.
The app ignores draft, prerelease, same and older versions.
For newer versions it reads a bounded prefix of the portable ZIP from github.com and accepts only HTTPS redirects to GitHub asset hosts.
The first entry is a small uncompressed manifest signed over the release version and the installer SHA-256 digest using RSA-PSS.
Its signature must match the embedded publisher key and its version must match the tag.
The new signature format prevents replay of signed preview builds from before the version reset.

The installer streams to a temporary file in **%LOCALAPPDATA%\LockedIn\Packages** with a 512 MiB limit.
The app checks its hash before staging and verifies the file again while holding it open for launch after a normal exit.
Setup checks the existing files and ownership marker before replacing a per-user installation.
The first upgrade accepts the original marker series through 1.7.4 and writes a new marker for the public version series.
Portable updates replace only the existing app in a writable local folder, without setting up shortcuts or editing the registry.
The updater does not change mail data or Windows Update settings.


**Open validation work** includes live provider policies and revocation, external security review, stress and fuzz testing for hostile formats, Windows 11 and physical multi-monitor validation, and interactive install/update/uninstall on a disposable user profile. See [Checklist.md](Checklist.md).
