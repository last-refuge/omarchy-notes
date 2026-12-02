# Validation — 2 December 2026

Reference: Rust 1.1.0 at `248c22716dd0cf6fdf0940e8fc0b68b254821aa9`.
Candidate: independent C#/Avalonia 0.1.0. All implementation changes remain
under `avalonia/`. The original Rust source, target, installed binary, profiles,
launchers and packages are excluded from these tests.

## Functional checks

Final locked restore and Release test run pass with **83 tests, zero failures,
zero skipped**: Core 25, Editor 31, App 27. The final restore fetched vulnerability
metadata successfully; earlier sandbox-denied NU1900 logs are retained as earlier
runs. There are no C# compiler warnings in the final suite.

Versions: .NET SDK 10.0.404, Avalonia 12.2.1, SkiaSharp 3.119.4,
HarfBuzzSharp 8.3.1.1 and Markdig 1.6.0. PDF bidi layout uses installed native
`libfribidi.so.0`; storage uses native system SQLite.

| Check | Result |
| --- | --- |
| Full Release .NET suite | 83 passed |
| Separate-process CLI contracts | 16 operations passed |
| Owned process interruption/storage/IPC tests | 16 passed |
| Exchange workflows, including bidi line maps | 8 passed |
| Benchmark harness checks | 7 passed |
| Actual A4/Letter PDF syntax, rasterized tables/media, Unicode markers | Passed; limits below |
| Build comparison | See [BENCHMARK.md](BENCHMARK.md) for exact frozen inputs and results |

[Storage/handoff evidence](evidence/storage-and-handoff.md) covers acknowledged
WAL durability, killed precommit rollback, interrupted backup/restore publication,
permissions, genuine SQLite page exhaustion, owner-startup contention, lost
capture replies, peer/request identity and replaced-socket-file preservation.
Tests use scratch profiles. Actual filesystem exhaustion and power loss were
not simulated.

GUI regressions cover new typing during an earlier save, stale asynchronous note
opens, actual editor identity/Undo/history/selection during Quick handoff,
redirected later saves, and visible revision-checked deletion Undo. Checked
subtree deletion preserves existing trash and refuses stale batches atomically.
Deleting pauses both owned windows during the final save/mutation boundary.
The source closes its empty Quick window before awaiting the destination refresh.

## Native Linux checks

Native runs use an owned nested Hyprland 0.57.2/Aquamarine 0.16.0 compositor,
private D-Bus/AT-SPI, separate XWayland :1, and temporary libraries. The host
compositor's input, clipboard and configuration are excluded. The installed Rust
reference binary was copied and verified against its source-revision receipt;
its user library was never opened. Raw native receipts/screenshots are retained
locally under `avalonia/artifacts/native-parity/session-1/`.

- Avalonia 12 registers its real AT-SPI window, controls and editable text.
  The original Avalonia 11 candidate did not; upgrading fixed that concrete gap.
  Note list names now expose titles rather than serialized note records.
- Actual native Unicode entry/save, New Note, search filtering, Quick Note open
  and Quick-to-main text handoff pass. Real launch forwarding rejects an absent
  note and acknowledges `--new` only after the new editor is opened.
- Native clipboard copy advertises the Rust fragment MIME, HTML and plain text;
  native paste into a ready destination preserves the copied text. Portable
  cross-library/media envelopes have focused tests. Actual Rust-to-C# native
  clipboard interoperability remains unverified: the Wayland driver could not
  attest the Rust surface or capture its private output within its timeout.
- Real Fcitx5 Pinyin preedit leaves committed text unchanged; commit inserts
  `你好`, and one Undo removes that commit. Explicit `EnableIme=true` fixes the
  framework's language-dependent default for non-CJK desktop locales. The final
  candidate refuses save/close during preedit; Escape cancels without changing
  committed text. Only the allowlisted Pinyin/X11/IBus plugins run; no dictation.
- Silent Orca 51.2 receives 26 owned events and generates 11 owned utterances,
  including actual note-list titles. Speech, sound and braille transports are
  disabled. Editor caret/selection narration and human audible usability remain
  unverified; these counters do not establish complete screen-reader parity.
- PDF export through the actual GTK picker produces a readable qpdf-clean file.
  A dedicated xdg-desktop-portal backend was not present in the private bus, so
  this verifies GTK fallback, not portal-backend equivalence.
- Settled native layouts at 1×, 1.5× and 2× were inspected; responsive panes react
  to resized work areas. A clipped note-action row was changed to wrap. Initial
  resize frames/timeouts are retained and are not counted as settled passes.
  This does not certify identical physical-pixel quality or native Wayland DPI.

## Runtime findings

The complete bounded runtime run exits zero and records all raw samples in
[preserved JSON](evidence/runtime-final.json), with source/binary hashes. The
[method and results](../benchmarks/RuntimeChecks/RESULTS.md) keep historical
pilots and explain their narrower headless Skia measurement boundary.

| Workload | p95 | Observation |
| --- | ---: | --- |
| 1,000 ordinary editor inputs | 14.39 ms | Meets numeric 16 ms budget |
| 100 large-note inputs | 39.76 ms | **Fails 33 ms budget** |
| 100 distinct large-note scroll positions | 102.86 ms | **Fails 8 ms budget** |
| 100 actual MainWindow note switches | 18.41 ms | Meets numeric 100 ms budget |
| 50 SQLite pages / 10,000 unique notes | 41.41 ms | Data paging, not UI query latency |

Viewport realization reduces the 3,180-leaf pilot from 3,180 controls to 53;
its peak RSS drops from about 898 MB to 201 MB. The full longer workload peaks at
308 MB, retains at most five editors, and keeps history below 32 MiB/100 steps.
It still allocates 31.81 GB cumulatively. Large editing and scrolling remain
measured performance gaps; build speed cannot erase them. Cold-pilot startup
and warmed startup are reported separately. Native input-to-display timing,
1 GiB media sessions and multi-hour retention remain unverified.

## PDF and comparison limits

A4 and Letter fixtures preserve table/media pagination, 93 distinct cell markers,
final-page text and normalized CJK. FriBidi paragraph/line resolution corrects
multiword Hebrew/Arabic visual ordering, mixed digits/brackets and RTL table
cells; all reviewed pages and qpdf checks pass. PDFs remain untagged; Arabic
presentation forms, CJK compatibility aliases and emoji omission limit text
extraction. This is not a PDF accessibility certification.

This is **not a claim of complete feature-equivalence certification**. The
candidate uses X11/XWayland; the GPUI reference uses native Wayland. Unverified
native paths above and the measured runtime failures remain explicit. The build
comparison measures the complete frozen implementations and dependency
distributions, including precompiled NuGet versus source-built GPUI, rather than
an isolated language-compiler advantage.
