# Pinned Avalonia 12.2.1 rendering timing hooks

Source review only, at Avalonia commit `f82550b9cd828c89a362de308cf57e433b6f147f`. No framework installation or Rust change is needed.

## CPU regions

Set `AppContext.SetSwitch("Avalonia.Diagnostics.Diagnostic.IsEnabled", true)` before framework initialization. Use a `System.Diagnostics.Metrics.MeterListener`, enable only instruments whose meter is `Avalonia.Diagnostic.Meter`, and register a double measurement callback. Durations are milliseconds measured with Stopwatch at scope entry/disposal:

| Instrument | Region |
| --- | --- |
| `avalonia.ui.input.time` | UI input processing; may contain synchronous layout work |
| `avalonia.ui.measure.time` | UI measurement pass |
| `avalonia.ui.arrange.time` | UI arrangement pass |
| `avalonia.ui.render.time` | UI render-recording pass |
| `avalonia.comp.update.time` | Render-thread compositor update |
| `avalonia.comp.render.time` | Render-thread compositor render |

Retain counts, raw timestamps, thread IDs and phase boundaries. Input may include synchronous measure/arrange work, so summing these regions can double-count. These are not compositor-presentation acknowledgements. Source: [metrics scopes](https://github.com/AvaloniaUI/Avalonia/blob/f82550b9cd828c89a362de308cf57e433b6f147f/src/Avalonia.Base/Diagnostics/Diagnostic.Metrics.cs), [instrument names](https://github.com/AvaloniaUI/Avalonia/blob/f82550b9cd828c89a362de308cf57e433b6f147f/src/Avalonia.Base/Diagnostics/Diagnostic.Consts.cs).

## Completion fences

The public compositor is available through `ElementComposition.GetElementVisual(editor)?.Compositor`. `RequestCompositionBatchCommitAsync()` exposes:

- `Processed`: the batch was deserialized on the render thread, before rendering.
- `Rendered`: the render thread completed rendering the batch.

`RequestCommitAsync()` returns the Processed task. Neither fence establishes physical display presentation. Source: [Compositor](https://github.com/AvaloniaUI/Avalonia/blob/f82550b9cd828c89a362de308cf57e433b6f147f/src/Avalonia.Base/Rendering/Composition/Compositor.cs).

## SceneInvalidated

The internal `IRenderer.SceneInvalidated` event is coalesced. CompositingRenderer waits for the batch's Rendered task, then posts the notification to the UI dispatcher at Input priority. Input-to-event latency therefore includes rendering and UI queue delay. It must not be labelled scene-only CPU recording or display presentation. Source: [CompositingRenderer.UpdateCore](https://github.com/AvaloniaUI/Avalonia/blob/f82550b9cd828c89a362de308cf57e433b6f147f/src/Avalonia.Base/Rendering/Composition/CompositingRenderer.cs).

The headless input helper drains dispatcher jobs and forces render ticks before and after each injected input. Its duration includes full headless CPU raster and frame-drain overhead. That existing raw measurement remains valid under its own description; adding native/region diagnostics does not retroactively make its failed budget pass. Source: [HeadlessWindowExtensions.RunJobsOnImpl](https://github.com/AvaloniaUI/Avalonia/blob/f82550b9cd828c89a362de308cf57e433b6f147f/src/Headless/Avalonia.Headless/HeadlessWindowExtensions.cs).

## RuntimeChecks recording format

RuntimeChecks enables only the six public histograms before framework initialization. Existing action counts, full-frame Stopwatch scopes and budgets remain unchanged. `runtime.json` contains `cpu_regions`: compact per-phase/per-instrument count, inclusive sum/min/max/mean and managed thread IDs. `cpu-regions.jsonl` retains raw measurement callbacks and action begin/end markers for `typical_edit`, `large_navigation`, `large_edit` and `large_scroll`. Action end markers carry six matching counts and inclusive sums in the named instrument order. Startup, teardown and work received between action windows are retained as `outside_action`.

Attribution is by callback reception time inside each action window, not causal input identity: render-thread scopes can straddle windows. Timestamps are monotonic milliseconds from the recorded Stopwatch origin; thread IDs are managed .NET IDs, not OS thread IDs. Raw measurements are capped at 100,000, with explicit drop counts; aggregate counters continue. Incremental JSONL serialization/file writes occur outside the existing full-frame Stopwatches. Enabled diagnostics and in-memory callback recording still add overhead inside framework scopes, so this is an instrumented attribution run, not a retroactive reinterpretation of earlier raw results.

## Executed instrumented editor run

The release build passed with zero warnings/errors. The full editor-only workload completed once, exit 0: 1,000 ordinary edits, 100 large edits, 100 navigation markers and 100 distinct achieved scroll offsets. All six instruments published; 11,772 raw measurements and 1,300 completed actions were retained with zero drops/scope errors. Every callback ran on managed thread 4 in this headless run, so a separate parallel GPU render thread is not inferred.

| Existing full-frame scope | p95 | Existing limit | Result |
| --- | ---: | ---: | --- |
| Ordinary edit | 13.6954 ms | 16 ms | Pass |
| Large edit | 39.6741 ms | 33 ms | Fail |
| Scroll | 23.0911 ms | 8 ms | Fail |

Ordinary p99 was 14.2452 ms; large maximum 43.0582 ms; first viewport 134.0047 ms. The same raw gates remain in force. Per-action inclusive CPU-region sums place substantial time in headless compositor raster: p95 10.1082 ms for ordinary edits, 25.3001 ms for large edits, 12.7080 ms for scrolling. UI render-recording p95 was 0.0721/0.7486/0.3782 ms respectively. Scroll measure-pass p95 was 7.4710 ms. These regions are correlation windows and must not replace the full-frame failures or be summed with inclusive input as disjoint time.

Portable receipts: [full report](runtime-cpu-final.json), [CPU summary](runtime-cpu-summary-final.json), [source manifest](runtime-cpu-final-source.json), [complete compressed raw JSONL](runtime-cpu-regions-final.jsonl.gz), [hashes and gate record](runtime-cpu-preservation.json). The 267 hashed source files were rechecked after the run with zero changes. Originals and logs remain under `/tmp/avalonia-parity-latency-final*`. SQL paging and window switching were not repeated by this editor-only attribution run.
