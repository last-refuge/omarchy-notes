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
    private (JsonObject Table, JsonObject Cell)? SharedCell()
    {
        (JsonObject, JsonObject)? result = null;
        foreach (var table in AllTables(Blocks(_document))) foreach (var cell in (table["cells"] as JsonArray ?? []).OfType<JsonObject>())
            if (LeafBlocksFrom(cell).Any(b => String(b, "id") == Selection.Anchor.BlockId) && LeafBlocksFrom(cell).Any(b => String(b, "id") == Selection.Head.BlockId)) result = (table, cell);
        return result;
    }
    public bool InTable => LocateCell(Selection.Head.BlockId) is not null;
    public EditorTableContext? TableContext
    {
        get
        {
            if (SharedCell() is not { } context) return null;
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
        if (SharedCell() is not { } context)
        {
            if (InTable) throw new InvalidOperationException("Select content within one cell before moving between cells.");
            return false;
        }
        var row = Number(context.Cell, "row"); var col = Number(context.Cell, "col");
        Transaction(() =>
        {
            var table = context.Table; NormalizeTable(table);
            var cells = table["cells"]!.AsArray().OfType<JsonObject>().ToArray();
            var index = Array.FindIndex(cells, c => Number(c, "row") == row && Number(c, "col") == col);
            if (previous && index == 0) return;
            var target = index + (previous ? -1 : 1);
            if (target >= cells.Length)
            {
                var rows = Number(table, "rows"); if (rows >= 1000) throw new InvalidOperationException("The table has reached its size limit.");
                table["rows"] = rows + 1; NormalizeTable(table); cells = table["cells"]!.AsArray().OfType<JsonObject>().ToArray();
            }
            var leaves = LeafBlocksFrom(cells[target]).ToArray();
            Select(new EditorPosition(String(leaves[0], "id"), 0), new EditorPosition(String(leaves[^1], "id"), TextOf(leaves[^1]).Length));
        });
        BreakTyping(); return true;
    }
    public void TableAction(string action)
    {
        if (SharedCell() is not { } original) throw new InvalidOperationException("Place the caret or selection within one table cell first.");
        Transaction(() =>
        {
            var table = original.Table; NormalizeTable(table);
            var cell = table["cells"]!.AsArray().OfType<JsonObject>().First(c => LeafBlocksFrom(c).Any(b => String(b, "id") == Selection.Head.BlockId));
            var cells = table["cells"]!.AsArray(); var row = Number(cell, "row"); var column = Number(cell, "col");
            if (action == "remove")
            {
                var parent = Container(Blocks(_document), String(table, "id"))!; var index = parent.IndexOf(table); parent.RemoveAt(index);
                if (index == parent.Count || parent[index] is JsonObject next && String(next, "type") == "table") parent.Insert(index, Paragraph());
                Caret(new(String(parent[index]!.AsObject(), "id"), 0)); return;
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
            if (!Leaves(_document).Any(b => String(b, "id") == Selection.Head.BlockId) || !Leaves(_document).Any(b => String(b, "id") == Selection.Anchor.BlockId))
            {
                var targetRow = Math.Min(row, Number(table, "rows") - 1); var targetCol = Math.Min(column, Number(table, "columns") - 1);
                var nearest = table["cells"]!.AsArray().OfType<JsonObject>().First(c => Number(c, "row") <= targetRow && targetRow < Number(c, "row") + Number(c, "rowSpan", 1) && Number(c, "col") <= targetCol && targetCol < Number(c, "col") + Number(c, "colSpan", 1));
                var replacement = LeafBlocksFrom(nearest).First(); Caret(new(String(replacement, "id"), 0));
            }
        }); BreakTyping();
    }
    public JsonObject CopyFragment()
    {
        var (start, end) = Range;
        static JsonObject Finish(JsonObject fragment)
        {
            // Rust's clipboard packet uses Document::from_blocks: the fragment
            // needs schema 2 only if its selected content contains a quotation.
            fragment["schema"] = Leaves(fragment).Any(b => String(b, "type") == "quote") ? 2 : 1;
            return fragment;
        }
        if (start != end && start == 0 && end == TextLength) return Finish(Document);
        JsonArray ClipBlocks(JsonArray blocks, ref int offset)
        {
            var clipped = new JsonArray();
            foreach (var block in blocks.OfType<JsonObject>())
            {
                if (String(block, "type") == "table")
                {
                    var copy = Clone(block); var included = false;
                    foreach (var cell in copy["cells"]!.AsArray().OfType<JsonObject>())
                    {
                        var content = ClipBlocks(cell["blocks"]!.AsArray(), ref offset); included |= content.Count != 0;
                        if (content.Count == 0) content.Add(Paragraph()); cell["blocks"] = content;
                    }
                    if (included) clipped.Add(copy);
                }
                else
                {
                    var blockEnd = offset + TextOf(block).Length;
                    // A selection starting at a paragraph's end includes its
                    // separator, so the empty first paragraph is meaningful.
                    if (start <= blockEnd && end > offset)
                    { var copy = Clone(block); copy["spans"] = Slice(block["spans"] as JsonArray, Math.Max(0, start - offset), Math.Min(end, blockEnd) - offset); clipped.Add(copy); }
                    offset = blockEnd + 1;
                }
            }
            return clipped;
        }
        var result = Clone(_document); result["blocks"] = new JsonArray();
        if (start == end) return Finish(result);
        var first = Position(start); var last = Position(end);
        var container = Container(Blocks(_document), first.BlockId)!;
        if (!container.OfType<JsonObject>().Any(b => String(b, "id") == last.BlockId)) container = Blocks(_document);
        var firstLeaf = EditorDocument.LeafBlocks(container).FirstOrDefault();
        var fragmentOffset = firstLeaf is null ? 0 : Global(new(String(firstLeaf, "id"), 0));
        result["blocks"] = ClipBlocks(container, ref fragmentOffset);
        return Finish(result);
    }
    public void PasteFragment(JsonObject fragment)
    {
        var copy = Clone(fragment); Validate(copy);
        if (Blocks(copy).Count == 0) return;
        if (Number(copy, "schema") == 2 && !QuotesEnabled) throw new InvalidOperationException("Enable quotations before pasting a quotation.");
        void Renew(JsonArray blocks)
        {
            foreach (var block in blocks.OfType<JsonObject>())
            { block["id"] = Guid.NewGuid().ToString(); foreach (var cell in (block["cells"] as JsonArray ?? []).OfType<JsonObject>()) Renew(cell["blocks"]!.AsArray()); }
        }
        Renew(Blocks(copy));
        Transaction(() =>
        {
            ReplaceCore(""); var current = CurrentBlock; var at = Selection.Head.Offset;
            var left = Slice(current["spans"] as JsonArray, 0, at); var right = Slice(current["spans"] as JsonArray, at, TextOf(current).Length);
            var container = Container(Blocks(_document), String(current, "id"))!; var index = container.IndexOf(current);
            var inserted = Blocks(copy).OfType<JsonObject>().Select(Clone).ToList();
            var suffix = Clone(current); suffix["id"] = Guid.NewGuid().ToString();
            if (String(inserted[0], "type") == "table" ||
                String(inserted[0], "type") == "quote" && String(current, "type") != "quote" && left.Count != 0)
            {
                if (left.Count != 0) { var prefix = Clone(current); prefix["spans"] = left; inserted.Insert(0, prefix); }
            }
            else
            {
                var first = inserted[0]; first["id"] = String(current, "id");
                if (left.Count != 0 || inserted.Count == 1 && String(first, "type") == "paragraph")
                {
                    // Rust preserves the target paragraph style/attrs when a
                    // pasted first block joins an existing prefix (or a lone
                    // paragraph). All other source blocks retain their attrs.
                    foreach (var key in first.Select(p => p.Key).Where(k => k is not "id" and not "type" and not "spans" and not "cells").ToArray()) first.Remove(key);
                    foreach (var property in current.Where(p => p.Key is not "id" and not "type" and not "spans" and not "cells")) first[property.Key] = property.Value?.DeepClone();
                    first["type"] = String(current, "type");
                }
                Add(left, first["spans"] as JsonArray ?? []); first["spans"] = left;
            }
            if (String(inserted[^1], "type") == "table") inserted.Add(Paragraph());
            var final = inserted[^1]; var caret = new EditorPosition(String(final, "id"), TextOf(final).Length);
            if (String(final, "type") == "quote" && String(current, "type") != "quote" && right.Count != 0)
            { suffix["spans"] = right; inserted.Add(suffix); }
            else { var spans = final["spans"] as JsonArray ?? new JsonArray(); Add(spans, right); final["spans"] = spans; }
            container.RemoveAt(index);
            for (var i = 0; i < inserted.Count; i++) container.Insert(index + i, inserted[i]);
            Caret(caret);
            _document["schema"] = Math.Max(Number(_document, "schema"), Number(copy, "schema"));
        }); BreakTyping();
    }
}
