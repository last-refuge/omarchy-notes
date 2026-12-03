using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia.Editor;
using Xunit;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Editor.Tests;

public sealed class CopyFragmentTests
{
    private static JsonObject Fixture()
    {
        var heading = Paragraph("alpha"); heading["type"] = "heading"; heading["level"] = 2; heading["blockMetadata"] = 42;
        heading["spans"]![0]!["marks"] = new JsonArray("bold"); heading["spans"]![0]!["href"] = "https://example.com"; heading["spans"]![0]!["runMetadata"] = "keep";
        var table = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = 1, ["columns"] = 4, ["tableMetadata"] = "keep",
            ["cells"] = new JsonArray(
                new JsonObject { ["row"] = 0, ["col"] = 0, ["colSpan"] = 2, ["cellMetadata"] = 7, ["blocks"] = new JsonArray(heading, Paragraph("beta")) },
                new JsonObject { ["row"] = 0, ["col"] = 2, ["blocks"] = new JsonArray(Paragraph("gamma")) },
                new JsonObject { ["row"] = 0, ["col"] = 3, ["cellMetadata"] = "unselected retained", ["blocks"] = new JsonArray(Paragraph("untouched")) }) };
        return new() { ["schema"] = 1, ["rootMetadata"] = "keep", ["blocks"] = new JsonArray(Paragraph("before"), table, Paragraph("after")) };
    }

    [Fact]
    public void SelectionWithinOneCellCopiesItsParagraphsNotTheContainingTable()
    {
        var model = new RichEditorModel(Fixture()); var before = model.Document;
        var alpha = model.LeafBlocks.Single(b => EditorDocument.Text(b) == "alpha"); var beta = model.LeafBlocks.Single(b => EditorDocument.Text(b) == "beta");
        model.Select(new EditorPosition(String(alpha, "id"), 1), new EditorPosition(String(beta, "id"), 2)); var selection = model.Selection;
        var fragment = model.CopyFragment(); var blocks = Blocks(fragment).OfType<JsonObject>().ToArray();
        Assert.Equal(new[] { "heading", "paragraph" }, blocks.Select(b => String(b, "type"))); Assert.Equal("lpha\nbe", PlainText(fragment));
        Assert.Equal(model.SelectedText, PlainText(fragment)); Assert.Equal(42, Number(blocks[0], "blockMetadata"));
        Assert.True(HasMark(blocks[0]["spans"]![0]!.AsObject(), "bold")); Assert.Equal("keep", String(blocks[0]["spans"]![0]!.AsObject(), "runMetadata"));
        Assert.Equal("https://example.com", String(blocks[0]["spans"]![0]!.AsObject(), "href")); Assert.Equal("keep", String(fragment, "rootMetadata"));
        Assert.Equal(selection, model.Selection); Assert.True(JsonNode.DeepEquals(before, model.Document)); Assert.False(model.CanUndo);
        var target = new RichEditorModel(); target.PasteFragment(fragment); Assert.Equal("lpha\nbe", target.Text); Assert.Equal("heading", String(target.LeafBlocks[0], "type"));
    }

    [Fact]
    public void MultiCellSelectionRetainsMergedTableAndUnknownCellMetadata()
    {
        var model = new RichEditorModel(Fixture());
        var alpha = model.LeafBlocks.Single(b => EditorDocument.Text(b) == "alpha"); var gamma = model.LeafBlocks.Single(b => EditorDocument.Text(b) == "gamma");
        model.Select(new EditorPosition(String(alpha, "id"), 1), new EditorPosition(String(gamma, "id"), 2)); var fragment = model.CopyFragment();
        var table = Assert.Single(Blocks(fragment).OfType<JsonObject>()); Assert.Equal("table", String(table, "type")); Assert.Equal("keep", String(table, "tableMetadata"));
        var cells = table["cells"]!.AsArray(); Assert.Equal(3, cells.Count); Assert.Equal(2, Number(cells[0]!.AsObject(), "colSpan")); Assert.Equal(7, Number(cells[0]!.AsObject(), "cellMetadata"));
        Assert.Equal("lpha\nbeta", string.Join('\n', EditorDocument.LeafBlocks(cells[0]!["blocks"]!.AsArray()).Select(EditorDocument.Text)));
        Assert.Equal("ga", EditorDocument.Text(cells[1]!["blocks"]![0]!.AsObject()));
        Assert.Equal("unselected retained", String(cells[2]!.AsObject(), "cellMetadata")); Assert.Equal("", EditorDocument.Text(cells[2]!["blocks"]![0]!.AsObject()));
        Assert.Equal("keep", String(cells[0]!["blocks"]![0]!["spans"]![0]!.AsObject(), "runMetadata")); Validate(fragment);
        model.SelectAll(); Assert.True(JsonNode.DeepEquals(model.Document, model.CopyFragment()));
    }

    [Fact]
    public void CopiedParagraphSeparatorRemainsMeaningfulAndEmptySelectionHasNoBlocks()
    {
        var model = new RichEditorModel(Create("abc\ndef"));
        var empty = model.CopyFragment(); Assert.Empty(Blocks(empty)); Assert.False(model.CanUndo);
        model.Select(3, 5); var fragment = model.CopyFragment();
        Assert.Equal(2, Blocks(fragment).Count); Assert.Equal("\nd", PlainText(fragment)); Assert.Equal(model.SelectedText, PlainText(fragment));
        var target = new RichEditorModel(); target.PasteFragment(fragment); Assert.Equal("\nd", target.Text); Assert.Equal(2, target.LeafBlocks.Count);
    }

    [Fact]
    public void FragmentSchemaDependsOnSelectedQuotesRatherThanUnselectedLibraryContent()
    {
        var doc = Create("plain\nquotation"); doc["schema"] = 2; Blocks(doc)[1]!["type"] = "quote";
        var source = new RichEditorModel(doc) { QuotesEnabled = true }; source.Select(0, 5);
        var plain = source.CopyFragment(); Assert.Equal(1, Number(plain, "schema"));
        var target = new RichEditorModel(); target.PasteFragment(plain); Assert.Equal("plain", target.Text);
        source.Select(6, source.TextLength); var quoted = source.CopyFragment(); Assert.Equal(2, Number(quoted, "schema"));
        Assert.Throws<InvalidOperationException>(() => target.PasteFragment(quoted)); Assert.Equal("plain", target.Text);
    }
}
