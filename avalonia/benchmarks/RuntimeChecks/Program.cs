using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Headless;
using global::Avalonia.Media;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia;
using OmarchyNotes.Avalonia.Editor;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using Doc = OmarchyNotes.Avalonia.Editor.EditorDocument;

if (!args.Contains("--run"))
{
    Console.WriteLine("Plan only. RuntimeChecks --run --output NEW_DIRECTORY [--pilot] [--scenario editor|library|all]. Synthetic headless Skia frames only; no host GUI/audio/user library. Full editor:1000 ordinary edits,100 large edits,100 scroll offsets; library:10k notes/200-row SQL paging/100 actual window note switches. --pilot measures only initial large layout and up to3 edits, retaining failure before expensive full sampling.");
    return;
}
string Argument(string name, string fallback) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback; }
var output = Path.GetFullPath(Argument("--output", ""));
if (string.IsNullOrWhiteSpace(Argument("--output", "")) || Directory.Exists(output) || File.Exists(output)) throw new ArgumentException("Choose a new output directory.");
var scenario = Argument("--scenario", "all"); if (!new[] { "all", "editor", "library" }.Contains(scenario)) throw new ArgumentException("Unknown scenario.");
Directory.CreateDirectory(output);
if (args.Contains("--pdf-only")) { PdfFixtures.Write(output); Console.WriteLine("Actual current exporter PDF fixtures written: " + output); return; }
var scratch = Path.Combine(Path.GetTempPath(), "avalonia-runtime-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(scratch);
foreach (var (key, folder) in new[] { ("XDG_CONFIG_HOME", "config"), ("XDG_DATA_HOME", "data"), ("XDG_STATE_HOME", "state"), ("XDG_CACHE_HOME", "cache") })
{ var path = Path.Combine(scratch, folder); Directory.CreateDirectory(path); Environment.SetEnvironmentVariable(key, path); }
var report = new JsonObject
{
    ["status"] = "incomplete", ["backend"] = "Avalonia.Headless12.2.1 + actual Skia CPU framebuffer; native X11/XWayland submission and display presentation excluded",
    ["method"] = "Public headless input helpers drain dispatcher/render ticks before and after input; full CPU layout/raster completion is included, not equivalent to GPUI scene-only draw. Frame readback/capture is outside timed loops.",
    ["source_revision"] = Environment.GetEnvironmentVariable("NOTES_RUNTIME_REVISION") ?? "unrecorded",
    ["source_condition"] = Environment.GetEnvironmentVariable("NOTES_RUNTIME_SOURCE_CONDITION") ?? "worktree; revision label alone does not establish source identity",
    ["application_sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(RichNoteEditor).Assembly.Location))),
    ["runtime_check_sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(System.Reflection.Assembly.GetExecutingAssembly().Location))),
    ["source_manifest"] = Environment.GetEnvironmentVariable("NOTES_RUNTIME_SOURCE_MANIFEST") is { } manifest ? JsonNode.Parse(File.ReadAllText(manifest)) : null,
    ["logical_viewport"] = new JsonArray(1440, 960), ["scale"] = 1, ["machine_before"] = Memory(), ["pilot"] = args.Contains("--pilot"),
    ["budgets"] = new JsonObject { ["typical_p95_ms"] = 16, ["typical_p99_ms"] = 50, ["large_first_viewport_ms"] = 500, ["large_p95_ms"] = 33, ["large_max_ms"] = 100, ["scroll_p95_ms"] = 8, ["ordinary_switch_p95_ms"] = 100 },
    ["limitations"] = new JsonArray("Pure editor viewport is wider than production document column; MainWindow save/sidebar work excluded from edit timing", "Large first-render time includes in-memory fixture generation, editor construction/load and first CPU framebuffer; not cold-process launch", "No native IME/AT-SPI/input or display presentation", "10k query paging timings measure SQL, not debounce-to-rendered search", "No 1GB media corpus, cold-process launch or compositor idle proof", "Background machine load recorded; no language comparison is established by different renderer/timing boundaries")
};
void Save() => File.WriteAllText(Path.Combine(output, "runtime.json"), report.ToJsonString(new() { WriteIndented = true }));
Save();
try
{
    var session = HeadlessUnitTestSession.StartNew(typeof(RuntimeBuilder));
    try { await session.Dispatch<int>(async () =>
    {
        if (scenario is "all" or "editor")
        {
            if (!args.Contains("--pilot"))
            {
                using var owned = new EditorWindow(Typical(0)); var window = owned.Window; var editor = owned.Editor;
                var before = editor.Model.Revision; var values = new List<double>();
                for (var i = 0; i < 1000; i++) { var sw = Stopwatch.StartNew(); window.KeyTextInput("x"); values.Add(sw.Elapsed.TotalMilliseconds); if ((i + 1) % 100 == 0) { report["typical_edits"] = Samples(values); Save(); } }
                Check(editor.Model.Revision - before == 1000, "Every ordinary edit must reach the model");
                report["typical_edits"] = Samples(values); report["typical_history"] = JsonSerializerNode(editor.Model.History); report["typical_memory"] = Memory(); Save();
            }
            var started = Stopwatch.StartNew();
            using (var owned = new EditorWindow(Large()))
            {
                var window = owned.Window; var editor = owned.Editor;
                report["large_first_render_ms"] = started.Elapsed.TotalMilliseconds;
                report["large_initial_textboxes"] = window.GetVisualDescendants().OfType<TextBox>().Count();
                report["large_initial_memory"] = Memory(); Save();
                using (var frame = window.GetLastRenderedFrame()) frame?.Save(Path.Combine(output, "large-first.png"), global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                var edits = new List<double>(); var before = editor.Model.Revision; var expected = args.Contains("--pilot") ? 3 : 100;
                for (var i = 0; i < expected; i++)
                {
                    editor.Model.Select(i % 2 == 0 ? 0 : Math.Min(200_000, editor.Model.Text.Length), i % 2 == 0 ? 0 : Math.Min(200_000, editor.Model.Text.Length)); editor.FocusWriting();
                    var sw = Stopwatch.StartNew(); window.KeyTextInput("z"); edits.Add(sw.Elapsed.TotalMilliseconds);
                    report["large_edits"] = Samples(edits); report["large_completed_edits"] = editor.Model.Revision - before; Save();
                    if (args.Contains("--pilot") && edits[^1] > 1000) { report["pilot_stopped_after_slow_edit"] = true; break; }
                }
                report["large_full_100_edit_workload_complete"] = !args.Contains("--pilot") && edits.Count == 100;
                report["large_history"] = JsonSerializerNode(editor.Model.History);
                if (!args.Contains("--pilot"))
                {
                    var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First(); var timings = new List<double>(); var offsets = new List<double>();
                    for (var i = 0; i < 100; i++) { var sw = Stopwatch.StartNew(); scroll.Offset = new Vector(0, i * 1000); Draw(window); timings.Add(sw.Elapsed.TotalMilliseconds); offsets.Add(scroll.Offset.Y); }
                    Check(offsets.Distinct().Count() == 100, "Scrolling requires100 distinct achieved positions"); report["large_scroll"] = Samples(timings); report["achieved_scroll_y"] = new JsonArray(offsets.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                }
                report["large_final_textboxes"] = window.GetVisualDescendants().OfType<TextBox>().Count(); report["large_final_memory"] = Memory(); Save();
            }
        }
        if (!args.Contains("--pilot") && scenario is "all" or "library")
        {
            var seed = Stopwatch.StartNew(); using var store = new LibraryStore(Path.Combine(scratch, "library")); var ids = new List<string>();
            store.RunAtomic(() => { for (var i = 0; i < 10_000; i++) { var note = store.CreateNote(Typical(i)); if (i < 100) ids.Add(note.Id); } return true; });
            report["library_seed_excluded_ms"] = seed.Elapsed.TotalMilliseconds;
            var seen = new HashSet<string>(); var pages = new List<double>();
            for (var offset = 0; offset < 10_000; offset += 200) { var sw = Stopwatch.StartNew(); var page = store.ListNotes(limit: 200, offset: offset); pages.Add(sw.Elapsed.TotalMilliseconds); Check(page.Count == 200, "Every fixture page must contain200 actual notes"); foreach (var note in page) Check(seen.Add(note.Id), "Paging returned a duplicate identity"); }
            Check(seen.Count == 10_000, "Paging must reach all10000 notes"); report["sql_10k_paging"] = Samples(pages); report["paged_distinct_ids"] = seen.Count; Save();
            var open = Stopwatch.StartNew(); var main = new MainWindow(store, new Preferences { Appearance = "reference" }); main.Show(); await main.Ready; Draw(main);
            report["library_first_shell_ready_frame_ms"] = open.Elapsed.TotalMilliseconds;
            var switches = new List<double>(); var retained = new List<int>(); var rss = new List<long>();
            for (var i = 0; i < 100; i++)
            {
                var sw = Stopwatch.StartNew(); await main.OpenNote(ids[i]); Draw(main); switches.Add(sw.Elapsed.TotalMilliseconds); retained.Add(main.RetainedEditorCount); rss.Add(Process.GetCurrentProcess().WorkingSet64);
                if ((i + 1) % 10 == 0) { report["ordinary_switches"] = Samples(switches); report["retained_editors"] = new JsonArray(retained.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()); report["switch_rss_bytes"] = new JsonArray(rss.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()); Save(); }
            }
            Check(retained.All(n => n <= 5), "Saved-session retention must remain active+four idle editors");
            Check(await main.SaveAll(), "Final fixture drafts must be acknowledged saved"); main.Close(); Draw(null);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); report["library_after_close_gc_memory"] = Memory(); Save();
        }
        report["workload_callback_completed"] = true; Save();
        return 0;
    }, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); }
    finally { await Task.Run(session.Dispose); }
    report["status"] = args.Contains("--pilot") ? "observed bounded pilot; full acceptance samples unverified" : "observed; inspect unchanged budgets and method limits";
}
catch (Exception error) { report["status"] = "failed"; report["error"] = error.ToString(); throw; }
finally { report["machine_after"] = Memory(); Save(); try { Directory.Delete(scratch, true); } catch (IOException) { } }
Console.WriteLine(report.ToJsonString(new() { WriteIndented = true }));

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static JsonNode? JsonSerializerNode<T>(T value) => System.Text.Json.JsonSerializer.SerializeToNode(value);
static JsonObject Memory()
{
    using var process = Process.GetCurrentProcess(); process.Refresh();
    return new() { ["rss_bytes"] = process.WorkingSet64, ["peak_rss_bytes"] = process.PeakWorkingSet64, ["managed_heap_bytes"] = GC.GetTotalMemory(false), ["total_allocated_bytes"] = GC.GetTotalAllocatedBytes(), ["timestamp_utc"] = DateTimeOffset.UtcNow.ToString("O"), ["load_average"] = File.Exists("/proc/loadavg") ? File.ReadAllText("/proc/loadavg").Trim() : "unavailable" };
}
static JsonObject Samples(List<double> values)
{
    var sorted = values.Order().ToArray(); double? P(double p) => sorted.Length == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * p) - 1, 0, sorted.Length - 1)];
    return new() { ["samples"] = values.Count, ["p50_ms"] = P(.5), ["p95_ms"] = P(.95), ["p99_ms"] = P(.99), ["min_ms"] = values.Count == 0 ? null : values.Min(), ["max_ms"] = values.Count == 0 ? null : values.Max(), ["mean_ms"] = values.Count == 0 ? null : values.Average(), ["raw_ms"] = new JsonArray(values.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) };
}
static void Draw(Window? window)
{
    for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); if (!Dispatcher.UIThread.HasJobsWithPriority(DispatcherPriority.SystemIdle)) break; }
}
static JsonObject Typical(int index)
{
    var doc = Doc.Create($"Synthetic research note {index:D5}\nRoadmap budget research customer migration meeting sqlite Wayland é 👩‍👩‍👧‍👦 日本語 العربية.\nA second independent paragraph for bounded realistic note switching.");
    Doc.Kind(Doc.Blocks(doc)[0]!.AsObject(), "h1"); return doc;
}
static JsonObject Large()
{
    var blocks = new JsonArray();
    for (var i = 0; i < 3000; i++)
    {
        var p = Doc.Paragraph(); p["spans"] = new JsonArray(new JsonObject { ["text"] = $"Paragraph {i} of a long research note with " }, new JsonObject { ["text"] = "some emphasis", ["marks"] = new JsonArray("italic") }, new JsonObject { ["text"] = " and enough text to wrap across the column." }); blocks.Add(p);
        if (i % 150 == 0)
        {
            var cells = new JsonArray(); for (var y = 0; y < 3; y++) for (var x = 0; x < 3; x++) cells.Add(new JsonObject { ["row"] = y, ["col"] = x, ["blocks"] = new JsonArray(Doc.Paragraph("cell")) });
            blocks.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = 3, ["columns"] = 3, ["cells"] = cells });
        }
    }
    return new() { ["schema"] = 1, ["blocks"] = blocks };
}
public static class RuntimeBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<global::OmarchyNotes.Avalonia.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
sealed class EditorWindow : IDisposable
{
    public RichNoteEditor Editor { get; }
    public Window Window { get; }
    public EditorWindow(JsonObject document)
    {
        Editor = new RichNoteEditor { Document = document, WritingFontFamily = new FontFamily("avares://omarchy-notes-avalonia/Assets/Fonts#Noto Serif") };
        Window = new Window { Width = 1440, Height = 960, Content = Editor }; Window.Show(); Editor.FocusWriting();
        Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); using var frame = Window.GetLastRenderedFrame();
        if (frame is null) throw new InvalidOperationException("No genuine Skia framebuffer was rendered.");
    }
    public void Dispose() { Window.Close(); Editor.ReleaseResources(); }
}
