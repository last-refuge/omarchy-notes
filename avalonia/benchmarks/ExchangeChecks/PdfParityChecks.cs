using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using OmarchyNotes.Exchange;
using SkiaSharp;

internal static class PdfParityChecks
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static string Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var child = Process.Start(start) ?? throw new Exception("Could not start " + program);
        var text = child.StandardOutput.ReadToEnd(); var errors = child.StandardError.ReadToEnd();
        if (!child.WaitForExit(30000)) { child.Kill(true); throw new Exception(program + " timed out."); }
        Check(child.ExitCode == 0, program + ": " + errors); return text;
    }
    public static void WriteAndCheck(string output)
    {
        var directory = Path.Combine(output, "pdf-media-parity"); Directory.CreateDirectory(directory);
        using var store = new LibraryStore(Path.Combine(directory, "library")); var note = store.CreateNote(RichDocument.Create("PDF media and cell parity"));
        JsonObject P(string text) => RichDocument.Block(text, "paragraph");
        JsonObject Image(string name, SKColor color)
        {
            var path = Path.Combine(directory, name);
            using var bitmap = new SKBitmap(180, 90); using var canvas = new SKCanvas(bitmap); canvas.Clear(color);
            using (var paint = new SKPaint { Color = SKColors.Gold }) canvas.DrawCircle(90, 45, 26, paint);
            using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(path, data.ToArray());
            return store.ImportAsset(note.Id, path, image: true);
        }
        var inlineImage = Image("inline-blue.png", SKColors.CornflowerBlue); inlineImage["alt"] = "INLINE_IMAGE_CAPTION";
        var cellImage = Image("cell-red.png", SKColors.IndianRed); cellImage["alt"] = "CELL_IMAGE_CAPTION";
        var receipt = Path.Combine(directory, "receipt.txt"); File.WriteAllText(receipt, "EXACT_ATTACHMENT_CONTENTS_MUST_NOT_BE_EMBEDDED");
        var attachment = store.ImportAsset(note.Id, receipt, image: false);
        var inline = P(""); inline["spans"] = new JsonArray(new JsonObject { ["text"] = "BEFORE_INLINE_IMAGE" }, inlineImage, new JsonObject { ["text"] = "AFTER_INLINE_IMAGE" });
        var cellParagraph = P(""); cellParagraph["spans"] = new JsonArray(new JsonObject { ["text"] = "BEFORE_CELL_IMAGE" }, cellImage, new JsonObject { ["text"] = "AFTER_CELL_IMAGE" }, attachment);
        var cells = new JsonArray(new JsonObject { ["row"] = 0, ["col"] = 0, ["colSpan"] = 2, ["blocks"] = new JsonArray(P("Merged first row")) }, new JsonObject { ["row"] = 1, ["col"] = 0, ["blocks"] = new JsonArray(cellParagraph) }, new JsonObject { ["row"] = 1, ["col"] = 1, ["blocks"] = new JsonArray(P("Hebrew: אחד שתיים שלוש. Arabic: مرحبا بالعالم.")) });
        for (var row = 2; row < 22; row++) for (var col = 0; col < 2; col++) cells.Add(new JsonObject { ["row"] = row, ["col"] = col, ["blocks"] = new JsonArray(P($"CELL_R{row:D2}C{col} é 日本語 " + new string('x', 75))) });
        var table = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = 22, ["columns"] = 2, ["cells"] = cells };
        var body = RichDocument.Create("PDF media and cell parity"); body["blocks"]!.AsArray().Add(inline); body["blocks"]!.AsArray().Add(table); body["blocks"]!.AsArray().Add(P("FINAL_MEDIA_TABLE_MARKER"));
        note = store.Save(note with { Body = body }); var before = note.Body.ToJsonString();
        foreach (var paper in new[] { "a4", "letter" })
        {
            var pdf = Path.Combine(directory, "media-" + paper + ".pdf"); DocumentExchange.ExportNote(store, note, pdf, "pdf", paper);
            File.WriteAllText(Path.Combine(directory, paper + "-qpdf.txt"), Run("qpdf", "--check", pdf));
            var text = Run("pdftotext", "-layout", pdf, "-"); File.WriteAllText(Path.Combine(directory, paper + ".txt"), text);
            Check(text.IndexOf("BEFORE_INLINE_IMAGE", StringComparison.Ordinal) < text.IndexOf("INLINE_IMAGE_CAPTION", StringComparison.Ordinal) && text.IndexOf("INLINE_IMAGE_CAPTION", StringComparison.Ordinal) < text.IndexOf("AFTER_INLINE_IMAGE", StringComparison.Ordinal), "Inline media was hoisted before its surrounding text.");
            Check(text.Contains("BEFORE_CELL_IMAGE") && text.Contains("AFTER_CELL_IMAGE") && text.Contains("CELL_IMAGE_CAPTION"), "Table media flow lost surrounding text or caption.");
            Check(text.Contains("receipt.txt") && text.Contains("contents not included") && !text.Contains("EXACT_ATTACHMENT_CONTENTS"), "Attachment metadata label or its no-contents boundary changed.");
            foreach (var logical in new[] { "日本語", "e\u0301", "אחד שתיים שלוש", "مرحبا بالعالم", "Merged first row", "Attached file" }) Check(text.Contains(logical, StringComparison.Ordinal), "PDF source text mapping lost " + logical);
            foreach (var row in Enumerable.Range(2, 20)) foreach (var col in Enumerable.Range(0, 2)) Check(text.Contains($"CELL_R{row:D2}C{col}"), "Pagination lost a cell marker.");
            Check(text.Contains("FINAL_MEDIA_TABLE_MARKER"), "Pagination lost the final paragraph.");
            var pages = text.Split('\f', StringSplitOptions.RemoveEmptyEntries);
            foreach (var page in pages) Check(page.Split('\n').Count(line => line.Trim().Length > 0) > 1, "A trailing paragraph gap created an empty PDF page.");
            Check(pages.Where(page => page.Contains("CELL_R", StringComparison.Ordinal)).All(page => page.Contains("Merged ﬁrst row", StringComparison.Ordinal) || page.Contains("Merged first row", StringComparison.Ordinal)), "Independent table header was not repeated on continuation pages.");
            var images = Run("pdfimages", "-list", pdf); File.WriteAllText(Path.Combine(directory, paper + "-images.txt"), images);
            Check(images.Split('\n').Count(line => line.Contains(" image ", StringComparison.Ordinal)) == 2, "The top-level and cell image must both be embedded.");
            Check(!images.Contains(" jpeg ", StringComparison.Ordinal), "Stored PNG was recompressed with lossy JPEG instead of the Skia lossless default.");
            var prefix = Path.Combine(directory, paper + "-image"); Run("pdfimages", "-png", pdf, prefix);
            foreach (var (index, sourceName) in new[] { (0, "inline-blue.png"), (1, "cell-red.png") })
            {
                using var source = SKBitmap.Decode(Path.Combine(directory, sourceName)); using var extracted = SKBitmap.Decode(prefix + $"-{index:D3}.png");
                Check(source.Width == extracted.Width && source.Height == extracted.Height, "PDF changed image dimensions.");
                for (var y = 0; y < source.Height; y++) for (var x = 0; x < source.Width; x++) Check(source.GetPixel(x, y) == extracted.GetPixel(x, y), "PDF changed a stored image pixel.");
            }
        }
        var mappingSource = "Mapping source: office ffi e\u0301 日本語 世界 👩‍👩‍👧‍👦.\nArabic: مرحبا بالعالم.\nHebrew: אחד שתיים שלוש.\nMixed brackets: abc (שלום 123 עולם) xyz; مرحبا (42) بالعالم.";
        var mappingPdf = Path.Combine(directory, "logical-source-map.pdf"); DocumentExchange.ExportPdf(DocumentExchange.FromText(mappingSource), mappingPdf);
        var mapped = Run("pdftotext", "-layout", mappingPdf, "-"); File.WriteAllText(Path.Combine(directory, "logical-source-map.txt"), mapped);
        foreach (var logical in new[] { "office ffi", "e\u0301", "日本語 世界", "👩‍👩‍👧‍👦", "مرحبا بالعالم", "אחד שתיים שלוש", "שלום", "עולם", "123", "42" }) Check(mapped.Contains(logical, StringComparison.Ordinal), "Mixed-script/ligature/ZWJ PDF source mapping lost " + logical);
        Check(!mapped.EnumerateRunes().Any(r => r.Value is >= 0xfb50 and <= 0xfdff or >= 0xfe70 and <= 0xfeff or >= 0x2f00 and <= 0x2fdf), "PDF extraction used Arabic presentation forms or CJK compatibility aliases instead of its source text.");
        File.WriteAllText(Path.Combine(directory, "logical-source-map-qpdf.txt"), Run("qpdf", "--check", mappingPdf));
        Check(store.GetNote(note.Id)!.Body.ToJsonString() == before, "PDF export mutated its source JSON.");
        // Frozen Rust explicitly refuses nested grids and more than eight PDF
        // columns instead of silently flattening or shrinking text to 3 pt.
        var unsupported = RichDocument.Create("retain source"); var outer = (JsonObject)table.DeepClone();
        outer["cells"]![0]!["blocks"]!.AsArray().Add((JsonObject)table.DeepClone());
        // Use fresh whole documents to ensure every nested table identity is unique.
        void FreshIds(JsonObject block) { block["id"] = Guid.NewGuid().ToString(); foreach (var c in (block["cells"] as JsonArray ?? []).OfType<JsonObject>()) foreach (var b in c["blocks"]!.AsArray().OfType<JsonObject>()) FreshIds(b); }
        FreshIds(outer); unsupported["blocks"]!.AsArray().Add(outer);
        var nestedPath = Path.Combine(directory, "nested-rejected.pdf");
        try { DocumentExchange.ExportNote(store, note with { Body = unsupported }, nestedPath, "pdf"); throw new Exception("Nested table export should fail explicitly."); } catch (InvalidDataException error) { Check(error.Message.Contains("Nested tables"), "Unexpected nested table failure: " + error.Message); }
        Check(!File.Exists(nestedPath), "Rejected nested PDF was published.");
        var wide = RichDocument.Create("wide table"); var wideCells = new JsonArray();
        for (var col = 0; col < 9; col++) wideCells.Add(new JsonObject { ["row"] = 0, ["col"] = col, ["blocks"] = new JsonArray(P("visible text")) });
        wide["blocks"]!.AsArray().Add(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = 1, ["columns"] = 9, ["cells"] = wideCells });
        var widePath = Path.Combine(directory, "wide-rejected.pdf");
        try { DocumentExchange.ExportPdf(wide, widePath); throw new Exception("Nine-column table export should fail explicitly."); } catch (InvalidDataException error) { Check(error.Message.Contains("eight columns"), "Unexpected wide table failure: " + error.Message); }
        Check(!File.Exists(widePath) && !Directory.EnumerateFiles(directory, ".notes-export-*").Any(), "Rejected PDF retained staged output.");
    }
}
