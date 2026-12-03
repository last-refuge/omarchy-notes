using System.Text.Json.Nodes;
using global::Avalonia.Controls;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using Xunit;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Editor.Tests;

public sealed class EditorNestedTableParityTests
{
    private static JsonObject FindTable(JsonObject document, string id)
    {
        JsonObject? Visit(JsonArray blocks)
        {
            foreach (var block in blocks.OfType<JsonObject>())
            {
                if (String(block, "id") == id) return block;
                foreach (var cell in (block["cells"] as JsonArray ?? []).OfType<JsonObject>())
                    if (Visit(cell["blocks"]!.AsArray()) is { } found) return found;
            }
            return null;
        }
        return Visit(Blocks(document)) ?? throw new InvalidOperationException("Missing table.");
    }
    private static void Draw() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

    [Fact]
    public void NestedInsertionRetainsCellMetadataAndOnlyMutatesTheInnermostTable()
    {
        // Frozen Rust tables.rs278 and table_tests.rs247 insert after the current
        // paragraph in its own cell, then route tools to the innermost table.
        var model = new RichEditorModel(Create("outer")); model.InsertTable(); var outerId = model.TableContext!.TableId;
        model.CurrentBlock["futureParagraph"] = new JsonObject { ["keep"] = true };
        var originalId = model.Selection.Head.BlockId; model.InsertText("cell"); model.BreakTyping();
        var before = model.Document; model.InsertTable(); var innerId = model.TableContext!.TableId;
        Assert.NotEqual(outerId, innerId); var outer = FindTable(model.Document, outerId);
        var cellBlocks = outer["cells"]![0]!["blocks"]!.AsArray();
        Assert.Equal(originalId, String(cellBlocks[0]!.AsObject(), "id"));
        Assert.True(cellBlocks[0]!["futureParagraph"]!["keep"]!.GetValue<bool>());
        Assert.Equal(innerId, String(cellBlocks[1]!.AsObject(), "id")); Assert.Equal("paragraph", String(cellBlocks[2]!.AsObject(), "type"));
        var inserted = model.Document; model.TableAction("column-after"); Assert.Equal(3, model.TableContext!.Columns);
        Assert.Equal(2, Number(FindTable(model.Document, outerId), "columns")); model.Undo(); Assert.True(JsonNode.DeepEquals(inserted, model.Document));
        model.LeaveTable(innerId); Assert.Equal(outerId, model.TableContext!.TableId); Assert.Equal("", Text(model.CurrentBlock));
        model.Undo(); Assert.True(JsonNode.DeepEquals(before, model.Document));
    }

    [Fact]
    public void FiveTableLevelsAreSupportedAndDeeperInsertionRollsBackDocumentSelectionAndHistory()
    {
        var model = new RichEditorModel(Create("retain"));
        for (var depth = 0; depth < 5; depth++) { model.InsertTable(1, 1); Validate(model.Document); }
        var before = model.Document; var selection = model.Selection; var history = model.History;
        Assert.Throws<InvalidDataException>(() => model.InsertTable(1, 1));
        Assert.True(JsonNode.DeepEquals(before, model.Document)); Assert.Equal(selection, model.Selection); Assert.Equal(history, model.History);
        model.Undo(); Validate(model.Document); model.Redo(); Assert.True(JsonNode.DeepEquals(before, model.Document));
    }

    [AvaloniaFact]
    public void VerticalMotionKeepsTheVisualColumnAcrossTableRows()
    {
        var model = new RichEditorModel(Create("before")); model.InsertTable(); var document = model.Document; var table = FindTable(document, model.TableContext!.TableId);
        var cells = table["cells"]!.AsArray();
        for (var index = 0; index < 4; index++) cells[index]!["blocks"]![0]!["spans"] = new JsonArray(new JsonObject { ["text"] = new[] { "top left", "top right", "bottom left", "bottom right" }[index] });
        var editor = new RichNoteEditor { Document = document }; var window = new Window { Width = 800, Height = 600, Content = editor }; window.Show();
        try
        {
            var topLeft = new EditorPosition(String(cells[0]!["blocks"]![0]!.AsObject(), "id"), 2);
            var bottomLeft = String(cells[2]!["blocks"]![0]!.AsObject(), "id");
            editor.Model.Select(topLeft, topLeft); editor.FocusWriting(); Draw();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Shift); window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            Assert.Equal(topLeft, editor.Model.Selection.Anchor); Assert.Equal(bottomLeft, editor.Model.Selection.Head.BlockId);
            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Shift); window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Shift);
            Assert.Equal(topLeft, editor.Model.Selection.Anchor); Assert.Equal(topLeft, editor.Model.Selection.Head); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void NestedNativeCellsUseInnerTabContextAndRejectAnUnrelatedOuterCellSelection()
    {
        var editor = new RichNoteEditor { Document = Create("before") }; editor.Model.InsertTable(); var outerId = editor.TableContext!.TableId;
        editor.Model.InsertTable(); var innerId = editor.TableContext!.TableId; editor.Model.InsertText("inner first");
        var window = new Window { Width = 800, Height = 600, Content = editor }; window.Show(); editor.FocusWriting(); Draw();
        try
        {
            Assert.True(window.GetVisualDescendants().OfType<TextBox>().Count() >= 8);
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.Equal(innerId, editor.TableContext!.TableId); Assert.Equal(1, editor.TableContext.Column); Assert.Equal(2, Number(FindTable(editor.Document, outerId), "columns"));
            var outer = FindTable(editor.Document, outerId); var other = outer["cells"]![1]!["blocks"]![0]!.AsObject();
            editor.Model.Select(editor.Model.Selection.Anchor, new EditorPosition(String(other, "id"), 0)); editor.FocusWriting(); Draw();
            var before = editor.Document; var selection = editor.Model.Selection; Assert.Null(editor.TableContext);
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.Contains("within one cell", editor.Error); Assert.Equal(selection, editor.Model.Selection); Assert.True(JsonNode.DeepEquals(before, editor.Document));
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
}
