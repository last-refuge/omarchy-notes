using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using OmarchyNotes.Exchange;
using SkiaSharp;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static IEnumerable<JsonObject> Blocks(JsonObject doc) => ((JsonArray)doc["blocks"]!).OfType<JsonObject>();
static string Kind(JsonObject node) => node["type"]!.GetValue<string>();
var output = args.Length == 0 ? Path.Combine(Path.GetTempPath(), "avalonia-exchange-" + Guid.NewGuid().ToString("N")) : Path.GetFullPath(args[0]);
if (Directory.Exists(output)) throw new Exception("Choose a new check output directory."); Directory.CreateDirectory(output);
var completed = new List<string>();
var markdown = "# Exchange plan\n\n**bold** _italic_ ~~removed~~ `code` <u>underlined</u> <mark>highlight</mark> [site](https://example.com)\n\n- [x] checked\n    - nested\n\n| Item | Value |\n| --- | --- |\n| café | 世界 |\n\n> A quotation";
var doc = DocumentExchange.FromMarkdown(markdown); RichDocument.Validate(doc);
Check(Blocks(doc).Any(b => Kind(b) == "table") && Blocks(doc).Any(b => Kind(b) == "quote"), "Markdown block semantics");
foreach (var mark in new[] { "bold", "italic", "underline", "strikethrough", "highlight", "code" }) Check(doc.ToJsonString().Contains('"' + mark + '"'), "Markdown mark " + mark);
var roundtrip = DocumentExchange.FromMarkdown(DocumentExchange.ToMarkdown(doc));
foreach (var visible in new[] { "café", "世界", "checked", "quotation", "underlined" }) Check(RichDocument.PlainText(roundtrip).Contains(visible), "Markdown roundtrip lost " + visible);
Console.WriteLine("Checking next exchange workflow"); completed.Add("Markdown marks/lists/quotes/table semantic roundtrip");
var common = DocumentExchange.FromMarkdown("""
[Reference][target] and [balanced](https://example.com/a(b(c))) and [escaped](https://example.com/a\(b\)).

[target]: https://example.org/reference "Reference title"

***nested emphasis*** and \*literal stars\*.

```csharp
var literal = "<tag> & **not bold**";
```
""");
var commonJson = common.ToJsonString();
Check(commonJson.Contains("https://example.org/reference") && commonJson.Contains("https://example.com/a(b(c))") && commonJson.Contains("https://example.com/a(b)"), "CommonMark reference or balanced/escaped URL lost");
Check(Blocks(common).SelectMany(b => ((JsonArray)b["spans"]!).OfType<JsonObject>()).Any(s => s["text"]?.GetValue<string>() == "nested emphasis" && s["marks"]!.AsArray().Any(m => m!.GetValue<string>() == "bold") && s["marks"]!.AsArray().Any(m => m!.GetValue<string>() == "italic")), "Nested CommonMark emphasis lost");
Check(RichDocument.PlainText(common).Contains("*literal stars*") && RichDocument.PlainText(common).Contains("<tag> & **not bold**"), "CommonMark escaped/fenced literal data changed");
var literalDocument = DocumentExchange.FromText("*literal* [x] #heading _text_ 3. marker");
Check(RichDocument.PlainText(DocumentExchange.FromMarkdown(DocumentExchange.ToMarkdown(literalDocument))) == RichDocument.PlainText(literalDocument), "Markdown export reinterpreted literal punctuation");
completed.Add("CommonMark reference/balanced/escaped links, nested emphasis, fenced code and literal roundtrip");
var html = DocumentExchange.FromHtmlReviewed("<html><head><script>secret-script</script></head><body><div><ul><li><strong>one</strong><ul><li>two</li></ul></li></ul><p><a href='javascript:bad()'>label</a><img src='https://example.com/private.png' alt='remote image'></p><table><tr><th colspan='2'>merged</th></tr><tr><td>A</td><td><em>B</em></td></tr></table></div></body></html>");
Check(!RichDocument.PlainText(html.Body).Contains("secret-script"), "Active HTML leaked");
Check(!DocumentExchange.ToHtml(html.Body).Contains("javascript:"), "Unsafe HTML href leaked");
var lists = Blocks(html.Body).Where(b => Kind(b) == "list").ToArray(); Check(lists.Length == 2 && lists[0]["indent"]!.GetValue<int>() == 0 && lists[1]["indent"]!.GetValue<int>() == 1, "HTML list nesting");
Check(html.Warnings.Count >= 2 && html.Body.ToJsonString().Contains("colSpan"), "HTML warnings/merged table"); Console.WriteLine("Checking next exchange workflow"); completed.Add("Inert HTML, warnings, links, nested lists and merged cells");
var source = Path.Combine(output, "source", "notes"); Directory.CreateDirectory(source);
using (var bitmap = new SKBitmap(48, 24)) { using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.CornflowerBlue); using var image = SKImage.FromBitmap(bitmap); using var png = image.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(Path.Combine(source, "plot.png"), png.ToArray()); }
File.WriteAllText(Path.Combine(source, "a.md"), "# Frozen source\n\n![Plot][plot]\n\n[Other note][other]\n\n[file][file]\n\n[plot]: plot.png\n[other]: b.txt\n[file]: receipt.bin");
File.WriteAllText(Path.Combine(source, "b.txt"), "Second imported note"); File.WriteAllText(Path.Combine(source, "receipt.bin"), "Receipt bytes");
var previews = DocumentExchange.PreviewImport([source]); Check(previews.Count == 2, "Folder note scan");
var frozenHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(source, "plot.png"))));
File.WriteAllText(Path.Combine(source, "a.md"), "Changed after preview"); File.WriteAllBytes(Path.Combine(source, "plot.png"), [1, 2, 3]);
using var store = new LibraryStore(Path.Combine(output, "library")); store.CreateFolder("notes");
var imported = DocumentExchange.Import(store, previews);
Check(imported.Count == 2 && store.ListFolders().Any(f => f.Name == "notes (2)"), "Folder collision/preserved hierarchy");
var media = imported.Single(n => n.Title.Contains("Frozen source"));
Check(media.Body.ToJsonString().Contains(frozenHash) && !media.Body.ToJsonString().Contains("Changed after preview"), "Prepared bytes/body were reread");
Check(media.Body.ToJsonString().Contains("note://"), "Selected note link not remapped");
Check(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(store.AssetPath(frozenHash)))) == frozenHash, "Imported asset hash");
Console.WriteLine("Checking next exchange workflow"); completed.Add("Reviewed folder import freezes source/body/assets and remaps selected note links");
var before = store.ListNotes(limit: 1000).Count; var beforeFolders = store.ListFolders().Count;
var invalid = DocumentExchange.FromText("deliberate rollback"); ((JsonObject)((JsonArray)Blocks(invalid).First()["spans"]!)[0]!)["importToken"] = "missing";
try { DocumentExchange.Import(store, [previews[0], new ImportPreview("rollback.txt", "rollback", invalid, []) { RelativeFolder = "rollback-folder" }]); throw new Exception("Expected transaction failure"); } catch (InvalidOperationException) { }
Check(store.ListNotes(limit: 1000).Count == before && store.ListFolders().Count == beforeFolders, "Import batch partially committed"); Console.WriteLine("Checking next exchange workflow"); completed.Add("Whole import SQL rollback after a later note fails");
media.Body["futureProperty"] = new JsonObject { ["opaque"] = 42 }; media = store.Save(media);
DocumentExchange.ExportNote(store, media, Path.Combine(output, "note.html"), "html");
Check(File.ReadAllText(Path.Combine(output, "note.html")).Contains(".assets/"), "Portable HTML lacks asset URLs");
var oldOutput = File.ReadAllBytes(Path.Combine(output, "note.html"));
try { DocumentExchange.ExportNote(store, media, Path.Combine(output, "note.html"), "html"); throw new Exception("Expected collision refusal"); } catch (IOException) { }
Check(File.ReadAllBytes(Path.Combine(output, "note.html")).SequenceEqual(oldOutput), "Existing export changed");
store.RunAtomic(() => { for (var i = 0; i < 205; i++) store.CreateNote(DocumentExchange.FromText("Paged note " + i)); return 0; });
DocumentExchange.ExportLibrary(store, Path.Combine(output, "portable-library"));
var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "portable-library", "manifest.json")))!;
Check(((JsonArray)manifest["notes"]!).Count == before + 205, "Library export truncated at 200 notes");
Check(store.GetNote(media.Id)!.Body["futureProperty"]!["opaque"]!.GetValue<int>() == 42, "Export changed source unknown data"); Console.WriteLine("Checking next exchange workflow"); completed.Add("Paged whole-library export, media copies, collision refusal and unchanged source");
var pdfDoc = DocumentExchange.FromMarkdown("# Unicode PDF\n\nCafé e\u0301 — 世界 — العربية עברית — 🙂\n\n**Bold** _italic_ <u>underline</u> <mark>highlight</mark>\n\n| Cell A | Cell B |\n|---|---|\n| Grid text | 世界 |\n\n" + string.Join("\n\n", Enumerable.Range(0, 110).Select(i => $"Paragraph {i}: pagination preserves every final line.")));
static string VisualOrder(string value)
{
    var bidi = new PdfBidi(value); var runes = value.EnumerateRunes().ToArray();
    return string.Concat(bidi.VisualOrder(Enumerable.Range(0, runes.Length).Select(i => (i, 1)).ToArray()).Select(i => runes[i].ToString()));
}
Check(VisualOrder("abc אבג 123 def") == "abc 123 גבא def", "Mixed-direction PDF run ordering separated RTL words from their numeric context");
Check(VisualOrder("abc (אבג 123 דהו) xyz") == "abc (והד 123 גבא) xyz", "PDF paired-bracket direction resolution changed mixed text");
var wrappedBidi = new PdfBidi("abc אבג דהו xyz");
Check(wrappedBidi.VisualOrder(new[] { (4, 3), (7, 1), (8, 3) }).SequenceEqual(new[] { 2, 1, 0 }), "Wrapped PDF line lost its paragraph embedding context or nonzero offset");
var hebrewBidi = new PdfBidi("אחד שתיים שלוש");
Check(hebrewBidi.RightToLeft && hebrewBidi.VisualOrder(new[] { (0, 3), (3, 1), (4, 5), (9, 1), (10, 4) }).SequenceEqual(new[] { 4, 3, 2, 1, 0 }), "RTL PDF word groups are not ordered visually");
Console.WriteLine("Generating Unicode PDF"); DocumentExchange.ExportPdf(pdfDoc, Path.Combine(output, "unicode-a4.pdf"), "Unicode PDF", "a4");
Console.WriteLine("Generating media PDF"); DocumentExchange.ExportNote(store, media, Path.Combine(output, "media.pdf"), "pdf");
DocumentExchange.ExportNote(store, media, Path.Combine(output, "media-letter.pdf"), "pdf", "letter");
Check(Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(output, "unicode-a4.pdf")), 0, 5) == "%PDF-", "PDF header");
Console.WriteLine("Checking next exchange workflow"); completed.Add("In-process Unicode shaped PDF, page flow, table grid and stored image");
PdfParityChecks.WriteAndCheck(output);
completed.Add("PDF inline/cell image order, attachment cards, whole-cell pagination and explicit nested/wide rejection");
var preserved = Path.Combine(output, "preserved.txt"); File.WriteAllText(preserved, "keep existing output");
var cancelledFile = Path.Combine(output, "cancelled.txt"); var callbackRan = false;
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    using var scope = OperationCancellation.Begin(cancelled.Token);
    try { DocumentExchange.PublishFile(cancelledFile, temporary => { callbackRan = true; File.WriteAllText(temporary, "must not publish"); }); throw new Exception("Expected cancellation before export"); } catch (OperationCanceledException) { }
    try { DocumentExchange.PreviewImport([source]); throw new Exception("Expected cancellation before import preview"); } catch (OperationCanceledException) { }
    try { DocumentExchange.ExportPdf(pdfDoc, Path.Combine(output, "cancelled.pdf")); throw new Exception("Expected cancellation before PDF export"); } catch (OperationCanceledException) { }
}
Check(!callbackRan && !File.Exists(cancelledFile) && !File.Exists(Path.Combine(output, "cancelled.pdf")), "Pre-cancelled operation produced output");
using (var cancelAtPublication = new CancellationTokenSource())
{
    using var scope = OperationCancellation.Begin(cancelAtPublication.Token);
    try
    {
        DocumentExchange.PublishFile(cancelledFile, temporary => { File.WriteAllText(temporary, "staged bytes"); cancelAtPublication.Cancel(); });
        throw new Exception("Expected cancellation between staging and publication");
    }
    catch (OperationCanceledException) { }
}
Check(!File.Exists(cancelledFile) && !Directory.EnumerateFileSystemEntries(output, ".notes-export-*").Any(), "Cancelled publication retained partial files");
int CountNotes() { var count = 0; while (true) { var page = store.ListNotes(limit: 200, offset: count); count += page.Count; if (page.Count < 200) return count; } }
var countBeforeCancellation = CountNotes(); var foldersBeforeCancellation = store.ListFolders().Count;
using (var cancelBeforeCommit = new CancellationTokenSource())
{
    using var scope = OperationCancellation.Begin(cancelBeforeCommit.Token);
    try
    {
        store.RunAtomic(() => { var copied = DocumentExchange.Import(store, previews); cancelBeforeCommit.Cancel(); return copied; });
        throw new Exception("Expected cancellation at the operation transaction boundary");
    }
    catch (OperationCanceledException) { }
}
Check(CountNotes() == countBeforeCancellation && store.ListFolders().Count == foldersBeforeCancellation, "Cancelled import partially committed SQL");
Check(File.ReadAllText(preserved) == "keep existing output", "Cancellation changed existing output");
completed.Add("Cancellation before work and after staging preserves existing output and rolls back import SQL");
File.WriteAllText(Path.Combine(output, "result.json"), new JsonObject { ["status"] = "passed", ["checks"] = new JsonArray(completed.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()), ["output"] = output }.ToJsonString(new() { WriteIndented = true }));
Console.WriteLine($"PASS {completed.Count} exchange workflows; artifacts {output}");
