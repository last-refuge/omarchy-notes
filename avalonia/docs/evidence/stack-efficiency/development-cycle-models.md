# Development build-wait scenarios

These are assumed command frequencies applied to the completed measured median seconds. Positive seconds saved favors C#; negative favors Rust. They are not measured LLM active time, tokens, or overall project productivity. The UI profiles use real UI implementation edits; the CLI profiles use the separate executable shim edit.

| Profile | 1 clean + 40 edits + 10 core + 10 no-ops: C# seconds saved/day | 0 clean + 40 edits + 10 core + 10 no-ops | 0 clean + 40 edits + 0 core + 10 no-ops |
| --- | ---: | ---: | ---: |
| release-cli | +373.30 | +143.01 | -59.11 |
| release-ui | +714.62 | +484.33 | +282.21 |
| debug-cli | +17.81 | -47.72 | -53.91 |
| debug-ui | +56.11 | -9.43 | -15.61 |
| debug-cli-roslyn-server | +42.66 | -22.88 | -36.02 |
| debug-ui-roslyn-server | +100.06 | +34.53 | +21.38 |

Compiler waiting is fully synchronous in these examples. If only half the waiting blocks useful agent work, halve the saved seconds; task implementation, diagnosis, review and human intervention remain unmeasured. Twenty-workday projections and measured phase values are in [development-cycle-models.json](development-cycle-models.json).

The Debug warm-Roslyn profiles exclude one-time server setup; their clean phase, where used, is the measured baseline clean build with servers disabled. Zero-clean variants describe steady state more directly. Cargo check-only feedback is a separate endpoint from a runnable build and is not substituted into these executable-build profiles.

Focused core edit-and-test invocations rebuild only the tested core, not the GUI executable. Their C# baseline has servers disabled. They must not be double-counted as full core executable rebuilds unless the workflow actually executes both commands.

| Focused edit-and-test | Rust median seconds | C# median seconds | C# seconds saved over 100 invocations |
| --- | ---: | ---: | ---: |
| Core test only | 0.4808 | 2.0869 | -160.61 |

The first Rust Release clean sample used heavier observation than the subsequent two. The raw study retains all three; the JSON includes the later-two sensitivity rather than concealing the method change. These small samples and illustrative frequencies are a local decision aid, not a causal language-productivity experiment.
