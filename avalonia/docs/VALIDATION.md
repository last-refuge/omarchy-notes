# Validation — 2 December 2026

Reference: Rust 1.1.0 at `248c22716dd0cf6fdf0940e8fc0b68b254821aa9`.
Implementation: independent C#/Avalonia development version 0.1.0.

Release builds have **zero warnings and errors**; locked restore succeeds.
Versions: .NET SDK 10.0.404, Avalonia 11.3.23, SkiaSharp 2.88.9,
HarfBuzzSharp 8.3.1.1 and Markdig 1.6.0.

| Check | Result |
|---|---|
| Core storage/document tests | 16 passed, 0 skipped |
| Rich-editor model/native headless control tests | 25 passed, 0 skipped |
| App shell, clipboard/IPC, view/cache and rendered samples | 23 passed, 0 skipped |
| Separate-process CLI contracts | 16 operations passed |
| Exchange workflows | 8 passed |
| Benchmark-tool checks | 3 passed |
| PDF structure, Letter size, Latin/CJK and final-page extraction | Passed |
| Full stack performance comparison | Not run |

The 64 .NET tests include real SQLite transactions and copied frozen fixtures;
unknown-property/merged-cell preservation; revision conflicts; nested folders,
Unfiled paging and 30-day expiry; capture receipts after purge and read-only
lookup without creating a library; backup/restore and quotation upgrade;
cross-library rich media clipboard; cancellation rollback; and private IPC.

Editor checks cover styled text, bounded undo, graphemes, paragraphs/lists/tables,
autoformatting, find, keyboard shortcuts, native headless TextBox editing and
synthetic IME preedit/cancel/commit. App tests verify four inactive editors plus
the active editor, restored typing/view state, pin-then-edit revision safety,
empty Quick Note behavior, narrow layout and actual dark/light Skia renders.

Exchange checks cover CommonMark reference/balanced/escaped links, nested
emphasis and fenced literals; inert HTML; frozen import snapshots and assets;
internal-link remapping; batch rollback; export beyond 200 notes; collision
refusal; shaped Unicode/table/image PDF, A4/Letter; and cancellation before
publication without changing existing output.

Commands: [README](../README.md). Ignored local logs are under `.cache/`;
receipts, screenshots and export artifacts are under `artifacts/`. An initial
PDF font-lifetime crash was corrected with duplicate-owned HarfBuzz font bytes;
all final PDF checks complete successfully.

Existing tracked files outside `avalonia/` are unchanged. Existing Rust libraries,
Cargo targets, launchers, shortcuts and releases were not modified. No system
packages, desktop settings or audio/dictation services were changed.

This is **not a full feature-equivalence certification**. Native IME, screen
readers, pointer flows, portals, compositor activation/scaling, large libraries,
long documents, interruptions and long-session retention still need the matched
acceptance runs in [PARITY.md](PARITY.md). This Avalonia configuration uses
X11/XWayland; GPUI uses native Wayland. Build timings alone do not establish GUI
performance or an inherent advantage for either language.
