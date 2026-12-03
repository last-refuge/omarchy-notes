using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Media;
using global::Avalonia.Media.TextFormatting;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using System.Text.Json.Nodes;
using Xunit;

namespace OmarchyNotes.Editor.Tests;

public sealed class EditorPointerParityTests
{
    private static void Draw() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers) { window.KeyPressQwerty(key, modifiers); window.KeyReleaseQwerty(key, modifiers); }
    private static (Window Window, RichNoteEditor Editor) Open(string text, int width = 700)
    {
        var editor = new RichNoteEditor { Document = EditorDocument.Create(text), WritingFontFamily = new FontFamily("monospace") };
        var window = new Window { Width = width, Height = 600, Content = editor }; window.Show(); Draw(); return (window, editor);
    }
    private static Point At(TextPresenter presenter, int offset, Window window)
    {
        var layout = presenter.TextLayout; var line = layout.TextLines[layout.GetLineIndexFromCharacterIndex(offset, false)];
        return presenter.TranslatePoint(new Point(line.GetDistanceFromCharacterHit(new CharacterHit(offset)) + .2, line.Height / 2), window)!.Value;
    }

    [AvaloniaFact]
    public void ClickingTheActualEmptyLeafCenterFocusesNativeInput()
    {
        var (window, editor) = Open("");
        try
        {
            var box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>());
            var point = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Draw();
            Assert.True(box.IsFocused, $"Empty leaf center did not focus: bounds={box.Bounds}, point={point}");
            window.KeyTextInput("n"); Assert.Equal("n", editor.Model.Text);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void NativeShiftArrowsRetainForwardAndReverseSingleLeafSelections()
    {
        const string text = "abc é 👩‍👩‍👧‍👦";
        var (window, editor) = Open(text);
        try
        {
            editor.Model.Select(0, 0); editor.FocusWriting(); Draw();
            var box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>());
            Assert.True(box.IsFocused); Assert.Equal(0, box.CaretIndex);
            Press(window, PhysicalKey.Home, RawInputModifiers.Control); Draw();
            Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Shift); Draw();
            Assert.Equal(0, editor.Model.Selection.Anchor.Offset); Assert.Equal(1, editor.Model.Selection.Head.Offset);
            Assert.Equal("a", editor.SelectedText); Assert.Equal(0, Math.Min(box.SelectionStart, box.SelectionEnd)); Assert.Equal(1, Math.Max(box.SelectionStart, box.SelectionEnd));
            Assert.Equal(1, box.CaretIndex); Assert.True(box.IsFocused);
            Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift); Draw();
            Assert.False(editor.Model.HasSelection); Assert.Equal(0, editor.Model.Selection.Head.Offset); Assert.Equal(box.SelectionStart, box.SelectionEnd);
            Press(window, PhysicalKey.ArrowRight, RawInputModifiers.None); Draw();
            Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift); Draw();
            Assert.Equal(1, editor.Model.Selection.Anchor.Offset); Assert.Equal(0, editor.Model.Selection.Head.Offset);
            Assert.Equal("a", editor.SelectedText); Assert.Equal(0, Math.Min(box.SelectionStart, box.SelectionEnd)); Assert.Equal(1, Math.Max(box.SelectionStart, box.SelectionEnd));
            Assert.Equal(0, box.CaretIndex); Assert.Equal(text, editor.Model.Text); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void CtrlClickFollowsOnlyTheActuallyHitLinkText()
    {
        var document = EditorDocument.Create("linked plain");
        document["blocks"]![0]!["spans"] = new JsonArray(new JsonObject { ["text"] = "linked", ["href"] = "https://example.org/" }, new JsonObject { ["text"] = " plain" });
        var editor = new RichNoteEditor { Document = document }; var window = new Window { Width = 700, Height = 500, Content = editor }; window.Show(); editor.FocusWriting(); Draw();
        try
        {
            var followed = new List<string>(); editor.LinkActivated += followed.Add;
            var presenter = Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>());
            var before = editor.Model.Selection;
            var linked = At(presenter, 2, window); window.MouseDown(linked, MouseButton.Left, RawInputModifiers.Control); window.MouseUp(linked, MouseButton.Left, RawInputModifiers.Control); Draw();
            Assert.Equal(new[] { "https://example.org/" }, followed); Assert.Equal(before, editor.Model.Selection);
            var plain = At(presenter, 6, window); window.MouseDown(plain, MouseButton.Left, RawInputModifiers.Control); window.MouseUp(plain, MouseButton.Left, RawInputModifiers.Control); Draw();
            Assert.Single(followed); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void ShiftClickAcrossParagraphsRetainsTheGlobalAnchor()
    {
        var (window, editor) = Open("first paragraph\nsecond paragraph");
        try
        {
            editor.Model.Select(2, 2); editor.FocusWriting(); Draw(); var anchor = editor.Model.Selection.Anchor;
            var presenter = window.GetVisualDescendants().OfType<TextPresenter>().Last(); var point = At(presenter, 5, window);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.Shift); window.MouseUp(point, MouseButton.Left, RawInputModifiers.Shift); Draw();
            Assert.Equal(anchor, editor.Model.Selection.Anchor); Assert.Equal(5, editor.Model.Selection.Head.Offset);
            Assert.Equal("rst paragraph\nsecon", editor.SelectedText); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void ShiftHomeAndVerticalMotionInsideAWrappedHeadPreserveTheOriginalParagraphAnchor()
    {
        var body = string.Join(' ', Enumerable.Range(0, 60).Select(i => $"word{i:D2}")); var (window, editor) = Open("anchor\n" + body, 350);
        try
        {
            var anchor = editor.Model.Position(2); var head = new EditorPosition(editor.Model.LeafBlocks[1]["id"]!.GetValue<string>(), 95);
            editor.Model.Select(anchor, head); editor.FocusWriting(); Draw();
            var presenter = window.GetVisualDescendants().OfType<TextPresenter>().Last(); var layout = presenter.TextLayout;
            var index = layout.GetLineIndexFromCharacterIndex(head.Offset, false); Assert.True(index > 0);
            var line = layout.TextLines[index]; var previous = layout.TextLines[index - 1];
            var x = line.GetDistanceFromCharacterHit(new CharacterHit(head.Offset)); var hit = previous.GetCharacterHitFromDistance(x);
            var expected = hit.FirstCharacterIndex + hit.TrailingLength;
            Press(window, PhysicalKey.Home, RawInputModifiers.Shift); Assert.Equal(anchor, editor.Model.Selection.Anchor); Assert.Equal(line.FirstTextSourceIndex, editor.Model.Selection.Head.Offset);
            editor.Model.Select(anchor, head); editor.FocusWriting(); Draw();
            Press(window, PhysicalKey.ArrowUp, RawInputModifiers.Shift); Assert.Equal(anchor, editor.Model.Selection.Anchor); Assert.Equal(expected, editor.Model.Selection.Head.Offset);
            Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
}
