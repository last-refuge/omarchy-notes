using System.Text.Json.Nodes;
using global::Avalonia.Automation;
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

public sealed class EditorMotionParityTests
{
    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    { window.KeyPressQwerty(key, modifiers); window.KeyReleaseQwerty(key, modifiers); }
    private static void Draw() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    private static JsonObject TableDocument()
    {
        JsonObject Cell(int row, int col, params string[] text) => new() { ["row"] = row, ["col"] = col, ["blocks"] = new JsonArray(text.Select(t => (JsonNode)Paragraph(t)).ToArray()) };
        var merged = Cell(0, 0, "A", "second"); merged["colSpan"] = 2; merged["futureCell"] = "keep";
        return new() { ["schema"] = 1, ["blocks"] = new JsonArray(Paragraph("before"), new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["type"] = "table", ["rows"] = 2, ["columns"] = 3, ["futureTable"] = 42,
            ["cells"] = new JsonArray(merged, Cell(0, 2, "B"), Cell(1, 0, "C"), Cell(1, 1, "D"), Cell(1, 2, "E")),
        }, Paragraph("after")) };
    }
    private static EditorPosition At(RichEditorModel model, string text, int offset = 0) => new(String(model.LeafBlocks.Single(b => EditorDocument.Text(b) == text), "id"), offset);

    [Fact]
    public void DocumentWordMotionKeepsRustUnicodeSegmentBoundariesAcrossParagraphs()
    {
        var model = new RichEditorModel(Create("one  é, 👩‍👩‍👧‍👦\n日本語"));
        foreach (var expected in new[] { 3, 5, 7, 8, 9, 20, 21, 22, 23, 24 }) { model.MoveHorizontal(true, word: true); Assert.Equal(expected, model.Global(model.Selection.Head)); }
        foreach (var expected in new[] { 23, 22, 21, 20, 9, 8, 7, 5, 3, 0 }) { model.MoveHorizontal(false, word: true); Assert.Equal(expected, model.Global(model.Selection.Head)); }
        model.Select(1, 22); model.MoveHorizontal(false, word: true); Assert.Equal(1, model.Global(model.Selection.Head)); Assert.False(model.HasSelection);
        Assert.False(model.CanUndo);
    }

    [AvaloniaFact]
    public void CtrlArrowsCrossParagraphBoundariesAndExtendTheDocumentSelection()
    {
        var editor = new RichNoteEditor { Document = Create("one\ntwo") }; var window = new Window { Width = 700, Height = 500, Content = editor }; window.Show(); editor.FocusWriting(); Draw();
        try
        {
            foreach (var expected in new[] { 3, 4, 7 }) { Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Control); Assert.Equal(expected, editor.Model.Global(editor.Model.Selection.Head)); }
            foreach (var expected in new[] { 4, 3, 0 }) { Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Control); Assert.Equal(expected, editor.Model.Global(editor.Model.Selection.Head)); }
            Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Control | RawInputModifiers.Shift);
            Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(0, editor.Model.Global(editor.Model.Selection.Anchor)); Assert.Equal(4, editor.Model.Global(editor.Model.Selection.Head)); Assert.Equal("one\n", editor.SelectedText);
            Assert.Equal("one\ntwo", editor.Model.Text); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [Fact]
    public void TabSelectsWholeMergedCellsAndAppendsOneUndoablePhysicalRow()
    {
        var model = new RichEditorModel(TableDocument()); model.Select(At(model, "A"), At(model, "A"));
        var initial = model.Selection; Assert.True(model.MoveCell(true)); Assert.Equal(initial, model.Selection); Assert.False(model.CanUndo);
        model.MoveCell(); Assert.Equal("B", model.SelectedText);
        model.MoveCell(true); Assert.Equal("A\nsecond", model.SelectedText); Assert.Equal(2, model.TableContext!.ColumnSpan);
        foreach (var expected in new[] { "B", "C", "D", "E" }) { model.MoveCell(); Assert.Equal(expected, model.SelectedText); }
        var before = model.Document; var selection = model.Selection; model.MoveCell();
        Assert.Equal(3, model.TableContext!.Rows); Assert.Equal(2, model.TableContext.Row); Assert.Equal(0, model.TableContext.Column); Assert.Equal("", model.SelectedText);
        model.Undo(); Assert.True(JsonNode.DeepEquals(before, model.Document)); Assert.Equal(selection, model.Selection); model.Redo(); Assert.Equal(3, model.TableContext!.Rows);
        var table = Blocks(model.Document).OfType<JsonObject>().Single(b => String(b, "type") == "table"); Assert.Equal(42, Number(table, "futureTable")); Assert.Equal("keep", String(table["cells"]![0]!.AsObject(), "futureCell"));
    }

    [AvaloniaFact]
    public void AmbiguousCrossCellSelectionRejectsTabAndTableMutationWithoutLosingTheSelection()
    {
        var editor = new RichNoteEditor { Document = TableDocument() }; var window = new Window { Width = 700, Height = 500, Content = editor }; window.Show();
        try
        {
            editor.Model.Select(At(editor.Model, "A"), At(editor.Model, "B", 1)); editor.FocusWriting(); Draw();
            var before = editor.Document; var selection = editor.Model.Selection;
            Assert.True(editor.Model.InTable); Assert.Null(editor.TableContext);
            Assert.Throws<InvalidOperationException>(() => editor.Model.TableAction("row-delete"));
            Press(window, PhysicalKey.Tab); Assert.Contains("within one cell", editor.Error);
            Assert.Equal(selection, editor.Model.Selection); Assert.True(JsonNode.DeepEquals(before, editor.Document)); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [Fact]
    public void RemovingTableReusesTheFollowingParagraphAndDeletingAxisSelectsTheNearestCell()
    {
        // Frozen Rust tables.rs314–327 reuses the next existing non-table block;
        // lines357–379 choose the nearest surviving logical cell after deletion.
        var model = new RichEditorModel(TableDocument()); var before = model.Document;
        var afterId = At(model, "after").BlockId; model.Select(At(model, "E"), At(model, "E")); model.TableAction("remove");
        Assert.Equal("before\nafter", model.Text); Assert.Equal(2, Blocks(model.Document).Count); Assert.Equal(afterId, model.Selection.Head.BlockId);
        model.Undo(); Assert.True(JsonNode.DeepEquals(before, model.Document));
        model.Select(At(model, "D"), At(model, "D")); model.TableAction("column-delete");
        Assert.Equal("E", EditorDocument.Text(model.CurrentBlock)); Assert.Equal(1, model.TableContext!.Row); Assert.Equal(1, model.TableContext.Column);
        model.Undo(); model.Select(At(model, "E"), At(model, "E")); model.TableAction("row-delete");
        Assert.Equal("B", EditorDocument.Text(model.CurrentBlock)); Assert.Equal(0, model.TableContext!.Row); Assert.Equal(2, model.TableContext.Column);
    }
}
