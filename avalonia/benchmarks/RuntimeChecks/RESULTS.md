# Avalonia 12 runtime observations, 2026-12-02

The bounded run completed with exit 0. These are headless Skia CPU measurements,
with the method and exclusions in [README.md](README.md), not native display or
whole-application edit latency. Source was the dirty Avalonia parity worktree
based on `9e8d9bd1d21028fc24b99b3a091ef54b74166de9`, before the subsequent
shell rapid-NewNote correction. The run records source hashes and binaries:

- Application SHA-256: `7415feebfbf7ae8b322ab8952442911e99875e4b273df9bc5f6a00cee573b733`.
- Runtime checker SHA-256: `a6ef08d318af8bb1ea1de8dba25b2d818c94d04e1e4917767548300c3ac32b4b`.
- Raw samples and source manifest: [preserved runtime JSON](../../docs/evidence/runtime-final.json).
- Final focused editor checks: 31 passed, 0 failed; `/tmp/avalonia-editor-v12-tests-final.log`.

## Timings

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

## Retention and limits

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

## PDF visual QA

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
