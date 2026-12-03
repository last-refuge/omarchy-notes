# Omarchy Notes — C# / Avalonia comparison implementation

An independent implementation of the **Rust 1.1.0** application at
`248c22716dd0cf6fdf0940e8fc0b68b254821aa9`, for side-by-side stack experiments.
All new source, tests, assets, package metadata and build output live in this
folder. The Rust application, Cargo workspace, installer and release files are
unchanged.

This comparison version is **0.1.0**. The audited Rust 1.1.0 feature workflows
are implemented and the final Release suite passes **161 tests**. Native
clipboard, text input, accessibility, theme refresh and portal checks have
recorded evidence. See [the parity matrix](docs/PARITY.md) and
[validation](docs/VALIDATION.md) for the exact scope and measured performance
differences; feature coverage does not imply identical backend performance.

## Build and run

Requires the .NET **10.0.404** SDK, native SQLite, FriBidi (`libfribidi.so.0`) for Unicode PDF layout, and the normal Avalonia Linux
libraries (X11/XWayland, fontconfig, FreeType and a graphics driver). Versions are
pinned; NuGet dependency lockfiles are included. There is no Rust, Qt, browser or
paid rich-editor dependency in this implementation.

From this directory:

```sh
./scripts/dotnet restore OmarchyNotes.slnx --locked-mode --disable-build-servers -m:1 -nr:false
./scripts/dotnet build OmarchyNotes.slnx -c Release --no-restore --disable-build-servers -m:1 -nr:false
./scripts/dotnet run --project src/OmarchyNotes.Avalonia -c Release --no-build -- --demo --reference
```

The wrapper finds `~/.dotnet/dotnet` when that contains an installed .NET 10 SDK,
otherwise uses `dotnet` on PATH. Set `DOTNET_SDK_PATH` to override it. It confines
CLI and HTTP caches to `.cache/`. Normal restore may use an existing package cache;
the cold-build benchmark disables that fallback explicitly.

For your own **separate** Avalonia profile:

```sh
./scripts/dotnet run --project src/OmarchyNotes.Avalonia -c Release --no-build
```

Application identity: `org.omarchy.Notes.Avalonia`; executable:
`omarchy-notes-avalonia`. Default data is
`$XDG_DATA_HOME/omarchy-notes-avalonia` (normally
`~/.local/share/omarchy-notes-avalonia`); preferences use the corresponding XDG
config directory. Demo mode creates a disposable library. This implementation
refuses the live Rust profile. Use verified library copies when testing storage
interchange. Its desktop file and icon are in `packaging/`; nothing is installed
or registered automatically, and existing shortcuts are not changed.

The application contains rich formatting, live Markdown shortcuts, lists,
checklists, quotations, editable tables, links, images/files, per-note undo,
autosave, save-failure recovery, folders, pins, prefix search, sorting, Recently
Deleted, Quick Note, CLI capture, import/export and library backups. Quotations
require the same explicit backed-up schema upgrade as Rust. Tags, Smart Folders,
gallery and other interfaces deferred by Rust remain outside the comparison.

## CLI and repeatable data

```sh
./scripts/dotnet src/OmarchyNotes.Avalonia/bin/Release/net10.0/omarchy-notes-avalonia.dll --help
./scripts/dotnet src/OmarchyNotes.Avalonia/bin/Release/net10.0/omarchy-notes-avalonia.dll --quick-note
./scripts/dotnet src/OmarchyNotes.Avalonia/bin/Release/net10.0/omarchy-notes-avalonia.dll --data-dir /tmp/avalonia-notes-test --capture 'A thought to keep'
```

Capture accepts UTF-8 stdin with `--capture -`, idempotent retries with
`--request-id UUID`, and durable receipt queries with `--capture-status UUID`.
`--backup NEW_DIRECTORY`, `--inspect-backup DIRECTORY` and
`--restore DIRECTORY --data-dir NEW_DIRECTORY` also run without a desktop.
Window launches and capture requests forward to this implementation's private
per-library socket. Rust and Avalonia can run simultaneously with separate
profiles.

The frozen `fixtures/` contain sample JSON, a copied legacy-compatible SQLite
library and media. Tests copy them again into disposable libraries. They are
never opened as user profiles. Document and backup interchange preserve unknown
metadata, merged cells, revisions and asset bytes; lossy portable exports are
labelled separately from exact backups.

## Validation

The [validation record](docs/VALIDATION.md) contains focused .NET tests,
separate-process fault checks, CLI/exchange workflows, native UI receipts and
measured runtime limits. Build measurements have their own source snapshots and
raw receipts.

```sh
./scripts/dotnet test OmarchyNotes.slnx -c Release --no-restore --disable-build-servers -m:1 -nr:false
./scripts/dotnet run --project benchmarks/ExchangeChecks -c Release --no-build -- artifacts/exchange-check-new
python3 tests/check_cli.py
python3 benchmarks/test_compare_builds.py
```

Tests exercise real SQLite transactions, JSON preservation, capture receipts,
backups, rich-editor behavior, native Avalonia text input and Skia headless
rendering. The .NET test runner uses local loopback IPC. A restricted sandbox may
need permission for that local socket. These tests do not establish native IME,
screen-reader, compositor, scaling, portal or large-library performance parity.
No dictation or audible screen-reader testing is started.

## Measure the stacks

```sh
python3 benchmarks/compare_builds.py
# A full comparison downloads isolated dependencies and performs multiple builds:
python3 benchmarks/compare_builds.py --run --allow-network --csharp-ref COMMIT --repeat 3 --jobs 4
```

Read [the measurement protocol](benchmarks/README.md) first. It snapshots both
implementations, builds the frozen Rust revision in a separate directory, and
records raw measurements and source/toolchain identities. It never uses or
modifies the existing Rust target directory. Restore, first build, no-op rebuild,
source-edit rebuild, dependency-warm clean rebuild, peak build RSS and output
sizes are separate measurements.

The selected Avalonia Linux backend is **X11/XWayland**; the reference GPUI app
uses Wayland. C# binds the system SQLite library; Rust builds its bundled SQLite.
Record these native-library versions for runtime or packaging comparisons. Avalonia's normal release output is managed code and uses a shared
.NET runtime, while the Rust output is native code. Those are explicit variables
in the experiment. Keep renderer, runtime packaging, compiler caches, font/data
fixtures, build parallelism and hardware recorded. Gate conclusions on matched
features and correctness: an unfinished or differently packaged implementation
cannot demonstrate an inherent advantage for a language or UI stack.

For a self-contained deployment measurement, publish separately and include the
runtime in artifact-size accounting:

```sh
./scripts/dotnet publish src/OmarchyNotes.Avalonia -c Release -r linux-x64 --self-contained true -o artifacts/publish/linux-x64
```

This is distinct from the framework-dependent build benchmark. Native AOT is
not silently enabled or compared as if it were the same configuration.
