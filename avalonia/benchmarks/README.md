# Isolated stack measurements

`compare_builds.py` defaults to printing a plan. It never builds or modifies the
existing Rust checkout. A real run archives frozen Rust revision
`248c22716dd0cf6fdf0940e8fc0b68b254821aa9` and an exact committed Avalonia
`--csharp-ref` into a new directory below `benchmarks/runs/`. Dirty and untracked
files are excluded from both source snapshots.

```sh
python3 avalonia/benchmarks/compare_builds.py
# Only after sources are frozen and the machine is idle:
python3 avalonia/benchmarks/compare_builds.py --run --allow-network --csharp-ref COMMIT --repeat 3 --jobs 4
```

Each trial has separate empty Cargo/NuGet/SDK-user caches. The installed Rust
toolchain and .NET SDK themselves are retained; their download is excluded.
NuGet global fallback folders are disabled for measurement. Dependency restore,
first release build, unchanged rebuild, compiled diagnostic-label app source rebuild (or explicit comment-only mode), clean,
and dependency-warm clean rebuild have independent raw receipts. Language order
alternates between trials. Linux wait4 records monotonic wall/user/system seconds and maximum
individual process resident KiB, not simultaneous aggregate build-tree memory.
Logs and completed phase results survive failures; cancellation
stops only the benchmark's own process group.

**Memory limitation:** the controller holds source-archive bytes in memory.
Linux child `wait4` maximum RSS can therefore include a pre-exec/fork launch
floor. In the completed three-trial run every C# phase, including no-op/clean,
reported the same 334,856 KiB. Treat this run's RSS values as **non-comparable**;
they do not establish the compiler's independent peak and must not be used for
memory ratios or a stack-memory advantage. Raw values are retained. A future
memory study needs a separately validated lightweight measurement launcher;
wall/user/system timing and output accounting are distinct from that issue.
No-op and semantic edit phases retain primary artifact hashes/mtimes. Original
source/output hashes and live-profile metadata are compared before/after; live
notebook contents are never read. NuGet assets files must confirm that no global
package fallback was used. Background compiler servers, telemetry and workload
update helpers are disabled for the measurements. Inherited compiler/profile
flags and output overrides are cleared. Git discovery stops at the isolated run
root, and C# assembly metadata uses the archived commit rather than an ancestor
checkout. Standard clean commands must remove each primary compiled artifact;
retained output bytes are recorded. Generated/restore metadata may remain after
a standard clean.

Cargo fetch covers the frozen workspace target lock graph, including possible
dev/optional packages; .NET restore covers the selected app project closure.
Their network restoration phases do not compare equal dependency graphs.

The JSON records compiler/SDK and locked renderer versions, source hashes,
commands, cache policies, timings, artifact file counts/bytes and debug-excluded
bytes. C# output is framework-dependent and includes copied dependencies and
native runtime files; the shared .NET runtime is not included. Rust's metric is
its executable, including embedded line-table debug data. Separate PDB/debug-file
exclusion is reported, not falsely described as stripping embedded Rust DWARF.
These are build-output measurements, not equivalent installer
sizes. OS page caches and thermal/network conditions are uncontrolled. The
harness does not claim GUI latency, memory retention, input, accessibility or
visual parity from build timing. Reserve about 80 GiB for three retained trials;
each trial's caches and targets are independent. After a completed run:

```sh
python3 avalonia/benchmarks/summarize_builds.py avalonia/benchmarks/runs/RUN/report.json
```

The summary retains sample counts, individual values, mean/median/range, sample
standard deviation and CV. Do not turn the precompiled NuGet versus source-built
GPUI distribution difference into a universal language conclusion.

SQLite is another explicit variable: the C# implementation uses native system
SQLite through P/Invoke, while the frozen Rust app uses the bundled SQLite from
its locked rusqlite dependency. Record native versions before runtime/database
comparisons. C# restores precompiled framework packages while GPUI is compiled
from pinned source; build results describe these complete stack distributions,
not an isolated measurement of language compiler speed.

## Private native services

`native/private_services.py` is an opt-in helper for the controller-owned private
desktop. `prepare` writes only its scratch Pinyin profile and an invocation
receipt. `run-fcitx` and `run-orca` are foreground commands for the controller to
start and stop; neither sends input. Fcitx disables all addons and enables only
the named Pinyin/X11/IBus subset, excluding dictation and cloud addons. Orca 51.2
retains actual event and utterance generation with speech-server initialization,
sound playback and braille initialization disabled before the engine starts.
It logs only the supplied private application's PID, requires its explicit
synthetic profile, checks private socket peer identities, and stops after a
bounded duration. This silent diagnostic does not replace human screen-reader
acceptance. Do not start native services during build measurements.
