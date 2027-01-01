# LockedIn and New Outlook for Windows

**1.7.3 preview · December 2026.** This table uses the [Microsoft feature comparison](https://support.microsoft.com/en-us/outlook/getstarted/feature-comparison-between-new-outlook-and-classic-outlook) and [Windows orientation](https://support.microsoft.com/en-us/outlook/getstarted/getting-started-with-the-new-outlook-for-windows) as references. The Windows controls, branding and icon were created independently. Visual similarity is an approximation. See [Tests](Tests.md) for the precise scope of each result.

Version 1.1 preserves the C# WPF interface and profile format. It moves text normalization, message previews and IMAP inventory comparison to a [Rust library with a C# fallback](Rust.md).

## Mail and desktop

| Outlook workflow | LockedIn implementation | Limits and differences |
|---|---|---|
| Navigation and ribbon | App rail, folders, Favorites with local names and account labels, search, Home, View, Help, message menus, collapsible panels, My Day | Simplified commands. Narrow widths move actions into menus or stack panes. No Microsoft app launcher or add-in store. |
| Reading and appearance | Splitters, right/bottom/hidden pane, colored initials, three densities, light/dark/system, accents, selectable address fields, immediate or delayed read status, keyboard controls, saved layout | A subset of Outlook shortcuts. Per-monitor DPI declared. Mixed-DPI and multiple physical displays still require testing. |
| Language | English and Arabic UI with RTL, regional and clock preferences | Provider text, message content, names of custom folders, some technical labels and licenses retain their own language. Native Arabic review pending. |
| Contact cards | [Open a profile](contact-card.png) from the sender, To or Cc. Browse recent messages, filter messages with files and open a separate reader. | Exact sender address in the selected mailbox’s local cache. No online directory, presence or calling. The list excludes the open message, drafts, queued mail, spam and trash. |
| Inbox and search | Unified and per-account views, Focused/Other, conversation groups, unread and attachment filters, sender suggestions, local bilingual full-text index | Classification uses provider hints, lists and rules. No cloud model. Thread grouping uses provider IDs and local headers. Search covers cached items. The header checkbox selects loaded rows. A second action includes every matching cached message, including grouped mail. |
| Organize messages | Read, flag, move, archive, junk, trash, pin, snooze, categories, reminder, favorites, nested folders, bulk and drag actions | Server changes depend on protocol and rights. Pin, snooze, categories, focus preferences, favorite folders and follow-up timers are local. Rules evaluate new downloads in order, stopping at the first match. No server rules editor or permanent purge command. |
| Compose | New, reply, reply all, forward, aliases, Cc/Bcc, signatures, templates, rich text, tables, inline images, attachments, drafts and send queue | HTML is a safe formatting subset. Drafts, scheduling and undo are local. No cloud draft synchronization, recall, simultaneous editing or S/MIME. Receipt requests depend on the service and recipient. |
| Files and source | Drag attachments, view text and supported images, save allowed files, print, headers, original source, EML export | Verified Microsoft and Gmail messages can show pictures and backgrounds automatically. Show content stays available on formatted mail for one-time loading, local color changes, hiding pictures or reading text. The reader supports PNG, JPEG, GIF, still WebP and a subset of email layout and CSS. No Office or PDF preview engine. 25 MiB combined outgoing attachments, 48 MiB incoming MIME ceiling. Provider limits may be lower. |
| Migration | Read EML, convert compatible MSG and import mail from compatible PST files locally | No Outlook automation. Conversion can lose RTF, embedded objects, MAPI properties, signatures, flags and custom fields. No encrypted archives, OST, PST writing or general MSG export. Keep originals. |
| Notifications | Windows notification area, alerts, sound, reminders, optional Windows startup and minimize to tray | Requires the process to run. No push service. OS notification policies apply. |
| Advertising | No ad slot, sponsored inbox insertion or telemetry SDK | Promotional messages delivered by the mailbox remain normal email. Opening externally hosted pictures may tell the host when you read mail. |

## Account capabilities

The owner confirmed Microsoft sign-in on 1.5.1. Release checks on this preview used simulated provider responses. Live provider behavior still needs validation. The [setup guide](Account-setup.txt) and [design record](Design.md) describe permissions and references. Automatic configuration covers selected common domains. Custom and organizational domains can require manual provider selection.

| Account | Implemented path | Conditions |
|---|---|---|
| Outlook.com, Hotmail, Live, Microsoft 365 and Exchange Online | Microsoft Graph delegated OAuth, folder discovery, incremental delta, MIME, send, shared mail | One publisher registration covers personal and organizational accounts. Administrators can restrict consent. Delegated shared mail needs existing access and send rights. No on-premises Exchange, EWS, sovereign cloud discovery or shared calendars. |
| Gmail and Google Workspace | Gmail OAuth, history sync, paged inventory, multiple labels, send and media upload | The Windows release includes browser sign-in. Google may limit access to unverified apps. Owner-only Google Personal mode is available in advanced settings. Eligible personal Gmail accounts can use mail-only IMAP and SMTP with a Google app password. One local primary folder plus secondary labels on the API path. Some special-label workflows differ from Gmail. |
| Yahoo and iCloud | IMAP and SMTP presets | Use an app password where required. No proprietary calendar or contact endpoint. |
| Other IMAP and SMTP | Server settings, TLS or required STARTTLS, UIDs, flags, moves, append to Sent when possible | Folder conventions and server capabilities vary. A move without a new UID can retain a local copy until exact bytes match. Server-side auto-filing can produce duplicate sent copies. |
| POP3 and SMTP | TLS retrieval using UIDL, SMTP submission | Leaves mail on server. Folders and flags stay local. No synchronization of remote deletions. |

Failed offline edits remain queued. A rejected operation holds dependent work. Review pending changes in the bell menu. A failed large Graph submission can leave a provider draft. Check Drafts and Sent Items before retrying. [Graph attachment sessions](https://learn.microsoft.com/en-us/graph/outlook-large-attachments) and [Gmail media uploads](https://developers.google.com/workspace/gmail/api/guides/uploads) were exercised with simulated HTTP.

## Calendar, People and Tasks

- **Calendar** has day, workweek, week and month views, multiple local calendars, events, reminders, time zones, basic recurrence, invitations and ICS import/export. Complex exceptions, arbitrary recurrence sets, bulk ICS import, resource scheduling and full series management are outside this version.
- **Remote calendars** sync the primary Microsoft or Google calendar by default when permission is granted. The calendar window starts 90 days in the past and ends 365 days ahead. Creation, responses, organizer edits of supported fields and cancellation require connectivity. A provider occurrence can be edited individually. Guests and full meeting body are preserved during supported edits. Teams creation depends on [calendar capabilities and permissions](https://learn.microsoft.com/en-us/graph/outlook-calendar-online-meetings). No Teams chat or calling client.
- **People** includes local contacts, lists, address suggestions and CSV exchange. Use UTF-8 comma-separated files with a header and primary email. Import reads common English Outlook or Google headings and selected Arabic equivalents. Extra phones, addresses and photos are skipped. LockedIn list membership uses an additional column. Maximum 25,000 rows and 10 MiB per import. Review skipped counts. No cloud directory sync.
- **Tasks** supports local lists, due dates, recurrence, completion and My Day. Microsoft To Do and Google Tasks are separate services and do not sync here.
- **Automatic replies** are implemented for supported Microsoft and Google accounts with additional permissions. No local autoresponder sends messages behind the user's back.
- **Updates** use a user-selected local directory of signed releases. Checks default to off. No online release feed or service.

## Before daily use

Use a secondary mailbox for provider validation. Confirm sending and delivery, background reconnection, folder and alias behavior, access revocation, recovery, calendars and account removal. Keep a trusted copy of each original archive. The [remaining verification checklist](Checklist.md) is part of the delivery.
