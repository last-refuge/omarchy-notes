using System.Text.Json;
using System.Text.Json.Nodes;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Avalonia.Editor;

public sealed partial class RichEditorModel
{
    private JsonObject[] _leaves = [];
    private string[] _leafTexts = [];
    private int[] _leafStarts = [], _leafJsonLengths = [];
    private readonly Dictionary<string, int> _leafOrdinals = new(StringComparer.Ordinal);
    private string? _plainText;
    private long _documentBytes;
    private bool _inFullTransaction;

    private void Reindex(long? validatedBytes = null)
    {
        _leafIndex.Clear(); _leafOrdinals.Clear();
        _leaves = Leaves(_document).ToArray();
        _leafTexts = new string[_leaves.Length]; _leafStarts = new int[_leaves.Length]; _leafJsonLengths = new int[_leaves.Length];
        var offset = 0;
        for (var i = 0; i < _leaves.Length; i++)
        {
            var block = _leaves[i]; var id = String(block, "id");
            _leafIndex.Add(id, block); _leafOrdinals.Add(id, i);
            _leafStarts[i] = offset; _leafTexts[i] = EditorDocument.Text(block); offset += _leafTexts[i].Length + 1;
            _leafJsonLengths[i] = JsonSerializer.SerializeToUtf8Bytes(block).Length;
        }
        _plainText = null;
        _documentBytes = validatedBytes ?? JsonSerializer.SerializeToUtf8Bytes(_document).Length;
    }

    private void ReplaceIndexedLeaf(string id, JsonObject replacement, int serializedLength)
    {
        var index = _leafOrdinals[id]; var old = _leaves[index];
        var container = old.Parent as JsonArray ?? throw new InvalidOperationException("An edited paragraph lost its container.");
        container[container.IndexOf(old)] = replacement;
        _documentBytes += serializedLength - _leafJsonLengths[index]; _leafJsonLengths[index] = serializedLength;
        var text = EditorDocument.Text(replacement); var difference = text.Length - _leafTexts[index].Length;
        _leaves[index] = replacement; _leafIndex[id] = replacement; _leafTexts[index] = text;
        if (difference != 0) for (var i = index + 1; i < _leafStarts.Length; i++) _leafStarts[i] += difference;
        _plainText = null;
    }

    /// <summary>
    /// Normal committed TextBox input changes one leaf. Retain its lossless JSON
    /// bytes instead of serializing the entire document for every keystroke.
    /// Structural/cross-leaf edits retain the full transaction/validation path.
    /// </summary>
    private bool TryReplaceLeaf(string text, bool coalesce, EditorSelection? undoSelection = null)
    {
        if (_inFullTransaction || Selection.Anchor.BlockId != Selection.Head.BlockId || text.Contains('\n') || text.Contains('\r')) return false;
        var id = Selection.Head.BlockId; var block = Block(id); var index = _leafOrdinals[id];
        var before = Snapshot(id); if (undoSelection is { } original) before = before with { Selection = original };
        var a = Math.Min(Selection.Anchor.Offset, Selection.Head.Offset); var b = Math.Max(Selection.Anchor.Offset, Selection.Head.Offset);
        var replacement = Clone(block); var spans = Slice(block["spans"] as JsonArray, 0, a);
        if (text.Length > 0) spans.Add(WithText(_typing, text));
        Add(spans, Slice(block["spans"] as JsonArray, b, EditorDocument.Text(block).Length)); replacement["spans"] = spans;
        NormalizeLeaf(replacement); ValidateLeafSpans(replacement);
        var after = JsonSerializer.SerializeToUtf8Bytes(replacement);
        // The cached full size includes root/table/unknown metadata. Replacing
        // this exact JSON object changes only its serialized byte contribution.
        if (_documentBytes + after.Length - _leafJsonLengths[index] > MaxDocumentBytes) throw new InvalidDataException("This document exceeds the 32 MiB editing limit.");
        ReplaceIndexedLeaf(id, replacement, after.Length);
        Caret(new(id, a + text.Length));
        if (before.Body.AsSpan().SequenceEqual(after)) return true;
        Clear(_redo);
        if (!coalesce || _undo.Count == 0 || _undo[^1].BlockId != id) Push(_undo, before);
        Revision++; RefreshFind(); SelectionChanged?.Invoke(this, EventArgs.Empty); Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
