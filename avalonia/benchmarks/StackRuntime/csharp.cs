using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using OmarchyNotes.Exchange;
using OmarchyNotes.Avalonia.Editor;

internal static class Program
{
    private static object? sink;
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_libversion();
    private static JsonObject Measure(Action<int> operation, int count)
    {
        var samples = new double[count];
        for (int i = 0; i < count; i++)
        {
            long started = Stopwatch.GetTimestamp(); operation(i);
            samples[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        return new JsonObject { ["sample_values_ms"] = new JsonArray(samples.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()), ["samples"] = count };
    }
    private static JsonObject Memory()
    {
        using var process = Process.GetCurrentProcess(); process.Refresh();
        return new JsonObject { ["rss_bytes"] = process.WorkingSet64, ["high_water_rss_bytes"] = process.PeakWorkingSet64,
            ["managed_heap_bytes"] = GC.GetTotalMemory(false), ["managed_allocated_bytes_cumulative"] = GC.GetTotalAllocatedBytes(),
            ["gc_collections"] = new JsonArray(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)) };
    }
    private static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    private static JsonObject One(double milliseconds) => new() { ["samples"] = 1, ["sample_values_ms"] = new JsonArray(milliseconds) };
    public static void Main(string[] arguments)
    {
        Require(arguments.Length == 2, "Use probe FIXTURE_DIRECTORY NEW_TRIAL_DIRECTORY");
        string fixtures = Path.GetFullPath(arguments[0]), output = Path.GetFullPath(arguments[1]);
        Require(!File.Exists(Path.Combine(output, "result.json")), "Refusing to overwrite result");
        var measurements = new JsonObject(); var memory = new JsonObject(); var checks = new JsonObject();
        var result = new JsonObject { ["stack"] = "csharp", ["pid"] = Environment.ProcessId,
            ["measurements"] = measurements, ["memory"] = memory, ["checks"] = checks,
            ["warmup"] = new JsonObject { ["parse_per_fixture"] = 5, ["serialize_per_fixture"] = 5, ["editor_edits_per_fixture"] = 20, ["query_calls"] = 20, ["conversion_per_fixture"] = 5 },
            ["scope"] = "Production library operations. No GUI rendering, native input or process-start timer. Normal .NET tiered JIT/GC settings. Managed allocation metrics are diagnostic only, not comparable to Rust RSS/history accounting. System SQLite through production P/Invoke.",
            ["runtime"] = RuntimeInformation.FrameworkDescription };
        memory["before"] = Memory();
        result["sqlite_version"] = Marshal.PtrToStringUTF8(sqlite3_libversion());
        string typicalText = File.ReadAllText(Path.Combine(fixtures, "typical.json"));
        foreach (string name in new[] { "typical", "medium", "large" })
        {
            string text = File.ReadAllText(Path.Combine(fixtures, name + ".json"));
            var document = RichDocument.Parse(text); int count = name == "typical" ? 1000 : 30;
            for (int i = 0; i < 5; i++) { sink = RichDocument.Parse(text); sink = document.ToJsonString(RichDocument.JsonOptions); }
            measurements[name + "_parse_validate"] = Measure(_ => sink = RichDocument.Parse(text), count);
            measurements[name + "_serialize"] = Measure(_ => sink = document.ToJsonString(RichDocument.JsonOptions), count);
            measurements[name + "_model_construct"] = Measure(_ => sink = new RichEditorModel(document), name == "typical" ? 100 : 10);
            var leaves = RichDocument.Leaves(document).ToArray();
            string first = RichDocument.String(leaves[0], "id"), last = RichDocument.String(leaves[^1], "id");
            var warm = new RichEditorModel(document);
            for (int i = 0; i < 20; i++) { var position = new EditorPosition(i % 2 == 0 ? first : last, 0); warm.Select(position, position); warm.InsertText("z", 1000 + i * 1000); }
            var editor = new RichEditorModel(document); int edits = name == "typical" ? 1000 : 100;
            measurements[name + "_select_leaf_and_insert"] = Measure(i =>
            {
                var position = new EditorPosition(i % 2 == 0 ? first : last, 0); editor.Select(position, position); editor.InsertText("z", 1000 + i * 1000);
            }, edits);
            Require(editor.Revision == edits, "Not every model edit committed");
            string finalText = editor.Text; var history = editor.History;
            checks[name] = new JsonObject { ["paragraph_leaves"] = leaves.Length, ["inserted_characters"] = edits, ["revision"] = editor.Revision,
                ["retained_undo_steps"] = history.UndoSteps, ["history_bytes_implementation_accounting"] = history.RetainedBytes, ["history_limit_reached"] = history.LimitReached };
            File.WriteAllText(Path.Combine(output, name + "-edited.txt"), finalText);
            measurements[name + "_undo"] = Measure(_ => editor.Undo(), history.UndoSteps);
            measurements[name + "_redo"] = Measure(_ => editor.Redo(), history.UndoSteps);
            Require(editor.Text == finalText, "Redo did not restore exact edited text");
            if (name != "large")
            {
                for (int i = 0; i < 5; i++) { sink = DocumentExchange.ToMarkdown(document); sink = DocumentExchange.ToHtml(document); }
                measurements[name + "_markdown_export"] = Measure(_ => sink = DocumentExchange.ToMarkdown(document), name == "typical" ? 100 : 10);
                measurements[name + "_html_export"] = Measure(_ => sink = DocumentExchange.ToHtml(document), name == "typical" ? 100 : 10);
                File.WriteAllText(Path.Combine(output, name + ".md"), DocumentExchange.ToMarkdown(document));
                File.WriteAllText(Path.Combine(output, name + ".html"), DocumentExchange.ToHtml(document));
            }
            sink = null;
            memory[name] = Memory();
            File.WriteAllText(Path.Combine(output, "result.partial.json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        string root = Path.Combine(output, "library");
        long startedOpen = Stopwatch.GetTimestamp(); var store = new LibraryStore(root);
        measurements["library_open_validate_10000"] = One(Stopwatch.GetElapsedTime(startedOpen).TotalMilliseconds);
        for (int i = 0; i < 20; i++) sink = store.QueryNotes(i % 2 == 0 ? "research" : "");
        foreach (var (name, text) in new[] { ("metadata_page_200", ""), ("fts_prefix_200", "research"), ("fts_two_terms_200", "road budget") })
            measurements[name] = Measure(_ => { var page = store.QueryNotes(text); Require(page.Rows.Count == 200 && page.HasMore, "Expected full metadata page"); sink = page; }, 100);
        string? firstId = null;
        measurements["read_all_10000_documents"] = Measure(_ => { var notes = store.ListNotes(limit: 10000); Require(notes.Count == 10000, "Wrong library cardinality"); firstId = notes[0].Id; sink = notes; }, 1);
        sink = null;
        var body = RichDocument.Parse(typicalText); var created = new List<Note>();
        measurements["durable_create_typical"] = Measure(_ => created.Add(store.CreateNote(body)), 50);
        var note = created[0];
        measurements["durable_save_typical"] = Measure(i =>
        {
            note.Body["blocks"]![0]!["spans"]![0]!["text"] = "Saved revision " + (i + 1);
            note = store.Save(note);
        }, 50);
        Require(note.Revision == 51, "Durable save revision mismatch");
        checks["library"] = new JsonObject { ["seed_notes"] = 10000, ["created_notes"] = 50, ["last_saved_revision"] = note.Revision, ["first_note_id"] = firstId,
            ["sql_query_samples_per_kind"] = 100, ["create_save_synchronous"] = "FULL", ["journal_mode"] = "WAL" };
        File.WriteAllText(Path.Combine(output, "result.partial.json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        measurements["pdf_typical_a4_publish"] = Measure(i => DocumentExchange.ExportPdf(body, Path.Combine(output, $"typical-{i}.pdf"), RichDocument.Title(body), "a4"), 5);
        string attachmentPath=Path.Combine(fixtures,"attachment-32m.bin");
        Require(new FileInfo(attachmentPath).Length==32*1024*1024,"Prepare exact shared32MiB input");
        var attachmentIds=new List<string>();
        for(int i=0;i<2;i++)
        {
            JsonObject? span=null;
            measurements[i==0?"attachment_import_32m":"attachment_duplicate_content_32m"] = Measure(_=>span=store.ImportAsset(note.Id,attachmentPath,false),1);
            string id=RichDocument.String(span!,"attachment");attachmentIds.Add(id);
            Require(store.AttachmentInfo(id)["size"]!.GetValue<long>()==32*1024*1024,"Wrong imported attachment size");
            var paragraph=RichDocument.Block();paragraph["spans"]=new JsonArray(span);
            note.Body["blocks"]!.AsArray().Add(paragraph);
            measurements["attachment_insert_save_"+(i+1)] = Measure(_=>note=store.Save(note),1);
        }
        Require(attachmentIds[0]!=attachmentIds[1],"Duplicate content must get fresh attachment identities");
        var firstInfo=store.AttachmentInfo(attachmentIds[0]);var secondInfo=store.AttachmentInfo(attachmentIds[1]);
        Require(RichDocument.String(firstInfo,"hash")==RichDocument.String(secondInfo,"hash"),"Duplicate content did not deduplicate");
        checks["media"] = new JsonObject { ["input_bytes"]=32*1024*1024,["attachment_ids"]=new JsonArray(attachmentIds.Select(x=>(JsonNode?)JsonValue.Create(x)).ToArray()),["blob_hash"]=RichDocument.String(firstInfo,"hash"),["note_revision"]=note.Revision };
        memory["before_close"] = Memory();
        long startedClose = Stopwatch.GetTimestamp(); store.Dispose(); measurements["library_close"] = One(Stopwatch.GetElapsedTime(startedClose).TotalMilliseconds);
        long startedReopen = Stopwatch.GetTimestamp(); using (var reopened = new LibraryStore(root))
        {
            measurements["library_reopen_validate_10050"] = One(Stopwatch.GetElapsedTime(startedReopen).TotalMilliseconds);
            Require(reopened.QueryNotes().Rows.Count == 200, "Reopened store unusable");
        }
        string backup=Path.Combine(output,"backup");JsonObject? backupReceipt=null;
        measurements["closed_library_backup_10050_plus_32m"] = Measure(_=>{using var closedOwner=new LibraryStore(root);backupReceipt=closedOwner.Backup(backup);},1);
        var manifest=backupReceipt!["manifest"]!.AsObject();
        Require(manifest["notes"]!.GetValue<long>()==10050 && manifest["blobs"]!.GetValue<int>()==1,"Backup cardinality mismatch");
        checks["backup"] = new JsonObject { ["notes"]=manifest["notes"]!.DeepClone(),["blobs"]=manifest["blobs"]!.DeepClone(),["bytes"]=manifest["bytes"]!.DeepClone() };
        measurements["inspect_backup_10050_plus_32m"] = Measure(_=>sink=LibraryStore.InspectBackup(backup),1);
        measurements["restore_backup_10050_plus_32m"] = Measure(_=>sink=LibraryStore.RestoreBackup(backup,Path.Combine(output,"restored")),1);
        sink=null;
        memory["final"] = Memory();
        File.WriteAllText(Path.Combine(output, "result.json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        GC.KeepAlive(sink); Console.WriteLine("Completed C# paired-library probe");
    }
}
