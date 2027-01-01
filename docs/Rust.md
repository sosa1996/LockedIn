# LockedIn 1.7.3 · Rust components

The desktop window, WPF controls, accounts, storage format and user settings remain in C#. Three processing paths use a bundled Windows x64 Rust library. People upgrading from 1.0 use the existing encrypted profile. There is no schema conversion, background process, additional runtime installer or network service.

## What moved

1. **Text processing.** The routines in [text.rs](../native/src/text.rs) scan UTF-16 directly for header cleanup, whitespace normalization in HTML text nodes, literal text, directional control removal and inbox preview generation. The order of operations matters. Previews use the first 720 UTF-16 units and collapse whitespace before applying the 285-unit limit and removing controls. C# retains final trimming, MimeKit decoding, HTML parsing, the tag and URL policies, and all rendering.
2. **IMAP inventory.** [imap.rs](../native/src/imap.rs) compares the cached, live, unread and flagged UID lists. [ImapInventory.cs](../src/Providers/ImapInventory.cs) validates the UIDVALIDITY prefix, packs a 32-bit UID and original position into each 64-bit entry, and pins scratch space. Rust sorts the four spans in place and walks them with advancing cursors. It returns bytes in the caller's order, including which UIDs to fetch. This avoids formatting each UID as several temporary strings and retaining four hash sets. C# handles network access, fetch limits, database writes and protection of pending edits.

3. **Still WebP images.** [webp.rs](../native/src/webp.rs) checks RIFF lengths, the optional canvas and the actual frame dimensions. [image-webp 0.2.5](https://docs.rs/crate/image-webp/0.2.5) decodes a single frame in memory. The bridge reduces the image to the requested display budget and returns BGRA bytes. Alpha-weighted sampling preserves transparent edges. The ordinary build can show WebP without the [optional Windows codec](https://learn.microsoft.com/en-us/windows/win32/wic/native-wic-codecs). C# retains network policy, sizing and WPF layout.

## Text and inventory measurements from 1.1

Windows 10 x64, .NET 10 Release, Rust 1.101.0 GNU x64 Release, one development PC. Run **.\scripts\Benchmark.ps1** in PowerShell from the repository root. Each workload warms up three times and measures nine iterations with tiered JIT off. Values are medians. The original text algorithms and string-set reconciliation are retained in [Performance.cs](../tests/Performance.cs). The original inventory work is adapted to emit comparable state and missing arrays. The mixed mail comparison runs the production MIME parser in two processes, one with the managed fallback and one with Rust enabled.

| Synthetic batch | C# baseline | Hybrid | Speed ratio | Managed bytes before → after |
|---|---:|---:|---:|---:|
| 4,096 headers | 2.974 ms | 0.201 ms | 14.8× | 1,868,224 → 425,664 |
| 4,096 HTML text nodes | 15.633 ms | 0.675 ms | 23.2× | 4,349,888 → 1,307,968 |
| 4,096 inbox previews | 62.925 ms | 1.784 ms | 35.3× | 19,038,656 → 2,359,296 |
| 100,000 IMAP IDs | 38.146 ms | 4.864 ms | 7.8× | 38,354,704 → 2,094,528 |
| Parse 512 MIME messages | 38.932 ms | 15.306 ms | 2.5× | 40,202,736 → 34,713,600 |

[Raw benchmark output](Benchmark.txt). Timings include the managed bridge. The MIME workload alternates plain text and HTML and omits attachment extraction. The inventory comparison excludes SQL and network time. Allocation counters measure managed allocations on the calling thread, excluding native memory and working set. Batches use synthetic data and can vary across PCs. These results reflect both algorithm and implementation changes. They do not predict a whole-application speedup or faster provider responses.

## Boundary and failure handling

- [RustCore.cs](../src/Core/RustCore.cs) is the only C# file with unsafe calls. It verifies the SHA-256 captured by MSBuild before loading the native module, checks ABI version 2 and keeps the library alive. Standard .NET native extraction supplies the packaged DLL. The source, destination and integer scratch buffers remain owned by C# and pinned until the call returns. Pooled text buffers are cleared on return.
- [lib.rs](../native/src/lib.rs) checks lengths, pointer alignment and dimensions before constructing slices. Raw pointers require the caller to respect the documented allocation, aliasing and lifetime contract. Rust catches unwinding panics at the boundary. The runtime cannot recover from all native faults. The hash check identifies a mismatched build. It cannot establish trust in a replaced application or an already compromised Windows session.
- Missing or mismatched native code falls back to managed text and inventory algorithms. The image client then requests PNG, JPEG and GIF. An explicit WebP file in fallback mode depends on installed Windows codecs. Oversized images are rejected. The **--self-test** release check specifically requires successful Rust loading, so an accidental managed-only release fails packaging.
- The normal suite checks the Rust path against the original C# behavior, including all 65,536 UTF-16 code units, surrogates, Arabic, randomized and concurrent inputs, empty lists, stale versions, unsorted and repeated IDs and a 100,000-row exact comparison. Run the test executable with **--managed --ui** to exercise the C# fallback. **--core-only** skips desktop and account scenarios. **--expect-fallback --core-only** checks automatic fallback in an isolated test copy with a missing or damaged DLL.
- **scripts/Rust.ps1** runs Cargo with locked and offline flags. It verifies the three included crate source trees against [pinned checksums](../native/dependencies.json). Test mode checks the resolved versions and rejects unexpected build scripts and procedural macros. It runs the unit tests and builds the DLL. The WebP dependencies and their MIT notices ship in [WebP.txt](Notices/WebP.txt). The [optional bootstrap](../scripts/GetRust.ps1) uses fixed hashes for the official 2026-12-24 GNU x64 compiler archives. It writes to .tools only. Rust's own standard library includes upstream components documented under [Notices](Notices/Components.txt).

## Source layout

Use [the build instructions](Guide.md#build-from-the-source-archive-or-git) for the complete app. From a checkout with a working toolchain, run **.\scripts\Rust.ps1 -Test** for just the Rust component. Its DLL is generated in artifacts/rust/release. Keep build outputs and private signing material outside the source manifest.
