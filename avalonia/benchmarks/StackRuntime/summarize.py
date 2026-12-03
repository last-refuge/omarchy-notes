#!/usr/bin/env python3
"""Summarize per-process medians without pretending iterations are independent trials."""
import argparse
import json
import math
from pathlib import Path
import statistics


def percentile(values, p):
    ordered = sorted(values)
    return ordered[max(0, math.ceil(p * len(ordered)) - 1)]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path); parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    report = json.loads(args.results.read_text()); assert report["complete"], "Incomplete run"
    kinds = sorted(report["trials"][0]["measurements"])
    data = {"source": str(args.results.resolve()), "complete": True,
            "aggregation": "Median of per-process medians. Raw operation values remain in results.json. Iterations within one process are not independent process trials. No inferential confidence interval with only three trials.",
            "sqlite_versions": {stack: sorted({x["sqlite_version"] for x in report["trials"] if x["stack"] == stack}) for stack in ["rust", "csharp"]},
            "measurements": {}}
    for name in kinds:
        row = {}
        for stack in ["rust", "csharp"]:
            trials = [x["measurements"][name]["sample_values_ms"] for x in report["trials"] if x["stack"] == stack]
            medians = [statistics.median(t) for t in trials]
            row[stack] = {"trials": len(trials), "samples_per_trial": [len(t) for t in trials], "trial_medians_ms": medians,
                          "median_ms": statistics.median(medians), "median_trial_p95_ms": statistics.median([percentile(t, .95) for t in trials]),
                          "trial_median_min_ms": min(medians), "trial_median_max_ms": max(medians)}
        row["csharp_over_rust_median"] = row["csharp"]["median_ms"] / row["rust"]["median_ms"]
        if "undo" in name or "redo" in name: row["caveat"] = "Retained undo depth can differ; see checks/history limits and sample counts. Per-operation replay only, not equal total history retention."
        if "html" in name: row["caveat"] = "Rust emits a fragment; C# emits a complete document wrapper. Output bytes retained; not identical HTML bytes."
        if "pdf" in name: row["caveat"] = "Distinct renderers/font metrics; compare extracted marker coverage and page counts. Five operations include first font/cache initialization; no PDF warmup. Rust explicitly fsyncs before publication; C# closes and renames without explicit fsync, so durability endpoints differ."
        if name == "read_all_10000_documents": row["caveat"] = "Rust Store.load also reads folder metadata; C# ListNotes(limit:10000) reads notes. Both validate/decode10000 documents."
        if name.startswith("attachment_insert_save_"): row["caveat"] = "C# Save explicitly rehashes referenced attachment bytes on every save; Rust Save validates the document and updates committed metadata without that same blob reread. Different validation work, not pure language/storage overhead."
        if name == "closed_library_backup_10050_plus_32m": row["caveat"] = "Follows each production closed-library CLI setup: C# opens and validates LibraryStore before Backup; Rust backup acquires closed-library ownership directly."
        data["measurements"][name] = row
    args.output.write_text(json.dumps(data, indent=2) + "\n")
    print("| Operation | Rust median ms | C# median ms | C#/Rust |")
    print("|---|---:|---:|---:|")
    for name, row in data["measurements"].items():
        print(f'| {name} | {row["rust"]["median_ms"]:.4f} | {row["csharp"]["median_ms"]:.4f} | {row["csharp_over_rust_median"]:.2f} |')


if __name__ == "__main__": main()
