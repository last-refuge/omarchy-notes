#!/usr/bin/env python3
"""Plan or run isolated, serial build measurements. Never builds or edits the original Rust tree."""
from __future__ import annotations
import argparse
import datetime as dt
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import shutil
import signal
import subprocess
import tarfile
import time
import tomllib
import uuid
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
AVALONIA = ROOT / "avalonia"
FROZEN_RUST = "248c22716dd0cf6fdf0940e8fc0b68b254821aa9"
SKIP = {"bin", "obj", ".cache", ".git", "runs", "__pycache__", "artifacts", "TestResults"}


def digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def inventory(root: Path) -> dict[str, str]:
    return {p.relative_to(root).as_posix(): digest(p) for p in sorted(root.rglob("*"))
            if p.is_file() and p.suffix != ".log" and not any(part in SKIP for part in p.relative_to(root).parts)}


def hardware() -> dict:
    def read(path: str) -> str | None:
        try:
            return Path(path).read_text().strip()
        except OSError:
            return None
    cpu = read("/proc/cpuinfo") or ""
    model = next((line.split(":", 1)[1].strip() for line in cpu.splitlines() if line.startswith("model name")), None)
    memory = read("/proc/meminfo") or ""
    return {"platform": platform.platform(), "kernel": platform.release(), "machine": platform.machine(), "cpu_model": model,
            "cpu_count": os.cpu_count(), "cpu_affinity": sorted(os.sched_getaffinity(0)) if hasattr(os, "sched_getaffinity") else None,
            "ram_memtotal": next((line for line in memory.splitlines() if line.startswith("MemTotal:")), None),
            "cgroup_cpu_max": read("/sys/fs/cgroup/cpu.max"), "cgroup_memory_max": read("/sys/fs/cgroup/memory.max")}


def renderer_versions(source: Path) -> dict:
    result = {}
    for project in source.rglob("*.csproj"):
        for reference in ET.parse(project).getroot().iter("PackageReference"):
            if reference.get("Include") in {"Avalonia", "SkiaSharp", "HarfBuzzSharp"}:
                result[reference.get("Include")] = reference.get("Version") or reference.findtext("Version")
    return result


def native_versions() -> dict:
    result = {}
    for name in ("sqlite3", "fribidi", "fontconfig", "freetype2", "wayland-client", "xkbcommon", "vulkan"):
        version = subprocess.run(["pkg-config", "--modversion", name], capture_output=True, text=True)
        result[name] = version.stdout.strip() if version.returncode == 0 else None
    return result


def incremental_edit(entry: Path, kind: str) -> None:
    source = entry.read_text()
    if kind == "comment":
        changed = source + "\n// Isolated build benchmark edit.\n"
    else:
        import re
        literal = re.search(r'"[^"\n]*Omarchy Notes[^"\n]*"', source)
        if literal is None:
            raise ValueError(f"No compiled diagnostic label found for semantic edit: {entry}")
        value = literal.group().replace("Omarchy Notes", "Omarchy Notes [build comparison]", 1)
        changed = source[:literal.start()] + value + source[literal.end():]
    entry.write_text(changed)


def size(root: Path) -> dict:
    files = [p for p in root.rglob("*") if p.is_file() and not p.is_symlink()] if root.is_dir() else ([root] if root.is_file() else [])
    return {"files": len(files), "bytes": sum(p.stat().st_size for p in files),
            "bytes_without_separate_debug_files": sum(p.stat().st_size for p in files if p.suffix not in {".pdb", ".debug"})}


def text(command: list[str], cwd: Path) -> str:
    return subprocess.check_output(command, cwd=cwd, text=True, stderr=subprocess.STDOUT).strip()


def git_snapshot(ref: str, destination: Path, subtree: str | None = None) -> tuple[str, bytes]:
    revision = text(["git", "rev-parse", "--verify", f"{ref}^{{commit}}"], ROOT)
    command = ["git", "archive", revision]
    if subtree:
        command.extend(["--", subtree])
    archive = subprocess.check_output(command, cwd=ROOT)
    destination.mkdir()
    with tarfile.open(fileobj=io.BytesIO(archive)) as source:
        source.extractall(destination, filter="data")
    if subtree:
        nested = destination / subtree
        for item in list(nested.iterdir()):
            item.rename(destination / item.name)
        nested.rmdir()
    return revision, archive


def baseline() -> dict:
    """Metadata only for live profiles; never reads or opens notebook contents."""
    data = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share"))
    config = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config"))
    paths = [ROOT / "Cargo.toml", ROOT / "Cargo.lock", ROOT / "rust-toolchain.toml", ROOT / "target",
             Path("/usr/bin/omarchy-notes-rust"), Path("/usr/share/doc/omarchy-notes/SOURCE_REVISION"),
             AVALONIA / "src/OmarchyNotes.Avalonia/bin/Release/net10.0/omarchy-notes-avalonia.dll"]
    for edition in ("omarchy-notes-gpui", "omarchy-notes", "omarchy-notes-avalonia"):
        paths.extend(data / edition / name for name in ("library.sqlite3", "library.sqlite3-wal", "library.sqlite3-shm"))
        paths.extend(config / edition / name for name in ("preferences.json", "settings.ini"))
    result = {}
    for path in paths:
        try:
            value = path.stat()
            item = {"exists": True, "bytes": value.st_size, "mtime_ns": value.st_mtime_ns, "mode": value.st_mode}
            if path.name in {"Cargo.toml", "Cargo.lock", "rust-toolchain.toml", "omarchy-notes-avalonia.dll", "omarchy-notes-rust"} and path.is_file():
                item["sha256"] = digest(path)
            result[str(path)] = item
        except FileNotFoundError:
            result[str(path)] = {"exists": False}
    tracked = subprocess.check_output(["git", "ls-files", "-z", "--", "Cargo.toml", "Cargo.lock", "rust-toolchain.toml", "crates", "vendor"], cwd=ROOT).split(b"\0")
    rust_sources = {name.decode(): digest(ROOT / name.decode()) if (ROOT / name.decode()).is_file() else None for name in tracked if name}
    result["rust_tracked_source_inventory"] = {"files": len(rust_sources), "sha256": hashlib.sha256(json.dumps(rust_sources, sort_keys=True).encode()).hexdigest()}
    return result


def primary_artifact(path: Path) -> dict | None:
    primary = path if path.is_file() else path / "omarchy-notes-avalonia.dll"
    if not primary.is_file():
        return None
    return {"path": str(primary), "bytes": primary.stat().st_size, "mtime_ns": primary.stat().st_mtime_ns, "sha256": digest(primary)}


def validate_nuget_cache(source: Path, expected: Path) -> dict:
    found = {}
    for assets in source.rglob("project.assets.json"):
        values = json.loads(assets.read_text())
        folders = [str(Path(path).resolve()) for path in values.get("packageFolders", {})]
        if any(Path(path) != expected.resolve() for path in folders):
            raise ValueError(f"NuGet fallback/cache leaked into sample: {folders}")
        found[assets.relative_to(source).as_posix()] = folders
    if not found:
        raise ValueError("NuGet restore produced no project.assets.json cache receipt")
    return found


def build_environment(directory: Path, run_root: Path, jobs: int) -> dict:
    env = dict(os.environ)
    removed = {"RUSTC", "RUSTDOC", "RUSTUP_TOOLCHAIN", "RUSTC_WRAPPER", "RUSTC_WORKSPACE_WRAPPER", "RUSTFLAGS", "CARGO_ENCODED_RUSTFLAGS", "CARGO_INCREMENTAL", "CARGO_BUILD_TARGET", "CC", "CXX", "CFLAGS", "CXXFLAGS", "CPPFLAGS", "LDFLAGS", "AR", "RANLIB", "NUGET_FALLBACK_PACKAGES", "DOTNET_STARTUP_HOOKS", "BaseOutputPath", "OutputPath", "BaseIntermediateOutputPath", "IntermediateOutputPath", "MSBuildProjectExtensionsPath", "CMAKE_BUILD_PARALLEL_LEVEL", "NUM_JOBS", "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES"}
    for name in list(env):
        if name in removed or name.startswith(("CARGO_PROFILE_", "CARGO_TARGET_", "CARGO_BUILD_")):
            env.pop(name, None)
    env.update(LC_ALL="C", DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", AVALONIA_TELEMETRY_OPTOUT="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_ADD_GLOBAL_TOOLS_TO_PATH="false", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", RUSTUP_AUTO_INSTALL="0", MSBUILDDISABLENODEREUSE="1", NUGET_PACKAGES=str(directory / "nuget-packages"), DOTNET_CLI_HOME=str(directory / "dotnet-home"), CARGO_HOME=str(directory / "cargo-home"), CARGO_TARGET_DIR=str(directory / "cargo-target"), NUGET_HTTP_CACHE_PATH=str(directory / "nuget-http-cache"), NUGET_SCRATCH=str(directory / "nuget-scratch"), CCACHE_DISABLE="1", SCCACHE_DISABLE="1", CARGO_BUILD_JOBS=str(jobs), GIT_CEILING_DIRECTORIES=str(run_root))
    return env


def measure(command: list[str], cwd: Path, env: dict, destination: Path, timeout: int) -> dict:
    if platform.system() != "Linux" or not hasattr(os, "wait4"):
        raise ValueError("This Linux benchmark requires os.wait4 for per-command resource accounting")
    destination.mkdir()
    usage = destination / "time.json"
    started = dt.datetime.now(dt.timezone.utc).isoformat()
    begin = time.monotonic()
    with (destination / "stdout.log").open("wb") as out, (destination / "stderr.log").open("wb") as err:
        previous_handler = signal.getsignal(signal.SIGALRM)
        if signal.getitimer(signal.ITIMER_REAL)[0] != 0:
            raise ValueError("Benchmark requires an unused SIGALRM timer")
        process = subprocess.Popen(command, cwd=cwd, env=env, stdout=out, stderr=err, start_new_session=True)
        def expired(_signal, _frame):
            raise subprocess.TimeoutExpired(command, timeout)
        signal.signal(signal.SIGALRM, expired)
        signal.setitimer(signal.ITIMER_REAL, timeout)
        try:
            _, status, resources = os.wait4(process.pid, 0)
            result = os.waitstatus_to_exitcode(status)
            process.returncode = result
            ended = time.monotonic()
        except BaseException:
            try:
                os.killpg(process.pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
            try:
                process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                os.killpg(process.pid, signal.SIGKILL)
                process.wait()
            raise
        finally:
            signal.setitimer(signal.ITIMER_REAL, 0)
            signal.signal(signal.SIGALRM, previous_handler)
    metrics = {"wall_seconds": ended - begin, "user_seconds": resources.ru_utime,
               "system_seconds": resources.ru_stime, "max_rss_kib": resources.ru_maxrss,
               "exit_code": result, "method": "Linux wait4 rusage; monotonic wall clock"}
    usage.write_text(json.dumps(metrics, indent=2) + "\n")
    return {"command": command, "cwd": str(cwd), "started_utc": started,
            "process_exit_code": result, "metrics": metrics,
            "stdout": str(destination / "stdout.log"), "stderr": str(destination / "stderr.log")}


def run(args: argparse.Namespace) -> None:
    run_root = args.output.resolve()
    allowed = (AVALONIA / "benchmarks" / "runs").resolve()
    if run_root == allowed or not run_root.is_relative_to(allowed) or run_root.exists():
        raise ValueError("Choose a new child directory under avalonia/benchmarks/runs")
    if not args.allow_network:
        raise ValueError("Dependency-cold restore requires explicit --allow-network; installed compiler/SDK caches are retained")
    if shutil.disk_usage(run_root.parent if run_root.parent.exists() else ROOT).free < args.minimum_free_gib * 1024 ** 3:
        raise ValueError(f"Reserve at least {args.minimum_free_gib} GiB before a retained three-trial build run")
    run_root.mkdir(parents=True)
    args.created_run_root = True
    original_before = baseline()
    (run_root / "original-before.json").write_text(json.dumps(original_before, indent=2) + "\n")
    rust_source = run_root / "rust-source"
    rust_revision, rust_archive = git_snapshot(args.rust_ref, rust_source)
    archive = run_root / "rust-source.tar"
    archive.write_bytes(rust_archive)
    cs_source = run_root / "csharp-source"
    cs_revision, cs_archive = git_snapshot(args.csharp_ref, cs_source, "avalonia")
    (run_root / "csharp-source.tar").write_bytes(cs_archive)
    cs_files = inventory(cs_source)
    (run_root / "csharp-source-files.json").write_text(json.dumps(cs_files, indent=2) + "\n")
    # The copied development NuGet config must not silently reuse a global fallback.
    config = run_root / "NuGet.cold.Config"
    config.write_text('<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>\n')
    rust_lock = tomllib.loads((rust_source / "Cargo.lock").read_text())
    report = {"version": 2, "rust_revision": rust_revision, "rust_source_archive_sha256": digest(archive),
              "csharp_revision": cs_revision, "csharp_source_archive_sha256": hashlib.sha256(cs_archive).hexdigest(),
              "harness_sha256": digest(Path(__file__)),
              "csharp_source_inventory_sha256": digest(run_root / "csharp-source-files.json"),
              "host": hardware(), "job_bound": args.jobs, "incremental_edit": args.incremental_edit,
              "native_pkg_config_versions": native_versions(),
              "toolchains": {"dotnet": text([str(args.dotnet), "--info"], cs_source), "rustc": text(["rustc", "-vV"], rust_source), "cargo": text(["cargo", "--version"], rust_source)},
              "renderers": {"csharp_declared": renderer_versions(cs_source),
                            "rust_locked": [{k: p[k] for k in ("name", "version", "source") if k in p} for p in rust_lock["package"] if p["name"] in {"gpui", "gpui_wgpu", "wgpu", "wgpu-hal", "cosmic-text"}]},
              "definitions": {
                  "dependency_cold": "Empty per-trial CARGO_HOME / NUGET_PACKAGES / NUGET_HTTP_CACHE_PATH and DOTNET_CLI_HOME; NuGet HTTP caching and fallback disabled. Includes network dependency restore, excludes installed compiler/SDK download.",
                  "dependency_scope": "Cargo fetch covers the frozen workspace target lock graph, including possible dev/optional entries; dotnet restore covers the selected app project closure. Network restore timings do not represent equal dependency graphs or intrinsic language costs.",
                  "build_cold_target": "First release build after dependency restore; no prior compiled outputs in this trial.",
                  "build_noop": "Repeat the identical release build without source edits or deleting outputs.",
                  "build_incremental": "Change one compiled diagnostic label (or explicit comment-only mode) in the isolated app entry source; verify only that isolated source changed and rebuild with dependency/compiled caches retained. Rust release defaults are retained, not a forced CARGO_INCREMENTAL policy.",
                  "build_warm_clean": "After the stack's standard clean command, rebuild release outputs using populated dependency caches. The command may retain generated/restore metadata; clean is not recursive deletion of all caches.",
                  "memory": "Maximum individual process RSS in KiB reported by Linux wait4 for the command/descendants; not simultaneous aggregate build-tree RSS, a sum of concurrent processes, or retained GUI memory.",
                  "artifacts": "Rust release executable vs C# framework-dependent release build directory, including copied dependencies/native runtimes/fonts; shared .NET runtime is not bundled. Separate PDB/debug files can be excluded, but Rust embedded DWARF remains included. Not an equal packaging claim.",
                  "precompiled_dependencies": "C# restores precompiled Avalonia/Skia/HarfBuzz managed/native packages and uses system SQLite/FriBidi; Rust compiles GPUI/WGPU dependencies and bundled SQLite from source. These ecosystem/distribution differences are not intrinsic language costs.",
                  "build_servers": "Dotnet build servers/shared compiler and Avalonia telemetry collector are disabled; Rust cache wrappers are disabled. Four jobs is a build scheduler bound, not a hard four-CPU affinity limit.",
                  "system_cache": "OS page cache, DNS/TLS/server caches and machine temperature are uncontrolled; no privileged cache dropping. All measured phases are serial; language order alternates by trial.",
                  "renderer": "Build measurements only; no UI responsiveness/IME/AT-SPI/rendering comparison inferred."}, "trials": []}
    def save() -> None:
        temporary = run_root / "report.json.tmp"
        temporary.write_text(json.dumps(report, indent=2) + "\n")
        temporary.replace(run_root / "report.json")
    save()
    for trial in range(args.repeat):
        for language in (["rust", "csharp"] if trial % 2 == 0 else ["csharp", "rust"]):
            directory = run_root / f"trial-{trial + 1}-{language}"
            directory.mkdir()
            source = directory / "source"
            shutil.copytree(rust_source if language == "rust" else cs_source, source)
            env = build_environment(directory, run_root, args.jobs)
            entry = source / ("crates/omarchy-notes/src/main.rs" if language == "rust" else args.csharp_edit_file)
            if not entry.is_file() or not entry.resolve().is_relative_to(source.resolve()):
                raise ValueError(f"Missing or escaping incremental source: {entry}")
            if language == "rust":
                restore = ["cargo", "fetch", "--locked", "--target", "x86_64-unknown-linux-gnu"]
                build = ["cargo", "build", "--release", "--locked", "--offline", "-p", "omarchy-notes-preview", "--bin", "omarchy-notes-rust"]
                clean = ["cargo", "clean", "--release"]
                artifact = directory / "cargo-target/release/omarchy-notes-rust"
            else:
                common = [str(args.dotnet)]
                project = args.csharp_project
                restore = common + ["restore", project, "--locked-mode", "--no-http-cache", "--configfile", str(config), "--disable-build-servers", "-m:1", "-nr:false", "-p:NuGetAudit=false", "-p:RestoreFallbackFolders=", "-p:RestoreAdditionalProjectFallbackFolders="]
                build = common + ["build", project, "-c", "Release", "--no-restore", "--disable-build-servers", f"-m:{args.jobs}", "-nr:false", "-p:UseSharedCompilation=false", "-p:NuGetAudit=false", "-p:EnableSourceControlManagerQueries=false", "-p:SourceRevisionId=" + cs_revision]
                clean = common + ["clean", project, "-c", "Release", "--disable-build-servers", "-m:1", "-nr:false"]
                artifact = source / Path(project).parent / "bin/Release/net10.0"
            record = {"trial": trial + 1, "language": language, "environment_policy": {k: env[k] for k in ("CARGO_HOME", "CARGO_TARGET_DIR", "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "NUGET_SCRATCH", "DOTNET_CLI_HOME", "CARGO_BUILD_JOBS", "GIT_CEILING_DIRECTORIES")}, "phases": {}}
            report["trials"].append(record)
            for phase, command in [("dependency_restore_cold", restore), ("build_cold_target", build), ("build_noop", build), ("build_incremental", build), ("clean", clean), ("build_warm_clean", build)]:
                if phase == "build_incremental":
                    before = inventory(source)
                    incremental_edit(entry, args.incremental_edit)
                    after = inventory(source)
                    changed = {name for name in before.keys() | after.keys() if before.get(name) != after.get(name)}
                    if changed != {entry.relative_to(source).as_posix()}:
                        raise ValueError(f"Unexpected snapshot source changes: {changed}")
                print(f"trial {trial + 1} {language} {phase}", flush=True)
                prior_artifact = primary_artifact(artifact)
                result = measure(command, source, env, directory / phase, args.timeout)
                if phase == "dependency_restore_cold" and language == "csharp" and result["process_exit_code"] == 0:
                    result["verified_package_folders"] = validate_nuget_cache(source, directory / "nuget-packages")
                if phase.startswith("build"):
                    result["artifact"] = size(artifact)
                    result["primary_before"] = prior_artifact
                    result["primary_after"] = primary_artifact(artifact)
                if phase == "clean":
                    result["primary_after"] = primary_artifact(artifact)
                    result["retained_output_directory"] = size(artifact)
                    if result["process_exit_code"] == 0 and result["primary_after"] is not None:
                        result["metrics"]["measurement_error"] = f"Standard clean retained the primary compiled artifact: {artifact}"
                record["phases"][phase] = result
                save()
                if result["process_exit_code"] != 0 or "measurement_error" in result["metrics"]:
                    raise RuntimeError(f"Failed {language}/{phase}; raw logs retained in {directory}")
    original_after = baseline()
    report["status"] = "complete"
    report["original_after"] = original_after
    report["original_metadata_unchanged"] = original_before == original_after
    (run_root / "original-after.json").write_text(json.dumps(original_after, indent=2) + "\n")
    save()
    print(run_root / "report.json")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", action="store_true", help="Actually restore/build; default only prints the plan")
    parser.add_argument("--allow-network", action="store_true", help="Allow cold-cache dependency fetches in isolated caches")
    parser.add_argument("--rust-ref", default=FROZEN_RUST)
    parser.add_argument("--csharp-ref", default="HEAD", help="Exact committed Avalonia snapshot; working changes are excluded")
    parser.add_argument("--dotnet", type=Path, default=Path.home() / ".dotnet/dotnet")
    parser.add_argument("--repeat", type=int, default=3)
    parser.add_argument("--jobs", type=int, default=4)
    parser.add_argument("--timeout", type=int, default=1800)
    parser.add_argument("--minimum-free-gib", type=int, default=80)
    parser.add_argument("--csharp-project", default="src/OmarchyNotes.Avalonia/OmarchyNotes.Avalonia.csproj")
    parser.add_argument("--csharp-edit-file", default="src/OmarchyNotes.Avalonia/Program.cs")
    parser.add_argument("--incremental-edit", choices=["semantic", "comment"], default="semantic")
    parser.add_argument("--output", type=Path, default=AVALONIA / "benchmarks/runs" / (dt.datetime.now().strftime("%Y%m%d-%H%M%S") + "-" + uuid.uuid4().hex[:6]))
    args = parser.parse_args()
    if not 1 <= args.repeat <= 30 or not 1 <= args.jobs <= 64:
        parser.error("repeat must be 1–30 and jobs 1–64")
    if not args.run:
        print(json.dumps({"plan_only": True, "rust_ref": args.rust_ref, "csharp_ref": args.csharp_ref, "repeat": args.repeat, "jobs": args.jobs, "output": str(args.output), "phases": ["dependency_restore_cold", "build_cold_target", "build_noop", "build_incremental", "clean", "build_warm_clean"], "note": "Use --run --allow-network only with a quiet machine. No Rust build or source mutation has occurred."}, indent=2))
        return
    try:
        run(args)
    except BaseException as error:
        run_root = args.output.resolve()
        if getattr(args, "created_run_root", False) and run_root.exists():
            after = baseline()
            (run_root / "original-after.json").write_text(json.dumps(after, indent=2) + "\n")
            if (run_root / "report.json").exists():
                partial = json.loads((run_root / "report.json").read_text())
                partial.update(status="interrupted" if isinstance(error, KeyboardInterrupt) else "failed", failure=f"{type(error).__name__}: {error}", original_after=after)
                if (run_root / "original-before.json").exists():
                    partial["original_metadata_unchanged"] = json.loads((run_root / "original-before.json").read_text()) == after
                (run_root / "report.json").write_text(json.dumps(partial, indent=2) + "\n")
        raise


if __name__ == "__main__":
    main()
