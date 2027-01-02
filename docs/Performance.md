# Inbox performance on Windows x64

## Windows 1.0.2

Five runs used the same ReadyToRun build settings, an offscreen window and 1,800 generated messages on one PC.
The benchmark waits for each operation to complete through WPF events.
Earlier polling measurements included Windows timer delays and are kept separately below.

| Median time | 1.0.1 | 1.0.2 |
| --- | ---: | ---: |
| Open the window, switch to the inbox and read the first message | 583.54 ms | 557.97 ms |
| Open an individual message | 9.55 ms | 9.47 ms |

In a separate encrypted cache with 100,000 messages, fetching 150 conversations after the last visible row took a median 0.84 ms.
Skipping 33,000 conversations to fetch the same page took 72.92 ms.
These are database query times, separate from painting the window and downloading mail.

After a focus cycle, the private working set was 46.9 MiB while idle with the window active and 2.0 MiB after focus moved away.
The corresponding private commit figures were 90.2 and 90.0 MiB.
Windows can bring those pages back as soon as they are needed.

The app uses WPF and the Windows shell for tray commands.
Setup uses [Windows compression](https://learn.microsoft.com/en-us/windows/win32/api/wofapi/nf-wofapi-wofsetfiledatalocation) on the staged executable where supported.
On the test PC, the installed program files used 62.8 MB on disk, down from 177.7 MB with 1.0.1.
An upgrade of an existing portable copy used 62.7 MB after file replacement.
These numbers exclude mailbox data.
Unsupported volumes keep the ordinary executable.
Extracting the portable ZIP directly also gives you an ordinary executable of about 154 MB.

## Earlier internal build 1.7.3

## What the figures mean

The target is 20–60 MiB of **private working set** while idle. Windows also reports a larger total working set that includes shared and file-backed pages. Private commit includes memory that may be nonresident. Measurements use the Windows process counters in [ProfileInbox.cs](../tests/ProfileInbox.cs). A MiB is 1,048,576 bytes. These observations describe one PC. The app has no hard memory cap. Measuring Outlook alongside equivalent accounts and activity would require a separate test.

The standalone test process loads the real C# WPF window, the verified Rust library, and a temporary encrypted profile with 1,800 synthetic messages. It exercises scrolling, switching folders, refreshing the list and changing selection rapidly. Wall-clock runs use the normal housekeeping timer and Windows animation preference. A test switch keeps the window off-screen and prevents real sign-in, tray integration and provider traffic. The measured process includes the test harness.

## Idle observations

The median focused private working set was **47.6 MiB** across 12 fresh Windows processes. The range was 44.9–51.8 MiB. After 34 seconds out of focus, the median was **2.4 MiB**. Private commit was still **90.2 MiB**. The tests show a smaller amount of physical memory assigned to the process while it is inactive. They do not show a 100-fold reduction in memory demand.

| State | Private working set (MiB) | Total working set (MiB) | Private commit (MiB) | Estimated live managed memory (MiB) |
|---|---:|---:|---:|---:|
| Focused, 40 s | 47.6 | 145.5 | 90.4 | 7.1 |
| Unfocused, 14 s | 1.1 | 2.7 | 90.3 | 7.1 |
| Unfocused, 34 s | 2.4 | 6.2 | 90.2 | 7.1 |
| Minimized, 10 s | 14.5 | 42.4 | 89.7 | 7.0 |

The standalone harness uses an off-screen WPF window. It simulates whether the user is reading, runs the production housekeeping timer and then minimizes and restores the actual window. It leaves the reader focused for about 40 quiet seconds and unfocused for 34 seconds. The final sample comes 10 seconds after minimizing. Minimizing shortly after a background cleanup touches pages again. The rate limit prevents another immediate trim.

After a quiet interval the app can return unused SQLite and heap memory, compact temporary managed buffers and shrink large remote images in a minimized reader. It also asks Windows to [release resident pages](https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-emptyworkingset) once per background period, at most once a minute. A smaller [working set](https://learn.microsoft.com/en-us/windows/win32/memory/working-set) can coexist with a similar private commit. Accessing those pages can bring them back and cost time, especially under memory pressure.

### Workloads and return to the inbox

All four cases exercise 1,800 cached messages. The **inbox** case adds an 8 MiB synthetic Gmail MIME message, verifies its bytes and opens it three times. The **pictures** case also opens six PNGs. The **newsletter** case adds seven PNGs and seven WebP images, reuses one as a background and scrolls to the end and back. The source images are 960 × 540 pixels.

The median time to create the window and display the first preview was **634 ms** (575–670 ms), excluding process launch, test data setup, sign-in and remote sync. On restore, the first WPF dispatcher cycle completed in **11.0 ms** at the median (3.91–14.64 ms). A visible full-detail image was available after **19.85 ms** at the median across the six image runs (11.23–31.67 ms). These are dispatcher and image-source measurements. On-screen paint time was not measured. Selection, message height and scroll position survived, with no network access.

### Individual measurements

The five columns from Activity through Minimized are private working set in MiB. Activity is a point sample after the workload. It can miss a peak. Total and commit are also in MiB. The last column measures the first dispatcher cycle on restore.

| Run | Open ms | Activity | Focused 40 s | Away 14 s | Away 34 s | Minimized 10 s | Total focused | Total away 34 s | Commit away 34 s | Resume ms |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| idle-1 | 606 | 108.1 | 51.8 | 1.0 | 2.4 | 12.3 | 148.3 | 6.1 | 94.4 | 4.63 |
| inbox-1 | 670 | 191.7 | 45.3 | 1.1 | 2.5 | 12.6 | 141.7 | 6.5 | 87.5 | 10.93 |
| pictures-1 | 632 | 166.8 | 47.2 | 1.1 | 2.6 | 16.9 | 145.1 | 6.5 | 90.0 | 11.19 |
| newsletter-1 | 666 | 134.5 | 48.4 | 2.0 | 2.4 | 17.5 | 147.7 | 6.2 | 90.1 | 3.91 |
| idle-2 | 590 | 108.3 | 47.9 | 1.1 | 2.4 | 12.9 | 142.8 | 6.3 | 90.2 | 12.81 |
| inbox-2 | 637 | 190.5 | 44.9 | 1.1 | 2.5 | 12.8 | 141.3 | 6.5 | 87.6 | 12.57 |
| pictures-2 | 653 | 165.9 | 47.0 | 1.2 | 2.5 | 16.8 | 144.9 | 6.5 | 88.6 | 14.64 |
| newsletter-2 | 655 | 165.9 | 48.5 | 0.6 | 2.0 | 17.0 | 147.8 | 5.7 | 90.3 | 4.87 |
| idle-3 | 575 | 108.4 | 51.7 | 0.6 | 2.0 | 12.3 | 146.6 | 5.8 | 93.3 | 11.07 |
| inbox-3 | 596 | 181.4 | 47.3 | 0.6 | 2.1 | 11.8 | 144.7 | 5.8 | 90.9 | 4.25 |
| pictures-3 | 644 | 137.2 | 47.0 | 0.6 | 2.1 | 16.1 | 145.8 | 5.7 | 88.6 | 4.69 |
| newsletter-3 | 602 | 166.7 | 48.7 | 0.7 | 2.0 | 17.0 | 147.1 | 5.9 | 90.9 | 12.59 |

The CPU counter recorded zero milliseconds in the last seven seconds of each focused sample. Short operations can fall below its resolution. Other suites ran concurrently during some trials. Live sync, pending drafts and other windows can substantially change these figures.

### Longer newsletter run

A separate process kept a 14-picture newsletter out of focus for five minutes, then minimized it for another five. The time between those transitions allowed a new cleanup when the window minimized. Samples include later page use as the background timers continued. On restore, the first dispatcher cycle took 11.95 ms and a full-detail photo was available in 25.65 ms. The selected message and scroll position were preserved without another download.

| State | Private working set (MiB) | Total working set (MiB) | Private commit (MiB) |
|---|---:|---:|---:|
| Unfocused, 60 s | 2.4 | 6.7 | 90.5 |
| Unfocused, 120 s | 4.1 | 10.2 | 90.6 |
| Unfocused, 180 s | 4.1 | 10.3 | 90.6 |
| Unfocused, 300 s | 5.2 | 14.0 | 90.3 |
| Minimized, 60 s | 4.0 | 10.8 | 87.9 |
| Minimized, 120 s | 4.6 | 11.6 | 88.1 |
| Minimized, 180 s | 4.7 | 11.7 | 88.0 |
| Minimized, 300 s | 5.6 | 16.0 | 88.2 |

## Historical allocation comparison for 1.6.0 and 1.7.0

These are managed bytes allocated per operation in the short, unbundled release test host. Each value is the median of the per-operation results from three separate runs using the same workload on the 1.6.0 code and the revised inbox. For this test only, the harness normalizes the managed heap before each phase. Allocations measure work done over time. They do not measure resident memory.

| Work on synthetic mail | Before, bytes | Revised, bytes | Change |
|---|---:|---:|---:|
| Create window, show first inbox and preview | 22,544,856 | 18,337,296 | 18.7% less |
| Refresh an unchanged view | 5,060,801 | 120,766 | 97.6% less |
| Switch folders | 6,302,388 | 2,388,485 | 62.1% less |
| Open an ordinary message | 928,670 | 936,421 | 0.8% more |
| Make 18 rapid selections | 1,870,419 | 986,561 | 47.3% less |
| Ingest one 8 MiB Gmail MIME message | 134,776,128 | 19,774,176 | 85.3% less |
| Open a large attachment message and return | 41,312,106 | 10,703,565 | 74.1% less |

The ordinary open still constructs a native document and controls. The larger reductions come from retaining an unchanged preview, reusing the virtualized list, cancelling obsolete reader jobs, parsing Gmail's raw field from UTF-8 and deferring large attachment decoding. Forwarding and saving reopen the original MIME. No message content leaves the profile for these optimizations.

## Runtime choices and tradeoffs

* The Windows app uses [ReadyToRun](https://learn.microsoft.com/en-us/dotnet/core/deploying/ready-to-run) with individual precompiled assemblies. The [single-file executable](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview) keeps those assemblies uncompressed. The installer and portable archive compress them for transport. This uses more disk space and avoids inflating every assembly into private memory on startup.
* The reader keeps a shared photo budget for inline images and backgrounds. In longer messages, large off-screen photos can switch to 112-pixel-wide previews. Returning to those photos restores detail from compressed data in memory without another HTTP request. The 1.7.3 runtime uses a GC memory-conservation setting of 7 and disables tiered compilation.
* The list shows 150 rows per page and realizes a small area around the viewport. Full-folder selection reads identifiers and selection metadata without decoding message bodies. See the [100,000-message test](Tests.md#load-measurements) for bulk changes.
* SQLite has an 8 MiB page-cache target. After quiet time, LockedIn can release unused database pages, collect transient managed buffers and ask the Windows process heap to release unused caches. The first eligible check is after 5 seconds minimized, 9 seconds out of focus or following a large allocation burst or 20 seconds in ordinary use. The timer runs every 3 seconds. Repeat cleanup requires additional allocations and a cooldown. Active synchronization, reading, open child windows and edits can defer it.
* Real sign-in, mail servers, large images, display scaling, other windows, long-running sync and Windows memory pressure can change the measurements. A draft or active download can keep memory above the idle target. An idle measurement does not predict peak use.

## Reproduce in a new source checkout

Run the [build instructions](Guide.md#build-from-the-source-archive-or-git) first. In PowerShell from the repository root, run the following using the same .NET SDK and package cache. A focus cycle takes about 90 seconds. The extended run takes about 11 minutes. The harness uses fresh temporary data and requires no credentials.

~~~powershell
. .\scripts\Env.ps1
dotnet publish .\tests\LockedIn.Tests.csproj --no-restore -c ReleaseProfile -p:Optimize=true -m:1 -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:PublishTrimmed=false -o .\artifacts\profile
foreach ($round in 1..3) {
    foreach ($case in 'idle','inbox','pictures','newsletter') {
        & .\artifacts\profile\LockedIn.Tests.exe "--profile-$case" --real-delay --focus-cycle
        if ($LASTEXITCODE -ne 0) { throw 'Profile run failed' }
    }
}
& .\artifacts\profile\LockedIn.Tests.exe --profile-newsletter --extended-idle
& .\tests\bin\Release\net10.0-windows\win-x64\LockedIn.Tests.exe --profile-inbox
~~~
