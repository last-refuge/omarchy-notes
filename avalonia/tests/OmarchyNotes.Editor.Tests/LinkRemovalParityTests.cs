using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia.Editor;
using Xunit;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Editor.Tests;

public sealed class LinkRemovalParityTests
{
    [Fact]
    public void RemovingSelectedOrCollapsedLinksPreservesAdjacentTargetsRunMetadataAndOneStepUndo()
    {
        var document = Create("ABCDEF tail");
        document["blocks"]![0]!["spans"] = new JsonArray(
            new JsonObject { ["text"] = "AB", ["href"] = "https://example.org/a", ["marks"] = new JsonArray("bold"), ["future"] = new JsonObject { ["keep"] = 1 } },
            new JsonObject { ["text"] = "C", ["href"] = "https://example.org/a", ["marks"] = new JsonArray("italic") },
            new JsonObject { ["text"] = "DEF", ["href"] = "https://example.org/b", ["futureNeighbor"] = true }, new JsonObject { ["text"] = " tail" });
        var model = new RichEditorModel(document); model.Select(0, 3); var selected = model.Selection; model.RemoveLink();
        Assert.Equal(selected, model.Selection); Assert.Equal("ABCDEF tail", model.Text); Assert.Equal(1, model.History.UndoSteps);
        var spans = model.CurrentBlock["spans"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.All(spans.Where(s => String(s, "text") is "AB" or "C"), s => Assert.Null(s["href"]));
        Assert.Equal("https://example.org/b", String(spans.Single(s => String(s, "text") == "DEF"), "href"));
        Assert.True(spans.Single(s => String(s, "text") == "DEF")["futureNeighbor"]!.GetValue<bool>()); Assert.Equal(1, spans[0]["future"]!["keep"]!.GetValue<int>());
        model.Undo(); Assert.True(JsonNode.DeepEquals(document, model.Document)); Assert.Equal(selected, model.Selection); Assert.False(model.CanUndo);
        model.Select(1, 2); model.RemoveLink(); spans = model.CurrentBlock["spans"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.Equal("https://example.org/a", String(spans.Single(s => String(s, "text") == "A"), "href"));
        var middle = spans.Single(s => String(s, "text") == "B"); Assert.Null(middle["href"]); Assert.True(HasMark(middle, "bold")); Assert.Equal(1, middle["future"]!["keep"]!.GetValue<int>());
        Assert.Equal("https://example.org/a", String(spans.Single(s => String(s, "text") == "C"), "href")); model.Undo();
        model.Select(1, 1); Assert.Equal("https://example.org/a", model.SelectedLink); model.RemoveLink();
        Assert.All(model.CurrentBlock["spans"]!.AsArray().OfType<JsonObject>().Where(s => String(s, "text") is "AB" or "C"), s => Assert.Null(s["href"])); model.Undo();
        model.Select(3, 3); Assert.Equal("https://example.org/b", model.SelectedLink); model.RemoveLink();
        Assert.Equal("https://example.org/a", String(model.CurrentBlock["spans"]![0]!.AsObject(), "href")); Assert.Null(model.CurrentBlock["spans"]!.AsArray().OfType<JsonObject>().Single(s => String(s, "text") == "DEF")["href"]); model.Undo();
        model.Select(6, 6); Assert.Equal("https://example.org/b", model.SelectedLink); model.RemoveLink();
        Assert.Null(model.CurrentBlock["spans"]!.AsArray().OfType<JsonObject>().Single(s => String(s, "text") == "DEF")["href"]); model.Undo(); Assert.True(JsonNode.DeepEquals(document, model.Document));
        model.Select(0, 4); Assert.Null(model.SelectedLink); // A selection crossing two different targets is not one current link.
    }
}
