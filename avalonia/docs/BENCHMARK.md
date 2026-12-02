# Build comparison

On this machine, the C# application's median first Release build took **4.897 seconds**, against **227.937 seconds** for the Rust application. The median one-label source rebuild took **1.061 seconds for Rust** and **2.372 seconds for C#**. These are measured workflows for the two application stacks; dependency distribution and incremental compilation boundaries differ.

All **36 phases completed successfully**, without retries or source fixes, on 2026-12-02. Measurements ran serially from 13:22:03 to 13:49:23 MST (America/Phoenix; 20:22:03–20:49:23 UTC). Each phase has three samples. The [portable raw report](evidence/build-comparison-88547ba-report.json) preserves commands, timings, cache paths, source identity and before/after receipts; the [summary JSON](evidence/build-comparison-88547ba-summary.json) contains every wall/user/system/RSS sample, mean, median, range, sample standard deviation and CV. Only host path strings are normalized to `$CHECKOUT` and `$HOME` in the published copy. The exact local raw report SHA-256 is `d2de2573bc4b9f652cf402dbfdd29a5bd3f7a54063a03f2b1f5ff64c0015fc86`.

## Frozen inputs and machine

| Input | Measured value |
| --- | --- |
| Rust source | Rust 1.1.0, commit `248c22716dd0cf6fdf0940e8fc0b68b254821aa9` |
| C# source | Commit `88547ba31282ea5ff257dd3771c5ddf814b42c71` |
| Rust framework | GPUI/WGPU from Zed commit `a84689073d296dfd39987bc7dd478e43ef76d83a`, Linux Wayland/X11 enabled |
| C# framework | Avalonia 12.2.1; SkiaSharp 3.119.4; HarfBuzzSharp 8.3.1.1 |
| Rust tools | rustc/cargo 1.99.0; LLVM 23.1.1 |
| C# tools | .NET SDK 10.0.404; MSBuild 18.9.15; runtime 10.0.15 |
| Machine | Intel Core Ultra X7 358H; 16 logical CPUs; 65,320,864 KiB RAM |
| OS | Linux x86_64, kernel `7.3.6-1-omarchy`, glibc 2.44 |
| Parallelism | Four build-scheduler jobs; all 16 CPUs available; not a four-CPU affinity cap |

Exact native versions are retained in the raw report: system SQLite 3.54.1, FriBidi 1.0.18, Fontconfig 2.18.4, FreeType pkg-config 26.7.20, Wayland 1.26.0, xkbcommon 1.13.2 and Vulkan headers/loader metadata 1.4.363.

## Wall-time results

The ratio is **Rust median / C# median**: values below 1 mean the measured Rust workflow took less time. It is a ratio of medians, not a language-speed claim.

| Build workflow | Rust median seconds | C# median seconds | Rust / C# |
| --- | ---: | ---: | ---: |
| First Release build | 227.937 | 4.897 | 46.54 |
| No-op build | 0.253 | 0.885 | 0.29 |
| One-label source edit | 1.061 | 2.372 | 0.45 |
| Dependency-warm clean build | 231.142 | 5.167 | 44.74 |

Every wall-time sample follows, in seconds. SD is sample standard deviation; CV is SD divided by mean. Three samples describe this run's variation and do not establish a population-level statistical claim.

| Phase | Stack | Trial 1 | Trial 2 | Trial 3 | Median | Range | SD | CV |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Dependency cold restore | Rust | 59.862 | 64.140 | 72.764 | 64.140 | 59.862–72.764 | 6.572 | 10.02% |
| Dependency cold restore | C# | 5.743 | 5.873 | 6.008 | 5.873 | 5.743–6.008 | 0.132 | 2.25% |
| First Release build | Rust | 225.912 | 227.937 | 228.483 | 227.937 | 225.912–228.483 | 1.355 | 0.60% |
| First Release build | C# | 4.732 | 4.897 | 4.989 | 4.897 | 4.732–4.989 | 0.131 | 2.68% |
| No-op build | Rust | 0.295 | 0.252 | 0.253 | 0.253 | 0.252–0.295 | 0.025 | 9.23% |
| No-op build | C# | 0.885 | 0.824 | 0.901 | 0.885 | 0.824–0.901 | 0.041 | 4.67% |
| One-label source edit | Rust | 1.007 | 1.061 | 1.066 | 1.061 | 1.007–1.066 | 0.033 | 3.17% |
| One-label source edit | C# | 2.459 | 2.372 | 2.274 | 2.372 | 2.274–2.459 | 0.093 | 3.92% |
| Standard clean | Rust | 0.198 | 0.207 | 0.298 | 0.207 | 0.198–0.298 | 0.055 | 23.57% |
| Standard clean | C# | 0.478 | 0.477 | 0.456 | 0.477 | 0.456–0.478 | 0.012 | 2.65% |
| Dependency-warm clean build | Rust | 231.142 | 230.265 | 231.364 | 231.142 | 230.265–231.364 | 0.581 | 0.25% |
| Dependency-warm clean build | C# | 5.167 | 5.121 | 5.175 | 5.167 | 5.121–5.175 | 0.029 | 0.57% |

Restore is separate from compilation. Cargo fetch covers the frozen target-filtered workspace lock graph, including possible dev/optional entries. NuGet restore covers the selected app-project closure. Network download graphs differ, and server/DNS/TLS caches are uncontrolled.

## CPU time and reported memory

These are medians; every raw sample and its distribution is in the summary JSON. User/system seconds accumulate CPU work and can exceed elapsed wall time under parallel compilation.

| Phase | Stack | User seconds | System seconds | Reported maximum process RSS, KiB |
| --- | --- | ---: | ---: | ---: |
| First Release build | Rust | 867.835 | 43.546 | 1,260,528 |
| First Release build | C# | 8.306 | 0.730 | 334,856 |
| No-op build | Rust | 0.181 | 0.071 | 336,720 |
| No-op build | C# | 0.596 | 0.086 | 334,856 |
| One-label source edit | Rust | 1.626 | 1.658 | 1,261,996 |
| One-label source edit | C# | 4.112 | 0.465 | 334,856 |
| Dependency-warm clean build | Rust | 879.471 | 44.915 | 1,260,340 |
| Dependency-warm clean build | C# | 10.126 | 0.749 | 334,856 |

**RSS is non-comparable in this run:** these are the raw Linux `wait4` values, not simultaneous aggregate build-tree memory. All C# phases, including no-op and clean, reported exactly 334,856 KiB. The controller held source archives in memory, so a pre-exec/fork launch floor can dominate this value. These samples do not establish an independent C# compiler peak or a comparative memory advantage. No RSS ratios are inferred. Wall/user/system timings remain the measured command timings.

## Build-output bytes

These are outputs after each dependency-warm clean build, with the planned diagnostic-label edit still present. They are not equivalent installed distributions.

| Trial | Output | Files | Full bytes | Bytes excluding separate `.pdb` / `.debug` files |
| --- | --- | ---: | ---: | ---: |
| 1 | Rust executable | 1 | 284,603,272 | 284,603,272 |
| 2 | Rust executable | 1 | 284,601,536 | 284,601,536 |
| 3 | Rust executable | 1 | 284,600,656 | 284,600,656 |
| 1 | C# build directory | 81 | 594,539,993 | 276,074,717 |
| 2 | C# build directory | 81 | 594,539,993 | 276,074,717 |
| 3 | C# build directory | 81 | 594,539,993 | 276,074,717 |

The C# directory includes copied framework/native libraries for multiple RIDs, including Windows x86/x64/ARM64 Skia and HarfBuzz PDBs and Linux/macOS native libraries. Its full 594,539,993-byte output is not merely the managed application DLL. Removing separately counted debug files leaves 276,074,717 bytes, which still includes other-platform dependencies. The shared .NET runtime and system SQLite/FriBidi are excluded. No RID-specific `dotnet publish` was measured.

Rust's roughly 284.6 MB executable is unstripped Release build output with embedded line-table DWARF. Its debug-excluded column still includes that embedded data; it is not the size of the installed, stripped package binary. Shared system libraries/fonts are not bundled by this executable measurement. No stripping, repackaging or deployment-size inference was added to the benchmark.

## Procedure and preservation

Both inputs came from exact Git archives, excluding dirty/untracked files. Each stack/trial had separate empty Cargo dependency/target and NuGet package/HTTP/SDK-user directories under `avalonia/benchmarks/runs/full-3x4/`. Installed compilers/SDKs were retained. NuGet HTTP caching/global fallback was disabled, and generated assets receipts confirmed the private package directory. Build servers, shared C# compilation, telemetry and external compiler-cache wrappers were disabled. Inherited profile/compiler/output flags were cleared; Git discovery could not escape into the original checkout.

Trials alternated stack order: Rust/C#, C#/Rust, Rust/C#. Each stack ran cold dependency restore, first Release build, no-op, one compiled diagnostic-label edit, standard clean, then a dependency-warm clean build. No-op primary hashes and mtimes stayed unchanged; each planned source edit changed the primary artifact. All six standard cleans removed the primary compiled output. Standard clean may retain generated/restore metadata; it is not recursive deletion of all caches. Rust release defaults were retained, including its ordinary release incremental policy. The entry label is in a separate Rust binary crate but in the C# application assembly, so this edit does not predict the cost of editing arbitrary editor/storage code.

The raw report's `original_metadata_unchanged` is **true**. Before/after receipts match for all 204 tracked Rust workspace/vendor source files (aggregate SHA-256 `3d77ee81d621cb9a80352cc337bf9c28a408fb64f8f302a12ebb7dbedb35c444`), original manifests/toolchain, the existing C# output, installed Rust binary and live-profile metadata. The original root `target/` remained absent. Installed Rust SHA-256 remained `7ccc40b5786e58689562870b842c5ae418f0d50e6a2ddc4f0e7b8f6efa6c2c0a`. Live notebook contents were never read. Original profiles were not used for builds.

The exact raw report, per-command `time.json`, stdout/stderr, source archives and private caches/targets remain in the ignored [local run directory](../benchmarks/runs/full-3x4/). No benchmark child remains running.

```sh
python3 avalonia/benchmarks/compare_builds.py --run --allow-network \
  --rust-ref 248c22716dd0cf6fdf0940e8fc0b68b254821aa9 \
  --csharp-ref 88547ba31282ea5ff257dd3771c5ddf814b42c71 \
  --repeat 3 --jobs 4 --output avalonia/benchmarks/runs/NEW_EMPTY_RUN
python3 avalonia/benchmarks/summarize_builds.py \
  avalonia/benchmarks/runs/NEW_EMPTY_RUN/report.json
```

## Interpretation limits

C# restores precompiled Avalonia/Skia/HarfBuzz packages. Rust compiles pinned GPUI/WGPU dependencies and bundled SQLite from source; C# uses system SQLite and native FriBidi for PDF bidi ordering. The result describes these complete application-stack distributions. It does not isolate language compiler performance.

The OS page cache, remote caches and thermal state were not forcibly controlled. Build timing does not establish UI responsiveness, accessibility, IME, font coverage or complete behavioral parity. Those are separate runtime/native checks with their own documented limits. No additional publish workload or memory benchmark was substituted for this run.
