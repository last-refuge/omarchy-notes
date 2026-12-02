# Build comparison

The actual three-trial comparison is pending the final native-check checkpoint
and an exclusive measurement slot. No timings are reported yet.

## Frozen inputs

| Input | Value |
| --- | --- |
| Rust application | Rust 1.1.0, commit `248c22716dd0cf6fdf0940e8fc0b68b254821aa9` |
| C# application | Final validated commit to be recorded before measurement |
| C# framework | Avalonia 12.2.1, SkiaSharp 3.119.4; exact locked packages recorded in raw report |
| Rust toolchain | Pinned Rust 1.99.0; full compiler/LLVM version recorded per run |
| C# SDK | Installed .NET SDK 10.0.404, pinned by `global.json` |
| Machine | Intel Core Ultra X7 358H, 16 logical CPUs, 65,320,864 KiB RAM |
| OS | Linux x86_64, kernel `7.3.6-1-omarchy`; exact run metadata retained |
| Parallelism | Four build-scheduler jobs; no CPU-affinity restriction |

Both source inputs come from exact Git archives, excluding dirty and untracked
files. Every trial has its own Cargo dependency/target and NuGet package/HTTP/SDK
user directories under `avalonia/benchmarks/runs/`. The existing Rust checkout,
outputs, installed binary and live profiles are not used for compilation. Their
source/output hashes and profile metadata are compared before and after.

## Procedure

Three serial trials alternate stack order: Rust then C#, C# then Rust, Rust then
C#. Each stack executes the following phases in order:

| Phase | Definition |
| --- | --- |
| Dependency cold | Restore into empty trial-owned dependency caches over the network; installed compilers/SDKs are retained |
| First build | Release build with no previously compiled trial outputs |
| No-op | Repeat the same build without editing or removing outputs |
| Incremental | Change one compiled diagnostic label in the isolated app entry source and rebuild |
| Clean | Run the stack's ordinary clean command and verify its primary output was removed |
| Dependency warm clean build | Rebuild after ordinary clean, retaining dependency caches and any generated/restore metadata the clean command leaves |

The harness records exact commands, timestamps, raw stdout/stderr, monotonic wall
time, Linux `wait4` user/system time and maximum individual process RSS, output
bytes, and primary artifact hashes/mtimes. This is not aggregate memory of the
simultaneously resident compiler process tree. Build servers, shared C# compilation, telemetry and external
compiler-cache wrappers are disabled. Inherited profile/compiler/output flags
are cleared. Source-control discovery cannot escape into the original checkout.

```sh
python3 avalonia/benchmarks/compare_builds.py --run --allow-network \
  --rust-ref 248c22716dd0cf6fdf0940e8fc0b68b254821aa9 \
  --csharp-ref FINAL_VALIDATED_COMMIT --repeat 3 --jobs 4 \
  --output avalonia/benchmarks/runs/full-3x4
python3 avalonia/benchmarks/summarize_builds.py \
  avalonia/benchmarks/runs/full-3x4/report.json
```

## Results

Pending actual measurements. The completed report will retain every sample and
give median, range, sample standard deviation and coefficient of variation for
wall/user/system time and maximum RSS. Failed or interrupted phases will remain
in the raw record and will not be counted as successful timing samples.

## Limits of the comparison

C# restores precompiled Avalonia/Skia/HarfBuzz packages; Rust compiles its pinned
GPUI/WGPU dependencies and bundled SQLite from source. C# uses system SQLite
and native FriBidi for PDF bidirectional run ordering.
Cargo's target-filtered workspace fetch and the selected C# app closure are
different dependency graphs. Restore and build results therefore describe these
complete stack distributions, not an isolated language-compiler comparison.

C# artifact bytes describe its framework-dependent build directory with copied
managed/native dependencies and fonts, excluding the shared .NET runtime. Rust
artifact bytes describe its executable, including embedded line-table debug
data. Separately excluded PDB/debug files do not strip embedded Rust DWARF. These
figures do not compare equivalent installers or installed runtime footprints.

The OS page cache, network/server caches, thermal state and machine background
activity are not forcibly controlled. Native UI, accessibility, IME, rendering
and large-document runtime results belong to the separate validation evidence;
build speed does not establish feature parity or an intrinsic stack advantage.
