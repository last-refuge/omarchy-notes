using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Input.Platform;
using global::Avalonia.Media;
using global::Avalonia.Media.TextFormatting;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using Xunit;
using Doc = OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Editor.Tests;

public sealed class EditorGeometryTests
{
    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    { window.KeyPressQwerty(key, modifiers); window.KeyReleaseQwerty(key, modifiers); }
    private static (Window Window, RichNoteEditor Editor) Open(string text, int width = 700)
    {
        var editor = new RichNoteEditor { Document = Doc.Create(text), WritingFontFamily = new FontFamily("monospace") };
        var window = new Window { Width = width, Height = 600, Content = editor }; window.Show(); editor.FocusWriting();
        Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); return (window, editor);
    }
    [AvaloniaFact]
    public void NativeMotionAndDeletionKeepCombiningAndZwjClustersIntactInMixedBidiText()
    {
        const string text = "é👩‍👩‍👧‍👦 العربية abc עברית 中文";
        var (window, editor) = Open(text); try
        {
            var boundaries = StringInfo.ParseCombiningCharacters(text);
            Press(window, PhysicalKey.ArrowRight); Assert.Equal(boundaries[1], editor.Model.Selection.Head.Offset);
            Press(window, PhysicalKey.ArrowRight); Assert.Equal(boundaries[2], editor.Model.Selection.Head.Offset);
            Press(window, PhysicalKey.Backspace); Assert.Equal("é العربية abc עברית 中文", editor.Model.Text); editor.Undo(); Assert.Equal(text, editor.Model.Text);
            var presenter = Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>());
            Assert.NotEmpty(presenter.TextLayout.TextLines); Assert.DoesNotContain('\ufffd', editor.Model.Text);
            if (Environment.GetEnvironmentVariable("NOTES_EDITOR_SCREENSHOT_DIR") is { } output)
            { Directory.CreateDirectory(output); window.CaptureRenderedFrame()?.Save(Path.Combine(output, "avalonia-editor-bidi-combining-zwj.png"), global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
    [AvaloniaFact]
    public void HomeAndEndUseTheActualWrappedVisualLine()
    {
        var text = string.Join(" ", Enumerable.Range(0, 45).Select(i => $"word{i:D2}")); var (window, editor) = Open(text, 330);
        try
        {
            editor.Model.Select(95, 95); editor.FocusWriting(); var presenter = Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>());
            var layout = presenter.TextLayout; Assert.True(layout.TextLines.Count > 2);
            var line = layout.TextLines[layout.GetLineIndexFromCharacterIndex(95, false)]; var start = line.FirstTextSourceIndex; var end = start + line.Length - line.NewLineLength;
            Press(window, PhysicalKey.Home); Assert.Equal(start, editor.Model.Selection.Head.Offset);
            editor.Model.Select(95, 95); editor.FocusWriting(); Press(window, PhysicalKey.End); Assert.Equal(end, editor.Model.Selection.Head.Offset);
            Assert.Equal(text, editor.Model.Text); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
    [AvaloniaFact]
    public void ShiftMotionContinuesAcrossParagraphsWithoutCollapsingTheDocumentSelection()
    {
        var (window, editor) = Open("alpha\nsecond"); try
        {
            Press(window, PhysicalKey.A, RawInputModifiers.Control);
            Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Assert.Equal(0, editor.Model.Global(editor.Model.Selection.Anchor)); Assert.Equal(editor.Model.Text.Length - 1, editor.Model.Global(editor.Model.Selection.Head));
            Press(window, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
            var focused = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), b => b.IsFocused);
            Assert.Equal(0, editor.Model.Selection.Head.Offset); Assert.Equal(0, focused.CaretIndex); Assert.Equal("alpha\nsecond", editor.Model.Text);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
    [AvaloniaFact]
    public void PointerDragAcrossParagraphsMatchesLayoutHitTestingAndDoesNotEditTheDocument()
    {
        var (window, editor) = Open("alpha beta\nsecond row"); try
        {
            var presenters = window.GetVisualDescendants().OfType<TextPresenter>().ToArray(); Assert.Equal(2, presenters.Length);
            Point At(TextPresenter presenter, int offset)
            { var line = presenter.TextLayout.TextLines[0]; return presenter.TranslatePoint(new Point(line.GetDistanceFromCharacterHit(new CharacterHit(offset)) + .25, line.Height / 2), window)!.Value; }
            var a = At(presenters[0], 2); var b = At(presenters[1], 3);
            window.MouseDown(a, MouseButton.Left); window.MouseMove(b, RawInputModifiers.LeftMouseButton); window.MouseUp(b, MouseButton.Left);
            Assert.Equal("pha beta\nsec", editor.SelectedText); Assert.Equal("alpha beta\nsecond row", editor.Model.Text); Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
    [AvaloniaFact]
    public void LongDocumentRealizesABoundedViewportAndRecycledParagraphsUseTheCurrentDraft()
    {
        var (window, editor) = Open(string.Join('\n', Enumerable.Range(0, 2000).Select(i => $"Paragraph {i:D4} with retained formatting")));
        try
        {
            Assert.InRange(window.GetVisualDescendants().OfType<TextBox>().Count(), 1, 100);
            editor.Model.Select(editor.Model.Text.Length, editor.Model.Text.Length); editor.FocusWriting();
            window.KeyTextInput("!"); Assert.EndsWith("Paragraph 1999 with retained formatting!", editor.Model.Text);
            editor.Model.Select(0, 0); editor.FocusWriting(); Press(window, PhysicalKey.ArrowRight);
            editor.Model.Select(editor.Model.Text.Length, editor.Model.Text.Length); editor.FocusWriting();
            Assert.InRange(window.GetVisualDescendants().OfType<TextBox>().Count(), 1, 100);
            var focused = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), b => b.IsFocused);
            Assert.Equal("Paragraph 1999 with retained formatting!", focused.Text); Assert.Equal(focused.Text!.Length, focused.CaretIndex);
            editor.Undo(); Assert.EndsWith("Paragraph 1999 with retained formatting", editor.Model.Text);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
    [AvaloniaFact]
    public async Task ModernClipboardOffersExactRustMimeBytesAndRichPasteKeepsTheSelectedRuns()
    {
        var source = new RichNoteEditor { Document = Doc.Create("Rich text"), WritingFontFamily = FontFamily.Default };
        source.Model.SelectAll(); source.ToggleMark("bold"); source.Model.SelectAll();
        var target = new RichNoteEditor { WritingFontFamily = FontFamily.Default };
        var grid = new StackPanel(); grid.Children.Add(source); grid.Children.Add(target); var window = new Window { Width = 700, Height = 600, Content = grid }; window.Show();
        try
        {
            Assert.True(await source.CopyAsync()); var clipboard = window.Clipboard!;
            using var transfer = await clipboard.TryGetDataAsync();
            {
                Assert.NotNull(transfer); var format = DataFormat.CreateBytesPlatformFormat("application/x-omarchy-notes-fragment+json"); Assert.True(transfer.Contains(format));
                var bytes = await transfer.TryGetValueAsync(format); Assert.NotNull(bytes); var packet = JsonNode.Parse(Encoding.UTF8.GetString(bytes))!.AsObject(); Assert.NotNull(packet["blocks"]);
            }
            target.FocusWriting(); await target.PasteAsync(); Assert.Null(target.Error); Assert.Equal("Rich text", target.Model.Text);
            Assert.True(Doc.HasMark(target.Model.LeafBlocks[0]["spans"]![0]!.AsObject(), "bold")); Assert.Equal("Rich text", source.Model.Text);
        }
        finally { await window.Clipboard!.ClearAsync(); window.Close(); source.ReleaseResources(); target.ReleaseResources(); }
    }
}
