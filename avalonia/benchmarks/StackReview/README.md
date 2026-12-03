# Side-by-side efficiency review

The report generator combines fresh isolated build measurements, matched
production-library probes, native-window measurements, and a separately scoped
agent-effort census. It changes neither production implementation.

`../stack_efficiency_builds.py --prepare-only --output NEW_DIRECTORY` freezes the current C# product inputs
instead of pretending the completed, uncommitted parity work is the older Git
commit. Rust is archived from `248c22716dd0cf6fdf0940e8fc0b68b254821aa9`.
Read the build harness help before a real run (omitting `--prepare-only`): builds consume
minutes and substantial scratch space. Keep the resource-heavy build, core
runtime, and native-runtime phases serial. Framework/SDK installation is
outside measured source-build time.

## Production-library operations

See [StackRuntime](../StackRuntime/README.md). Its processes receive the same
JSON fixtures and byte-identical closed SQLite seed database. Model edits,
queries, durable storage and exports are checked for achieved work; timing
definitions and semantic differences are retained with each result.

## Native application measurements

The root controller starts `avalonia/tests/native_session.py --dual-drivers`
and retains its process handle. This owns a nested compositor, separate bus,
private XWayland display and private Cua drivers. No host input/profile/audio
service is involved. A real native measurement requires the host process
namespace, because peer credentials, process identities and application IPC
must agree.

`native_review.py` is plan-only without `--run`:

```sh
python3 avalonia/benchmarks/StackReview/native_review.py --run \
  --session-file OWNED_SESSION_JSON --config CONFIG_JSON --output NEW_DIRECTORY \
  --repeat 5 --switches 100 --idle-seconds 20
```

The config has `rust` and `csharp` entries with `executable`, `library`,
`note_a`, `note_b`, and source/fixture identity metadata. Executables must be
isolated copies under `avalonia/`; libraries must be synthetic copies under
the private session or `avalonia/artifacts/`. Bind the C# DLLs as well as its
apphost. The controller verifies actual screenshots before accepting a run.

Measure three cases separately: a two-note library; a 10,000-note library with
15-paragraph A/B notes; and the same library opening a 3,000-paragraph/20-table
note and switching between that note and an ordinary note. Native A/B fixtures
add equal-length ALPHA/BRAVO prefixes to the 15 paragraph starts. This makes
the actual editor rasters distinguishable without weakening the reference
separation test. Both stacks receive identical database bytes per scenario;
the core-probe fixture remains unchanged.

Trial -1 calibrates visibly distinct, stable A/B target images and is excluded
from launch/close summaries. The earlier small case used the retained prior
calibration implementation; exact harness snapshots are bound per case.
All measured launches require a known requested-note image. Stack order
alternates each trial. B is not opened before the first measured switch in a
fresh measured process; its first-load result is retained separately from
subsequent cached switches. App startup always uses a fresh process with warm
OS/font/GPU caches. There is no system cache drop or reboot-cold claim.

Only Cua Driver performs GUI input. Application invocation and navigation use
the production CLI/instance protocol. Xlib calls are read-only property,
geometry and drawable reads; no XTest, XSendEvent or activation bypass exists.
The driver socket, PID and UID and the compositor/bus peers are attested.
Rust's rich clipboard receives an inherited connection to the private Wayland
compositor, while its GPUI window and Avalonia's window use the same XWayland
display. This mixed clipboard route is disclosed rather than described as
pure X11 production coverage.

A 5 ms poll reads an editor region. It requires two matching target samples;
RGB pixels may differ only within the stated small caret allowance. Distinct
A/B references must be separated by at least four times that allowance. Read
cost and raw samples are preserved. This is a conservative observable raster
endpoint, **not** a photon timestamp, frame-rate benchmark, or isolated GPU
render time. CLI refresh additionally includes client startup, IPC and receipt
handling before observation. Never subtract those phases as if they were
disjoint or use the old GPUI scene/Avalonia CPU-frame timings for a speed ratio.

Close uses a fresh exact-window Cua read and the shared Ctrl+Q shortcut.
Command-to-exit includes driver setup/delivery; a passive exact-window X11
KeyPress/Unmap/Destroy subscriber separates observed key-notification-to-exit
from that overhead. Nominal polling is 5 ms; actual gaps are retained. Missing
notifications remain unverified. Window-removal-to-exit is also recorded.
These are notification-dequeue observations, not app-handler or physical-key
timestamps. The two-note primary run predates the key observer and retains only
command/cleanup observations. These are clean-close measurements unless an independently verified dirty
draft test is explicitly attached. Process PSS/RSS/private memory, CPU time,
thread/FD counts and I/O are separate snapshots. A single idle interval is
descriptive, not a battery-life experiment.

Stop only the controller-owned supervisor after all apps close. Retain its
cleanup receipt and check that its exact child PIDs and private scratch root
are gone.

## Report and validation

The report's presentation lives in `page.py`, `page.css` and `page.js`.
The generated HTML embeds its fonts, styles, scripts and measurement data;
linked evidence files stay beside it in `docs/evidence/stack-efficiency/`.
`report-reproduction-harness.tar.gz` retains this presentation, its exact inputs
and font licenses. The original build/runtime harness archives remain unchanged
as records of the measured experiment.

`report.py --help` combines measured JSON with a reviewed narrative JSON to
produce an offline HTML report, aggregate JSON and CSV. The workload calculator
uses actual per-phase medians and user-adjustable assumed invocation counts;
it does not infer agent token cost or active implementation time.

Regenerate the single-page report from the recorded results below. Run this
from the repository root; it rebuilds the presentation and derived review
JSON/CSV, without rerunning the measurements or building either application.

```sh
python3 avalonia/benchmarks/StackReview/report.py \
  --build avalonia/docs/evidence/stack-efficiency/builds-report.json \
  --runtime avalonia/docs/evidence/stack-efficiency/runtime-library-summary.json \
  --native avalonia/docs/evidence/stack-efficiency/native-small.json \
           avalonia/docs/evidence/stack-efficiency/native-library.json \
           avalonia/docs/evidence/stack-efficiency/native-large.json \
  --cli avalonia/docs/evidence/stack-efficiency/runtime-cli.json \
  --commentary avalonia/docs/evidence/stack-efficiency/analysis.json \
  --output avalonia/docs/STACK-EFFICIENCY.html
```

Check the generated page and run the measurement-helper regression tests:

```sh
python3 avalonia/benchmarks/StackReview/check_page.py --redesigned
python3 -m unittest discover -s avalonia/benchmarks/StackReview -p 'test_*.py'
```

The tests check aggregation/quantiles and raster-fence separation contracts.
They complement actual native pilot verification and measured-output checks.
The page checker verifies navigation, local evidence links, all recorded sample
arrays, the 39 operation groups, source/sample counts and calculator inputs.
Its reference cases use a 0–100 blocking percentage. Theme switching, persistence,
keyboard operation and responsive layouts are verified separately in a browser.
