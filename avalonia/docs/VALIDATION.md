# Validation — 2 December 2026

Reference: Rust 1.1.0 at `248c22716dd0cf6fdf0940e8fc0b68b254821aa9`.
Candidate: independent C#/Avalonia 0.1.0. All implementation changes remain
under `avalonia/`. The original Rust source, target, installed binary, profiles,
launchers and packages are excluded from these tests.

## Functional checks

The final frozen-source all-Release run passes **161 tests**: **25 Core,
77 Editor and 59 App**, zero failures/skips and zero build warnings. The local
bridge and generator were built in Release. [Build/binary receipt](evidence/feature-parity-completion/final-build.json),
[complete test log](evidence/feature-parity-completion/final-release-tests.log),
[locked restore log](evidence/feature-parity-completion/final-locked-restore.log)
and [334-file source/config/assets manifest](evidence/feature-parity-completion/final-source-manifest.json)
identify the uncommitted tested worktree; Git HEAD alone is not its source identity.
Final app SHA-256 is
`71f61c65e97f32f98aa8903c4c25dfc5fefe7ce71300f9d21c468571d115bd9d`;
Core/Exchange/bridge hashes are in the receipt. The [preceding 160-test B743 checkpoint](evidence/feature-parity-completion/preceding-build-b743.json)
and earlier 119-test run remain historical evidence.

The 23 new `NonEditorParityTests` cases pass within the complete 59-test App run.
They cover preferences, query/tree, related notes, captured async intent,
conflict Save copy and exact media-bearing recovery. The 77-test Editor run
includes motion/nested-table/pointer/link-removal follow-ups and eleven
accessibility cases. The bounded final native smoke also passes below. These
complete the functional workflow audit against frozen Rust 248c; independent
performance/platform/certification limits remain explicit.

The final native pass found and fixed a real Shift-selection defect: the custom
template's two-way CaretIndex binding fed intermediate caret changes back into
TextBox and collapsed the anchor. Matching the stock one-way binding fixes it.
The [headless reproduction failure](evidence/feature-parity-completion/selection-regression-before.log)
and [77-test confirmation](evidence/feature-parity-completion/selection-regression-editor-77.log)
are retained. The exact headless Shift+Right regression proves selection 0–1;
the latest actual native chord proves a nonempty 0–5 selection. Residual native
Control state can turn that chord into word selection, so exact one-character
native movement is not claimed. This real template bug is not dismissed as an
input-driver issue. [Final native receipt](evidence/feature-parity-completion/final-smoke.json).

Versions: .NET SDK 10.0.404, Avalonia 12.2.1, SkiaSharp 3.119.4,
HarfBuzzSharp 8.3.1.1 and Markdig 1.6.0. PDF bidi layout uses installed native
`libfribidi.so.0`; storage uses native system SQLite. The local AT-SPI bridge and
its generator are explicitly mapped into Release. Earlier sandbox-denied
NU1900 logs remain retained; builds with audit lookup disabled are not a new
vulnerability-audit success.

| Check | Final result |
| --- | --- |
| Mapped all-Release .NET suite | **161 passed**: Core 25 / Editor 77 / App 59; zero failed/skipped |
| Separate-process CLI contracts | **16 operations passed** — [receipt](evidence/feature-parity-completion/final-cli.json) |
| Owned process interruption/storage/IPC tests | **16 passed** — [receipt](evidence/feature-parity-completion/final-process-storage.json) |
| Exchange workflows / PDF Unicode text mapping | **9 passed** — [final result](evidence/feature-parity-completion/final-exchange.json) |
| Benchmark harness checks | **7 passed** |
| Native helper guard checks | **6 passed** |
| A4/Letter PDF syntax and all eight reviewed page rasters | Passed; exact Unicode text mapping and eight byte-identical page rasters |
| Actual native protocol, clipboard, IME, narration and portal cancellation | Scoped receipts and final bounded native/theme smoke pass; exact candidate scopes below |
| Build comparison | Historical frozen comparison in [BENCHMARK.md](BENCHMARK.md) |

Separate CLI/process receipts retain the B743 application hash used for those
runs and the same final Core hash. The later GUI change is the presenter binding
above; the complete solution was rerun on 71f6. Exchange receipts identify the
unchanged `a0605ba2…` assembly. No receipt is rewritten as a different binary.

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
locally under `avalonia/artifacts/native-parity/`. The portable
[native editor/interchange evidence](evidence/native-editor-interop-2026-12-02/README.md)
retains the successful API/payload/publication receipts and their exact binary
provenance. An earlier native target had a Debug bridge despite its Release app;
those results remain historical. The later 9f922 caret candidate and the C6D/5749
narration/IME candidate use verified Release app and bridge artifacts. The
[feature-completion receipts](evidence/feature-parity-completion/narration-evidence.md)
identify the tested C6D app hash and Release bridge hash. The [final bounded smoke](evidence/feature-parity-completion/final-smoke.json)
records actual private theme Dark→Light on B743, editor pixels changing from
`#202225` to `#faf8f2` after settling while selection 0–5 and the text hash remain
intact. The latest 71f6 candidate independently passes native 47-scalar text and
nonempty selection queries with the same text hash. These receipts identify
their own tested binaries rather than relabelling the earlier native runs.

- Avalonia 12 registers its real AT-SPI window, controls and editable text.
  The original Avalonia 11 candidate did not. The app-local pinned bridge then
  corrected stock 12.2.1's constant-zero caret/selection behavior. Actual native
  private-bus queries report 124 scalar characters; caret 2 and selection 2–4
  roundtrip correctly. An actual 22-byte UTF-8 insertion followed by deletion
  restores the original text hash. A 2×2 native table reports its two-column
  merged span at both covered coordinates. [Local action receipt](../artifacts/native-parity/large-editor-final/editor-atspi-actions.json).
  These are real protocol methods, distinct from headless handler tests; portable
  receipts are linked above. Note list names expose titles rather than serialized
  note records.
- Actual native Unicode entry/save, New Note, search filtering, Quick Note open
  and Quick-to-main text handoff pass. Real launch forwarding rejects an absent
  note and acknowledges `--new` only after the new editor is opened.
- Actual native rich clipboard interoperability passes in **both directions**:
  C# → frozen Rust and frozen Rust → C#. Strict receipts compare the committed
  six-block destination body, marks/links/checklist/merged table/unknown attributes,
  image and attachment SHA-256 bytes, and fresh attachment identities. The rich
  MIME offer is observed on the owned private compositor; plain-text fallback
  was not accepted as equivalence. Both GUIs used their supported X11 paths;
  Rust inherited an attested private Wayland FD for clipboard transport, not
  Wayland window automation. The portable receipts linked above supersede
  the earlier Wayland attestation timeout for this successful path. Focused
  bundle checks also cover aligned 64-resource / 32 MiB limits.
- Actual Fcitx5 Pinyin on the C6D/5749 Release candidate passes preedit,
  commit and one Undo. Visually reviewed underlined `ni hao` and the real
  candidate popup leave committed SQLite revision 1 and text length 36 unchanged;
  commit inserts `你好`, reaches revision 2/length 38, and one Undo restores the
  original text/hash. [Exact native IME receipt](evidence/feature-parity-completion/ime-evidence.json).
  Headless tests separately cover save/close refusal, Escape cancellation and
  wrapped CJK preedit/caret visibility. An extra native save/close repeat was
  refused after the owned session ended and is not counted as a native pass.
  Only allowlisted Pinyin/X11/IBus plugins ran; no dictation or audio.

- The earlier 9f922 Release candidate passes actual wrapped long-paragraph Ctrl+End
  visibility: the native caret reaches offset **17,577**. Real AT-SPI character
  extents report caret `(832,891,1,26)`, fully contained in outer viewport
  `(634,181,782,737)`. The end-offset and containment checks both pass, with
  app/bridge Release hashes recorded in the portable native evidence. This
  verifies the long-paragraph reveal fix on the actual backend. The separate
  C6D real-engine Pinyin receipt above identifies its own later candidate.
- Actual silent Orca 51.2 character/line narration passes on C6D/5749.
  The exact Right/Right/Down/Up prefix records 14 owned object events, eight
  owned press/release events with zero modifiers, and seven processed utterances:
  `Alpha beta.`, `l`, `p`, `Alpha beta.`, `Second line.`, `Alpha beta.`,
  `Second line.`. Real focused leaf/locus and caret events are retained.
  [Raw logs, prefix, binary hashes and diagnosis](evidence/feature-parity-completion/narration-evidence.md).
  The private session's Wayland variable prevented direct X11 keyboard monitoring
  in auto mode; the failed zero-key run remains preserved. The explicit private
  Orca X11 option selects actual `AtspiDeviceX11` without changing app/host
  environment or fabricating an input cause. Speech, sound and braille transports
  stayed disabled. This closes automated character/line narration, not human
  audible usability or full accessibility certification.

- Actual portal PDF export now passes: the owned app's FileChooser SaveFile
  reaches the owned GTK backend and its matching Request.Response returns code 0.
  The published PDF is qpdf-clean, SHA-256
  `717196214085634a33c38d59de2a3938c777878aa19649b7421f58e308b1eae4`.
  [Local matched portal receipt](../artifacts/native-parity/large-editor-final/portal-observe-924125/result.json).
  Portable frontend/backend/response and file-publication/qpdf evidence is linked
  above. Actual FileChooser cancellation also passes: the owned app's OpenFile
  request reaches the owned GTK backend and the matching Response returns code 1
  with empty URIs. [Matched cancellation receipt](evidence/feature-parity-completion/portal-cancel.json).
  Output publication/rollback is checked separately by export/cancellation tests;
  an empty URI response alone is not a file-publication assertion.
- Earlier settled native layouts at 1×, 1.5× and 2× were inspected; responsive panes react
  to resized work areas. A clipped note-action row was changed to wrap. Initial
  resize frames/timeouts are retained and are not counted as settled passes.
  This does not certify identical physical-pixel quality or native Wayland DPI.
- [Owned-process cleanup](evidence/feature-parity-completion/owned-process-cleanup.json)
  records the five listed app/service PIDs no longer alive after those runs. The
  final smoke receipt separately records graceful managed-session end, all owned
  apps exited and private scratch removed. Preserved artifacts remain; no host
  application was closed.

## Runtime findings

Functional route coverage and performance equivalence are separate results.
The latest matched-binary framebuffer check uses the same C6D app and RuntimeChecks
DLL, the same 1440×960 premultiplied 8-bit software frames and unchanged workload
scopes/budgets. Diagnostics remain OFF. RGBA is still the default.

| C6D software framebuffer, 1,000 typical / 100 large / 100 distinct scroll positions | Default RGBA | Explicit BGRA diagnostic |
| --- | ---: | ---: |
| Typical edit p95 | 12.9905 ms | 5.6780 ms |
| Large edit p95 | 29.1835 ms | 17.1340 ms |
| Scroll p95, unchanged 8 ms limit | **15.5099 ms — fails** | **8.7360 ms — fails** |
| First large viewport, unchanged 500 ms limit | 94.2568 ms | 92.8760 ms |

[RGBA raw report](evidence/framebuffer-byte-order/rgba.json),
[BGRA raw report](evidence/framebuffer-byte-order/bgra.json),
[binary hashes](evidence/framebuffer-byte-order/binary-inputs.json) and
[pixel-equality metadata](evidence/framebuffer-byte-order/pixel-equality.json)
show identical application/runtime binaries and a byte-identical first PNG
(SHA-256 `d60889848a2183d46e00ab28552df825f3825ee82510e441c412d0c8c71ea05f`).
The byte-order difference identifies substantial software-framebuffer cost; it
is not lower image quality, a changed 8 ms gate or native display-latency proof.
Neither result meets 8 ms. These reports identify the C6D binary, not a clean Git
snapshot or a later feature-audit binary; raw `source_manifest` is null and the
paired DLL hashes provide their comparison identity.

The preceding 9f922 diagnostics-**OFF** editor run completes once, exit 0, with all 1,000
ordinary edits, 100 large edits and 100 distinct achieved scroll positions.
Framework CPU diagnostics are disabled before initialization and no CPU-region
raw file is created. Existing full-frame scopes/actions/budgets remain unchanged.
[Earlier complete report](evidence/runtime-direct-presenter-final.json), [source manifest](evidence/runtime-direct-presenter-final-source.json)
and [hash/scope receipt](evidence/runtime-direct-presenter-final-preservation.json)
identify the exact dirty worktree and binaries. The raw revision label alone is
not a clean-source identity; all 224 recorded file hashes were rechecked without
changes. Measured app SHA-256 is
`9f922db8cc5d78e734d36cecb49932fddbd6fcc36d7129b824c2f047d11555d7`.

| Earlier 9f922 full-frame workload, diagnostics OFF | p95 | Unchanged limit/result |
| --- | ---: | --- |
| 1,000 ordinary editor inputs | 13.5867 ms | Meets 16 ms; p99 13.9509 ms meets 50 ms |
| 100 large-note inputs | 30.9395 ms | Meets 33 ms; maximum 35.2232 ms meets 100 ms |
| 100 distinct large-note scroll positions | 16.7928 ms | **Fails 8 ms** |
| First large viewport | 98.6566 ms | Meets 500 ms; fixture/load/first CPU frame, not cold launch |

The retained direct-presenter change removes only the optional disabled inner
ScrollViewer from each text leaf. Native text presenter/IME behavior stays in
place. A real long-paragraph caret reveal defect was corrected with actual caret
bounds and one-DIP padding. Its 58 focused Editor tests pass, including wrapped
Ctrl+End, typing and CJK preedit visibility; the original ScrollViewer template
also passed that regression with the same caret fix. No quality/timing threshold
was relaxed to obtain the improvement. This editor-only run allocated
766,097,208 managed bytes and peaked at 199,856,128 RSS bytes; SQL/library phases
were not repeated.

The preceding [diagnostics-OFF run](evidence/runtime-final-uninstrumented.json)
recorded large/scroll p95 **35.4278 / 20.5636 ms** before the direct presenter.
The [instrumented report](evidence/runtime-cpu-final.json), [CPU summary](evidence/runtime-cpu-summary-final.json)
and [complete compressed CPU raw](evidence/runtime-cpu-regions-final.jsonl.gz)
remain unchanged at **39.6741 / 23.0911 ms**. That earlier source precedes the
later key/preedit/palette and presenter corrections. It retains 11,772 framework
measurements, 1,300 action windows and zero drops/scope errors. Its callbacks ran
on managed thread 4, not a demonstrated parallel GPU render thread. Large-edit /
scroll compositor CPU raster p95 was 25.300 / 12.708 ms versus UI recording
0.749 / 0.378 ms. Callback windows can straddle work; inclusive input overlaps
layout. The attribution does not replace the unchanged full-frame gates or
establish native input/display latency. Diagnostics are now opt-in via
`--cpu-regions`; [scope definitions](evidence/render-timing-hooks.md) describe the
instrumented regions.

Other preserved uninstrumented stages are [recycling c](evidence/runtime-recycling-c.json)
large/scroll p95 **34.194 / 20.539 ms** and [shaping e](evidence/runtime-shaping-e.json)
**35.105 / 20.696 ms**. These source/method receipts are not pooled samples.
The [historical full run](evidence/runtime-final.json), both cold pilots and the
failed intermediate stabilization experiment remain in the
[runtime results](../benchmarks/RuntimeChecks/RESULTS.md).

The retained measured fixture realizes 53 text controls initially and 50 after scrolling.
History retains 100 undo steps charged at **100,656 bytes** (about 100 kB),
versus the older 47 full snapshots charged at 33,516,485 bytes near the same
32 MiB cap. These are history payloads, not whole-document or RSS memory.
Comparable complete all-phase run c allocated **1,677,918,440 bytes** (1.678 GB)
versus the historical **31,812,732,240 bytes** (31.81 GB), and retained at most
five editors. The final editor-only 766 MB total is not a replacement comparison
for that all-phase workload. Native input-to-display latency, a 1 GiB live media session and multi-hour retention
are outside these timing runs. Scrolling still fails its numeric budget; build
speed and faster component scopes do not erase that result.

## PDF and comparison limits

A4 and Letter fixtures preserve table/media pagination, 93 distinct cell markers
and final-page text. FriBidi paragraph/line resolution handles multiword
Hebrew/Arabic visual ordering, mixed digits/brackets and RTL table cells. The
bounded Unicode-to-glyph cluster mapping follow-up passes **9/9** Exchange
workflows and preserves all eight reviewed page rasters byte for byte. Actual
`pdftotext` now returns exact Arabic, Hebrew, CJK, combining text, `fi`/`ffi` and
family-ZWJ Unicode rather than presentation-form/compatibility aliases or omitted
logical source text. [Result](evidence/feature-parity-completion/pdf/result.json),
[raster hashes](evidence/feature-parity-completion/pdf/mapping-raster-comparison.json),
[logical text](evidence/feature-parity-completion/pdf/logical-source-map.txt) and
[copy/binary provenance](evidence/feature-parity-completion/pdf/copy-receipt.json)
are preserved. Pixel-identical output retains the prior visual review; Unicode
extraction does not imply new color/font artwork or tagged PDF semantics.
PDFs remain untagged, with native font/viewer variation outside this check.
The exporter refuses nested PDF grids and more than eight columns,
matching the frozen Rust exporter; this is not an editor table/nesting limit.

The feature matrix covers the shipped Rust workflows and their concrete C#
regressions. It is not a cross-platform, native Wayland, human accessibility or
identical-performance certification. The actual rich clipboard workflow used
both applications' supported X11 paths, with Rust inheriting an attested private
Wayland FD for clipboard transport. The measured default scrolling miss remains
explicit. The build comparison is historical at C# commit
`88547ba31282ea5ff257dd3771c5ddf814b42c71`, not rerun for these later feature fixes.
It measures complete frozen implementations and dependency distributions,
including precompiled NuGet versus source-built GPUI, rather than an isolated
language-compiler advantage.

## Current-source efficiency review, 2026-12-03

[The side-by-side report](STACK-EFFICIENCY.html) supersedes the historical build
comparison for the current C# implementation. It includes 132 successful timed
build commands, ten verified intentional compiler failures, three paired runtime
trials over 39 production operations, native raster/process measurements and
separate development-wait scenarios. Exact source manifests, binary hashes,
raw samples and qualifications are linked from that report.

The fresh default-RGBA software-framebuffer run measured large editing p95
35.289 ms against 33 ms, and scrolling p95 18.032 ms against 8 ms. These measured
budgets are unmet; no GPUI scene/Avalonia framebuffer speed ratio is inferred.
The review also identifies different PDF publication sync guarantees and
attachment-save validation work. These are comparison qualifications, not
production changes made during benchmarking. Rust source, installed binary and
live-profile metadata remain unchanged.
