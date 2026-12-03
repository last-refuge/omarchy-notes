using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Avalonia.Editor;

public readonly record struct EditorPosition(string BlockId, int Offset);
public readonly record struct EditorSelection(EditorPosition Anchor, EditorPosition Head);
public readonly record struct EditorMatch(string BlockId, int Start, int Length);
public sealed record EditorHistoryUsage(int UndoSteps, int RedoSteps, long RetainedBytes, bool LimitReached);

/// <summary>Structured editing addressed by stable leaf IDs and native UTF-16 offsets.</summary>
public sealed partial class RichEditorModel
{
    public const long MaxHistoryBytes = 32 * 1024 * 1024;
    public const int MaxHistorySteps = 100;
    private JsonObject _document;
    private readonly Dictionary<string, JsonObject> _leafIndex = new(StringComparer.Ordinal);
    private JsonObject _typing = new() { ["text"] = "" };
    private readonly List<HistoryEntry> _undo = [], _redo = [];
    private long _historyBytes;
    private bool _limited;
    private long _lastTypedAt = long.MinValue;
    private int _lastTypedEnd = -1;
    private bool _markerUndo;
    private string _find = "";
    private int _findIndex = -1;
    public event EventHandler? Changed;
    public event EventHandler? SelectionChanged;
    public EditorSelection Selection { get; private set; }
    public long Revision { get; private set; }
    public bool QuotesEnabled { get; set; }
    public bool CanUndo => _undo.Count != 0;
    public bool CanRedo => _redo.Count != 0;
    public string? FindError { get; private set; }
    public bool FindTruncated { get; private set; }
    public IReadOnlyList<EditorMatch> FindMatches { get; private set; } = [];
    public EditorHistoryUsage History => new(_undo.Count, _redo.Count, _historyBytes, _limited);
    public JsonObject Document => Clone(_document);
    internal JsonObject CurrentDocument => _document;
    public IReadOnlyList<JsonObject> LeafBlocks => _inFullTransaction ? Leaves(_document).ToArray() : _leaves;
    public string Text => _inFullTransaction ? PlainText(_document) : _plainText ??= string.Join('\n', _leafTexts);
    public int TextLength => _inFullTransaction ? PlainText(_document).Length : _leafTexts.Length == 0 ? 0 : _leafStarts[^1] + _leafTexts[^1].Length;
    public bool HasBlock(string id) => _inFullTransaction ? Leaves(_document).Any(b => String(b, "id") == id) : _leafOrdinals.ContainsKey(id);
    public JsonObject CurrentBlock => Block(Selection.Head.BlockId);
    public bool HasSelection => Selection.Anchor != Selection.Head;
    public string SelectedText { get { var (start, end) = Range; return Text[start..end]; } }
    public string? SelectedLink => CurrentLink()?.Href;
    private sealed record HistoryEntry(byte[] Body, string? BlockId, EditorSelection Selection, string Typing)
    {
        public long Bytes => Body.LongLength + Typing.Length * 2L + (Selection.Anchor.BlockId.Length + Selection.Head.BlockId.Length + (BlockId?.Length ?? 0)) * 2L + 512;
    }
    public RichEditorModel(JsonObject? document = null)
    {
        _document = Clone(document ?? Create()); Validate(_document); EnsureLeaf();
        Reindex();
        var first = new EditorPosition(String(Leaves(_document).First(), "id"), 0); Selection = new(first, first);
        _typing = StyleAt(first);
    }
    public void Load(JsonObject document)
    {
        var copy = Clone(document); Validate(copy); _document = copy; EnsureLeaf();
        Reindex();
        _undo.Clear(); _redo.Clear(); _historyBytes = 0; _limited = false; _typing = new() { ["text"] = "" };
        var first = new EditorPosition(String(Leaves(_document).First(), "id"), 0); Selection = new(first, first);
        _typing = StyleAt(first);
        Revision++; BreakTyping(); RefreshFind(); SelectionChanged?.Invoke(this, EventArgs.Empty); Changed?.Invoke(this, EventArgs.Empty);
    }
    private void EnsureLeaf()
    {
        foreach (var table in AllTables(Blocks(_document))) foreach (var cell in (table["cells"] as JsonArray ?? []).OfType<JsonObject>())
            if (!LeafBlocksFrom(cell).Any()) (cell["blocks"] as JsonArray ?? throw new InvalidDataException("Missing cell blocks.")).Add(Paragraph());
        if (!Leaves(_document).Any()) Blocks(_document).Add(Paragraph());
    }
    public JsonObject Block(string id)
    {
        if (_inFullTransaction) return Leaves(_document).FirstOrDefault(b => String(b, "id") == id) ?? throw new InvalidOperationException("The selected block is no longer available.");
        if (_leafIndex.TryGetValue(id, out var block)) return block;
        // A transaction may introduce a new leaf before its commit rebuilds the index.
        Reindex();
        return _leafIndex.TryGetValue(id, out block) ? block : throw new InvalidOperationException("The selected block is no longer available.");
    }
    public int Global(EditorPosition position)
    {
        if (!_inFullTransaction && _leafOrdinals.TryGetValue(position.BlockId, out var index)) return _leafStarts[index] + Clip(_leafTexts[index], position.Offset);
        if (!_inFullTransaction) return 0;
        var offset = 0;
        foreach (var b in Leaves(_document)) { if (String(b, "id") == position.BlockId) return offset + Clip(TextOf(b), position.Offset); offset += TextOf(b).Length + 1; }
        return 0;
    }
    public EditorPosition Position(int global)
    {
        if (!_inFullTransaction)
        {
            global = Math.Clamp(global, 0, TextLength);
            var index = Array.BinarySearch(_leafStarts, global); if (index < 0) index = ~index - 1;
            index = Math.Clamp(index, 0, _leaves.Length - 1);
            return new(String(_leaves[index], "id"), Clip(_leafTexts[index], global - _leafStarts[index]));
        }
        var blocks = LeafBlocks;
        for (var i = 0; i < blocks.Count; i++) { var text = TextOf(blocks[i]); if (global <= text.Length || i == blocks.Count - 1) return new(String(blocks[i], "id"), Clip(text, global)); global -= text.Length + 1; }
        throw new InvalidOperationException("No editable paragraph.");
    }
    public (int Start, int End) Range { get { var a = Global(Selection.Anchor); var b = Global(Selection.Head); return (Math.Min(a, b), Math.Max(a, b)); } }
    public void Select(EditorPosition anchor, EditorPosition head)
    {
        anchor = new(anchor.BlockId, Clip(TextOf(Block(anchor.BlockId)), anchor.Offset)); head = new(head.BlockId, Clip(TextOf(Block(head.BlockId)), head.Offset));
        var changed = Selection != new EditorSelection(anchor, head); Selection = new(anchor, head);
        if (changed) { BreakTyping(); _typing = StyleAt(head); SelectionChanged?.Invoke(this, EventArgs.Empty); }
    }
    public void Select(int start, int end) => Select(Position(start), Position(end));
    public void SelectAll() => Select(0, Text.Length);
    internal JsonObject CaptureTypingAndSelection() => new()
    {
        ["version"] = 1,
        ["anchor"] = new JsonObject { ["block"] = Selection.Anchor.BlockId, ["offset"] = Selection.Anchor.Offset },
        ["head"] = new JsonObject { ["block"] = Selection.Head.BlockId, ["offset"] = Selection.Head.Offset },
        ["typing"] = _typing.DeepClone(),
    };
    internal void RestoreTypingAndSelection(JsonObject state)
    {
        if (Number(state, "version") != 1 || state["anchor"] is not JsonObject anchor || state["head"] is not JsonObject head) return;
        var a = String(anchor, "block"); var b = String(head, "block");
        if (!Leaves(_document).Any(block => String(block, "id") == a) || !Leaves(_document).Any(block => String(block, "id") == b)) return;
        Select(new EditorPosition(a, Number(anchor, "offset")), new EditorPosition(b, Number(head, "offset")));
        if (state["typing"] is JsonObject typing && typing.ContainsKey("text")) _typing = WithText(typing, "");
        BreakTyping(); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    private void Caret(EditorPosition at) { Selection = new(at, at); }
    public static int Clip(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        if (offset > 0 && offset < text.Length && char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset])) offset--;
        return offset;
    }
    private static string TextOf(JsonObject block) => EditorDocument.Text(block);
    private JsonObject StyleAt(EditorPosition at)
    {
        var offset = 0;
        foreach (var span in (Block(at.BlockId)["spans"] as JsonArray ?? []).OfType<JsonObject>())
        {
            offset += SpanText(span).Length;
            if (offset >= at.Offset && span.ContainsKey("text")) return WithText(span, "");
        }
        return new() { ["text"] = "" };
    }
    private (JsonObject Block, int Start, int End, string Href)? CurrentLink()
    {
        var range = Range; var at = Position(range.Start); var block = Block(at.BlockId); var start = Global(new EditorPosition(at.BlockId, 0));
        if (range.End > start + TextOf(block).Length) return null;
        var runs = new List<(int Start, int End, string Href)>(); var offset = 0;
        foreach (var span in (block["spans"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var end = offset + SpanText(span).Length;
            if (span.ContainsKey("text") && end > offset && span["href"] is JsonValue href && href.TryGetValue<string>(out var link))
            {
                if (runs.Count > 0 && runs[^1].End == offset && runs[^1].Href == link) runs[^1] = (runs[^1].Start, end, link);
                else runs.Add((offset, end, link));
            }
            offset = end;
        }
        // An exact hit takes precedence at adjacent-link boundaries. Only a
        // collapsed caret may fall back to a link ending immediately before it.
        var index = runs.FindIndex(run => run.Start <= at.Offset && at.Offset < run.End);
        if (index < 0 && range.Start == range.End) index = runs.FindLastIndex(run => run.End == at.Offset);
        if (index >= 0 && range.End - start <= runs[index].End)
        { var run = runs[index]; return (block, run.Start, run.End, run.Href); }
        return null;
    }
    private HistoryEntry Snapshot(string? blockId = null) => new(JsonSerializer.SerializeToUtf8Bytes(blockId is null ? _document : Block(blockId)), blockId, Selection, _typing.ToJsonString());
    private void Restore(HistoryEntry value)
    {
        if (value.BlockId is null) { _document = JsonNode.Parse(value.Body)!.AsObject(); Reindex(value.Body.Length); }
        else ReplaceIndexedLeaf(value.BlockId, JsonNode.Parse(value.Body)!.AsObject(), value.Body.Length);
        Selection = value.Selection; _typing = JsonNode.Parse(value.Typing)!.AsObject();
        BreakTyping(); Revision++; RefreshFind(); SelectionChanged?.Invoke(this, EventArgs.Empty); Changed?.Invoke(this, EventArgs.Empty);
    }
    private void Clear(List<HistoryEntry> list) { foreach (var entry in list) _historyBytes -= entry.Bytes; list.Clear(); }
    private void Push(List<HistoryEntry> list, HistoryEntry entry)
    {
        if (entry.Bytes > MaxHistoryBytes) { Clear(_undo); Clear(_redo); _limited = true; return; }
        list.Add(entry); _historyBytes += entry.Bytes;
        while (_historyBytes > MaxHistoryBytes || _undo.Count + _redo.Count > MaxHistorySteps)
        {
            var oldest = _undo.Count > 0 ? _undo : _redo;
            _historyBytes -= oldest[0].Bytes; oldest.RemoveAt(0); _limited = true;
        }
    }
    private void Commit(HistoryEntry before, bool coalesce = false)
    {
        Normalize(_document);
        var after = JsonSerializer.SerializeToUtf8Bytes(_document);
        Validate(_document, after.Length);
        Reindex(after.Length);
        if (before.Body.AsSpan().SequenceEqual(after)) return;
        Clear(_redo);
        if (!coalesce || _undo.Count == 0) Push(_undo, before);
        Revision++; RefreshFind(); SelectionChanged?.Invoke(this, EventArgs.Empty); Changed?.Invoke(this, EventArgs.Empty);
    }
    private void Transaction(Action action, bool coalesce = false)
    {
        var before = Snapshot();
        try { _inFullTransaction = true; action(); _inFullTransaction = false; Commit(before, coalesce); }
        catch { _inFullTransaction = false; _document = JsonNode.Parse(before.Body)!.AsObject(); Reindex(before.Body.Length); Selection = before.Selection; _typing = JsonNode.Parse(before.Typing)!.AsObject(); throw; }
    }
    public void BreakTyping() { _lastTypedAt = long.MinValue; _lastTypedEnd = -1; _markerUndo = false; }
    public void Undo()
    {
        if (!CanUndo) return;
        var last = _undo[^1]; var current = Snapshot(last.BlockId); _undo.RemoveAt(_undo.Count - 1); _historyBytes -= last.Bytes;
        Push(_redo, current); Restore(last);
    }
    public void Redo()
    {
        if (!CanRedo) return;
        var last = _redo[^1]; var current = Snapshot(last.BlockId); _redo.RemoveAt(_redo.Count - 1); _historyBytes -= last.Bytes;
        Push(_undo, current); Restore(last);
    }
    private void ReplaceCore(string text, bool soft = false)
    {
        var (start, end) = Range;
        if (start != end && start == 0 && end == Text.Length &&
            (Blocks(_document).FirstOrDefault() is JsonObject firstRoot && String(firstRoot, "type") == "table" ||
             Blocks(_document).LastOrDefault() is JsonObject lastRoot && String(lastRoot, "type") == "table"))
        { _document["blocks"] = new JsonArray(Paragraph()); var at = new EditorPosition(String(Leaves(_document).First(), "id"), 0); Caret(at); }
        var a = Selection.Anchor; var b = Selection.Head;
        if (Global(a) > Global(b)) (a, b) = (b, a);
        var container = Container(Blocks(_document), a.BlockId)!;
        var first = container.OfType<JsonObject>().First(x => String(x, "id") == a.BlockId);
        var last = container.OfType<JsonObject>().FirstOrDefault(x => String(x, "id") == b.BlockId);
        if (last is null) throw new InvalidOperationException("Edit one table cell at a time; cross-cell replacement is unavailable.");
        var left = Slice(first["spans"] as JsonArray, 0, a.Offset); var right = Slice(last["spans"] as JsonArray, b.Offset, TextOf(last).Length);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var parts = soft ? [text] : text.Split('\n');
        var index = container.IndexOf(first); var lastIndex = container.IndexOf(last);
        for (var i = lastIndex; i >= index; i--) container.RemoveAt(i);
        JsonObject? final = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var block = i == 0 ? Clone(first) : Paragraph();
            if (i > 0 && String(first, "type") is "list" or "quote")
            {
                foreach (var property in first.Where(p => p.Key is not "id" and not "spans" and not "cells")) block[property.Key] = property.Value?.DeepClone();
                if (String(block, "list") == "check") block["checked"] = false;
            }
            var spans = i == 0 ? left : new JsonArray();
            if (parts[i].Length > 0) spans.Add(WithText(_typing, parts[i]));
            if (i == parts.Length - 1) Add(spans, right);
            block["spans"] = spans; container.Insert(index + i, block); final = block;
        }
        Caret(new(String(final!, "id"), parts.Length == 1 ? a.Offset + text.Length : parts[^1].Length));
        _leafIndex.Clear(); // Same stable ID may now refer to a replacement JSON object.
    }
    public void InsertText(string text, long? timestamp = null, bool autoformat = true)
    {
        var now = timestamp ?? Environment.TickCount64; var (start, end) = Range;
        var single = start == end && !text.Contains('\n') && !text.Contains('\r') && StringInfo.ParseCombiningCharacters(text).Length == 1;
        var coalesce = single && _lastTypedEnd == start && now >= _lastTypedAt && now - _lastTypedAt < 650;
        if (!TryReplaceLeaf(text, coalesce)) Transaction(() => ReplaceCore(text), coalesce);
        _lastTypedAt = single ? now : long.MinValue; _lastTypedEnd = single ? Global(Selection.Head) : -1;
        if (autoformat && single && text == " ") Autoformat();
    }
    /// <summary>Native TextBox commits are diffed; unchanged runs retain every unknown property.</summary>
    public void ApplyNativeText(string blockId, string oldText, string newText, int caret)
    {
        if (TextOf(Block(blockId)) != oldText) throw new InvalidOperationException("A stale text control cannot overwrite a newer draft.");
        var prefix = 0; while (prefix < oldText.Length && prefix < newText.Length && oldText[prefix] == newText[prefix]) prefix++;
        prefix = Clip(oldText, prefix);
        var suffix = 0; while (suffix < oldText.Length - prefix && suffix < newText.Length - prefix && oldText[^(suffix + 1)] == newText[^(suffix + 1)]) suffix++;
        var oldEnd = Clip(oldText, oldText.Length - suffix); var newEnd = Clip(newText, newText.Length - suffix);
        if (Selection.Anchor.BlockId == blockId && Selection.Head.BlockId == blockId)
        {
            var a = Math.Min(Selection.Anchor.Offset, Selection.Head.Offset); var b = Math.Max(Selection.Anchor.Offset, Selection.Head.Offset);
            var insertedLength = newText.Length - oldText.Length + b - a;
            if (insertedLength >= 0 && a + insertedLength <= newText.Length &&
                oldText.AsSpan(0, a).SequenceEqual(newText.AsSpan(0, a)) &&
                oldText.AsSpan(b).SequenceEqual(newText.AsSpan(a + insertedLength)))
            { prefix = a; oldEnd = b; newEnd = a + insertedLength; }
        }
        var insertion = newText[prefix..newEnd]; var now = Environment.TickCount64;
        var globalStart = Global(new(blockId, prefix));
        var single = prefix == oldEnd && !insertion.Contains('\n') && !insertion.Contains('\r') && StringInfo.ParseCombiningCharacters(insertion).Length == 1;
        var coalesce = single && _lastTypedEnd == globalStart && now >= _lastTypedAt && now - _lastTypedAt < 650;
        var originalSelection = Selection;
        Selection = new(new(blockId, prefix), new(blockId, oldEnd));
        try
        {
            if (!TryReplaceLeaf(insertion, coalesce, originalSelection))
            {
                Selection = originalSelection;
                Transaction(() => { Selection = new(new(blockId, prefix), new(blockId, oldEnd)); ReplaceCore(insertion); }, coalesce);
            }
        }
        catch { Selection = originalSelection; throw; }
        _lastTypedAt = single ? now : long.MinValue; _lastTypedEnd = single ? Global(Selection.Head) : -1;
        if (single && insertion == " ") Autoformat();
    }
    private void Autoformat()
    {
        var block = CurrentBlock; var text = TextOf(block);
        var match = new (string Marker, string Kind)[] { ("### ", "h3"), ("## ", "h2"), ("# ", "h1"), ("* ", "bullet"), ("- ", "bullet"), ("1. ", "ordered"), ("[] ", "check"), ("[ ] ", "check"), ("[x] ", "check"), ("> ", "quote") }.FirstOrDefault(m => Selection.Head.Offset == m.Marker.Length && text.StartsWith(m.Marker, StringComparison.Ordinal));
        if (match.Marker is null || match.Kind == "quote" && !QuotesEnabled || !(String(block, "type") == "paragraph" || String(block, "type") == "list" && match.Kind == "check")) return;
        Transaction(() => { block["spans"] = Slice(block["spans"] as JsonArray, match.Marker.Length, text.Length); var indent = Number(block, "indent"); Kind(block, match.Kind); if (indent > 0 && match.Kind == "check") block["indent"] = indent; if (match.Kind == "quote") _document["schema"] = 2; Caret(new(String(block, "id"), 0)); });
        BreakTyping(); _markerUndo = true;
    }
    public void Enter(bool soft = false)
    {
        Transaction(() =>
        {
            var block = CurrentBlock;
            if (!soft && !HasSelection && TextOf(block).Length == 0 && String(block, "type") is "list" or "quote")
            { if (String(block, "type") == "list" && Number(block, "indent") > 0) block["indent"] = Number(block, "indent") - 1; else Kind(block, "paragraph"); }
            else ReplaceCore("\n", soft);
        }); BreakTyping();
    }
    public void Delete(bool forward = false)
    {
        if (_markerUndo && !forward && !HasSelection && Selection.Head.Offset == 0) { Undo(); return; }
        Transaction(() =>
        {
            if (!HasSelection)
            {
                var block = CurrentBlock;
                if (!forward && Selection.Head.Offset == 0 && String(block, "type") is "list" or "heading" or "quote") { Kind(block, "paragraph"); return; }
                var caret = Global(Selection.Head); var boundaries = StringInfo.ParseCombiningCharacters(Text);
                var target = forward ? boundaries.FirstOrDefault(x => x > caret, Text.Length) : boundaries.LastOrDefault(x => x < caret, 0);
                Selection = new(Selection.Anchor, Position(target));
            }
            ReplaceCore("");
        }); BreakTyping();
    }
    public void SetBlockKind(string kind)
    {
        if (!new[] { "paragraph", "h1", "h2", "h3", "bullet", "ordered", "check", "quote" }.Contains(kind)) throw new ArgumentException("Unknown paragraph style.", nameof(kind));
        if (kind == "quote" && !QuotesEnabled) throw new InvalidOperationException("Enable quotations for this library before inserting a quote.");
        Transaction(() => { foreach (var (block, _, _) in SelectedLeaves(true)) Kind(block, kind); if (kind == "quote") _document["schema"] = 2; }); BreakTyping();
    }
    private IEnumerable<(JsonObject Block, int Start, int End)> SelectedLeaves(bool includeEmpty = false)
    {
        var (start, end) = Range; var offset = 0;
        foreach (var block in Leaves(_document))
        {
            var length = TextOf(block).Length;
            if ((start == end && String(block, "id") == Selection.Head.BlockId) || start < offset + length && end > offset || includeEmpty && start <= offset + length && end > offset)
                yield return (block, Math.Clamp(start - offset, 0, length), Math.Clamp(end - offset, 0, length));
            offset += length + 1;
        }
    }
    public bool? MarkState(string mark)
    {
        if (!HasSelection) return HasMark(_typing, mark);
        var states = SelectedLeaves().SelectMany(b => Slice(b.Block["spans"] as JsonArray, b.Start, b.End).OfType<JsonObject>()).Where(s => s.ContainsKey("text")).Select(s => HasMark(s, mark)).Distinct().ToArray();
        return states.Length > 1 ? null : states.FirstOrDefault();
    }
    public void ToggleMark(string mark)
    {
        if (!Marks.Contains(mark)) throw new ArgumentException("Unknown text mark.", nameof(mark));
        var original = Selection;
        if (!HasSelection)
        {
            var text = TextOf(CurrentBlock); var at = Selection.Head.Offset;
            var word = Regex.Matches(text, @"[\p{L}\p{N}\p{M}_]+").Cast<Match>().FirstOrDefault(m => m.Index < at && at < m.Index + m.Length);
            if (word is null) { Mark(_typing, mark, !HasMark(_typing, mark)); BreakTyping(); SelectionChanged?.Invoke(this, EventArgs.Empty); return; }
            Selection = new(new(original.Head.BlockId, word.Index), new EditorPosition(original.Head.BlockId, word.Index + word.Length));
        }
        var enabled = MarkState(mark) != true;
        var selected = SelectedLeaves().ToArray(); Selection = original;
        Transaction(() =>
        {
            foreach (var (block, start, end) in selected)
            {
                var result = Slice(block["spans"] as JsonArray, 0, start); var middle = Slice(block["spans"] as JsonArray, start, end);
                foreach (var span in middle.OfType<JsonObject>()) Mark(span, mark, enabled);
                Add(result, middle); Add(result, Slice(block["spans"] as JsonArray, end, TextOf(block).Length)); block["spans"] = result;
            }
            Selection = original; if (!HasSelection) Mark(_typing, mark, enabled);
        }); BreakTyping();
    }
    public void ToggleChecked(string? blockId = null)
    {
        Transaction(() => { var block = Block(blockId ?? Selection.Head.BlockId); if (String(block, "list") == "check") block["checked"] = !Boolean(block, "checked"); }); BreakTyping();
    }
    public void Indent(bool backwards)
    {
        Transaction(() => { foreach (var (block, _, _) in SelectedLeaves(true)) if (String(block, "type") == "list") block["indent"] = Math.Clamp(Number(block, "indent") + (backwards ? -1 : 1), 0, 16); }); BreakTyping();
    }
    public void InsertSpan(JsonObject span)
    {
        var owned = Clone(span);
        Transaction(() =>
        {
            ReplaceCore(""); var block = CurrentBlock; var at = Selection.Head.Offset;
            var result = Slice(block["spans"] as JsonArray, 0, at); result.Add(owned); Add(result, Slice(block["spans"] as JsonArray, at, TextOf(block).Length)); block["spans"] = result; Caret(new(String(block, "id"), at + SpanText(owned).Length));
        }); BreakTyping();
    }
    public void InsertLink(string href, string? label = null)
    {
        if (!IsSafeLink(href)) throw new ArgumentException("Use an http, https, mailto, or note link.", nameof(href));
        if (!HasSelection)
        {
            InsertSpan(new JsonObject { ["text"] = label ?? href, ["href"] = href }); return;
        }
        Transaction(() =>
        {
            foreach (var (block, start, end) in SelectedLeaves().ToArray())
            {
                var result = Slice(block["spans"] as JsonArray, 0, start); var middle = Slice(block["spans"] as JsonArray, start, end);
                foreach (var span in middle.OfType<JsonObject>()) if (span.ContainsKey("text")) span["href"] = href;
                Add(result, middle); Add(result, Slice(block["spans"] as JsonArray, end, TextOf(block).Length)); block["spans"] = result;
            }
        }); BreakTyping();
    }
    public void RemoveLink()
    {
        (JsonObject Block, int Start, int End)[] selected;
        if (HasSelection) selected = SelectedLeaves().ToArray();
        else if (CurrentLink() is { } link) selected = [(link.Block, link.Start, link.End)];
        else return;
        Transaction(() =>
        {
            foreach (var (block, start, end) in selected)
            {
                var result = Slice(block["spans"] as JsonArray, 0, start); var middle = Slice(block["spans"] as JsonArray, start, end);
                foreach (var span in middle.OfType<JsonObject>()) if (span.ContainsKey("text")) span.Remove("href");
                Add(result, middle); Add(result, Slice(block["spans"] as JsonArray, end, TextOf(block).Length)); block["spans"] = result;
            }
            _typing.Remove("href");
        }); BreakTyping();
    }
    public static bool IsSafeLink(string href)
    {
        if (Encoding.UTF8.GetByteCount(href) > 8192 || href.Any(char.IsControl)) return false;
        href = href.Trim();
        if (href.StartsWith("note://", StringComparison.Ordinal)) return href[7..] is { Length: > 0 } id && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
        return Uri.TryCreate(href, UriKind.Absolute, out var uri) && (uri.Scheme is "http" or "https" && uri.Host.Length > 0 || uri.Scheme == "mailto" && uri.AbsolutePath.Length > 0);
    }
    public EditorMatch? Find(string query, bool previous = false)
    {
        if (_find != query) { _find = query; _findIndex = -1; RefreshFind(); }
        if (FindMatches.Count == 0) return null;
        if (_findIndex < 0)
        {
            var caret = Global(Selection.Head);
            var positions = FindMatches.Select(m => Global(new(m.BlockId, m.Start))).ToArray();
            _findIndex = previous ? Array.FindLastIndex(positions, x => x < caret) : Array.FindIndex(positions, x => x >= caret);
            if (_findIndex < 0) _findIndex = previous ? FindMatches.Count - 1 : 0;
        }
        else _findIndex = (_findIndex + (previous ? -1 : 1) + FindMatches.Count) % FindMatches.Count;
        var hit = FindMatches[_findIndex]; Select(new EditorPosition(hit.BlockId, hit.Start), new EditorPosition(hit.BlockId, hit.Start + hit.Length)); return hit;
    }
    private void RefreshFind()
    {
        FindError = null; FindTruncated = false; var matches = new List<EditorMatch>();
        if (Encoding.UTF8.GetByteCount(_find) > 4096) FindError = "Use a shorter search (up to 4 KiB).";
        else if (_find.Length > 0) foreach (var block in Leaves(_document))
        {
            var text = TextOf(block); var start = 0;
            while (start <= text.Length - _find.Length)
            {
                var hit = text.IndexOf(_find, start, StringComparison.OrdinalIgnoreCase); if (hit < 0) break;
                if (matches.Count == 100_000) { FindTruncated = true; break; }
                matches.Add(new(String(block, "id"), hit, _find.Length)); start = hit + _find.Length;
            }
            if (FindTruncated) break;
        }
        FindMatches = matches; if (_findIndex >= matches.Count) _findIndex = -1;
    }
}
