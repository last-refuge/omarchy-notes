# Isolated stack measurements

`compare_builds.py` defaults to printing a plan. It never builds or modifies the
existing Rust checkout. A real run archives frozen Rust revision
`248c22716dd0cf6fdf0940e8fc0b68b254821aa9` and snapshots the Avalonia tree into a
new directory below `benchmarks/runs/`.

```sh
python3 avalonia/benchmarks/compare_builds.py
# Only after sources are frozen and the machine is idle:
python3 avalonia/benchmarks/compare_builds.py --run --allow-network --repeat 3 --jobs 4
```

Each trial has separate empty Cargo/NuGet/SDK-user caches. The installed Rust
toolchain and .NET SDK themselves are retained; their download is excluded.
NuGet global fallback folders are disabled for measurement. Dependency restore,
first release build, unchanged rebuild, compiled diagnostic-label app source rebuild (or explicit comment-only mode), clean,
and dependency-warm clean rebuild have independent raw receipts. Language order
alternates between trials. Linux wait4 records monotonic wall/user/system seconds and maximum
resident KiB. Logs and completed phase results survive failures; cancellation
stops only the benchmark's own process group.

Cargo fetch covers the frozen workspace target lock graph, including possible
dev/optional packages; .NET restore covers the selected app project closure.
Their network restoration phases do not compare equal dependency graphs.

The JSON records compiler/SDK and locked renderer versions, source hashes,
commands, cache policies, timings, artifact file counts/bytes and debug-excluded
bytes. C# output is framework-dependent and includes copied dependencies and
native runtime files; the shared .NET runtime is not included. Rust's metric is
its executable. These are build-output measurements, not equivalent installer
sizes. OS page caches and thermal/network conditions are uncontrolled. The
harness does not claim GUI latency, memory retention, input, accessibility or
visual parity from build timing. No full comparison has been run yet.

SQLite is another explicit variable: the C# implementation uses native system
SQLite through P/Invoke, while the frozen Rust app uses the bundled SQLite from
its locked rusqlite dependency. Record native versions before runtime/database
comparisons. C# restores precompiled framework packages while GPUI is compiled
from pinned source; build results describe these complete stack distributions,
not an isolated measurement of language compiler speed.
