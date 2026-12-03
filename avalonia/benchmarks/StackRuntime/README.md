# Matched production-library measurements

These opt-in probes exercise unchanged production Rust and C# APIs through
separate external executables. They never patch the Rust source, create a Rust
workspace target, open live libraries, send GUI input, or start audio services.
Freeze both source snapshots first; serialize these runs with other builds and
runtime benchmarks.

```sh
python3 avalonia/benchmarks/StackRuntime/run.py prepare \
  --output /absolute/new/output \
  --rust-source /absolute/frozen/rust-source \
  --csharp-source /absolute/frozen/csharp-source
python3 avalonia/benchmarks/StackRuntime/run.py media --output /absolute/new/output
python3 avalonia/benchmarks/StackRuntime/run.py build \
  --output /absolute/new/output \
  --cargo-home /absolute/frozen/cargo-cache \
  --cargo-target /absolute/owned/benchmark-target \
  --nuget-packages /absolute/frozen/nuget-cache
python3 avalonia/benchmarks/StackRuntime/run.py run \
  --output /absolute/new/output --repeat 3
```

`media` generates one deterministic incompressible 32 MiB attachment outside all
timed work. Run this setup after the isolated build measurement slot is free.
Both applications cap individual attachments/imports at 32 MiB, so a 100 MiB
single-file import would exercise rejection instead of useful throughput.

`prepare` creates matched UTF-8 JSON fixtures (15, 1,000 and 3,000 paragraphs; the last
also contains 20 3×3 tables), one closed 10,000-note SQLite seed database, separate
closed native-test template copies, and standalone probe projects. Seed database
creation is setup outside the measured phases. The native manifest identifies
the same A/B/large notes in each copy; its existence proves no GUI timings.

`build` is setup outside the measured production operations. It uses the frozen
Rust lock graph offline, adds only the standalone root package, and references
frozen C# projects. The selected Cargo target must be an owned benchmark target.
Do not point it at the existing Rust target or installed application. The .NET
probe uses the normal framework-dependent Release configuration. NuGet audit is
disabled for deterministic offline setup; this is not a vulnerability audit.

`run` alternates Rust/C# order across fresh processes. Each receives a fresh copy
of the exact same seed database. It records per-operation wall samples and exact
model revision/cardinality/replay checks. Five parse/serialize warmups, 20 model
edits, 20 queries, and five format conversions are disclosed. These bounded
warmups are not a guarantee of fully optimized .NET tiered-JIT steady state.
Normal production GC/JIT settings are retained, with no artificial GC inside
timed loops. OS filesystem caches are warm/uncontrolled, not reboot-cold.

The workloads include validated parsing, serialization, model construction,
selecting stable first/last leaves and inserting one character, undo/redo,
200-row metadata/FTS pages, 10,000 full document reads, durable 50 creates and 50
saves, PDF publication, and closing/reopening storage. History buffers may retain
different numbers of undo entries under their 32 MiB limits; measured replay
counts are disclosed rather than quietly changing those limits. Source code
representations, JSON validators, storage wrappers, and SQLite versions differ;
these are implementation/stack comparisons, not isolated language-compiler tests.

Each process also measures one 32 MiB attachment import, importing the same bytes
again, the two note saves that insert those separate attachment identities, a
closed-library backup, backup verification, and restore to a new library. Each
workflow has one sample per fresh process (three independent processes by
default), rather than presenting internal loops as independent full copies.
Verification requires exactly 10,050 notes, one physical content-addressed blob,
two attachment rows and the exact original SHA-256 in source, backup and restored
libraries. This is a 32 MiB media workflow, not a 1 GiB corpus stress test.
The closed-backup row follows the real CLI setup: C# constructs/validates a
LibraryStore before Backup, while Rust's closed-library backup acquires its
ownership directly. Both perform their production validation and durability
steps; their numbers reflect those complete implementation choices.

Only monotonic operation duration and achieved work are directly paired. Rust
history allocation accounting and C# serialized-history accounting are different
definitions. C# managed allocation/GC data is diagnostic only; neither is a
native process-memory ratio. RSS at phase boundaries is a process snapshot, not
proof of live object size or peak simultaneous memory. A warmed filesystem open
that validates a database is distinct from process launch to visible GUI. PDF
engines may paginate differently; inspect page counts and extracted content
before comparing their throughput. Existing headless GPUI scene-building times
and Avalonia CPU framebuffer times also have different endpoints and must not
be converted into renderer-speed ratios.

PDF publication has an additional durability difference: Rust explicitly syncs
the temporary file before publication. C# closes its PDF stream and renames the
file without an explicit fsync. The PDF row therefore compares the actual
production APIs and must not be called equal-durability export throughput.
