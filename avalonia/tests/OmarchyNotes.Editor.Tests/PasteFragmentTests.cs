using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia.Editor;
using Xunit;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Editor.Tests;

public sealed class PasteFragmentTests
{
    private static JsonObject Document(params JsonObject[] blocks) => new() { ["schema"] = 1, ["blocks"] = new JsonArray(blocks.Cast<JsonNode>().ToArray()) };
    private static JsonObject Heading(string text)
    { var p = Paragraph(text); p["type"] = "heading"; p["level"] = 2; p["sourceMetadata"] = "heading metadata"; return p; }
    private static JsonObject Table()
    {
        return new() { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = 1, ["columns"] = 2, ["tableMetadata"] = "keep",
            ["cells"] = new JsonArray(new JsonObject { ["row"] = 0, ["col"] = 0, ["colSpan"] = 2, ["cellMetadata"] = 7, ["blocks"] = new JsonArray(Paragraph("cell")) }) };
    }

    [Fact]
    public void EmptyTargetReceivesHeadingTableAndMediaWithoutAnInventedLeadingParagraph()
    {
        var media = Paragraph(); media["spans"] = new JsonArray(new JsonObject { ["image"] = new string('a', 64), ["alt"] = "image", ["spanMetadata"] = "keep" });
        var source = Document(Heading("Heading"), Table(), media); var sourceBefore = Clone(source);
        var targetDoc = Create(); targetDoc["targetRoot"] = "retained";
        var target = new RichEditorModel(targetDoc); var targetId = String(target.CurrentBlock, "id"); var before = target.Document;
        target.PasteFragment(source); var after = target.Document; var blocks = Blocks(after).OfType<JsonObject>().ToArray();
        Assert.Equal(new[] { "heading", "table", "paragraph" }, blocks.Select(b => String(b, "type")));
        Assert.Equal("Heading\ncell\n\ufffc", target.Text); Assert.Equal(targetId, String(blocks[0], "id"));
        Assert.Equal("heading metadata", String(blocks[0], "sourceMetadata")); Assert.Equal("retained", String(after, "targetRoot"));
        Assert.Equal(2, Number(blocks[1]["cells"]![0]!.AsObject(), "colSpan")); Assert.Equal(7, blocks[1]["cells"]![0]!["cellMetadata"]!.GetValue<int>());
        Assert.Equal("keep", String(blocks[2]["spans"]![0]!.AsObject(), "spanMetadata")); Assert.Equal(1, target.Selection.Head.Offset);
        var sourceIds = Leaves(source).Select(b => String(b, "id")).ToHashSet(); Assert.DoesNotContain(target.LeafBlocks, b => sourceIds.Contains(String(b, "id")));
        Assert.True(JsonNode.DeepEquals(sourceBefore, source)); target.Undo(); Assert.True(JsonNode.DeepEquals(before, target.Document)); target.Redo(); Assert.True(JsonNode.DeepEquals(after, target.Document));
    }

    [Fact]
    public void TableAtEmptyTargetHasOnlyTheRequiredTrailingEditableParagraph()
    {
        var target = new RichEditorModel(); target.PasteFragment(Document(Table())); var blocks = Blocks(target.Document).OfType<JsonObject>().ToArray();
        Assert.Equal(new[] { "table", "paragraph" }, blocks.Select(b => String(b, "type")));
        Assert.Equal("cell\n", target.Text); Assert.Equal(String(blocks[1], "id"), target.Selection.Head.BlockId); Assert.Equal(0, target.Selection.Head.Offset);
        target.Undo(); Assert.Equal("", target.Text); Assert.Single(target.LeafBlocks); target.Redo(); Assert.Equal("cell\n", target.Text);
    }

    [Fact]
    public void SelectionReplacementJoinsPrefixAndSuffixAndKeepsTheRustParagraphStyleRule()
    {
        var original = Paragraph("abcXYZdef"); original["type"] = "list"; original["list"] = "check"; original["indent"] = 1; original["checked"] = true; original["targetMetadata"] = "keep";
        original["spans"]![0]!["marks"] = new JsonArray("bold"); original["spans"]![0]!["spanMetadata"] = 42;
        var target = new RichEditorModel(Document(original)); var before = target.Document; var id = String(target.CurrentBlock, "id");
        var tail = Paragraph("two"); tail["sourceTail"] = "keep";
        target.Select(3, 6); target.PasteFragment(Document(Heading("one"), tail));
        var blocks = Blocks(target.Document).OfType<JsonObject>().ToArray(); Assert.Equal(2, blocks.Length);
        Assert.Equal("abcone\ntwodef", target.Text); Assert.Equal(id, String(blocks[0], "id")); Assert.Equal("list", String(blocks[0], "type"));
        Assert.True(Boolean(blocks[0], "checked")); Assert.Equal(1, Number(blocks[0], "indent")); Assert.Equal("keep", String(blocks[0], "targetMetadata"));
        Assert.False(blocks[0].ContainsKey("sourceMetadata")); Assert.Equal("keep", String(blocks[1], "sourceTail"));
        Assert.Equal(42, blocks[1]["spans"]!.AsArray()[^1]!["spanMetadata"]!.GetValue<int>());
        Assert.Equal(new EditorPosition(String(blocks[1], "id"), 3), target.Selection.Head);
        target.Undo(); Assert.True(JsonNode.DeepEquals(before, target.Document));
    }

    [Fact]
    public void QuotationPasteKeepsNonQuotePrefixAndSuffixOutsideTheQuotation()
    {
        var targetDoc = Create("leftRIGHT"); Blocks(targetDoc)[0]!["targetMetadata"] = "keep";
        var target = new RichEditorModel(targetDoc) { QuotesEnabled = true }; var before = target.Document;
        var quote = Paragraph("quoted"); quote["type"] = "quote"; quote["quoteMetadata"] = 7;
        var fragment = Document(quote); fragment["schema"] = 2;
        target.Select(4, 4); target.PasteFragment(fragment); var blocks = Blocks(target.Document).OfType<JsonObject>().ToArray();
        Assert.Equal(new[] { "paragraph", "quote", "paragraph" }, blocks.Select(b => String(b, "type")));
        Assert.Equal("left\nquoted\nRIGHT", target.Text); Assert.Equal(7, Number(blocks[1], "quoteMetadata"));
        Assert.Equal("keep", String(blocks[0], "targetMetadata")); Assert.Equal("keep", String(blocks[2], "targetMetadata"));
        Assert.Equal(new EditorPosition(String(blocks[1], "id"), 6), target.Selection.Head);
        target.Undo(); Assert.True(JsonNode.DeepEquals(before, target.Document));
    }

    [Fact]
    public void WholeTextSelectionRetainsTheOriginalFirstParagraphMetadataAndEmptyPasteIsANoop()
    {
        var doc = Create("one\ntwo"); Blocks(doc)[0]!["custom"] = "keep"; var target = new RichEditorModel(doc); var id = String(target.CurrentBlock, "id");
        target.SelectAll(); var selection = target.Selection; target.PasteFragment(Document());
        Assert.Equal(selection, target.Selection); Assert.False(target.CanUndo); Assert.Equal("one\ntwo", target.Text);
        target.PasteFragment(Create("replacement")); Assert.Equal("replacement", target.Text); Assert.Single(target.LeafBlocks);
        Assert.Equal(id, String(target.CurrentBlock, "id")); Assert.Equal("keep", String(target.CurrentBlock, "custom"));
        target.Undo(); Assert.True(JsonNode.DeepEquals(doc, target.Document));
    }
}
