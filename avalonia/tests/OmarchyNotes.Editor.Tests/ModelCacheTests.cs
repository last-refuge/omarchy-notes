using System.Text.Json;
using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia.Editor;
using Xunit;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Editor.Tests;

public sealed class ModelCacheTests
{
    private static void CheckOffsets(RichEditorModel model)
    {
        var leaves = Leaves(model.Document).ToArray(); var offset = 0;
        foreach (var block in leaves)
        {
            var id = String(block, "id"); var text = EditorDocument.Text(block);
            Assert.Equal(offset, model.Global(new(id, 0)));
            Assert.Equal(new EditorPosition(id, 0), model.Position(offset));
            Assert.Equal(offset + text.Length, model.Global(new(id, text.Length)));
            offset += text.Length + 1;
        }
        Assert.Equal(PlainText(model.Document), model.Text); Assert.Equal(model.Text.Length, model.TextLength);
    }

    [Fact]
    public void CachedOffsetsStayExactAcrossLeafChangesStructuralEditsAndMixedUndoRedo()
    {
        var model = new RichEditorModel(Create("first\né 👩‍👩‍👧‍👦\nlast")); var original = model.Document;
        model.Select(2, 2); model.InsertText("世界", 1000); CheckOffsets(model);
        model.Select(model.TextLength, model.TextLength); model.Enter(); model.InsertText("new", 2000); CheckOffsets(model);
        model.InsertTable(2, 2); model.InsertText("cell", 3000); CheckOffsets(model);
        var latest = model.Document;
        while (model.CanUndo) { model.Undo(); CheckOffsets(model); }
        Assert.True(JsonNode.DeepEquals(original, model.Document));
        while (model.CanRedo) { model.Redo(); CheckOffsets(model); }
        Assert.True(JsonNode.DeepEquals(latest, model.Document));
    }

    [Fact]
    public void LeafHistoryRetainsUnknownRootBlockAndRunDataThroughStructuralHistory()
    {
        var doc = Create("alpha beta\nsecond"); doc["unknownRoot"] = new JsonObject { ["version"] = 42 };
        var block = Blocks(doc)[0]!.AsObject(); block["unknownBlock"] = new JsonArray(1, "opaque");
        block["spans"] = new JsonArray(new JsonObject { ["text"] = "alpha beta", ["marks"] = new JsonArray("bold"), ["unknownRun"] = new JsonObject { ["x"] = "keep" } });
        var model = new RichEditorModel(doc); var before = model.Document; var id = String(model.CurrentBlock, "id");
        model.Select(5, 5); model.ApplyNativeText(id, "alpha beta", "alpha🙂 beta", 7);
        model.Enter(); var after = model.Document;
        model.Undo(); model.Undo(); Assert.True(JsonNode.DeepEquals(before, model.Document));
        model.Redo(); model.Redo(); Assert.True(JsonNode.DeepEquals(after, model.Document));
        Assert.Equal(42, model.Document["unknownRoot"]!["version"]!.GetValue<int>());
    }

    [Fact]
    public void ManyLeafEditsRetainRecentStepsWithoutChargingTheUnchangedDocumentPerStep()
    {
        var model = new RichEditorModel(Create(string.Join('\n', Enumerable.Range(0, 1000).Select(i => $"Paragraph {i:D4} " + new string('a', 100)))));
        var initialLength = model.TextLength;
        for (var i = 0; i < 120; i++) { var at = i % 2 == 0 ? 0 : model.TextLength; model.Select(at, at); model.InsertText("x", i * 1000); }
        Assert.Equal(100, model.History.UndoSteps); Assert.True(model.History.LimitReached);
        Assert.InRange(model.History.RetainedBytes, 1, 1024 * 1024);
        var latest = model.Text;
        for (var i = 0; i < 100; i++) model.Undo();
        Assert.Equal(initialLength + 20, model.TextLength); Assert.False(model.CanUndo); CheckOffsets(model);
        for (var i = 0; i < 100; i++) model.Redo(); Assert.Equal(latest, model.Text); CheckOffsets(model);
        Assert.True(model.History.RetainedBytes <= RichEditorModel.MaxHistoryBytes);
    }

    [Fact]
    public void ExactUtf8LimitIncludesUnchangedUnknownMetadataAndFailedEditKeepsCachesAndHistory()
    {
        var doc = Create("start"); doc["opaquePadding"] = "";
        var overhead = JsonSerializer.SerializeToUtf8Bytes(doc).Length;
        doc["opaquePadding"] = new string('p', MaxDocumentBytes - overhead - 2);
        var model = new RichEditorModel(doc); model.Select(5, 5);
        Assert.Throws<InvalidDataException>(() => model.InsertText("世", 1000));
        Assert.Equal("start", model.Text); Assert.Equal(5, model.TextLength); Assert.False(model.CanUndo);
        model.InsertText("x", 2000); Assert.Equal("startx", model.Text); model.Undo(); Assert.Equal("start", model.Text);
        Assert.Equal(MaxDocumentBytes - 2, JsonSerializer.SerializeToUtf8Bytes(model.Document).Length);
    }
}
