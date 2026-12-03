#!/usr/bin/env python3
"""Isolated, paired production-library probes; never changes the Rust checkout.

Build and execution are separate so the controller can serialize resource-heavy
measurements. Every run gets new library copies. No GUI, audio or live profiles.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import resource
import shutil
import sqlite3
import subprocess
import time
import tomllib

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def write(path, value):
    Path(path).write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n")


def block(index, text, rich=False):
    value = {"id": f"20000000-0000-4000-8000-{index:012x}", "type": "paragraph",
             "spans": [{"text": text}]}
    if rich:
        value["spans"] += [{"text": " emphasized", "marks": ["italic"]}, {"text": " ending."}]
    return value


def fixture(paragraphs, tables=0):
    blocks = []
    for i in range(paragraphs):
        blocks.append(block(i, f"Paragraph {i:04}: research roadmap budget release planning. é 日本語 العربية 👩‍👩‍👧‍👦.", True))
        if tables and i % (paragraphs // tables) == 0:
            cells = [{"row": row, "col": col, "blocks": [block(100000 + i * 9 + row * 3 + col, f"Cell {row} {col} research.")]} for row in range(3) for col in range(3)]
            blocks.append({"id": f"30000000-0000-4000-8000-{i:012x}", "type": "table", "rows": 3, "columns": 3, "cells": cells})
    return {"schema": 1, "blocks": blocks}


def prepare(args):
    out = args.output.resolve()
    out.mkdir(parents=True, exist_ok=False)
    for name, count, tables in [("typical", 15, 0), ("medium", 1000, 0), ("large", 3000, 20)]:
        (out / (name + ".json")).write_text(json.dumps(fixture(count, tables), ensure_ascii=False, separators=(",", ":")))
    library = out / "seed-library"; library.mkdir()
    with sqlite3.connect(library / "library.sqlite3") as db:
        for name in ("schema-v1.sql", "schema-v2.sql"):
            db.executescript((args.rust_source / "crates/notes-storage/src" / name).read_text())
        db.execute("PRAGMA user_version=2")
        for i in range(10000):
            title = f"Synthetic note {i:05}"
            text = f"{title}\nresearch roadmap budget release planning item {i % 20} é 日本語 العربية."
            body = {"schema": 1, "blocks": [block(i * 2, title), block(i * 2 + 1, text.split("\n")[1])]}
            if i in (0, 1):
                title = "BENCHMARK-NOTE-" + ("ALPHA" if i == 0 else "BRAVO")
                body = fixture(15)
                body["blocks"][0]["spans"][0]["text"] = title
                text = "\n".join("".join(s["text"] for s in b["spans"]) for b in body["blocks"])
            elif i == 9999:
                title = "BENCHMARK-LARGE-3000"
                body = fixture(3000, 20)
                body["blocks"][0]["spans"][0]["text"] = title
                text = title + " research roadmap budget release planning large note."
            db.execute("INSERT INTO notes(id,title,snippet,plain_text,body,body_schema,created_at,updated_at) VALUES(?,?,?,?,?,1,?,?)",
                       (f"40000000-0000-4000-8000-{i:012x}", title, text, text, json.dumps(body, ensure_ascii=False, separators=(",", ":")), 1700000000000 + i, 1700000000000 + i))
    native = out / "native-libraries"; native.mkdir()
    native_manifest = {}
    for name in ["rust", "csharp"]:
        target = native / name; shutil.copytree(library, target)
        native_manifest[name] = {"library": str(target), "note_a": "40000000-0000-4000-8000-000000000000", "note_b": "40000000-0000-4000-8000-000000000001", "large": "40000000-0000-4000-8000-00000000270f", "database_sha256": digest(target / "library.sqlite3"), "notes": 10000}
    write(out / "native-libraries.json", native_manifest)
    projects = out / "projects"; projects.mkdir()
    rust = projects / "rust"; (rust / "src").mkdir(parents=True)
    deps = "\n".join(f'{name} = {{ path = {json.dumps(str(args.rust_source.resolve() / "crates" / name))} }}' for name in ["notes-core", "notes-editor", "notes-storage", "notes-exchange", "notes-export"])
    (rust / "Cargo.toml").write_text('[package]\nname="stack-runtime-probe"\nversion="0.0.0"\nedition="2024"\n[workspace]\n[profile.release]\ndebug="line-tables-only"\n[dependencies]\nanyhow="1"\nserde_json="1"\nrusqlite={version="0.32.1",features=["bundled","backup"]}\n' + deps + '\n')
    shutil.copy2(HERE / "rust.rs", rust / "src/main.rs")
    # Reuse the exact frozen dependency resolution. The standalone package only
    # adds its own root node; Cargo must not select newer production versions.
    shutil.copy2(args.rust_source / "Cargo.lock", rust / "Cargo.lock")
    cs = projects / "csharp"; cs.mkdir()
    cs_source = args.csharp_source.resolve()
    if not (cs_source / "src").is_dir(): cs_source /= "avalonia"
    refs = "\n".join(f'<ProjectReference Include="{cs_source / "src" / name / (name + ".csproj")}" />' for name in ["OmarchyNotes.Avalonia", "OmarchyNotes.Core", "OmarchyNotes.Exchange"])
    (cs / "Probe.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><LangVersion>14</LangVersion></PropertyGroup><ItemGroup>' + refs + '</ItemGroup></Project>\n')
    shutil.copy2(HERE / "csharp.cs", cs / "Program.cs")
    write(out / "inputs.json", {"rust_source": str(args.rust_source.resolve()), "csharp_source": str(args.csharp_source.resolve()), "fixtures": {x.name: {"bytes": x.stat().st_size, "sha256": digest(x)} for x in out.glob("*.json")}, "database": {"sha256": digest(library / "library.sqlite3"), "notes": 10000, "sqlite_seed_version": sqlite3.sqlite_version}, "timing_scope": "Production APIs in an external probe, not GUI input/render or cold process launch. Wall Stopwatch/Instant per operation; store construction includes integrity/document validation. Sequential fresh processes, matched seeded SQLite bytes and documents. C# normal tiered JIT/runtime settings retained. Warmup operations are disclosed separately."})
    print(out / "inputs.json")


def build(args):
    out = args.output.resolve(); env = os.environ.copy()
    env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")
    if args.cargo_home: env["CARGO_HOME"] = str(args.cargo_home.resolve())
    if args.cargo_target: env["CARGO_TARGET_DIR"] = str(args.cargo_target.resolve())
    rust = ["cargo", "build", "--release", "--offline", "--manifest-path", str(out / "projects/rust/Cargo.toml"), "-j", str(args.jobs)]
    cs = [args.dotnet, "build", str(out / "projects/csharp/Probe.csproj"), "-c", "Release", "--disable-build-servers", "-m:1", "-nr:false", "-p:NuGetAudit=false", "-p:RestoreIgnoreFailedSources=true"]
    if args.nuget_packages: cs.append("-p:RestorePackagesPath=" + str(args.nuget_packages.resolve()))
    for name, command in [("rust", rust), ("csharp", cs)]:
        with (out / (name + "-build.log")).open("w") as log:
            subprocess.run(command, env=env, stdout=log, stderr=subprocess.STDOUT, check=True)
    inputs = json.loads((out / "inputs.json").read_text())
    def graph(path):
        return {(x["name"], x["version"], x.get("source", "path")) for x in tomllib.loads(path.read_text())["package"]}
    added = graph(out / "projects/rust/Cargo.lock") - graph(Path(inputs["rust_source"]) / "Cargo.lock")
    assert added == {("stack-runtime-probe", "0.0.0", "path")}, "Standalone probe changed frozen Rust dependency versions"
    rust_binary = (args.cargo_target.resolve() if args.cargo_target else out / "projects/rust/target") / "release/stack-runtime-probe"
    cs_binary = out / "projects/csharp/bin/Release/net10.0/Probe.dll"
    write(out / "binaries.json", {"rust": {"path": str(rust_binary), "sha256": digest(rust_binary)}, "csharp": {"path": str(cs_binary), "sha256": digest(cs_binary)},
                                "probe_sources": {x.name: digest(x) for x in HERE.iterdir() if x.is_file()},
                                "commands": {"rust": rust, "csharp": cs}, "rust_dependency_lock_added": sorted(added)})


def media(args):
    """Setup deliberately separate from prepare to avoid I/O during timed builds."""
    out = args.output.resolve(); target = out / "attachment-32m.bin"
    assert not target.exists(), "Refusing to replace a prepared payload"
    with target.open("xb") as stream:
        for index in range(512):
            stream.write(hashlib.shake_256(("omarchy-stack-efficiency-v1-" + str(index)).encode()).digest(65536))
        stream.flush(); os.fsync(stream.fileno())
    write(out / "media-input.json", {"file": str(target), "bytes": target.stat().st_size, "sha256": digest(target), "pattern": "Deterministic SHAKE256(counter-labelled domain),512 distinct64KiB chunks; no zeros/repeated compressible chunk", "limit": "Both production APIs cap one attachment/import at32MiB.100MiB would be rejected."})


def run(args):
    out = args.output.resolve(); binaries = json.loads((out / "binaries.json").read_text()); results = []
    for trial in range(args.repeat):
        order = ["rust", "csharp"] if trial % 2 == 0 else ["csharp", "rust"]
        for stack in order:
            binary = Path(binaries[stack]["path"])
            assert digest(binary) == binaries[stack]["sha256"], "Probe identity changed"
            directory = out / f"trial-{trial + 1}-{stack}"; directory.mkdir(exist_ok=False)
            shutil.copytree(out / "seed-library", directory / "library")
            command = ([args.dotnet] if stack == "csharp" else []) + [str(binary), str(out), str(directory)]
            cpu_before = resource.getrusage(resource.RUSAGE_CHILDREN)
            started = time.perf_counter()
            with (directory / "probe.log").open("w") as log:
                subprocess.run(command, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=240)
            process_wall = time.perf_counter() - started
            cpu_after = resource.getrusage(resource.RUSAGE_CHILDREN)
            result = json.loads((directory / "result.json").read_text())
            result["output_checks"] = {x.name: {"sha256": digest(x), "bytes": x.stat().st_size} for x in directory.glob("*-edited.txt")}
            for pdf in directory.glob("typical-*.pdf"):
                checked = subprocess.run(["qpdf", "--check", str(pdf)], capture_output=True, text=True, timeout=15)
                require_pdf = checked.returncode == 0
                if not require_pdf: raise RuntimeError("PDF verification failed: " + str(pdf))
                text = subprocess.run(["pdftotext", "-enc", "UTF-8", str(pdf), "-"], capture_output=True, text=True, check=True, timeout=15).stdout
                assert "Paragraph 0000" in text and "Paragraph 0014" in text, "PDF missing first/final paragraph"
                info = subprocess.run(["pdfinfo", str(pdf)], capture_output=True, text=True, check=True, timeout=15).stdout
                pages = int(next(x.split(":", 1)[1].strip() for x in info.splitlines() if x.startswith("Pages:")))
                result["output_checks"][pdf.name] = {"bytes": pdf.stat().st_size, "sha256": digest(pdf), "pages": pages, "first_and_last_marker": True, "qpdf": "passed"}
            result["process_wall_seconds"] = process_wall
            result["process_cpu_seconds"] = {"user": cpu_after.ru_utime - cpu_before.ru_utime, "system": cpu_after.ru_stime - cpu_before.ru_stime}
            media_info = json.loads((out / "media-input.json").read_text())
            result["output_checks"]["media_backup_restore"] = {}
            for subdir in ["library", "backup", "restored"]:
                library = directory / subdir
                with sqlite3.connect(f"file:{library / 'library.sqlite3'}?mode=ro", uri=True) as db:
                    assert db.execute("PRAGMA quick_check").fetchone()[0] == "ok"
                    notes, blobs, attachments = (db.execute("SELECT count(*) FROM " + table).fetchone()[0] for table in ["notes", "blobs", "attachments"])
                    assert (notes, blobs, attachments) == (10050, 1, 2), "Media/backup cardinality mismatch"
                    blob_hash, blob_size = db.execute("SELECT hash,size FROM blobs").fetchone()
                    assert (blob_hash, blob_size) == (media_info["sha256"], media_info["bytes"])
                blob_files = [x for x in (library / "blobs").rglob("*") if x.is_file()]
                assert len(blob_files) == 1 and digest(blob_files[0]) == media_info["sha256"]
                result["output_checks"]["media_backup_restore"][subdir] = {"notes": notes, "blobs": blobs, "fresh_attachment_rows": attachments, "blob_sha256": blob_hash, "blob_bytes": blob_size, "quick_check": "ok"}
            write(directory / "result.json", result); results.append(result)
            write(out / "results.json", {"complete": False, "trials": results})
        pair = results[-2:]
        for fixture in ["typical", "medium", "large"]:
            name = fixture + "-edited.txt"
            assert pair[0]["output_checks"][name]["sha256"] == pair[1]["output_checks"][name]["sha256"], "Paired editor work produced different exact text"
    write(out / "results.json", {"complete": True, "trials": results})
    print(out / "results.json")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=["prepare", "media", "build", "run"])
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--rust-source", type=Path, default=REPO)
    parser.add_argument("--csharp-source", type=Path, default=REPO)
    parser.add_argument("--cargo-home", type=Path); parser.add_argument("--cargo-target", type=Path)
    parser.add_argument("--nuget-packages", type=Path); parser.add_argument("--jobs", type=int, default=4)
    parser.add_argument("--dotnet", default="/home/jason/.dotnet/dotnet")
    parser.add_argument("--repeat", type=int, default=3)
    args = parser.parse_args(); globals()[args.mode](args)


if __name__ == "__main__": main()
