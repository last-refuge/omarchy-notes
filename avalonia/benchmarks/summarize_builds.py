#!/usr/bin/env python3
"""Summarize retained raw build samples; never substitutes a failed sample for success."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import statistics

PHASES = ["dependency_restore_cold", "build_cold_target", "build_noop", "build_incremental", "clean", "build_warm_clean"]


def distribution(values: list[float]) -> dict:
    mean = statistics.mean(values)
    stdev = statistics.stdev(values) if len(values) > 1 else 0.0
    return {"n": len(values), "values": values, "mean": mean, "median": statistics.median(values),
            "minimum": min(values), "maximum": max(values), "sample_stdev": stdev,
            "coefficient_of_variation_percent": stdev / mean * 100 if mean else None}


def summarize(report: dict) -> dict:
    groups = {}
    for trial in report["trials"]:
        for phase, result in trial["phases"].items():
            if result["process_exit_code"] != 0 or result["metrics"].get("exit_code") != 0:
                continue
            group = groups.setdefault(trial["language"], {}).setdefault(phase, {})
            for metric in ("wall_seconds", "user_seconds", "system_seconds", "max_rss_kib"):
                group.setdefault(metric, []).append(result["metrics"][metric])
            if "artifact" in result:
                group.setdefault("artifact_bytes", []).append(result["artifact"]["bytes"])
                group.setdefault("artifact_bytes_without_separate_debug_files", []).append(result["artifact"]["bytes_without_separate_debug_files"])
    return {"status": report.get("status", "partial"), "rust_revision": report["rust_revision"], "csharp_revision": report["csharp_revision"],
            "original_metadata_unchanged": report.get("original_metadata_unchanged"), "definitions": report["definitions"],
            "samples": {language: {phase: {metric: distribution(values) for metric, values in metrics.items()} for phase, metrics in phases.items()} for language, phases in groups.items()}}


def markdown(summary: dict) -> str:
    rows = ["# Isolated build comparison", "", f"Status: **{summary['status']}**. Rust `{summary['rust_revision']}`; C# `{summary['csharp_revision']}`.", "",
            "Each cell gives median wall seconds, sample standard deviation and observed range; n is the number of successful samples.", "",
            "| Phase | Rust seconds | C# seconds |", "|---|---:|---:|"]
    for phase in PHASES:
        values = []
        for language in ("rust", "csharp"):
            sample = summary["samples"].get(language, {}).get(phase, {}).get("wall_seconds")
            values.append("unmeasured" if not sample else f"{sample['median']:.3f} (sd {sample['sample_stdev']:.3f}; {sample['minimum']:.3f}–{sample['maximum']:.3f}; n={sample['n']})")
        rows.append(f"| {phase} | {values[0]} | {values[1]} |")
    rows += ["", "These are this application's build workflows. C# restores precompiled Avalonia/Skia/HarfBuzz libraries; Rust compiles GPUI/WGPU dependencies from source. Dependency graphs, native renderer backends and artifact layouts differ. Installed compilers/SDKs are retained; local dependency caches start empty; OS page caches are uncontrolled. Build servers and telemetry helpers are disabled. This is not an intrinsic language-speed, editor-latency or equal-package-size claim.", "", f"Original source/output/profile metadata unchanged: `{summary['original_metadata_unchanged']}`.", "", "Raw per-trial wall/user/system time, Linux maximum process RSS, output bytes, commands and logs remain in report.json; summary.json retains all values, means, medians, ranges, sample standard deviations and CVs.", ""]
    return "\n".join(rows)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    result = summarize(json.loads(args.report.read_text()))
    (args.report.parent / "summary.json").write_text(json.dumps(result, indent=2) + "\n")
    content = markdown(result)
    (args.report.parent / "summary.md").write_text(content)
    print(content)


if __name__ == "__main__":
    main()
