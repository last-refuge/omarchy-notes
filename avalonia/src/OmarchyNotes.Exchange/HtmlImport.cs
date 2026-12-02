using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OmarchyNotes.Core;

namespace OmarchyNotes.Exchange;

public sealed record HtmlImportResult(JsonObject Body, IReadOnlyList<string> Warnings);

public static partial class DocumentExchange
{
    sealed class HtmlNode(string name, string text = "")
    {
        public string Name { get; } = name;
        public string Text { get; } = text;
        public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<HtmlNode> Children { get; } = [];
    }
    static readonly HashSet<string> ActiveTags = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "head", "iframe", "object", "embed", "svg", "math", "template", "noscript" };
    static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase) { "br", "img", "hr", "input", "meta", "link", "wbr", "source", "area", "base", "col", "param" };
    public static JsonObject FromHtml(string html) => FromHtmlReviewed(html).Body;

    /// <summary>Inert HTML fragment parser. No browser, remote requests, scripts, CSS execution or external entities.</summary>
    public static HtmlImportResult FromHtmlReviewed(string html) => ImportHtml(html, false);

    internal static HtmlImportResult ImportHtml(string html, bool fileResources)
    {
        OperationCancellation.Check(); Limit(html); var warnings = new List<string>(); var root = new HtmlNode("root"); var stack = new List<HtmlNode> { root }; var count = 0;
        // HTML is tokenized, never interpreted by an XML entity resolver or a browser.
        foreach (Match match in Regex.Matches(html, "<!--.*?-->|<![^>]*>|<[^>]*>|[^<]+|<", RegexOptions.Singleline))
        {
            OperationCancellation.Check();
            if (++count > 200000) throw new InvalidDataException("HTML fragment exceeds 200,000 nodes.");
            var value = match.Value;
            if (value.StartsWith("<!", StringComparison.Ordinal)) continue;
            if (!value.StartsWith('<') || value == "<") { stack[^1].Children.Add(new HtmlNode("#text", WebUtility.HtmlDecode(value))); continue; }
            var tag = Regex.Match(value, @"^<\s*(/?)\s*([a-zA-Z][a-zA-Z0-9:-]*)"); if (!tag.Success) { stack[^1].Children.Add(new HtmlNode("#text", value)); continue; }
            var name = tag.Groups[2].Value.ToLowerInvariant();
            if (tag.Groups[1].Length != 0)
            {
                var index = stack.FindLastIndex(n => n.Name == name); if (index > 0) stack.RemoveRange(index, stack.Count - index); continue;
            }
            if ((name == "li" && stack[^1].Name == "li") || (name is "td" or "th" && stack[^1].Name is "td" or "th") || (name == "tr" && stack[^1].Name == "tr") || (name == "p" && stack[^1].Name == "p")) stack.RemoveAt(stack.Count - 1);
            var node = new HtmlNode(name);
            foreach (Match attribute in Regex.Matches(value[tag.Length..].TrimEnd('>'), "([a-zA-Z_:][a-zA-Z0-9_:.-]*)(?:\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+)))?"))
            {
                var key = attribute.Groups[1].Value.ToLowerInvariant(); var val = attribute.Groups[2].Success ? attribute.Groups[2].Value : attribute.Groups[3].Success ? attribute.Groups[3].Value : attribute.Groups[4].Value;
                node.Attributes[key] = WebUtility.HtmlDecode(val);
                if (key == "style") warnings.Add("HTML font, colour and layout styles are reduced to supported note formatting.");
                if (key is not ("href" or "src" or "alt" or "rowspan" or "colspan" or "type" or "checked" or "disabled" or "class" or "style")) warnings.Add("Unsupported HTML attributes are omitted.");
            }
            stack[^1].Children.Add(node);
            if (!VoidTags.Contains(name) && !value.EndsWith("/>", StringComparison.Ordinal)) { if (stack.Count >= 128) throw new InvalidDataException("HTML is nested too deeply."); stack.Add(node); }
        }
        var blocks = HtmlFlow(root.Children, warnings, 0, fileResources: fileResources); if (blocks.Count == 0) blocks.Add(Paragraph());
        var document = new JsonObject { ["schema"] = Walk(blocks).Any(b => S(b, "type") == "quote") ? 2 : 1, ["blocks"] = new JsonArray(blocks.Select(b => (JsonNode)b).ToArray()) };
        RichDocument.Validate(document); return new HtmlImportResult(document, warnings.Distinct(StringComparer.Ordinal).ToArray());
    }
    static List<JsonObject> HtmlFlow(IEnumerable<HtmlNode> nodes, List<string> warnings, int depth, int listDepth = 0, bool fileResources = false)
    {
        if (depth > 32) throw new InvalidDataException("HTML block nesting exceeds the import limit.");
        var blocks = new List<JsonObject>(); var pending = new List<HtmlNode>();
        void Flush() { if (pending.Count == 0) return; var spans = HtmlSpans(pending, warnings, fileResources: fileResources); pending.Clear(); if (spans.Count != 0 && spans.Any(s => !string.IsNullOrWhiteSpace(S(s, "text")))) { var p = Paragraph(); p["spans"] = new JsonArray(spans.Select(s => (JsonNode)s).ToArray()); blocks.Add(p); } }
        foreach (var node in nodes)
        {
            OperationCancellation.Check();
            if (ActiveTags.Contains(node.Name)) { warnings.Add("Active HTML, embedded documents and stylesheets are omitted."); continue; }
            if (node.Name == "table") { Flush(); blocks.Add(HtmlTable(node, warnings, depth + 1, fileResources)); continue; }
            if (node.Name is "ul" or "ol")
            {
                Flush();
                foreach (var item in node.Children.Where(n => n.Name == "li"))
                {
                    var spans = HtmlSpans(item.Children.Where(n => n.Name is not ("ul" or "ol")), warnings, fileResources: fileResources); var list = Paragraph(); list["type"] = "list"; list["list"] = node.Name == "ol" ? "ordered" : "bullet"; list["indent"] = Math.Min(listDepth, 16);
                    var check = item.Children.FirstOrDefault(n => n.Name == "input" && n.Attributes.GetValueOrDefault("type") == "checkbox"); if (check is not null) { list["list"] = "check"; list["checked"] = check.Attributes.ContainsKey("checked"); }
                    list["spans"] = new JsonArray(spans.Select(s => (JsonNode)s).ToArray()); blocks.Add(list); blocks.AddRange(HtmlFlow(item.Children.Where(n => n.Name is "ul" or "ol"), warnings, depth + 1, listDepth + 1, fileResources));
                }
                continue;
            }
            if (node.Name is "p" or "div" or "section" or "article" or "body" or "html" or "blockquote" or "pre" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
            {
                Flush(); var children = HtmlFlow(node.Children, warnings, depth + 1, listDepth, fileResources);
                if (children.Count == 0) children.Add(Paragraph());
                foreach (var child in children)
                {
                    if (node.Name.StartsWith('h') && node.Name.Length == 2 && char.IsDigit(node.Name[1])) { child["type"] = "heading"; child["level"] = Math.Min(3, node.Name[1] - '0'); if (node.Name[1] > '3') warnings.Add("Heading levels 4–6 are represented as level 3."); }
                    else if (node.Name == "blockquote" && S(child, "type") == "paragraph") child["type"] = "quote";
                    else if (node.Name == "pre")
                    {
                        child["codeBlock"] = true;
                        var language = node.Children.FirstOrDefault(n => n.Name == "code")?.Attributes.GetValueOrDefault("class", "").Split(' ').FirstOrDefault(c => c.StartsWith("language-", StringComparison.Ordinal));
                        if (language is not null) child["language"] = language[9..];
                        foreach (var s in Objects(child["spans"])) AddMark(s, "code");
                    }
                    blocks.Add(child);
                }
                continue;
            }
            pending.Add(node);
        }
        Flush(); return blocks;
    }
    static List<JsonObject> HtmlSpans(IEnumerable<HtmlNode> nodes, List<string> warnings, HashSet<string>? inherited = null, string? href = null, bool fileResources = false, string? resource = null)
    {
        var spans = new List<JsonObject>();
        foreach (var node in nodes)
        {
            OperationCancellation.Check();
            if (ActiveTags.Contains(node.Name)) { warnings.Add("Active HTML, embedded documents and stylesheets are omitted."); continue; }
            if (node.Name == "input") continue;
            var marks = new HashSet<string>(inherited ?? [], StringComparer.Ordinal); var link = href; var pendingResource = resource;
            var mark = node.Name switch { "b" or "strong" => "bold", "i" or "em" => "italic", "u" => "underline", "s" or "strike" or "del" => "strikethrough", "mark" => "highlight", "code" => "code", _ => "" }; if (mark.Length != 0) marks.Add(mark);
            if (node.Attributes.TryGetValue("style", out var css))
            {
                if (Regex.IsMatch(css, @"font-weight\s*:\s*(bold|[6-9]00)", RegexOptions.IgnoreCase)) marks.Add("bold");
                if (Regex.IsMatch(css, @"font-style\s*:\s*(italic|oblique)", RegexOptions.IgnoreCase)) marks.Add("italic");
                if (Regex.IsMatch(css, @"text-decoration[^:]*\s*:[^;]*underline", RegexOptions.IgnoreCase)) marks.Add("underline");
                if (Regex.IsMatch(css, @"text-decoration[^:]*\s*:[^;]*line-through", RegexOptions.IgnoreCase)) marks.Add("strikethrough");
                if (Regex.IsMatch(css, @"background(-color)?\s*:", RegexOptions.IgnoreCase)) { marks.Add("highlight"); warnings.Add("HTML background colours become the note highlight style."); }
                warnings.Add("HTML font, colour and layout styles are reduced to supported note formatting.");
            }
            if (node.Name == "a" && node.Attributes.TryGetValue("href", out var target)) { if (SafeLink(target)) { link = target; pendingResource = null; } else if (fileResources) { link = null; pendingResource = target; } else { link = null; warnings.Add("An unsupported/relative HTML link is retained as text."); } }
            string? text = node.Name == "#text" ? node.Text : node.Name == "br" ? "\n" : node.Name == "img" ? node.Attributes.GetValueOrDefault("alt", "[Image]") : null;
            if (node.Name == "img") { if (fileResources) pendingResource = node.Attributes.GetValueOrDefault("src", ""); else warnings.Add("HTML images are represented by their labels; remote and local image addresses are not fetched."); }
            if (node.Name == "#text" && !marks.Contains("code")) text = Regex.Replace(text!, @"[ \t\r\n\f]+", " ");
            if (text is not null) { var span = new JsonObject { ["text"] = text }; if (marks.Count != 0) span["marks"] = new JsonArray(marks.Order().Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()); if (link is not null) span["href"] = link; if (pendingResource is not null) { span["resourceTarget"] = pendingResource; if (node.Name == "img") span["resourceImage"] = true; } spans.Add(span); }
            else { if (node.Name is not ("span" or "a" or "b" or "strong" or "i" or "em" or "u" or "s" or "strike" or "del" or "mark" or "code" or "p" or "div" or "li")) warnings.Add("Unsupported HTML structure is reduced to visible text."); spans.AddRange(HtmlSpans(node.Children, warnings, marks, link, fileResources, pendingResource)); }
        }
        return spans;
    }
    static JsonObject HtmlTable(HtmlNode table, List<string> warnings, int depth, bool fileResources)
    {
        IEnumerable<HtmlNode> Rows(HtmlNode node) { foreach (var child in node.Children) { if (child.Name == "tr") yield return child; else if (child.Name != "table") foreach (var row in Rows(child)) yield return row; } }
        var rows = Rows(table).ToArray(); var cells = new JsonArray(); var occupied = new HashSet<(int, int)>(); var columns = 0;
        if (rows.Length is 0 or > 1000) throw new InvalidDataException("HTML table requires 1–1000 rows.");
        for (var r = 0; r < rows.Length; r++)
        {
            OperationCancellation.Check();
            var c = 0;
            foreach (var cell in rows[r].Children.Where(n => n.Name is "td" or "th"))
            {
                while (occupied.Contains((r, c))) c++;
                int Span(string key) => int.TryParse(cell.Attributes.GetValueOrDefault(key), out var n) && n > 0 ? Math.Min(n, 1000) : 1;
                var rs = Span("rowspan"); var cs = Span("colspan"); if (c + cs > 64 || r + rs > rows.Length) throw new InvalidDataException("HTML table spans exceed its bounds.");
                var children = HtmlFlow(cell.Children, warnings, depth + 1, fileResources: fileResources); if (children.Count == 0) children.Add(Paragraph()); if (cell.Name == "th") foreach (var span in children.SelectMany(b => Objects(b["spans"]))) AddMark(span, "bold");
                cells.Add(new JsonObject { ["row"] = r, ["col"] = c, ["rowSpan"] = rs, ["colSpan"] = cs, ["blocks"] = new JsonArray(children.Select(b => (JsonNode)b).ToArray()) });
                for (var rr = r; rr < r + rs; rr++) for (var cc = c; cc < c + cs; cc++) { if (!occupied.Add((rr, cc))) throw new InvalidDataException("HTML table cells overlap."); }
                c += cs; columns = Math.Max(columns, c);
            }
        }
        if (columns == 0) columns = 1;
        return new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = rows.Length, ["columns"] = columns, ["cells"] = cells };
    }
}
