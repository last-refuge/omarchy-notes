# Avalonia 12 runtime observations, 2026-12-02

## Final diagnostics-OFF editor workload

The final direct-presenter workload completes once, exit 0, without MeterListener
recording: `cpu_regions.enabled=false`, the framework diagnostic switch is false,
and no `cpu-regions.jsonl` is created. `--cpu-regions` is now opt-in. Action
counts, full-frame Stopwatches, achieved-position checks and budgets remain
unchanged. No native input, GPU submission or display-presentation claim is
inferred from these headless Skia CPU frame measurements.

The final source retains safe paragraph recycling, leaf history and glyph
shaping; it removes the optional disabled inner ScrollViewer while keeping the
native text presenter/IME bridge. A genuine long-paragraph caret rectangle
reveal defect was fixed with one-DIP padding; 58 Editor tests pass, including
actual wrapped Ctrl+End/typing/CJK preedit bounds. Final mapped Release checks
pass 119/119 (Core 25 / Editor 58 / App 36). The old template also passes
the same regression with the caret fix. Neither quality nor budgets were relaxed.

- [Final raw report](../../docs/evidence/runtime-direct-presenter-final.json), [224-file source manifest](../../docs/evidence/runtime-direct-presenter-final-source.json), [preservation/hash receipt](../../docs/evidence/runtime-direct-presenter-final-preservation.json).
- App SHA-256: `9f922db8cc5d78e734d36cecb49932fddbd6fcc36d7129b824c2f047d11555d7`.
- Runtime checker SHA-256: `c2593c44f953745085292cda56a5fe7a917101a7263145309f6b22fd1728c044`.
- Source is a frozen dirty parity worktree, identified by checked file/binary hashes. Its raw `source_revision` label `9e8d9bd...` is not a clean checkout identity; no historical JSON was rewritten to disguise that distinction.
- Original report/log: `/tmp/avalonia-parity-direct-presenter/runtime.json` and `/tmp/avalonia-parity-direct-presenter.log`.

All timing values are milliseconds. Counts are exactly 1,000 ordinary edits,
100 large edits and 100 distinct achieved scroll offsets.

| Final full-frame scope, diagnostics OFF | p50 | p95 | p99 | Range | Unchanged gate |
| --- | ---: | ---: | ---: | --- | --- |
| Ordinary input | 12.5033 | 13.5867 | 13.9509 | 11.4128–29.8621 | Meets p95 ≤16 / p99 ≤50 |
| Large input | 27.8030 | 30.9395 | 33.0791 | 15.0773–35.2232 | Meets p95 ≤33 / maximum ≤100 |
| Large scrolling | 14.2918 | 16.7928 | 18.2737 | 13.6478–19.9283 | **Fails p95 ≤8** |

First large viewport is **98.6566 ms**, including fixture generation/load and
first CPU frame, below the unchanged 500 ms comparison target. It is not cold
process startup. The current fixture retains 100 undo steps / 100,656 history
payload bytes and realizes 53 → 50 text controls. Editor-only managed allocation
is 766,097,208 bytes; peak RSS is 199,856,128 bytes. This run excludes SQL paging,
library seeding and MainWindow note switches, so its total allocation cannot be
compared directly with historical all-phase totals. The historical and prior
instrumented runs below remain preserved, including their failures.

## Preceding diagnostics-OFF baseline

Before the direct presenter, the same full editor workload with diagnostics OFF
recorded ordinary p95/p99 **14.1759 / 14.8804 ms**, large p95 **35.4278 ms**
(maximum 42.5501 ms), scroll p95 **20.5636 ms**, and first viewport 135.294 ms.
Both the 33 ms large-input and 8 ms scroll gates failed. That exact source
includes the key/preedit/palette fixes and is distinct from the older attribution
source. [Raw OFF report](../../docs/evidence/runtime-final-uninstrumented.json),
[source](../../docs/evidence/runtime-final-uninstrumented-source.json) and
[hash/scope receipt](../../docs/evidence/runtime-final-uninstrumented-preservation.json)
remain unchanged.

## Prior instrumented attribution run

The release diagnostic build passed with zero warnings/errors and the full
editor-only workload completed once, exit 0: 1,000 ordinary edits, 100 large
edits, 100 navigation markers and 100 distinct achieved scroll offsets. It uses
safe control recycling, leaf-owned history and retained glyph shaping. Existing
full-frame scopes/actions/budgets were not changed. Public framework MeterListener
diagnostics add overhead; these samples are not pooled with uninstrumented runs.

The exact source is the uncommitted parity worktree based on
`88f87b908c05b7c23d43a0487a7affd63e9b6a9b`, with a checked 267-file manifest.
It precedes the later readonly-key/preedit-caret guard change. No preedit or
readonly-key workload is present, and the following hashes identify the measured
artifact rather than that subsequent source:

- Application SHA-256: `172f80e5607ef8320753afe582e995075ee69050e8fdf1f15a1e30d8eb45d5fb`.
- Runtime checker SHA-256: `c5753b696d2542cb3930b85faa9891fb0b59b347b3cd26ef5b46d80955cb42be`.
- [Complete report](../../docs/evidence/runtime-cpu-final.json), [source manifest](../../docs/evidence/runtime-cpu-final-source.json), [CPU summary](../../docs/evidence/runtime-cpu-summary-final.json), [complete compressed JSONL](../../docs/evidence/runtime-cpu-regions-final.jsonl.gz), [preservation/hashes](../../docs/evidence/runtime-cpu-preservation.json).
- Local build/run logs: `/tmp/avalonia-parity-latency-final-build.log` and `/tmp/avalonia-parity-latency-final.log`; originals remain under `/tmp/avalonia-parity-latency-final/`.

All values below are milliseconds. The first large viewport took **134.005 ms**,
including fixture generation, editor load and the first CPU framebuffer; this
is below 500 ms but is not cold-process launch or native display presentation.

| Full-frame scope | Samples | p50 | p95 | p99 | Range | Unchanged numeric gate |
| --- | ---: | ---: | ---: | ---: | --- | --- |
| Ordinary editor input | 1,000 | 12.791 | 13.695 | 14.245 | 11.708–29.642 | p95 ≤16 / p99 ≤50 met |
| Large editor input | 100 | 31.998 | 39.674 | 41.602 | 15.136–43.058 | **p95 ≤33 fails**; maximum ≤100 met |
| Large scrolling | 100 | 18.529 | 23.091 | 25.922 | 17.199–32.740 | **p95 ≤8 fails** |

All six public histograms published; 11,772 measurements and 1,300 completed
actions were retained with zero drops/scope errors. The raw file contains 1,300
begin and 1,300 end markers separately. All measurement callbacks ran on managed
thread 4 in this headless backend: these are framework regions, not evidence of
a parallel native GPU render thread. Per-action inclusive-sum p95:

| CPU region | Ordinary input | Large input | Scrolling |
| --- | ---: | ---: | ---: |
| UI input | 1.046 | 8.795 | No raw input action |
| UI measure | 0.187 | 0.087 | 7.471 |
| UI arrange | 0.054 | 0.071 | 0.314 |
| UI render recording | 0.072 | 0.749 | 0.378 |
| Compositor update | 0.022 | 0.055 | 0.031 |
| Compositor CPU raster | 10.108 | 25.300 | 12.708 |

Large navigation's measure-region p95 is 20.854 ms and is recorded separately.
Callback reception defines these windows: queued work can cross them, and input
may include synchronous layout. Inclusive regions must not be summed as disjoint
CPU cost. Headless raster dominates substantial portions of full-frame time;
fast UI recording does **not** turn the large-edit/scroll failures into passes.
[Exact public scope definitions and completion limits](../../docs/evidence/render-timing-hooks.md).

Current fixture history retains **100 undo steps / 100,656 payload bytes**,
versus the earlier 47 snapshots / 33,516,485 bytes near the unchanged 32 MiB cap.
This is retained history payload, not total document/model/RSS memory. There are
53 realized text controls initially and 50 after scrolling. The editor-only
instrumented process peaks at 210,886,656 RSS bytes and accumulates 1,052,220,464
managed allocation bytes; it excludes library seeding/paging/switches.

## Recent uninstrumented trend and comparable allocations

These runs have distinct source/method receipts and are not pooled:

| Run | Large p95 | Scroll p95 | Workload / observation |
| --- | ---: | ---: | --- |
| [c: leaf history + recycling](../../docs/evidence/runtime-recycling-c.json) | 34.194 ms | 20.539 ms | Complete editor/library run; both gates fail |
| [d: intermediate stabilization experiment](../../docs/evidence/runtime-stabilization-d.json) | 47.876 ms | 27.221 ms | Worse intermediate editor-only result preserved |
| [e: retained glyph shaping](../../docs/evidence/runtime-shaping-e.json) | 35.105 ms | 20.696 ms | Editor-only; both gates fail |
| Prior instrumented run | 39.674 ms | 23.091 ms | Extra diagnostic overhead and separate machine/load conditions |
| Preceding OFF baseline | 35.428 ms | 20.564 ms | Same action counts; both gates fail |
| Final direct presenter, OFF | 30.940 ms | 16.793 ms | Large-input gate met; scroll gate still fails |

Comparable complete all-phase run c accumulated **1,677,918,440 bytes**
(1.678 GB), versus the older complete run's **31,812,732,240 bytes** (31.81 GB).
Run c included all 10,000 unique paged notes and 100 actual MainWindow switches,
retained at most five editors, and peaked at 225,189,888 RSS bytes. After window
close/collection, RSS was 193,728,512 bytes and managed heap 16,624,448 bytes.
Do not compare the new editor-only 1.052 GB total as if it were that full-workload
allocation replacement. These implementation improvements are not a language-only
conclusion or proof of native input/display latency.

## Historical complete run and pilots

The older complete run and both failed-teardown pilots follow unchanged. Their
31.81 GB allocation, 102.86 ms scroll p95 and earlier source hashes remain
historical receipts rather than the current implementation's results. SQL and
switch timings were not rerun in the latest instrumented editor-only workload.

The bounded run completed with exit 0. These are headless Skia CPU measurements,
with the method and exclusions in [README.md](README.md), not native display or
whole-application edit latency. Source was the dirty Avalonia parity worktree
based on `9e8d9bd1d21028fc24b99b3a091ef54b74166de9`, before the subsequent
shell rapid-NewNote correction. The run records source hashes and binaries:

- Application SHA-256: `7415feebfbf7ae8b322ab8952442911e99875e4b273df9bc5f6a00cee573b733`.
- Runtime checker SHA-256: `a6ef08d318af8bb1ea1de8dba25b2d818c94d04e1e4917767548300c3ac32b4b`.
- Raw samples and source manifest: [preserved runtime JSON](../../docs/evidence/runtime-final.json).
- Final focused editor checks: 31 passed, 0 failed; `/tmp/avalonia-editor-v12-tests-final.log`.

## Historical timings

All values are milliseconds. Thresholds remain unchanged from the Rust release
plan; meeting a number here does not establish identical measurement boundaries.

| Workload | Samples | p50 | p95 | p99 | Range | Numeric observation |
| --- | ---: | ---: | ---: | ---: | --- | --- |
| Ordinary editor input | 1,000 | 12.48 | 14.39 | 15.12 | 11.09–29.40 | Meets p95 ≤16 / p99 ≤50 |
| Large editor input | 100 | 35.90 | 39.76 | 43.65 | 22.89–44.62 | **Fails p95 ≤33**; maximum ≤100 |
| Large scrolling | 100 distinct positions | 89.98 | 102.86 | 111.10 | 52.18–166.84 | **Fails p95 ≤8** |
| Actual MainWindow note switch | 100 | 13.82 | 18.41 | 19.16 | 12.75–33.18 | Meets p95 ≤100 |
| SQL 200-row page | 50 | 38.09 | 41.41 | 42.42 | 22.76–42.42 | 10,000 unique IDs reached; not UI search latency |

The warmed large-note first CPU framebuffer took 207.94 ms, including fixture
generation, editor construction and document load (500 ms comparison target).
The two earlier cold pilots are preserved rather than discarded:

| Pilot | First frame | Realized TextBoxes | Three edit values | Peak RSS |
| --- | ---: | ---: | --- | ---: |
| Original eager editor | 4,673.40 ms | 3,180 | 648.43 / 714.85 / 615.49 ms | 897,486,848 bytes |
| Viewport + indexed lookup + retained layouts | 603.39 ms | 53 | 86.22 / 71.52 / 59.98 ms | 201,433,088 bytes |

Pilot JSON is preserved as [pilot A](../../docs/evidence/runtime-pilot-a.json) and [pilot B](../../docs/evidence/runtime-pilot-b.json).
Both pilots captured their workloads but timed out in the new console's headless
session teardown. Explicit async dispatch and off-UI session disposal corrected
that diagnostic issue; the full run completed normally. Cold pilot and warmed
full-run startup values must not be treated as the same startup condition.

## Historical retention and limits

The full process peaked at 308,482,048 RSS bytes. After the 100-note actual-window
session, close and explicit collection, RSS was 203,268,096 bytes and the managed
heap was 16,821,528 bytes. The process accumulated 31.81 GB of managed allocation
across all phases. Bounded retained memory does not imply low allocation cost.
Machine load averages changed from `2.50 2.96 2.61` to `4.06 3.30 2.74`.

The 100 switch receipts retained at most five editors (active plus four saved
idle). Large-note history retained 47 snapshots charged at 33,516,485 bytes,
below the strict 33,554,432-byte / 100-step limits. Realized large-note text
controls were 53 initially and 49 after scrolling. An individual visible table
still realizes its cells together; extreme single-table virtualization is not
established by this fixture. The 1 GiB media corpus, multi-hour retention and
native input/display timing remain unverified.

## Historical PDF visual QA

The actual current Skia3 exporter generated A4 and Letter, two pages each, under
`/tmp/avalonia-pdf-v12-visual-a`. All four rasterized pages were inspected. The
stored synthetic image, combining marks, CJK, merged heading, 31 data rows,
three table columns and final paragraph remain visible across pagination. Both
PDFs pass `qpdf --check`; embedded font tables have Unicode mappings.

The review found a concrete multiword RTL ordering defect: each Hebrew/Arabic
word is shaped, but whitespace-separated words are placed in logical LTR order.
For example `אחד שתיים שלוש` appears with the opposite visual word order to a
correct RTL run. Mixed brackets/digits also require full bidi resolution. This
is an export defect, not a missing-glyph claim; it was handed to the Exchange
owner for correction and another visual review. PDFs are untagged; syntax,
font embedding and visible text do not establish PDF accessibility or reliable
complex-script extraction.


The subsequent corrected exporter uses FriBidi paragraph embedding/bracket levels
and per-wrapped-line visual maps while preserving logical text for shaping.
The corrected A4/Letter fixture passes qpdf, retains all 93 cell markers and the
final paragraph, and the reviewed pages show correct multiword RTL ordering.
See [VALIDATION.md](../../docs/VALIDATION.md) for final status and extraction /
PDF-accessibility limits. The original failing fixture remains historical evidence.


## Current native and build evidence boundary

The app-local bridge has subsequently passed actual private AT-SPI document
queries, caret/selection actions, a 22-byte UTF-8 insertion/deletion roundtrip and
merged-table extent queries. Actual portal export traverses the owned frontend
and GTK backend and returns its matched success response; the published PDF is
qpdf-clean. Actual rich clipboard interoperability passes in both C#↔Rust
directions with committed structure, media hashes and fresh attachment IDs.
Silent selection-state events and a “Text unselected.” utterance are diagnostic
evidence; character/line narration and human audible usability remain unverified.
Final Release native Ctrl+End reaches offset 17,577 in a wrapped paragraph;
AT-SPI caret extents are fully contained in the actual outer viewport. Final
wrapped IME coverage is headless; earlier actual Pinyin commit evidence is
historical rather than a repeated final-engine pass. These observations are
controller-owned and separate from CPU measurements;
[portable native receipts](../../docs/evidence/native-editor-interop-2026-12-02/README.md)
and [VALIDATION.md](../../docs/VALIDATION.md) record scope and binary provenance.

The build comparison at C# commit `88547ba31282ea5ff257dd3771c5ddf814b42c71`
remains historical and was not rerun for these later changes. Its frozen inputs,
stack-distribution and memory limitations remain in [BENCHMARK.md](../../docs/BENCHMARK.md).
