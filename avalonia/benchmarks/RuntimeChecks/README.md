# Runtime parity checks

This is a bounded diagnostic, not a claim that the two language/framework stacks
have identical timing boundaries. It uses Avalonia 12.2.1 headless windows with
actual Skia software framebuffers, native TextBox input helpers and the production
editor/model. It sends no host GUI input, speech or audio and uses private
temporary library/configuration paths.

From the repository root:

```sh
avalonia/scripts/dotnet restore benchmarks/RuntimeChecks/RuntimeChecks.csproj -m:1 -nr:false -p:NuGetAudit=false
avalonia/scripts/dotnet build benchmarks/RuntimeChecks/RuntimeChecks.csproj -c Release --no-restore --disable-build-servers -m:1 -nr:false -p:NuGetAudit=false
NOTES_RUNTIME_REVISION="$(git rev-parse HEAD)" \
NOTES_RUNTIME_SOURCE_CONDITION='record actual dirty/source condition here' \
timeout 180s /home/jason/.dotnet/dotnet avalonia/benchmarks/RuntimeChecks/bin/Release/net10.0/RuntimeChecks.dll \
  --run --output /tmp/notes-runtime-NEW
```

Output must be a new directory. The default without `--run` only prints the plan.
`--pilot --scenario editor` captures large-note startup and up to three edits;
it does not supply a 100-sample p95. `--scenario editor` and `--scenario library`
can run the bounded phases separately. `--run --pdf-only --output NEW_DIRECTORY`
generates actual current-exporter A4/Letter fixtures for separate visual review.

CPU attribution is opt-in with `--cpu-regions`. It enables Avalonia's public
diagnostic meter before framework initialization and writes raw histogram
durations, callback timestamps, managed thread IDs and action markers to
`cpu-regions.jsonl`. Default timing runs leave this switch and listener off.
Keep attribution runs separate from ordinary before/after timings: instrumentation
adds work. Nested regions overlap, callback windows do not establish input
causality, and their durations must not be summed as end-to-end latency. See
[the pinned timing definitions](../../docs/evidence/render-timing-hooks.md).

`--framebuffer rgba|bgra` selects a separately labelled software framebuffer
byte-order diagnostic. The default remains RGBA8888. Both variants retain the
same 1440×960 viewport, premultiplied eight-bit channels, workloads and full-frame
timers. Use the same frozen application/checker binaries for a pair. The
[paired reports](../../docs/evidence/framebuffer-byte-order/pixel-equality.json)
retain byte-identical first-frame PNG evidence; do not substitute the BGRA
variant for an earlier RGBA result or call it native GPU presentation timing.

`runtime.json` retains raw milliseconds, nearest-rank percentiles, process/managed
memory, machine load, reached model revisions, achieved scroll offsets and editor
retention. It is rewritten after bounded substeps, so a failed run keeps its
observations. Application/check assembly SHA-256 values are recorded. A source
manifest can be included with `NOTES_RUNTIME_SOURCE_MANIFEST=/absolute/file.json`.
Revision labels alone do not establish a clean source identity.

The editor phase mounts the production rich editor alone at 1440×960, scale 1.
It measures 1,000 ordinary edits, a 3,000-paragraph/20-table fixture (3,180 leaves),
100 alternating-position edits, and 100 achieved scroll positions. Timed public
headless input helpers include dispatcher draining and completed CPU layout/raster
work; framebuffer readback is outside the timed loop. This writing area is wider
than the application's normal document column. The first-large-frame clock
includes in-memory fixture generation, editor construction/load and the first
CPU framebuffer; it is not cold-process launch. MainWindow save/sidebar work,
native X11/Wayland input, compositor submission and display presentation are
excluded. Unchanged Rust budgets are diagnostic comparison thresholds, not proof
of equivalent end-to-end measurements.

The library phase creates 10,000 synthetic Unicode notes in one owned SQLite
transaction, reads 50 explicit 200-row SQL pages with identity uniqueness checks,
then opens 100 notes through the actual MainWindow controller. It records the
active-plus-four-saved-idle editor bound and memory after close/collection.
SQL paging is not debounce-to-visible search or a 10,000-row UI rendering test.
The fixture has no 1 GiB media corpus. Native IME, AT-SPI, portal, fractional-scale
and human usability acceptance remain separate checks.
