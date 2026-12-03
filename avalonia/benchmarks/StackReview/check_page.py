#!/usr/bin/env python3
"""Check the redesigned study's navigation, evidence and frozen calculations.

Does not start browsers, applications, builds or native test services. Browser
interactions can be checked separately by the controller against a rendered page.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from html.parser import HTMLParser
import hashlib
import json
from pathlib import Path
import statistics
from urllib.parse import unquote, urlparse


ROOT = Path(__file__).resolve().parents[3]
EVIDENCE = ROOT / "avalonia/docs/evidence/stack-efficiency"


class Page(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.elements = []
        self.scripts = {}
        self._script = None
        self.title = []
        self._in_title = False
        self._parents = []

    def handle_starttag(self, tag, attrs):
        values = dict(attrs)
        self.elements.append({"tag": tag, "_ancestor_ids": [x[1] for x in self._parents if x[1]], **values})
        if tag not in {"area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"}:
            self._parents.append((tag, values.get("id")))
        if tag == "script":
            self._script = values.get("id", f"inline-{len(self.scripts)}")
            self.scripts[self._script] = ""
        if tag == "title":
            self._in_title = True

    def handle_data(self, data):
        if self._script is not None:
            self.scripts[self._script] += data
        if self._in_title:
            self.title.append(data)

    def handle_endtag(self, tag):
        if tag == "script":
            self._script = None
        if tag == "title":
            self._in_title = False
        for i in range(len(self._parents) - 1, -1, -1):
            if self._parents[i][0] == tag:
                del self._parents[i:]
                break


def read(path):
    return json.loads(Path(path).read_text())


def require(condition, explanation):
    if not condition:
        raise AssertionError(explanation)


def same_number(actual, expected, where):
    require(isinstance(actual, (int, float)), f"Missing numeric value at {where}")
    require(abs(actual - expected) <= max(1e-10, abs(expected) * 1e-12),
            f"Changed measured value at {where}: {actual!r} != {expected!r}")


def check_structure(path, page):
    ids = [x["id"] for x in page.elements if x.get("id")]
    counts = Counter(ids)
    duplicates = sorted(k for k, value in counts.items() if value > 1)
    require(not duplicates, f"Duplicate HTML IDs: {duplicates}")
    require(sum(x["tag"] == "h1" for x in page.elements) == 1, "Expected one page h1")
    require(any(x["tag"] == "main" for x in page.elements), "Missing main landmark")
    require(any(x["tag"] == "html" and x.get("lang") for x in page.elements), "Missing document language")
    require(bool("".join(page.title).strip()), "Missing page title")
    missing = []
    anchors = set()
    local_links = 0
    external_resources = []
    id_set = set(ids)
    for node in page.elements:
        if node["tag"] in {"a", "link"} and node.get("href"):
            href = node["href"]
            parsed = urlparse(href)
            if parsed.scheme or parsed.netloc:
                if node["tag"] == "link" and node.get("rel") == "stylesheet":
                    external_resources.append(href)
                continue
            if not parsed.path:
                if parsed.fragment:
                    target = unquote(parsed.fragment)
                    anchors.add(target)
                    if target not in id_set:
                        missing.append(href)
                continue
            target = (path.parent / unquote(parsed.path)).resolve()
            local_links += 1
            if not target.exists():
                missing.append(href)
        if node["tag"] in {"img", "script", "source"} and node.get("src"):
            src = node["src"]
            parsed = urlparse(src)
            if parsed.scheme == "data":
                continue
            if parsed.scheme or parsed.netloc:
                external_resources.append(src)
            elif not (path.parent / unquote(parsed.path)).resolve().exists():
                missing.append(src)
        if node.get("aria-controls"):
            for controlled in node["aria-controls"].split():
                if controlled not in id_set:
                    missing.append("aria-controls=" + controlled)
        if node["tag"] == "label" and node.get("for") not in (None, ""):
            if node["for"] not in id_set:
                missing.append("label[for=" + node["for"] + "]")
    require(not missing, f"Broken links or control references: {missing}")
    require(len(anchors) >= 5, "Deep report needs at least five valid navigation destinations")
    return {"html_ids": len(ids), "chapter_destinations": len(anchors),
            "local_links_checked": local_links, "missing_links": missing,
            "remote_rendering_resources": external_resources}


def embedded_data(page, data_id):
    if data_id in page.scripts:
        data = json.loads(page.scripts[data_id])
        return data
    candidates = []
    for key, content in page.scripts.items():
        try:
            value = json.loads(content)
        except (ValueError, TypeError):
            continue
        if isinstance(value, dict) and {"build", "runtime", "native"} <= value.keys():
            candidates.append(value)
    require(len(candidates) == 1, f"Missing unique embedded benchmark data block ({data_id})")
    return candidates[0]


def check_measurements(data):
    raw = read(EVIDENCE / "builds-report.json")
    groups = defaultdict(list)
    for sample in raw["samples"]:
        groups[(sample["phase"], sample["language"])].append(sample["metrics"]["wall_seconds"])
    for (phase, stack), values in groups.items():
        where = f"build.{phase}.{stack}.wall_seconds"
        shown = data["build"][phase][stack]["wall_seconds"]
        same_number(shown["median"], statistics.median(values), where + ".median")
        require(shown["n"] == len(values), "Changed sample count at " + where)
        require(shown["values"] == values, "Dropped/replaced samples at " + where)
    runtime = read(EVIDENCE / "runtime-library-summary.json")
    require(data["runtime"]["measurements"] == runtime["measurements"], "Runtime measurement data changed")
    require(len(runtime["measurements"]) == 39, "Unexpected runtime group count")
    native_names = ["native-small.json", "native-library.json", "native-large.json"]
    require(len(data["native"]) == len(native_names), "Changed native scenario count")
    measured_launches = 0
    transitions = 0
    for shown, name in zip(data["native"], native_names):
        original = read(EVIDENCE / name)
        require(shown == original, "Native dataset changed: " + name)
        require(shown["status"] == "passed", "Incomplete native scenario: " + name)
        for record in shown["stacks"].values():
            measured_launches += sum(x["trial"] >= 0 for x in record["launches"])
            transitions += len(record["switches"])
    require(measured_launches == 22, "Calibration counted as a measured launch")
    require(transitions == 600, "Unexpected native transition count")
    require(data.get("cli") == read(EVIDENCE / "runtime-cli.json"), "CLI dataset changed")
    success = sum(x["process_exit_code"] == 0 for x in raw["samples"])
    intentional = len(raw["samples"]) - success
    require((success, intentional) == (132, 10), "Build success/failure accounting changed")
    require(len(raw["csharp_snapshot"]["files"]) == 333, "Source manifest scope changed")
    return {"successful_build_commands": success, "expected_compiler_failures": intentional,
            "runtime_operation_groups": 39, "measured_native_launches": measured_launches,
            "native_transitions": transitions, "frozen_source_inputs": 333,
            "paired_build_phase_groups": len(groups)}


def check_profiles(data):
    profiles = data["analysis"]["calculator_profiles"]
    require(profiles, "No workload calculator profiles")
    results = {}
    for name, profile in profiles.items():
        original = read(EVIDENCE / f"cycle-timings-{name}.json")
        for operation in ("clean", "app", "core", "noop"):
            for stack in ("rust", "csharp"):
                same_number(profile[operation][stack], original[stack][operation],
                            f"calculator.{name}.{operation}.{stack}")
        # One independent reference workload: zero cleans, forty UI/CLI builds,
        # ten core builds and ten no-ops. This checks units and stack signs.
        seconds = sum(count * (original["rust"][operation] - original["csharp"][operation])
                      for operation, count in {"clean": 0, "app": 40, "core": 10, "noop": 10}.items())
        results[name] = {"csharp_seconds_saved_for_reference_day": seconds,
                         "at_50_percent_blocking": seconds * .5,
                         "at_zero_percent_blocking": 0}
    return {"profile_count": len(profiles), "reference_days": results}


def expected_calculation(profiles, profile, counts, blocking_percent):
    """Independent reference math; UI blocking is a 0..100 percentage."""
    selected = profiles[profile]
    count_values = {name: max(0, float(counts.get(name, 0))) for name in ("clean", "app", "core", "noop")}
    totals = {stack: sum(count_values[name] * selected[name][stack] for name in count_values)
              for stack in ("rust", "csharp")}
    blocked = max(0, min(100, float(blocking_percent))) / 100
    return {"saved_seconds": (totals["rust"] - totals["csharp"]) * blocked,
            "rust_seconds": totals["rust"], "csharp_seconds": totals["csharp"]}


def chart_references(data):
    """Measured pairs and honest scope for every proposed chart state."""
    result = {}
    for metric, suffix in {"ui": "ui_edit", "clean": "clean_build", "core": "core_edit", "app": "app_edit", "noop": "noop",
                           "test": "core_edit_test_loop", "error": "compiler_error_feedback"}.items():
        for mode in ("release", "debug", "warm"):
            fixed = metric in {"test", "error"}
            if fixed:
                rust_phase = cs_phase = suffix
            else:
                rust_phase = ("release_" if mode == "release" else "debug_") + suffix
                cs_phase = "roslyn_server_" + suffix if mode == "warm" and metric != "clean" else rust_phase
            result[f"{metric}/{mode}"] = {
                "rust_seconds": data["build"][rust_phase]["rust"]["wall_seconds"]["median"],
                "csharp_seconds": data["build"][cs_phase]["csharp"]["wall_seconds"]["median"],
                "rust_phase": rust_phase, "csharp_phase": cs_phase,
                "mode_scope": "Fixed Debug, servers off; mode must be disabled or explicitly qualified" if fixed else
                              "Baseline Debug clean, servers off; persistent warm clean was not measured" if mode == "warm" and metric == "clean" else
                              "Rust cached Debug / C# persistent Roslyn Debug" if mode == "warm" else mode.title(),
            }
    return result


def check_redesign_controls(page, data):
    by_id = {x["id"]: x for x in page.elements if x.get("id")}
    required = {"theme-toggle", "theme-label", "profile", "clean", "app", "core", "noop", "blocking", "saving", "edit-label",
                "build-metric", "native-scenario", "native-tail-note", "op-search", "op-group", "show-operations", "op-empty", "clear-search",
                "verdict", "builds", "workday", "native", "memory", "internals", "shipping", "agent", "method"}
    require(required <= by_id.keys(), "Missing redesigned controls/sections: " + str(sorted(required - by_id.keys())))
    theme = by_id["theme-toggle"]
    require(theme["tag"] == "button", "Theme control must be a keyboard-operable button")
    require(bool(theme.get("aria-label")), "Theme button lacks an accessible name")
    require(theme.get("aria-pressed") in {"true", "false"}, "Theme button needs boolean pressed state")
    html = next(x for x in page.elements if x["tag"] == "html")
    require(html.get("data-theme") in {"light", "dark"}, "Initial HTML theme must be light or dark")
    for name, default in {"clean": "0", "app": "40", "core": "10", "noop": "10"}.items():
        require(by_id[name].get("type") == "number", "Expected numeric workload control: " + name)
        require(by_id[name].get("value") == default, "Reference workload default changed: " + name)
    block = by_id["blocking"]
    require(block.get("type") == "range", "Blocking control should be the expected range")
    require(block.get("min") == "0" and block.get("max") == "100" and block.get("value") == "100",
            "Blocking range must use 0..100 percent, default100")
    modes = {x.get("data-build-mode") for x in page.elements if x.get("data-build-mode")}
    require(modes == {"release", "debug", "warm"}, "Unexpected build mode controls: " + str(modes))
    rows = [x for x in page.elements if x["tag"] == "tr" and "op-row" in x.get("class", "").split()]
    require(len(rows) == 39, "Detailed operations must include all39 measured groups")
    require(len({x.get("data-name") for x in rows}) == 39, "Operation rows have duplicate/missing names")
    require(all(x.get("data-group") in {"editor", "storage", "files"} for x in rows), "Invalid operation grouping")
    for control, expected in [("native-scenario", {"0", "1", "2"}), ("op-group", {"all", "editor", "storage", "files"})]:
        options = {x.get("value", "") for x in page.elements if x["tag"] == "option" and control in x["_ancestor_ids"]}
        require(options == expected, f"Unexpected {control} options: {options}")
    build_options = {x.get("value", "") for x in page.elements if x["tag"] == "option" and "build-metric" in x["_ancestor_ids"]}
    require(build_options == {"ui", "clean", "core", "app", "noop", "test", "error"}, "Unexpected build metric options")
    options = {x.get("value", "") for x in page.elements if x["tag"] == "option" and "profile" in x["_ancestor_ids"]}
    require(options == set(data["analysis"]["calculator_profiles"]), "Calculator profile options differ from data")
    counts = {"clean": 0, "app": 40, "core": 10, "noop": 10}
    reference_cases = [{"profile": name, "counts": counts, "blocking_percent": blocking,
                        **expected_calculation(data["analysis"]["calculator_profiles"], name, counts, blocking)}
                       for name in data["analysis"]["calculator_profiles"] for blocking in (100, 50, 0)]
    reference_cases.append({"profile": "debug-ui-roslyn-server", "counts": dict.fromkeys(counts, 0), "blocking_percent": 100,
                            **expected_calculation(data["analysis"]["calculator_profiles"], "debug-ui-roslyn-server", dict.fromkeys(counts, 0), 100)})
    return {"required_controls_and_sections": len(required), "operation_rows": len(rows),
            "build_modes": sorted(modes), "calculator_browser_reference_cases": reference_cases,
            "build_chart_browser_reference_cases": chart_references(data),
            "browser_followup": "Controller verifies actual data-saved-seconds/rust-seconds/csharp-seconds against these references, plus theme persistence/navigation/search."}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("page", nargs="?", type=Path, default=ROOT / "avalonia/docs/STACK-EFFICIENCY.html")
    parser.add_argument("--data-id", default="review-data")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--redesigned", action="store_true", help="Require the new theme/navigation/filter control contract")
    args = parser.parse_args()
    path = args.page.resolve()
    source = path.read_text()
    page = Page(); page.feed(source)
    data = embedded_data(page, args.data_id)
    result = {"status": "passed", "page": str(path),
              "sha256": hashlib.sha256(source.encode()).hexdigest(),
              "structure": check_structure(path, page),
              "measurements": check_measurements(data),
              "calculator": check_profiles(data),
              "scope": "Static structure and frozen evidence identity. Rendered keyboard/theme/responsive interactions need browser verification."}
    if args.redesigned:
        result["redesign"] = check_redesign_controls(page, data)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
