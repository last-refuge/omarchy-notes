using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OmarchyNotes.Core;
using Markdig;

namespace OmarchyNotes.Exchange;

/// <summary>Pure rich-document interchange. Portable formats are copies, not exact backups.</summary>
public static partial class DocumentExchange
{
    public const int MaxTextBytes = 4 * 1024 * 1024;
    internal static string S(JsonNode? node, string key, string fallback = "") => node?[key]?.GetValue<string>() ?? fallback;
    internal static int N(JsonNode? node, string key, int fallback = 0) => node?[key]?.GetValue<int>() ?? fallback;
    internal static bool B(JsonNode? node, string key) => node?[key]?.GetValue<bool>() ?? false;
    internal static JsonObject Paragraph(string text = "") => new() { ["id"] = Guid.NewGuid().ToString(), ["type"] = "paragraph", ["spans"] = new JsonArray(new JsonObject { ["text"] = text }) };
    internal static IEnumerable<JsonObject> Objects(JsonNode? values) => values is JsonArray a ? a.OfType<JsonObject>() : [];
    internal static IEnumerable<JsonObject> Spans(JsonObject document) => Walk(Objects(document["blocks"])).SelectMany(b => Objects(b["spans"]));
    internal static IEnumerable<JsonObject> Walk(IEnumerable<JsonObject> blocks)
    {
        foreach (var block in blocks) { OperationCancellation.Check(); yield return block; foreach (var cell in Objects(block["cells"])) foreach (var child in Walk(Objects(cell["blocks"]))) yield return child; }
    }
    internal static string H(string value) => WebUtility.HtmlEncode(value);
    internal static bool SafeLink(string href) => Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "mailto" or "note";
    static bool SafePortable(string value)
    {
        var path = Uri.UnescapeDataString(value);
        return path.Length != 0 && !path.StartsWith('/') && !path.Contains('\\') && !path.Contains(':') && !path.Any(char.IsControl) && !path.Split('/').Any(p => p is "." or "..");
    }
    static void Limit(string text) { if (Encoding.UTF8.GetByteCount(text) > MaxTextBytes) throw new InvalidDataException("Text exceeds the 4 MiB interchange limit."); }

    public static JsonObject FromText(string text)
    {
        OperationCancellation.Check(); Limit(text); var blocks = new JsonArray();
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) { OperationCancellation.Check(); blocks.Add(Paragraph(line)); }
        return new JsonObject { ["schema"] = 1, ["blocks"] = blocks };
    }

    public static JsonObject FromMarkdown(string text) => ParseMarkdown(text, []);

    static readonly Markdig.MarkdownPipeline MarkdownPipeline = new Markdig.MarkdownPipelineBuilder()
        .UsePipeTables().UseTaskLists()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough).Build();

    internal static JsonObject ParseMarkdown(string text, List<string> warnings)
    {
        OperationCancellation.Check(); Limit(text);
        var html = Markdig.Markdown.ToHtml(text, MarkdownPipeline);
        OperationCancellation.Check(); var imported = ImportHtml(html, true);
        warnings.AddRange(imported.Warnings);
        return imported.Body;
    }
    static void AddMark(JsonObject span, string mark)
    {
        if (span["text"] is null) return;
        var marks = span["marks"] as JsonArray ?? new JsonArray(); if (!marks.Any(n => n?.GetValue<string>() == mark)) marks.Add(mark); span["marks"] = marks;
    }
    public static string ToMarkdown(JsonObject document)
    {
        OperationCancellation.Check(); RichDocument.Validate(document); var output = new StringBuilder(); var ordered = new int[17];
        foreach (var block in Objects(document["blocks"]))
        {
            OperationCancellation.Check();
            var kind = S(block, "type"); if (kind == "table") { output.Append(HtmlBlock(block)).AppendLine().AppendLine(); continue; }
            if (kind != "list") Array.Clear(ordered);
            var indent = Math.Clamp(N(block, "indent"), 0, 16);
            var prefix = kind switch { "heading" => new string('#', Math.Clamp(N(block, "level", 1), 1, 3)) + " ", "quote" => "> ", "list" => new string(' ', indent * 4) + (S(block, "list") switch { "ordered" => $"{++ordered[indent]}. ", "check" => B(block, "checked") ? "- [x] " : "- [ ] ", _ => "- " }), _ => "" };
            if (B(block, "codeBlock")) output.Append("```").Append(S(block, "language")).AppendLine().Append(string.Concat(Objects(block["spans"]).Select(s => S(s, "text")))).AppendLine().AppendLine("```");
            else output.Append(prefix).Append(string.Concat(Objects(block["spans"]).Select(MarkdownInlineSpan))).AppendLine().AppendLine();
        }
        Limit(output.ToString()); return output.ToString();
    }
    public static string ToHtml(JsonObject document, string title = "Note")
    {
        OperationCancellation.Check(); RichDocument.Validate(document);
        return "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>" + H(title) + "</title><style>body{max-width:52rem;margin:3rem auto;padding:0 1rem;font:18px/1.6 sans-serif;color:#202020}table{border-collapse:collapse;width:100%}td,th{border:1px solid #aaa;padding:.5rem;vertical-align:top}blockquote{border-left:3px solid #ad8742;padding-left:1rem;margin-left:0}img{max-width:100%;height:auto}code{white-space:pre-wrap}mark{background:#ffeca2}</style></head><body>" + string.Concat(Objects(document["blocks"]).Select(HtmlBlock)) + "</body></html>";
    }
    static string HtmlBlock(JsonObject block)
    {
        OperationCancellation.Check();
        var kind = S(block, "type"); var content = string.Concat(Objects(block["spans"]).Select(HtmlInlineSpan));
        if (kind == "table")
        {
            var output = new StringBuilder("<table>");
            for (var r = 0; r < N(block, "rows"); r++) { OperationCancellation.Check(); output.Append("<tr>"); foreach (var c in Objects(block["cells"]).Where(c => N(c, "row") == r).OrderBy(c => N(c, "col"))) output.Append("<td rowspan=\"").Append(N(c, "rowSpan", 1)).Append("\" colspan=\"").Append(N(c, "colSpan", 1)).Append("\">").Append(string.Concat(Objects(c["blocks"]).Select(HtmlBlock))).Append("</td>"); output.Append("</tr>"); } return output.Append("</table>").ToString();
        }
        if (kind == "heading") { var h = Math.Clamp(N(block, "level", 1), 1, 3); return $"<h{h}>{content}</h{h}>"; }
        if (kind == "quote") return "<blockquote>" + content + "</blockquote>";
        if (kind == "list") { var check = S(block, "list") == "check" ? "<input type=\"checkbox\" disabled" + (B(block, "checked") ? " checked" : "") + "> " : ""; var tag = S(block, "list") == "ordered" ? "ol" : "ul"; return $"<{tag} style=\"margin-left:{Math.Clamp(N(block, "indent"), 0, 16) * 1.5}em\"><li>{check}{content}</li></{tag}>"; }
        return "<p>" + (content.Length == 0 ? "<br>" : content) + "</p>";
    }
    static string MarkdownInlineSpan(JsonObject span) => HtmlInlineSpan(span, true);
    static string HtmlInlineSpan(JsonObject span) => HtmlInlineSpan(span, false);
    static string HtmlInlineSpan(JsonObject span, bool markdown)
    {
        OperationCancellation.Check();
        if (span["image"] is not null) return span["portablePath"] is JsonValue p && SafePortable(p.GetValue<string>()) ? "<img src=\"" + H(p.GetValue<string>()) + "\" alt=\"" + H(S(span, "alt", "Image")) + "\">" : H(S(span, "alt", "[Image]"));
        if (span["attachment"] is not null) return span["portablePath"] is JsonValue a && SafePortable(a.GetValue<string>()) ? "<a href=\"" + H(a.GetValue<string>()) + "\">" + H(S(span, "name", S(span, "alt", "Attached file"))) + "</a>" : H(S(span, "name", S(span, "alt", "[Attached file]")));
        var original = S(span, "text");
        var text = markdown ? string.Concat(original.EnumerateRunes().Select(r => { OperationCancellation.Check(); return r.IsAscii && r.Value >= 33 && r.Value <= 126 && !char.IsLetterOrDigit((char)r.Value) ? "&#" + r.Value + ";" : H(r.ToString()); })).Replace("\n", "<br>") : H(original).Replace("\n", "<br>");
        foreach (var (mark, tag) in new[] { ("bold", "strong"), ("italic", "em"), ("underline", "u"), ("strikethrough", "s"), ("highlight", "mark"), ("code", "code") }) if (ObjectsMarks(span).Contains(mark)) text = $"<{tag}>{text}</{tag}>";
        var href = S(span, "portableHref", S(span, "href")); if (SafeLink(href) || (span["portableHref"] is not null && SafePortable(href))) text = "<a href=\"" + H(href) + "\">" + text + "</a>";
        return text;
    }
    internal static IEnumerable<string> ObjectsMarks(JsonObject span) => span["marks"] is JsonArray a ? a.Select(n => n!.GetValue<string>()) : [];
    public static void ExportPdf(JsonObject document, string path, string title = "Note", string paper = "a4") => PublishFile(path, temporary => PdfWriter.Write(document, temporary, title, paper, null));
    internal static void PublishFile(string path, Action<string> write)
    {
        OperationCancellation.Check();
        var destination = Path.GetFullPath(path); if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Choose a new export path; existing files are preserved.");
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".notes-export-" + Guid.NewGuid().ToString("N"));
        try { write(temporary); OperationCancellation.Check(); File.Move(temporary, destination, false); } finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
