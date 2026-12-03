# Agent development effort and maintenance evidence

This part of the review answers how much the available evidence can say about
**developing this application with an LLM agent**. The current build/runtime
measurements belong in their own tables. Faster execution and faster compilation
have different effects on an agent's overall delivery time.

## What can be concluded

A faster clean build reduces one real source of waiting. The relevant daily
comparison also includes unchanged builds, app-only edits, shared-core edits,
targeted tests, diagnosis, implementation, review and user intervention. A stack
that wins a clean build can lose a typical day if incremental checks dominate;
a runtime advantage does not by itself make an agent faster at implementing
features. Independent work can hide some compiler waiting.

The repository does **not** contain controlled paired task trials, reliably
separated active agent seconds, per-language tokens, per-language tool calls or
human intervention time. Therefore it supports a measured conclusion about
build-loop cost, and an informed choice for this kind of application, but not an
empirical percentage improvement in total agent productivity. Commit dates,
calendar spans and source lines cannot recover those missing measurements.

The Rust implementation was itself a port of an existing Qt application. The
C# implementation then had the completed Rust behavior, schema, fixtures,
release decisions and a detailed parity audit available. Neither was a blind
implementation from a fresh equal specification. Order effects favor the later
port; models, task scoping and testing policies also were not held constant.

## Reproducible implementation surface

[agent-effort.json](agent-effort.json) includes individual file hashes and the
read-only census can be regenerated with
`python3 avalonia/docs/evidence/stack-efficiency/agent_effort_metrics.py`.
Rust is read directly from frozen Git commit
`248c22716dd0cf6fdf0940e8fc0b68b254821aa9`; C# is the current completed-parity
worktree, including its uncommitted source. Generated `bin`/`obj` files are
excluded. These are physical text lines and bytes, **not parser-based SLOC**.

| Counted surface | Files | Physical lines | UTF-8 source bytes |
| --- | ---: | ---: | ---: |
| Rust first-party `.rs`, all `crates/` | 131 | 45,106 | 1,698,140 |
| Rust `src/`, including inline tests and check helpers | 99 | 43,604 | 1,643,715 |
| Rust examples | 27 | 821 | 30,373 |
| Rust other external test files | 5 | 681 | 24,052 |
| Rust vendored `.rs` dependency surface | 19 | 2,572 | 81,015 |
| C# first-party application `.cs`, `avalonia/src/` | 45 | 6,928 | 473,718 |
| C# test and fault-host `.cs` | 23 | 2,765 | 210,010 |
| C# vendored bridge/runtime/generator `.cs` | 187 | 17,331 | 687,192 |

The Rust examples/external tests are subsets of the first row, as is `src/`;
they must not be summed again. Rust has tests and native diagnostic helpers in
its source modules, whereas the C# tests/benchmarks are mostly separate. A named
path/column-zero `cfg(test)` heuristic recognizes 8,773 lines in dedicated
Rust test/example/check files and another 2,749 in 27 inline test modules;
33,584 lines remain. That remaining value is **not exact production SLOC**:
unrecognized diagnostics and tests may remain. The JSON records each recognized
module and the policy. C# also packs more statements onto a physical line.
Neither the raw line ratio nor this heuristic is an effort or quality ratio.

The smaller C# app source surface is consistent with considerable framework
reuse, but the pinned local AT-SPI bridge adds a real maintenance obligation.
Most vendored files are copied upstream code rather than newly authored work;
counting them as agent-generated code would also mislead.

The frozen Rust workspace has nine first-party crates. C# has three production
projects plus a local bridge and its source generator. `Cargo.lock` contains
770 package entries; the union of the three C# production lockfiles contains
25 NuGet names. Those are different units with different target/dev/optional
closures and precompiled distributions. They are not equal-scope dependency
complexity, vulnerability counts or independent compilers' input volumes.

## What history actually records

The first tracked Rust checkpoint already contains 28,436 Rust lines; the first
C# checkpoint already contains 4,725 C# application lines. Git records 13 commits
affecting `crates/` and three affecting `avalonia/` through HEAD `88f87b9`, but
the substantial final C# parity work is uncommitted. Reporting three C# commits
as the cost of delivering parity would omit that work.

The current C# application differs from historical build benchmark commit
`88547ba` in **25 `.cs` files, including 11 new files, with 1,935 lines added
and 345 removed**. From the initial C# checkpoint, 36 app `.cs` files changed,
including 15 new files, with 2,758 additions and 555 removals. The new benchmark
must therefore measure the current source rather than re-label the old numbers.
Patch counts cover app C# source only; they exclude tests, vendor and harness
changes, and do not count edit/revert iterations.

## Concrete sources of agent work

Both stacks required custom rich-editor, persistence and native platform work;
framework selection did not remove domain complexity.

- The Rust release fixed retained full-document undo snapshots with bounded
  delta history, bounded geometry caches and library query/recovery behavior.
  Its evidence also records an app-local `accesskit_unix` bridge patch. These
  are specific implementation/integration costs; no recorded diagnostic census
  separates ownership/lifetime compiler errors from other errors, so the review
  cannot attribute a measured productivity penalty to the borrow checker.
- The C# parity work fixed excessive large-document editing/scrolling allocation,
  shaped-text/cache/recycling behavior, asynchronous navigation/save intent,
  preferences and recovery. Its custom text-presenter two-way caret binding
  produced a real Shift-selection failure; matching the stock one-way template
  binding fixed the focused reproduction and the full test run.
- C# required an app-local pinned Avalonia AT-SPI bridge to supply actual
  caret/selection, Unicode offsets and table contracts, plus native narration
  diagnostics. PDF logical source mapping required a separate Unicode fix.
  These are examples of framework-specific agent debugging despite functional
  API availability. They do not establish that all Avalonia applications need
  the same work.

C#'s final recorded regression run is 161 passing Release tests (25 Core,
77 Editor, 59 App), with separately scoped CLI/process/Exchange/native checks.
Rust's release evidence records 171 passing workspace tests and three ignored
subprocess helpers at its stated release checkpoint. These counts have different
assertion scopes and are not equivalent coverage, quality, or test-duration
measurements. A parity matrix is evidence of implemented workflows, not a
mathematical guarantee of identical defects or every backend's behavior.

## Build-wait break-even model

Let `R_phase` and `C_phase` be current measured median seconds for equal-scope
Rust and C# invocations. For chosen **separate** daily invocation counts:

`C# seconds saved/day = clean_count*(R_clean-C_clean) + app_count*(R_app-C_app) + core_count*(R_core-C_core) + noop_count*(R_noop-C_noop)`

Positive favors C#; negative favors Rust. Multiply by the fraction of build wait
that actually blocks the agent to estimate the critical-path component. A value
of one is a synchronous upper bound, not observed agent time. Cold dependency
restoration/onboarding belongs in a separate occasional event rather than every
warm clean invocation. Targeted-test timing can be added only when the tasks and
check scope are comparable.

`development_cycle.py` implements this model without embedding invented timing
values. Supply the current measured medians in `cycle-timings.json` with this
shape (all values in seconds):

```json
{"rust":{"clean":0,"app":0,"core":0,"noop":0},"csharp":{"clean":0,"app":0,"core":0,"noop":0}}
```

The zeros above are a schema example, **not results**. An illustrative assumed
day of one clean build, 40 app edits, 10 core edits and 10 no-ops can be calculated
with:

```sh
python3 avalonia/docs/evidence/stack-efficiency/development_cycle.py cycle-timings.json --clean-builds 1 --app-edits 40 --core-edits 10 --noops 10 --workdays 20 --critical-path-fraction 1
```

Repeat with zero clean builds and different app/core mixes; do not present those
assumed frequencies as measured behavior. The output includes the clean-build
count at which C# breaks even with the other assumed invocations fixed. If C#
has the clean advantage but an incremental disadvantage, the break-even count
is `max(0, -sum(nonclean_count*(R_nonclean-C_nonclean))/(R_clean-C_clean))`.

## Current measured build-loop result

The complete current-source study and its supplements are now included in
[development-cycle-models.json](development-cycle-models.json) and the readable
[scenario table](development-cycle-models.md). The generator refuses incomplete
baseline, UI, diagnostic-feedback or warm-server studies. Regenerate with:

```sh
python3 avalonia/docs/evidence/stack-efficiency/summarize_agent_cycles.py avalonia/docs/evidence/stack-efficiency/builds-report.json --roslyn-configuration debug
```

| Measured invocation, median seconds | Rust | C# |
| --- | ---: | ---: |
| Release output-empty clean | 237.0652 | 6.7764 |
| Release UI implementation edit | 9.6896 | 2.4710 |
| Release shared-core edit and full executable rebuild | 22.2147 | 2.0021 |
| Debug output-empty clean, one sample | 72.2930 | 6.7566 |
| Debug UI implementation edit, compiler servers disabled | 2.2678 | 2.4916 |
| Debug shared-core edit and full executable rebuild, servers disabled | 2.5347 | 1.9164 |
| Debug UI edit, C# persistent Roslyn server warm | 2.2678 | 1.5722 |
| Debug core edit, C# persistent Roslyn server warm | 2.5347 | 1.2201 |
| Debug no-op, C# persistent Roslyn server warm | 0.2399 | 0.8839 |
| Focused core edit and test only, servers disabled | 0.4808 | 2.0869 |

The optimized Release UI and core rebuild results clearly favor C#. The
ordinary Debug comparison is much closer: UI edits slightly favor Rust with
compiler servers disabled, then favor C# once its persistent compiler is warm.
Rust retains an advantage for no-op checks and the selected focused core test
loop. Rust's check-only UI feedback is 0.6792 seconds, but that command does not
produce a runnable executable and is not silently substituted for a full build.

For an **assumed** 40 UI edits, ten core executable rebuilds and ten no-ops per
day, with **no clean build**, the measured medians imply:

- Release executable work: C# saves **484.33 seconds/day** of synchronous wait.
- Debug, servers disabled: Rust saves **9.43 seconds/day**.
- Debug, C# persistent compiler warm: C# saves **34.53 seconds/day**.

Add one measured clean build and C# saves 714.62, 56.11 and 100.06 seconds/day,
respectively. The warm-server clean term uses the explicitly labeled
server-disabled clean measurement; server warmup is a separate cost. The
selected warmup took 2.4616 seconds once, rather than being charged to every edit.
If the agent can overlap half the wait with useful independent work, halve
these savings. These are sensitivity scenarios, not observed daily command
frequencies or total agent productivity.

A different assumed workload can reverse the result: 40 thin CLI-shim edits
and ten no-ops without core rebuilds or cleans favor Rust by 59.11 seconds in
Release and 53.91 seconds in server-disabled Debug. One hundred selected
core-only edit/test invocations favor Rust by 160.61 seconds over the measured
server-disabled C# test workflow. Neither scenario represents normal UI
implementation work; each exposes a real workflow where a generic clean-build
claim would mislead.

The initial Rust Release clean sample used a heavier sampler. Keeping all
three successful samples gives 237.0652 seconds; the later two lighter-sampler
samples have a 239.7243-second median. The limitation is explicit, and this
sensitivity does not change the clean-build conclusion. Small sample counts
and non-randomized project history still limit broader claims.

## Practical decision

For a future desktop application with comparable requirements, give substantial
weight to the measured local edit/test loop, framework feature availability,
platform fit and the team's ability to diagnose it. Treat a faster C# clean
build as a verified operational advantage where the new measurements confirm
it, rather than a universal claim about language productivity. Treat an app/core
incremental or runtime Rust win with the same specificity.

An empirical answer about **total LLM development efficiency** needs matched
maintenance tasks on both isolated apps: same acceptance criteria, comparable
starting state, same model/effort/tool budget, randomized language order,
multiple tasks and logged active time/tokens/tool calls/retries/human changes.
Count successful accepted implementations and review defects, not generated
lines. That missing experiment limits causal claims; it does not invalidate
this review's measured stack build/runtime costs or prevent a practical stack
recommendation based on them.
