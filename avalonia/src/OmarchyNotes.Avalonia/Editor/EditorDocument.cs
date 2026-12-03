using System.Text;
using System.Text.Json.Nodes;

namespace OmarchyNotes.Avalonia.Editor;

/// <summary>Lossless JSON operations. Only explicitly edited fields are replaced.</summary>
public static class EditorDocument
{
    public const int MaxDocumentBytes = 32 * 1024 * 1024;
    public static readonly string[] Marks = ["bold", "italic", "underline", "strikethrough", "highlight", "code"];
    public static string String(JsonObject value, string key, string fallback = "") => value[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : fallback;
    public static int Number(JsonObject value, string key, int fallback = 0) => value[key] is JsonValue v && v.TryGetValue<int>(out var number) ? number : fallback;
    public static bool Boolean(JsonObject value, string key) => value[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public static JsonObject Clone(JsonObject value) => (JsonObject)value.DeepClone();
    public static JsonObject Paragraph(string text = "") => new() { ["id"] = Guid.NewGuid().ToString(), ["type"] = "paragraph", ["spans"] = new JsonArray(new JsonObject { ["text"] = text }) };
    public static JsonObject Create(string text = "") => new() { ["schema"] = 1, ["blocks"] = new JsonArray(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(s => (JsonNode)Paragraph(s)).ToArray()) };
    public static JsonArray Blocks(JsonObject document) => document["blocks"] as JsonArray ?? throw new InvalidDataException("A document needs a blocks array.");
    public static string SpanText(JsonObject span) => span.ContainsKey("text") ? String(span, "text") : "\ufffc";
    public static string Text(JsonObject block) => string.Concat((block["spans"] as JsonArray ?? []).OfType<JsonObject>().Select(SpanText));
    public static IEnumerable<JsonObject> Leaves(JsonObject document) => LeafBlocks(Blocks(document));
    public static IEnumerable<JsonObject> LeafBlocks(JsonArray blocks)
    {
        foreach (var block in blocks.OfType<JsonObject>())
            if (String(block, "type") == "table")
            {
                foreach (var cell in (block["cells"] as JsonArray ?? []).OfType<JsonObject>())
                    foreach (var leaf in LeafBlocks(cell["blocks"] as JsonArray ?? [])) yield return leaf;
            }
            else yield return block;
    }
    public static string PlainText(JsonObject document) => string.Join("\n", Leaves(document).Select(Text));
    public static JsonArray? Container(JsonArray blocks, string id)
    {
        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (String(block, "id") == id) return blocks;
            foreach (var cell in (block["cells"] as JsonArray ?? []).OfType<JsonObject>())
                if (Container(cell["blocks"] as JsonArray ?? [], id) is { } found) return found;
        }
        return null;
    }
    public static bool HasMark(JsonObject span, string mark) => (span["marks"] as JsonArray)?.Any(m => m?.GetValue<string>() == mark) == true;
    public static void Mark(JsonObject span, string mark, bool enabled)
    {
        if (!span.ContainsKey("text")) return;
        var marks = new JsonArray((span["marks"] as JsonArray ?? []).Where(m => m?.GetValue<string>() != mark).Select(m => m?.DeepClone()).ToArray());
        if (enabled) marks.Add(mark);
        if (marks.Count == 0) span.Remove("marks"); else span["marks"] = marks;
    }
    public static JsonObject WithText(JsonObject span, string text) { var copy = Clone(span); copy["text"] = text; return copy; }
    public static JsonArray Slice(JsonArray? spans, int start, int end)
    {
        var result = new JsonArray();
        var offset = 0;
        foreach (var span in (spans ?? []).OfType<JsonObject>())
        {
            var text = SpanText(span);
            var a = Math.Max(start - offset, 0); var b = Math.Min(end - offset, text.Length);
            if (a < b) result.Add(span.ContainsKey("text") ? WithText(span, text[a..b]) : span.DeepClone());
            offset += text.Length;
        }
        return result;
    }
    public static void Add(JsonArray destination, JsonArray source) { foreach (var value in source) destination.Add(value?.DeepClone()); }
    public static void Kind(JsonObject block, string kind)
    {
        foreach (var key in new[] { "level", "list", "indent", "checked" }) block.Remove(key);
        switch (kind)
        {
            case "h1": case "h2": case "h3": block["type"] = "heading"; block["level"] = kind[1] - '0'; break;
            case "bullet": case "ordered": case "check":
                block["type"] = "list"; block["list"] = kind; block["indent"] = 0;
                if (kind == "check") block["checked"] = false;
                break;
            default: block["type"] = kind == "quote" ? "quote" : "paragraph"; break;
        }
    }
    public static void Normalize(JsonObject document)
    {
        foreach (var block in Leaves(document)) NormalizeLeaf(block);
    }
    internal static void NormalizeLeaf(JsonObject block)
    {
            var source = block["spans"] as JsonArray;
            static bool SameStyle(JsonObject a, JsonObject b) => a.Count == b.Count && a.All(p => p.Key == "text" || b.TryGetPropertyValue(p.Key, out var value) && JsonNode.DeepEquals(p.Value, value));
            var previousInput = (JsonObject?)null;
            var needsNormalization = false;
            foreach (var input in (source ?? []).OfType<JsonObject>())
            {
                if (input.ContainsKey("text") && String(input, "text").Length == 0) { needsNormalization = true; break; }
                if (previousInput is not null && previousInput.ContainsKey("text") && input.ContainsKey("text") && SameStyle(previousInput, input)) { needsNormalization = true; break; }
                previousInput = input;
            }
            // Preserve unchanged span identities so unrelated native text layouts stay valid.
            if (!needsNormalization && source is not null) return;
            var spans = new JsonArray();
            foreach (var input in (source ?? []).OfType<JsonObject>())
            {
                var span = Clone(input);
                if (span.ContainsKey("text") && String(span, "text").Length == 0) continue;
                if (spans.LastOrDefault() is JsonObject previous && previous.ContainsKey("text") && span.ContainsKey("text"))
                {
                    if (SameStyle(previous, span)) { previous["text"] = String(previous, "text") + String(span, "text"); continue; }
                }
                spans.Add(span);
            }
            block["spans"] = spans;
    }
    public static void Validate(JsonObject document) => Validate(document, Encoding.UTF8.GetByteCount(document.ToJsonString()));
    internal static void Validate(JsonObject document, long serializedBytes)
    {
        if (serializedBytes > MaxDocumentBytes) throw new InvalidDataException("This document exceeds the 32 MiB editing limit.");
        var schema = Number(document, "schema");
        if (schema is < 1 or > 2) throw new InvalidDataException("Unsupported document schema. The original is retained.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Visit(JsonArray blocks, int depth)
        {
            if (depth > 5) throw new InvalidDataException("Tables are nested too deeply.");
            foreach (var node in blocks)
            {
                if (node is not JsonObject block || String(block, "id") is not { Length: > 0 } id || !ids.Add(id)) throw new InvalidDataException("Missing or duplicate block identity.");
                var kind = String(block, "type");
                if (!(new[] { "paragraph", "heading", "list", "table" }.Contains(kind) || kind == "quote" && schema == 2)) throw new InvalidDataException("Unsupported block type: " + kind);
                if (kind == "heading" && Number(block, "level") is < 1 or > 3) throw new InvalidDataException("Invalid heading level.");
                if (kind == "list" && (!new[] { "bullet", "ordered", "check" }.Contains(String(block, "list")) || Number(block, "indent") is < 0 or > 16)) throw new InvalidDataException("Invalid list format.");
                if (kind == "table")
                {
                    var rows = Number(block, "rows"); var cols = Number(block, "columns");
                    if (rows is < 1 or > 1000 || cols is < 1 or > 64 || block["cells"] is not JsonArray cells) throw new InvalidDataException("Invalid table dimensions.");
                    var occupied = new bool[rows * cols];
                    foreach (var cell in cells.OfType<JsonObject>())
                    {
                        var r = Number(cell, "row", -1); var c = Number(cell, "col", -1); var rs = Number(cell, "rowSpan", 1); var cs = Number(cell, "colSpan", 1);
                        if (r < 0 || c < 0 || rs < 1 || cs < 1 || r + rs > rows || c + cs > cols) throw new InvalidDataException("Invalid merged cell bounds.");
                        for (var y = r; y < r + rs; y++) for (var x = c; x < c + cs; x++)
                            if (occupied[y * cols + x]) throw new InvalidDataException("Overlapping table cells cannot be edited safely."); else occupied[y * cols + x] = true;
                        Visit(cell["blocks"] as JsonArray ?? throw new InvalidDataException("A cell needs blocks."), depth + 1);
                    }
                }
                ValidateLeafSpans(block);
            }
        }
        Visit(Blocks(document), 0);
    }
    internal static void ValidateLeafSpans(JsonObject block)
    {
        foreach (var span in (block["spans"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (new[] { "text", "image", "attachment" }.Count(span.ContainsKey) != 1) throw new InvalidDataException("Unsupported span content.");
            if (span.ContainsKey("text") && (span["text"] is not JsonValue value || !value.TryGetValue<string>(out _))) throw new InvalidDataException("Invalid text span.");
            if (span.ContainsKey("image") && (String(span, "image") is not { Length: 64 } hash || hash.Any(c => !char.IsAsciiDigit(c) && c is not (>= 'a' and <= 'f')))) throw new InvalidDataException("Invalid image reference.");
            if (span.ContainsKey("attachment") && !Guid.TryParse(String(span, "attachment"), out _)) throw new InvalidDataException("Invalid attachment reference.");
            foreach (var mark in (span["marks"] as JsonArray ?? [])) if (!Marks.Contains(mark?.GetValue<string>())) throw new InvalidDataException("Unsupported text mark.");
        }
    }
}
