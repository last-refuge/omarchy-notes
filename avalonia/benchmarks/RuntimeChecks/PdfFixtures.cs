using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using OmarchyNotes.Exchange;
using SkiaSharp;

internal static class PdfFixtures
{
    public static void Write(string output)
    {
        var blocks = new JsonArray();
        JsonObject P(string text) => RichDocument.Block(text, "paragraph");
        var heading = P("Unicode, direction, table and media visual QA"); heading["type"] = "heading"; heading["level"] = 1; blocks.Add(heading);
        blocks.Add(P("LTR reference: one two three. Combining: e\u0301 A\u030a. Emoji: 👩‍👩‍👧‍👦. CJK: 日本語 中文."));
        blocks.Add(P("Hebrew phrase: אחד שתיים שלוש."));
        blocks.Add(P("Arabic phrase: مرحبا بالعالم اليوم."));
        blocks.Add(P("Mixed brackets: abc (שלום 123 עולם) xyz; مرحبا (42) بالعالم."));
        var marked = P(""); marked["spans"] = new JsonArray(
            new JsonObject { ["text"] = "Bold ", ["marks"] = new JsonArray("bold") },
            new JsonObject { ["text"] = "italic ", ["marks"] = new JsonArray("italic") },
            new JsonObject { ["text"] = "highlight ", ["marks"] = new JsonArray("highlight") },
            new JsonObject { ["text"] = "underlined ", ["marks"] = new JsonArray("underline") },
            new JsonObject { ["text"] = "last words.", ["marks"] = new JsonArray("strikethrough") }); blocks.Add(marked);
        var cells = new JsonArray();
        cells.Add(new JsonObject { ["row"] = 0, ["col"] = 0, ["colSpan"] = 3, ["blocks"] = new JsonArray(P("Merged heading: three columns")) });
        for (var y = 1; y < 32; y++) for (var x = 0; x < 3; x++)
            cells.Add(new JsonObject { ["row"] = y, ["col"] = x, ["blocks"] = new JsonArray(P($"R{y:D2}C{x + 1} " + (x == 0 ? "العربية עברית" : "long wrapped cell text é and more independent content"))) });
        blocks.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = 32, ["columns"] = 3, ["headerRows"] = 1, ["cells"] = cells });
        blocks.Add(P("FINAL-PARAGRAPH: Every table row and this marker must remain visible after pagination."));
        var document = new JsonObject { ["schema"] = 1, ["blocks"] = blocks }; RichDocument.Validate(document);
        using var store = new LibraryStore(Path.Combine(output, "fixture-library"));
        var note = store.CreateNote(document); var imageFile = Path.Combine(output, "source-image.png");
        using (var bitmap = new SKBitmap(320, 160))
        {
            using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.CornflowerBlue);
            using var paint = new SKPaint { Color = SKColors.Gold }; canvas.DrawCircle(160, 80, 50, paint);
            using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(imageFile, data.ToArray());
        }
        var span = store.ImportAsset(note.Id, imageFile, image: true); span["alt"] = "Blue rectangle with gold circle";
        var body = RichDocument.Clone(note.Body); var media = P(""); media["spans"] = new JsonArray(span); body["blocks"]!.AsArray().Insert(6, media);
        note = store.Save(note with { Body = body });
        File.WriteAllText(Path.Combine(output, "fixture-document.json"), note.Body.ToJsonString(new() { WriteIndented = true }));
        DocumentExchange.ExportNote(store, note, Path.Combine(output, "visual-a4.pdf"), "pdf", "a4");
        DocumentExchange.ExportNote(store, note, Path.Combine(output, "visual-letter.pdf"), "pdf", "letter");
    }
}
