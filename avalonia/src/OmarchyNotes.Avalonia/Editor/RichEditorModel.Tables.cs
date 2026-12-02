using System.Text.Json.Nodes;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Avalonia.Editor;

public sealed record EditorTableContext(string TableId, int Row, int Column, int RowSpan, int ColumnSpan, int Rows, int Columns);

public sealed partial class RichEditorModel
{
    private static IEnumerable<JsonObject> LeafBlocksFrom(JsonObject cell) => EditorDocument.LeafBlocks(cell["blocks"] as JsonArray ?? []);
    private static IEnumerable<JsonObject> AllTables(JsonArray blocks)
    {
        foreach (var table in blocks.OfType<JsonObject>().Where(b => String(b, "type") == "table"))
        {
            yield return table;
            foreach (var cell in (table["cells"] as JsonArray ?? []).OfType<JsonObject>())
                foreach (var nested in AllTables(cell["blocks"] as JsonArray ?? [])) yield return nested;
        }
    }
    private (JsonObject Table, JsonObject Cell)? LocateCell(string blockId)
    {
        (JsonObject, JsonObject)? result = null;
        foreach (var table in AllTables(Blocks(_document))) foreach (var cell in (table["cells"] as JsonArray ?? []).OfType<JsonObject>())
            if (LeafBlocksFrom(cell).Any(b => String(b, "id") == blockId)) result = (table, cell);
        return result;
    }
    public EditorTableContext? TableContext
    {
        get
        {
            if (LocateCell(Selection.Head.BlockId) is not { } context) return null;
            return new(String(context.Table, "id"), Number(context.Cell, "row"), Number(context.Cell, "col"), Number(context.Cell, "rowSpan", 1), Number(context.Cell, "colSpan", 1), Number(context.Table, "rows"), Number(context.Table, "columns"));
        }
    }
    private static JsonObject EmptyCell(int row, int col) => new() { ["row"] = row, ["col"] = col, ["blocks"] = new JsonArray(Paragraph()) };
    private static void NormalizeTable(JsonObject table)
    {
        var rows = Number(table, "rows"); var columns = Number(table, "columns");
        if (rows is < 1 or > 1000 || columns is < 1 or > 64) throw new InvalidOperationException("Choose 1–1,000 rows and 1–64 columns.");
        var cells = table["cells"] as JsonArray ?? new JsonArray(); var occupied = new bool[rows * columns];
        foreach (var cell in cells.OfType<JsonObject>())
        {
            var r = Number(cell, "row"); var c = Number(cell, "col"); var rs = Number(cell, "rowSpan", 1); var cs = Number(cell, "colSpan", 1);
            if (r < 0 || c < 0 || rs < 1 || cs < 1 || r + rs > rows || c + cs > columns) throw new InvalidOperationException("Invalid merged cell bounds.");
            for (var y = r; y < r + rs; y++) for (var x = c; x < c + cs; x++)
                if (occupied[y * columns + x]) throw new InvalidOperationException("Overlapping table cells are retained but cannot be structurally edited."); else occupied[y * columns + x] = true;
            if (!LeafBlocksFrom(cell).Any()) (cell["blocks"] as JsonArray)!.Add(Paragraph());
        }
        for (var y = 0; y < rows; y++) for (var x = 0; x < columns; x++) if (!occupied[y * columns + x]) cells.Add(EmptyCell(y, x));
        table["cells"] = new JsonArray(cells.OfType<JsonObject>().OrderBy(c => Number(c, "row")).ThenBy(c => Number(c, "col")).Select(c => c.DeepClone()).ToArray());
    }
    public void InsertTable(int rows = 2, int columns = 2)
    {
        Transaction(() =>
        {
            var container = Container(Blocks(_document), Selection.Head.BlockId)!;
            var index = container.OfType<JsonObject>().ToList().FindIndex(b => String(b, "id") == Selection.Head.BlockId);
            var table = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = rows, ["columns"] = columns, ["cells"] = new JsonArray() };
            NormalizeTable(table); container.Insert(index + 1, table);
            if (index + 2 == container.Count || String(container[index + 2]!.AsObject(), "type") == "table") container.Insert(index + 2, Paragraph());
            var first = LeafBlocksFrom(table["cells"]![0]!.AsObject()).First(); Caret(new(String(first, "id"), 0));
        }); BreakTyping();
    }
    public void LeaveTable(string tableId)
    {
        var table = AllTables(Blocks(_document)).FirstOrDefault(t => String(t, "id") == tableId) ?? throw new InvalidOperationException("The table is no longer available.");
        var parent = Container(Blocks(_document), tableId)!; var index = parent.IndexOf(table);
        if (parent.ElementAtOrDefault(index + 1) is JsonObject next && String(next, "type") != "table")
        { var at = new EditorPosition(String(next, "id"), 0); Select(at, at); return; }
        Transaction(() => { var paragraph = Paragraph(); parent.Insert(index + 1, paragraph); Caret(new(String(paragraph, "id"), 0)); }); BreakTyping();
    }
    public bool MoveCell(bool previous = false)
    {
        if (LocateCell(Selection.Head.BlockId) is not { } context) return false;
        var cells = context.Table["cells"]!.AsArray().OfType<JsonObject>().OrderBy(c => Number(c, "row")).ThenBy(c => Number(c, "col")).ToArray();
        var index = Array.FindIndex(cells, c => ReferenceEquals(c, context.Cell));
        var target = index + (previous ? -1 : 1);
        if (target < 0) return false;
        if (target >= cells.Length)
        {
            if (previous) return false;
            TableAction("row-after");
            var next = LocateCell(Selection.Head.BlockId)!.Value;
            var row = Number(context.Cell, "row") + Number(context.Cell, "rowSpan", 1);
            var cell = next.Table["cells"]!.AsArray().OfType<JsonObject>().First(c => Number(c, "row") == row && Number(c, "col") == 0);
            var leaf = LeafBlocksFrom(cell).First(); Select(new EditorPosition(String(leaf, "id"), 0), new EditorPosition(String(leaf, "id"), 0)); return true;
        }
        var block = LeafBlocksFrom(cells[target]).First(); var at = new EditorPosition(String(block, "id"), 0); Select(at, at); return true;
    }
    public void TableAction(string action)
    {
        if (LocateCell(Selection.Head.BlockId) is not { } original) throw new InvalidOperationException("Select a table cell first.");
        Transaction(() =>
        {
            var table = original.Table; NormalizeTable(table);
            var cell = table["cells"]!.AsArray().OfType<JsonObject>().First(c => LeafBlocksFrom(c).Any(b => String(b, "id") == Selection.Head.BlockId));
            var cells = table["cells"]!.AsArray(); var row = Number(cell, "row"); var column = Number(cell, "col");
            if (action == "remove")
            {
                var parent = Container(Blocks(_document), String(table, "id"))!; var index = parent.IndexOf(table); parent.RemoveAt(index);
                var paragraph = Paragraph(); parent.Insert(index, paragraph); Caret(new(String(paragraph, "id"), 0)); return;
            }
            if (action is "header-row" or "header-column")
            {
                var name = action == "header-row" ? "headerRows" : "headerColumns"; table[name] = Number(table, name) == 0 ? 1 : 0; return;
            }
            if (action == "split-cell")
            {
                cell.Remove("rowSpan"); cell.Remove("colSpan"); NormalizeTable(table); return;
            }
            if (action is "merge-right" or "merge-down")
            {
                var horizontal = action == "merge-right"; var rs = Number(cell, "rowSpan", 1); var cs = Number(cell, "colSpan", 1);
                var neighbor = cells.OfType<JsonObject>().FirstOrDefault(c => horizontal
                    ? Number(c, "row") == row && Number(c, "col") == column + cs && Number(c, "rowSpan", 1) == rs
                    : Number(c, "col") == column && Number(c, "row") == row + rs && Number(c, "colSpan", 1) == cs);
                if (neighbor is null) throw new InvalidOperationException("Choose adjacent cells with matching edges to merge.");
                Add(cell["blocks"]!.AsArray(), neighbor["blocks"]!.AsArray());
                cell[horizontal ? "colSpan" : "rowSpan"] = horizontal ? cs + Number(neighbor, "colSpan", 1) : rs + Number(neighbor, "rowSpan", 1);
                cells.Remove(neighbor); NormalizeTable(table); return;
            }
            var isRow = action.StartsWith("row-", StringComparison.Ordinal); var isColumn = action.StartsWith("column-", StringComparison.Ordinal);
            if (!isRow && !isColumn) throw new ArgumentException("Unknown table action.", nameof(action));
            var key = isRow ? "rows" : "columns"; var coordinate = isRow ? "row" : "col"; var span = isRow ? "rowSpan" : "colSpan";
            var count = Number(table, key); var at = isRow ? row : column; var delete = action.EndsWith("delete", StringComparison.Ordinal);
            if (delete)
            {
                if (count == 1) throw new InvalidOperationException("Keep one row/column or remove the table.");
                foreach (var current in cells.OfType<JsonObject>().ToArray())
                {
                    var start = Number(current, coordinate); var length = Number(current, span, 1);
                    if (start > at) current[coordinate] = start - 1;
                    else if (start + length > at) { if (length == 1) cells.Remove(current); else current[span] = length - 1; }
                }
                table[key] = count - 1;
            }
            else
            {
                if (count >= (isRow ? 1000 : 64)) throw new InvalidOperationException("The table has reached its size limit.");
                if (action.EndsWith("after", StringComparison.Ordinal)) at += Number(cell, span, 1);
                foreach (var current in cells.OfType<JsonObject>())
                {
                    var start = Number(current, coordinate); var length = Number(current, span, 1);
                    if (start >= at) current[coordinate] = start + 1; else if (start + length > at) current[span] = length + 1;
                }
                table[key] = count + 1;
            }
            NormalizeTable(table);
            if (!Leaves(_document).Any(b => String(b, "id") == Selection.Head.BlockId))
            { var replacement = LeafBlocksFrom(table["cells"]![0]!.AsObject()).First(); Caret(new(String(replacement, "id"), 0)); }
        }); BreakTyping();
    }
    public JsonObject CopyFragment()
    {
        var (start, end) = Range;
        if (start == 0 && end == Text.Length) return Document;
        var selected = SelectedLeaves().ToDictionary(b => String(b.Block, "id"), b => (b.Start, b.End));
        JsonArray ClipBlocks(JsonArray blocks)
        {
            var clipped = new JsonArray();
            foreach (var block in blocks.OfType<JsonObject>())
            {
                if (String(block, "type") == "table")
                {
                    if (!EditorDocument.LeafBlocks(new JsonArray(block.DeepClone())).Any(b => selected.ContainsKey(String(b, "id")))) continue;
                    var copy = Clone(block);
                    foreach (var cell in copy["cells"]!.AsArray().OfType<JsonObject>())
                    { var content = ClipBlocks(cell["blocks"]!.AsArray()); if (content.Count == 0) content.Add(Paragraph()); cell["blocks"] = content; }
                    clipped.Add(copy);
                }
                else if (selected.TryGetValue(String(block, "id"), out var range))
                { var copy = Clone(block); copy["spans"] = Slice(block["spans"] as JsonArray, range.Start, range.End); clipped.Add(copy); }
            }
            return clipped;
        }
        var result = Clone(_document); result["blocks"] = ClipBlocks(Blocks(_document));
        if (Blocks(result).Count == 0) Blocks(result).Add(Paragraph()); return result;
    }
    public void PasteFragment(JsonObject fragment)
    {
        var copy = Clone(fragment); Validate(copy);
        if (Number(copy, "schema") == 2 && !QuotesEnabled) throw new InvalidOperationException("Enable quotations before pasting a quotation.");
        void Renew(JsonArray blocks)
        {
            foreach (var block in blocks.OfType<JsonObject>())
            { block["id"] = Guid.NewGuid().ToString(); foreach (var cell in (block["cells"] as JsonArray ?? []).OfType<JsonObject>()) Renew(cell["blocks"]!.AsArray()); }
        }
        Renew(Blocks(copy));
        Transaction(() =>
        {
            ReplaceCore(""); var current = CurrentBlock; var at = Selection.Head.Offset; var right = Slice(current["spans"] as JsonArray, at, TextOf(current).Length);
            var container = Container(Blocks(_document), String(current, "id"))!; var index = container.IndexOf(current);
            var inserted = Blocks(copy).OfType<JsonObject>().Select(Clone).ToList();
            if (inserted.Count == 1 && String(inserted[0], "type") == "paragraph")
            {
                var result = Slice(current["spans"] as JsonArray, 0, at); Add(result, inserted[0]["spans"] as JsonArray ?? []); var caret = at + TextOf(inserted[0]).Length; Add(result, right); current["spans"] = result; Caret(new(String(current, "id"), caret));
            }
            else
            {
                current["spans"] = Slice(current["spans"] as JsonArray, 0, at);
                for (var i = 0; i < inserted.Count; i++) container.Insert(index + 1 + i, inserted[i]);
                var final = inserted.LastOrDefault();
                if (final is null || String(final, "type") == "table") { final = Paragraph(); container.Insert(index + 1 + inserted.Count, final); }
                var caret = TextOf(final).Length; var spans = final["spans"] as JsonArray ?? new JsonArray(); Add(spans, right); final["spans"] = spans; Caret(new(String(final, "id"), caret));
            }
            _document["schema"] = Math.Max(Number(_document, "schema"), Number(copy, "schema"));
        }); BreakTyping();
    }
}
