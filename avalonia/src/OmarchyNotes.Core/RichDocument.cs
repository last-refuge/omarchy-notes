using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OmarchyNotes.Core;

/// <summary>Lossless JSON schemas shared with the Rust and Qt editions.</summary>
public static class RichDocument
{
    public static readonly JsonSerializerOptions JsonOptions = new() { MaxDepth = 128 };
    private static readonly HashSet<string> Marks = ["bold", "italic", "underline", "strikethrough", "highlight", "code"];
    public static JsonObject Block(string text = "", string kind = "paragraph")
    {
        var block = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = kind, ["spans"] = new JsonArray() };
        if (text.Length != 0) ((JsonArray)block["spans"]!).Add(new JsonObject { ["text"] = text });
        if (kind == "heading") block["level"] = 1;
        if (kind == "list") { block["list"] = "bullet"; block["indent"] = 0; }
        return block;
    }
    public static JsonObject Create(string text = "") => new()
    {
        ["schema"] = 1,
        ["blocks"] = new JsonArray(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(t => (JsonNode)Block(t)).ToArray())
    };
    public static JsonObject Clone(JsonObject document) => (JsonObject)document.DeepClone();
    public static JsonObject Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > 32 * 1024 * 1024) throw new InvalidDataException("The document exceeds 32 MiB.");
        var document = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 128 }) as JsonObject
            ?? throw new InvalidDataException("The document must be a JSON object.");
        Validate(document); return document;
    }
    public static string String(JsonObject value, string key, string fallback = "") => value[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;
    public static int Number(JsonObject value, string key, int fallback = 0) => value[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : fallback;
    public static bool ValidHash(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static void Validate(JsonObject document)
    {
        Require(Encoding.UTF8.GetByteCount(document.ToJsonString(JsonOptions)) <= 32 * 1024 * 1024, "The document exceeds 32 MiB.");
        var schema = Number(document, "schema"); Require(schema is 1 or 2, "Unsupported document schema; original data is unchanged.");
        Require(document["blocks"] is JsonArray, "Document blocks must be an array.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void ValidateBlocks(JsonArray blocks, int depth)
        {
            Require(depth <= 5, "Tables are nested too deeply.");
            foreach (var item in blocks)
            {
                Require(item is JsonObject, "Invalid document block."); var b = (JsonObject)item!;
                var id = String(b, "id"); Require(id.Length > 0 && ids.Add(id), "Missing or duplicate block ID.");
                var kind = String(b, "type"); Require(kind is "paragraph" or "heading" or "list" or "table" || (schema == 2 && kind == "quote"), "Unsupported block type.");
                if (kind == "heading") Require(Number(b, "level") is >= 1 and <= 3, "Invalid heading level.");
                if (kind == "list")
                {
                    Require(String(b, "list") is "bullet" or "ordered" or "check", "Invalid list type.");
                    Require(Number(b, "indent") is >= 0 and <= 16, "Invalid list indentation.");
                    if (b["checked"] is not null) Require(b["checked"] is JsonValue check && check.TryGetValue<bool>(out _), "Invalid checklist value.");
                }
                if (kind == "table")
                {
                    int rows = Number(b, "rows"), columns = Number(b, "columns");
                    Require(rows is >= 1 and <= 1000 && columns is >= 1 and <= 64, "Invalid table dimensions.");
                    Require(b["cells"] is null or JsonArray, "Invalid table cells.");
                    foreach (var cell in (b["cells"] as JsonArray ?? []))
                    {
                        Require(cell is JsonObject, "Invalid table cell."); var c = (JsonObject)cell!;
                        int row = Number(c, "row", -1), col = Number(c, "col", -1), rs = Number(c, "rowSpan", 1), cs = Number(c, "colSpan", 1);
                        Require(row >= 0 && col >= 0 && rs > 0 && cs > 0 && (long)row + rs <= rows && (long)col + cs <= columns, "Invalid table cell span.");
                        Require(c["blocks"] is JsonArray, "Invalid table cell blocks."); ValidateBlocks((JsonArray)c["blocks"]!, depth + 1);
                    }
                }
                Require(b["spans"] is null or JsonArray, "Invalid spans.");
                foreach (var value in b["spans"] as JsonArray ?? [])
                {
                    Require(value is JsonObject, "Invalid span."); var span = (JsonObject)value!;
                    Require(new[] { "text", "image", "attachment" }.Count(span.ContainsKey) == 1, "A span must have exactly one content kind.");
                    if (span.ContainsKey("text"))
                    {
                        Require(span["text"] is JsonValue t && t.TryGetValue<string>(out _), "Invalid text span.");
                        if (span.ContainsKey("marks")) Require(span["marks"] is JsonArray marks && marks.All(m => m is JsonValue v && v.TryGetValue<string>(out var name) && Marks.Contains(name)), "Unsupported text mark.");
                    }
                    else if (span.ContainsKey("image")) Require(ValidHash(String(span, "image")), "Invalid image hash.");
                    else Require(Guid.TryParse(String(span, "attachment"), out _), "Invalid attachment reference.");
                }
            }
        }
        ValidateBlocks((JsonArray)document["blocks"]!, 0);
    }
    internal static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    public static IEnumerable<JsonObject> Leaves(JsonObject document)
    {
        IEnumerable<JsonObject> Walk(JsonArray blocks)
        {
            foreach (var b in blocks.OfType<JsonObject>())
                if (String(b, "type") == "table")
                { foreach (var c in (b["cells"] as JsonArray ?? []).OfType<JsonObject>()) foreach (var child in Walk(c["blocks"] as JsonArray ?? [])) yield return child; }
                else yield return b;
        }
        return Walk(document["blocks"] as JsonArray ?? []);
    }
    public static string BlockText(JsonObject block, bool objects = false) => string.Concat((block["spans"] as JsonArray ?? []).OfType<JsonObject>().Select(s => s.ContainsKey("text") ? String(s, "text") : objects ? "\ufffc" : ""));
    public static string PlainText(JsonObject document) => string.Join('\n', Leaves(document).Select(b => BlockText(b)).Where(s => s.Length > 0));
    private static string TakeUtf16(string text, int limit) { if (text.Length <= limit) return text; return text[..(limit > 0 && char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)]; }
    public static string Title(JsonObject document) => TakeUtf16(Leaves(document).SelectMany(b => BlockText(b).Split('\n')).Select(s => s.TrimEnd('\r').Trim()).FirstOrDefault(s => s.Length > 0) ?? "", 200);
    public static string Snippet(JsonObject document)
    {
        var words = Leaves(document).SelectMany(b => BlockText(b).Split('\n')).Where(s => !string.IsNullOrWhiteSpace(s)).Skip(1).SelectMany(s => Regex.Split(s.Trim(), @"\s+")).ToArray();
        var text = string.Join(' ', words); return text.Length > 160 ? TakeUtf16(text, 159) + "…" : text;
    }
    public static IEnumerable<string> References(JsonObject document, string key) => Leaves(document).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>()).Where(s => s[key] is JsonValue v && v.TryGetValue<string>(out _)).Select(s => String(s, key)).Distinct(StringComparer.Ordinal);
    internal static IEnumerable<string> Tags(JsonObject document)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var span in Leaves(document).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>()))
        {
            if (!span.ContainsKey("text") || String(span, "href").Length > 0 || (span["marks"] as JsonArray ?? []).Any(m => m?.ToString() == "code")) continue;
            foreach (Match m in Regex.Matches(String(span, "text"), "(?:^|[\\s(\\[\\{\"'“‘])#([\\p{L}\\p{N}_/-]+)"))
            { var tag = m.Groups[1].Value.TrimEnd('-', '/'); if (tag.Length <= 64 && !tag.StartsWith('-') && !tag.StartsWith('/') && tag.Any(char.IsLetter)) tags.Add(tag.ToLowerInvariant()); }
        }
        return tags;
    }
}

public record Note(string Id, string? FolderId, JsonObject Body, long Revision, long CreatedAt, long UpdatedAt, bool Pinned, long? DeletedAt = null)
{
    public string Title => RichDocument.Title(Body);
    public string Snippet => RichDocument.Snippet(Body);
}
public record Folder(string Id, string? ParentId, string Name, long SortKey = 0);
public sealed class RevisionConflictException(long expected, long actual) : InvalidOperationException($"The note changed elsewhere (expected revision {expected}, current {actual}). Your draft is unchanged.")
{ public long ExpectedRevision { get; } = expected; public long ActualRevision { get; } = actual; }
