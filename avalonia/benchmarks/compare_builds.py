#!/usr/bin/env python3
"""Plan or run isolated, serial build measurements. Never builds or edits the original Rust tree."""
from __future__ import annotations
import argparse
import datetime as dt
import hashlib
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
            "bytes_without_debug_symbols": sum(p.stat().st_size for p in files if p.suffix not in {".pdb", ".debug"})}


def text(command: list[str], cwd: Path) -> str:
    return subprocess.check_output(command, cwd=cwd, text=True, stderr=subprocess.STDOUT).strip()


def measure(command: list[str], cwd: Path, env: dict, destination: Path, timeout: int) -> dict:
    if platform.system() != "Linux" or not hasattr(os, "wait4"):
        raise ValueError("This Linux benchmark requires os.wait4 for per-command resource accounting")
    destination.mkdir()
    usage = destination / "time.json"
    started = dt.datetime.now(dt.timezone.utc).isoformat()
    begin = time.monotonic()
    with (destination / "stdout.log").open("wb") as out, (destination / "stderr.log").open("wb") as err:
        process = subprocess.Popen(command, cwd=cwd, env=env, stdout=out, stderr=err, start_new_session=True)
        try:
            while True:
                waited, status, resources = os.wait4(process.pid, os.WNOHANG)
                if waited:
                    result = os.waitstatus_to_exitcode(status)
                    process.returncode = result
                    break
                if time.monotonic() - begin > timeout:
                    raise subprocess.TimeoutExpired(command, timeout)
                time.sleep(.01)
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
    metrics = {"wall_seconds": time.monotonic() - begin, "user_seconds": resources.ru_utime,
               "system_seconds": resources.ru_stime, "max_rss_kib": resources.ru_maxrss,
               "exit_code": result, "method": "Linux wait4 rusage; monotonic wall clock"}
    usage.write_text(json.dumps(metrics, indent=2) + "\n")
    return {"command": command, "cwd": str(cwd), "started_utc": started,
            "process_exit_code": result, "metrics": metrics,
            "stdout": str(destination / "stdout.log"), "stderr": str(destination / "stderr.log")}


def snapshot_cs(destination: Path) -> dict:
    before = inventory(AVALONIA)
    destination.mkdir()
    for name in before:
        source = AVALONIA / name
        if source.is_symlink():
            raise ValueError(f"Refusing source symlink: {source}")
        target = destination / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
    if inventory(AVALONIA) != before or inventory(destination) != before:
        raise ValueError("Avalonia sources changed during snapshot; freeze sources and retry")
    return before


def run(args: argparse.Namespace) -> None:
    run_root = args.output.resolve()
    allowed = (AVALONIA / "benchmarks" / "runs").resolve()
    if run_root == allowed or not run_root.is_relative_to(allowed) or run_root.exists():
        raise ValueError("Choose a new child directory under avalonia/benchmarks/runs")
    if not args.allow_network:
        raise ValueError("Dependency-cold restore requires explicit --allow-network; installed compiler/SDK caches are retained")
    run_root.mkdir(parents=True)
    rust_source = run_root / "rust-source"
    rust_source.mkdir()
    rust_revision = text(["git", "rev-parse", "--verify", f"{args.rust_ref}^{{commit}}"], ROOT)
    archive = run_root / "rust-source.tar"
    with archive.open("wb") as output:
        subprocess.run(["git", "archive", rust_revision], cwd=ROOT, stdout=output, check=True)
    with tarfile.open(archive) as source:
        source.extractall(rust_source, filter="data")
    cs_source = run_root / "csharp-source"
    cs_files = snapshot_cs(cs_source)
    (run_root / "csharp-source-files.json").write_text(json.dumps(cs_files, indent=2) + "\n")
    # The copied development NuGet config must not silently reuse a global fallback.
    config = run_root / "NuGet.cold.Config"
    config.write_text('<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>\n')
    rust_lock = tomllib.loads((rust_source / "Cargo.lock").read_text())
    report = {"version": 1, "rust_revision": rust_revision, "rust_source_archive_sha256": digest(archive),
              "csharp_source_inventory_sha256": digest(run_root / "csharp-source-files.json"),
              "host": hardware(), "job_bound": args.jobs, "incremental_edit": args.incremental_edit,
              "toolchains": {"dotnet": text([str(args.dotnet), "--info"], cs_source), "rustc": text(["rustc", "-vV"], rust_source), "cargo": text(["cargo", "--version"], rust_source)},
              "renderers": {"csharp_declared": renderer_versions(cs_source),
                            "rust_locked": [{k: p[k] for k in ("name", "version", "source") if k in p} for p in rust_lock["package"] if p["name"] in {"gpui", "gpui_wgpu", "wgpu", "wgpu-hal", "cosmic-text"}]},
              "definitions": {
                  "dependency_cold": "Empty per-trial CARGO_HOME / NUGET_PACKAGES and DOTNET_CLI_HOME; no NuGet fallback. Includes network dependency restore, excludes installed compiler/SDK download.",
                  "dependency_scope": "Cargo fetch covers the frozen workspace target lock graph, including possible dev/optional entries; dotnet restore covers the selected app project closure. Network restore timings do not represent equal dependency graphs or intrinsic language costs.",
                  "build_cold_target": "First release build after dependency restore; no prior compiled outputs in this trial.",
                  "build_noop": "Repeat the identical release build without source edits or deleting outputs.",
                  "build_incremental": "Change one compiled diagnostic label (or explicit comment-only mode) in the isolated app entry source; verify only that isolated source changed and rebuild with dependency/compiled caches retained. Rust release defaults are retained, not a forced CARGO_INCREMENTAL policy.",
                  "build_warm_clean": "After clean, rebuild all release outputs using already populated dependency caches.",
                  "memory": "Linux wait4 maximum resident set in KiB for the measured process/children; not a sum of concurrent process RSS or retained GUI memory.",
                  "artifacts": "Rust release executable vs C# framework-dependent release build directory, including copied dependencies/native runtimes/fonts; shared .NET runtime is not bundled. PDB-excluded bytes also reported. Not an equal packaging claim.",
                  "system_cache": "OS page cache, DNS/TLS/server caches and machine temperature are uncontrolled; no privileged cache dropping. All measured phases are serial; language order alternates by trial.",
                  "renderer": "Build measurements only; no UI responsiveness/IME/AT-SPI/rendering comparison inferred."}, "trials": []}
    def save() -> None:
        (run_root / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    save()
    for trial in range(args.repeat):
        for language in (["rust", "csharp"] if trial % 2 == 0 else ["csharp", "rust"]):
            directory = run_root / f"trial-{trial + 1}-{language}"
            directory.mkdir()
            source = directory / "source"
            shutil.copytree(rust_source if language == "rust" else cs_source, source)
            env = dict(os.environ, LC_ALL="C", DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", MSBUILDDISABLENODEREUSE="1", NUGET_PACKAGES=str(directory / "nuget-packages"), DOTNET_CLI_HOME=str(directory / "dotnet-home"), CARGO_HOME=str(directory / "cargo-home"), CARGO_TARGET_DIR=str(directory / "cargo-target"))
            # Prevent inherited build flags/cache daemons from changing either sample silently.
            for name in ("RUSTC_WRAPPER", "RUSTC_WORKSPACE_WRAPPER", "RUSTFLAGS", "CARGO_ENCODED_RUSTFLAGS", "CARGO_INCREMENTAL", "NUGET_FALLBACK_PACKAGES", "DOTNET_STARTUP_HOOKS"):
                env.pop(name, None)
            env["CARGO_BUILD_JOBS"] = str(args.jobs)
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
                restore = common + ["restore", project, "--locked-mode", "--configfile", str(config), "--disable-build-servers", "-m:1", "-nr:false", "-p:NuGetAudit=false", "-p:RestoreFallbackFolders=", "-p:RestoreAdditionalProjectFallbackFolders="]
                build = common + ["build", project, "-c", "Release", "--no-restore", "--disable-build-servers", f"-m:{args.jobs}", "-nr:false", "-p:NuGetAudit=false"]
                clean = common + ["clean", project, "-c", "Release", "--disable-build-servers", "-m:1", "-nr:false"]
                artifact = source / Path(project).parent / "bin/Release/net10.0"
            record = {"trial": trial + 1, "language": language, "environment_policy": {k: env[k] for k in ("CARGO_HOME", "CARGO_TARGET_DIR", "NUGET_PACKAGES", "DOTNET_CLI_HOME", "CARGO_BUILD_JOBS")}, "phases": {}}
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
                result = measure(command, source, env, directory / phase, args.timeout)
                if phase.startswith("build"):
                    result["artifact"] = size(artifact)
                record["phases"][phase] = result
                save()
                if result["process_exit_code"] != 0 or "measurement_error" in result["metrics"]:
                    raise RuntimeError(f"Failed {language}/{phase}; raw logs retained in {directory}")
    print(run_root / "report.json")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", action="store_true", help="Actually restore/build; default only prints the plan")
    parser.add_argument("--allow-network", action="store_true", help="Allow cold-cache dependency fetches in isolated caches")
    parser.add_argument("--rust-ref", default=FROZEN_RUST)
    parser.add_argument("--dotnet", type=Path, default=Path.home() / ".dotnet/dotnet")
    parser.add_argument("--repeat", type=int, default=3)
    parser.add_argument("--jobs", type=int, default=4)
    parser.add_argument("--timeout", type=int, default=1800)
    parser.add_argument("--csharp-project", default="src/OmarchyNotes.Avalonia/OmarchyNotes.Avalonia.csproj")
    parser.add_argument("--csharp-edit-file", default="src/OmarchyNotes.Avalonia/Program.cs")
    parser.add_argument("--incremental-edit", choices=["semantic", "comment"], default="semantic")
    parser.add_argument("--output", type=Path, default=AVALONIA / "benchmarks/runs" / (dt.datetime.now().strftime("%Y%m%d-%H%M%S") + "-" + uuid.uuid4().hex[:6]))
    args = parser.parse_args()
    if not 1 <= args.repeat <= 30 or not 1 <= args.jobs <= 64:
        parser.error("repeat must be 1–30 and jobs 1–64")
    if not args.run:
        print(json.dumps({"plan_only": True, "rust_ref": args.rust_ref, "repeat": args.repeat, "jobs": args.jobs, "output": str(args.output), "phases": ["dependency_restore_cold", "build_cold_target", "build_noop", "build_incremental", "clean", "build_warm_clean"], "note": "Use --run --allow-network only with a quiet machine. No Rust build or source mutation has occurred."}, indent=2))
        return
    run(args)


if __name__ == "__main__":
    main()
