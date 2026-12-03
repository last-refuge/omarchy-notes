using System.Text.Json.Nodes;
using System.Security.Cryptography;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Media;
using global::Avalonia.Media.TextFormatting;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using SkiaSharp;
using Xunit;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

[assembly: AvaloniaTestApplication(typeof(OmarchyNotes.Editor.Tests.EditorTestBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace OmarchyNotes.Editor.Tests;

public static class EditorTestBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<global::OmarchyNotes.Avalonia.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class EditorTests
{
    private static string Id(RichEditorModel model, int index = 0) => String(model.LeafBlocks[index], "id");
    private static RichEditorModel Rich()
    {
        var document = Create(); document["extension"] = new JsonObject { ["opaque"] = 99 };
        var block = Blocks(document)[0]!.AsObject(); block["unknown"] = "retained";
        block["spans"] = new JsonArray(new JsonObject { ["text"] = "alpha", ["marks"] = new JsonArray("bold"), ["future"] = new JsonObject { ["value"] = 42 } }, new JsonObject { ["text"] = " beta", ["marks"] = new JsonArray("italic") });
        return new(document);
    }
    [Fact]
    public void LoadAndGetterOwnTheirJsonWithoutDroppingUnknownMetadata()
    {
        var input = Create("Owned"); input["future"] = new JsonObject { ["nested"] = 1 };
        var model = new RichEditorModel(input); input["future"]!["nested"] = 2;
        var outside = model.Document; outside["future"]!["nested"] = 3;
        Assert.Equal(1, model.Document["future"]!["nested"]!.GetValue<int>());
        var old = model.Document; var invalid = Create("Unsupported"); invalid["schema"] = 999;
        Assert.Throws<InvalidDataException>(() => model.Load(invalid)); Assert.True(JsonNode.DeepEquals(old, model.Document));
    }
    [Fact]
    public void TypingInsideAFormattedRunPreservesUneditedRunsAndOpaqueProperties()
    {
        var model = Rich(); model.Select(2, 2); model.InsertText("Z", 0);
        Assert.Equal("alZpha beta", model.Text);
        var spans = model.CurrentBlock["spans"]!.AsArray();
        Assert.True(HasMark(spans[0]!.AsObject(), "bold")); Assert.Equal(42, spans[0]!["future"]!["value"]!.GetValue<int>());
        Assert.True(HasMark(spans[^1]!.AsObject(), "italic")); Assert.Equal("retained", String(model.CurrentBlock, "unknown"));
        Assert.Equal(99, model.Document["extension"]!["opaque"]!.GetValue<int>());
        model.Undo(); Assert.Equal("alpha beta", model.Text); model.Redo(); Assert.Equal("alZpha beta", model.Text);
    }
    [Fact]
    public void MarkSplitsOnlySelectedTextAndCaretToggleFormatsFutureTyping()
    {
        var model = Rich(); model.Select(1, 4); model.ToggleMark("underline");
        var spans = model.CurrentBlock["spans"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.Equal("a", String(spans[0], "text")); Assert.False(HasMark(spans[0], "underline"));
        Assert.Equal("lph", String(spans[1], "text")); Assert.True(HasMark(spans[1], "bold")); Assert.True(HasMark(spans[1], "underline"));
        model.Select(model.Text.Length, model.Text.Length); model.ToggleMark("code"); model.InsertText("!", 0);
        Assert.True(HasMark(model.CurrentBlock["spans"]!.AsArray()[^1]!.AsObject(), "code"));
    }
    [Fact]
    public void NativeCommittedDiffRetainsStylesInsteadOfFlatteningTheBlock()
    {
        var model = Rich(); model.Select(2, 2); model.ApplyNativeText(Id(model), "alpha beta", "alXpha beta", 3);
        Assert.Equal("alXpha beta", model.Text); Assert.True(HasMark(model.CurrentBlock["spans"]![0]!.AsObject(), "bold"));
        Assert.True(HasMark(model.CurrentBlock["spans"]!.AsArray()[^1]!.AsObject(), "italic"));
        Assert.Throws<InvalidOperationException>(() => model.ApplyNativeText(Id(model), "stale body", "bad overwrite", 0));
        Assert.Equal("alXpha beta", model.Text);
    }
    [Fact]
    public void RecentContiguousTypingCoalescesAndRedoIsInvalidatedByANewBranch()
    {
        var model = new RichEditorModel(); model.InsertText("a", 0); model.InsertText("b", 100); model.InsertText("c", 200);
        Assert.Equal(1, model.History.UndoSteps); model.Undo(); Assert.Equal("", model.Text);
        model.Redo(); Assert.Equal("abc", model.Text); model.Undo(); model.InsertText("z", 1000); Assert.False(model.CanRedo);
    }
    [Fact]
    public void HistoryHasExplicitByteAndCountBounds()
    {
        var model = new RichEditorModel(Create(new string('a', 1024 * 1024)));
        for (var i = 0; i < 40; i++) { model.Select(model.Text.Length, model.Text.Length); model.InsertText("x", i * 1000); }
        Assert.True(model.History.LimitReached); Assert.True(model.History.RetainedBytes <= RichEditorModel.MaxHistoryBytes);
        Assert.InRange(model.History.UndoSteps, 1, RichEditorModel.MaxHistorySteps);
        var latest = model.Text; model.Undo(); Assert.Equal(latest[..^1], model.Text); model.Redo(); Assert.Equal(latest, model.Text);
    }
    [Fact]
    public void EnterListContinuationExitAndSoftBreakAreStructured()
    {
        var model = new RichEditorModel(Create("first")); model.SetBlockKind("check"); model.ToggleChecked(); model.Select(5, 5); model.Enter();
        Assert.Equal(2, model.LeafBlocks.Count); Assert.Equal("check", String(model.CurrentBlock, "list")); Assert.False(Boolean(model.CurrentBlock, "checked"));
        model.Enter(); Assert.Equal("paragraph", String(model.CurrentBlock, "type")); model.InsertText("line"); model.Enter(true); model.InsertText("two");
        Assert.Equal(2, model.LeafBlocks.Count); Assert.Equal("line\ntwo", EditorDocument.Text(model.CurrentBlock));
    }
    [Fact]
    public void TypedMarkersHaveTheirOwnUndoStepAndQuoteUpgradeIsExplicit()
    {
        var model = new RichEditorModel(); model.InsertText("#", 0); model.InsertText(" ", 1);
        Assert.Equal("heading", String(model.CurrentBlock, "type")); Assert.Equal("", model.Text);
        model.Undo(); Assert.Equal("# ", model.Text); Assert.Equal("paragraph", String(model.CurrentBlock, "type"));
        Assert.Throws<InvalidOperationException>(() => model.SetBlockKind("quote"));
        model.QuotesEnabled = true; model.SetBlockKind("quote"); Assert.Equal(2, Number(model.Document, "schema"));
    }
    [Fact]
    public void GraphemeDeletionDoesNotSplitCombiningMarksOrFamilyEmoji()
    {
        const string family = "👩‍👩‍👧‍👦"; var model = new RichEditorModel(Create("é" + family));
        model.Select(model.Text.Length, model.Text.Length); model.Delete(); Assert.Equal("é", model.Text); model.Delete(); Assert.Equal("", model.Text);
        model.Undo(); Assert.Equal("é", model.Text); model.Undo(); Assert.Equal("é" + family, model.Text);
    }
    [Fact]
    public void PartialParagraphAndCrossParagraphReplacementPreservesMetadata()
    {
        var model = new RichEditorModel(Create("one\ntwo\nthree")); var first = Id(model); model.CurrentBlock["custom"] = "keep";
        model.Select(1, 9); model.InsertText("Z"); Assert.Equal("oZhree", model.Text);
        Assert.Equal(first, Id(model)); Assert.Equal("keep", String(model.CurrentBlock, "custom")); model.Undo(); Assert.Equal("one\ntwo\nthree", model.Text);
    }
    [Fact]
    public void MergedTableStructureSurvivesTextAndHistoryAndStructuralTools()
    {
        var model = new RichEditorModel(Create("before")); model.InsertTable(2, 2); model.InsertText("left"); model.TableAction("merge-right");
        Assert.Equal(2, model.TableContext!.ColumnSpan); var merged = model.Document;
        model.InsertText("!", 1000); model.Undo(); Assert.True(JsonNode.DeepEquals(merged, model.Document)); model.Redo();
        model.TableAction("row-after"); Assert.Equal(3, model.TableContext!.Rows); Assert.Equal(2, model.TableContext.ColumnSpan);
        model.TableAction("split-cell"); Assert.Equal(1, model.TableContext!.ColumnSpan); Validate(model.Document);
    }
    [Fact]
    public void CrossCellReplacementIsRejectedWithoutDiscardingAnyDraft()
    {
        var model = new RichEditorModel(Create("before")); model.InsertTable(1, 2); model.InsertText("left"); model.MoveCell(); model.InsertText("right");
        var cells = model.LeafBlocks.Where(b => EditorDocument.Text(b) is "left" or "right").ToArray();
        model.Select(new EditorPosition(String(cells[0], "id"), 2), new EditorPosition(String(cells[1], "id"), 2));
        var before = model.Document; Assert.Throws<InvalidOperationException>(() => model.InsertText("replace")); Assert.True(JsonNode.DeepEquals(before, model.Document));
    }
    [Fact]
    public void RichCopyPasteRetainsMarksTablesMediaAndCreatesFreshBlockIds()
    {
        var source = Rich(); source.Select(source.Text.Length, source.Text.Length); source.InsertTable(1, 2); source.InsertText("Cell"); source.TableAction("merge-right"); source.SelectAll();
        var fragment = source.CopyFragment(); var target = new RichEditorModel(); target.PasteFragment(fragment);
        var table = Blocks(target.Document).OfType<JsonObject>().Single(b => String(b, "type") == "table");
        Assert.Equal(2, Number(table["cells"]![0]!.AsObject(), "colSpan")); Assert.Contains("Cell", target.Text);
        var oldIds = source.LeafBlocks.Select(b => String(b, "id")).ToHashSet(); Assert.DoesNotContain(target.LeafBlocks, b => oldIds.Contains(String(b, "id")));
        Assert.Contains(target.LeafBlocks.SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>()), s => HasMark(s, "bold") && s["future"] is not null);
    }
    [Fact]
    public void LiteralFindWrapsWithoutCrossingParagraphOrCellBoundaries()
    {
        var model = new RichEditorModel(Create("One ONE\none. [x] 中文")); var before = model.Document;
        Assert.NotNull(model.Find("one")); Assert.Equal(3, model.FindMatches.Count); Assert.NotNull(model.Find("one", true));
        Assert.True(JsonNode.DeepEquals(before, model.Document)); model.Find("ONE\none"); Assert.Empty(model.FindMatches);
        model.Find("[x]"); Assert.Single(model.FindMatches); model.Find(new string('a', 4097)); Assert.NotNull(model.FindError);
    }
    [Fact]
    public void UnsafeLinksAreRejectedAndSelectedLinksDoNotLoseMarks()
    {
        var model = Rich(); model.Select(0, 5); model.InsertLink("https://example.invalid/a");
        Assert.True(HasMark(model.CurrentBlock["spans"]![0]!.AsObject(), "bold")); Assert.Equal("https://example.invalid/a", model.SelectedLink);
        var before = model.Document; Assert.Throws<ArgumentException>(() => model.InsertLink("javascript:alert(1)")); Assert.True(JsonNode.DeepEquals(before, model.Document));
    }
    [AvaloniaFact]
    public async Task NativeTextInputRendersRichRunsAndRetainsTheModelFormatting()
    {
        var editor = new RichNoteEditor { Document = Rich().Document, WritingFontFamily = FontFamily.Default };
        var window = new Window { Width = 800, Height = 600, Content = editor }; window.Show(); editor.FocusWriting();
        window.KeyTextInput("Z"); await Task.Delay(30);
        Assert.StartsWith("Zalpha beta", editor.Model.Text);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBox>(), b => b.Text == editor.Model.Text);
        var presenter = Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>());
        Assert.NotEmpty(presenter.TextLayout.TextLines); Assert.True(HasMark(editor.Model.CurrentBlock["spans"]![0]!.AsObject(), "bold"));
        editor.Model.Select(1, 3); editor.InsertLink("https://example.com");
        window.UpdateLayout();
        var linkedLayout = Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>()).TextLayout; editor.RemoveLink(); window.UpdateLayout();
        Assert.NotSame(linkedLayout, Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>()).TextLayout); Assert.Null(editor.SelectedLink);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => global::Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("Open link ") == true);
        window.Close();
    }
    [AvaloniaFact]
    public async Task KeyboardEnterAndUndoUseStructuredHistoryRatherThanNativePlainTextUndo()
    {
        var editor = new RichNoteEditor { Document = Create("hello"), WritingFontFamily = FontFamily.Default };
        var window = new Window { Width = 800, Height = 600, Content = editor }; window.Show(); editor.Model.Select(5, 5); editor.FocusWriting();
        Press(window, PhysicalKey.Enter); window.KeyTextInput("world"); await Task.Delay(30);
        Assert.Equal("hello\nworld", editor.Model.Text); Assert.Equal(2, editor.Model.LeafBlocks.Count);
        editor.Undo(); Assert.Equal("hello\n", editor.Model.Text); editor.Undo(); Assert.Equal("hello", editor.Model.Text); window.Close();
    }
    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    { window.KeyPressQwerty(key, modifiers); window.KeyReleaseQwerty(key, modifiers); }
    [Fact]
    public void RepeatedGlyphNativeDiffUsesActualSelectionAndUndoRestoresTheOriginalCaret()
    {
        var model = Rich(); model.Select(1, 1); model.ApplyNativeText(Id(model), "alpha beta", "aalpha beta", 2);
        model.Undo(); Assert.Equal(new EditorPosition(Id(model), 1), model.Selection.Head); Assert.Equal(model.Selection.Anchor, model.Selection.Head);
        model.Select(2, 2); model.ToggleMark("underline"); var before = model.Selection; model.Undo(); Assert.Equal(before, model.Selection);
        Assert.False(RichEditorModel.IsSafeLink("note://../../escape"));
    }
    [AvaloniaFact]
    public async Task NativePreeditCancelRetainsCommittedSelectionAndCompositionCommitIsOneUndoStep()
    {
        var editor = new RichNoteEditor { Document = Create("hello"), WritingFontFamily = FontFamily.Default };
        var window = new Window { Width = 800, Height = 600, Content = editor }; window.Show(); editor.Model.Select(1, 4); editor.FocusWriting();
        var box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>()); var presenter = Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>());
        presenter.PreeditText = "ni"; await Task.Delay(20); Assert.True(editor.IsComposing); Assert.Equal("hello", editor.Model.Text); Assert.False(editor.CanUndo);
        presenter.PreeditText = null; global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(20); Assert.False(editor.IsComposing, $"preedit={presenter.PreeditText ?? "<null>"}; native={box.Text}; committed={editor.Model.Text}; error={editor.Error}"); Assert.Equal("hello", editor.Model.Text); Assert.Equal("hello", box.Text);
        editor.Model.Select(1, 4); editor.FocusWriting(); presenter.PreeditText = "ni"; window.KeyTextInput("你"); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(30);
        Assert.False(editor.IsComposing); Assert.Equal("h你o", editor.Model.Text); Assert.Equal(1, editor.Model.History.UndoSteps);
        editor.Undo(); Assert.Equal("hello", editor.Model.Text); Assert.Equal(1, editor.Model.Selection.Anchor.Offset); Assert.Equal(4, editor.Model.Selection.Head.Offset); window.Close();
    }
    [AvaloniaFact]
    public async Task VerticalNavigationKeepsColumnAcrossAnEmptyParagraphInBothDirections()
    {
        var editor = new RichNoteEditor { Document = Create("abcdefgh\n\nijklmnop"), WritingFontFamily = new FontFamily("monospace") };
        var window = new Window { Width = 900, Height = 600, Content = editor }; window.Show(); editor.Model.Select(5, 5); editor.FocusWriting();
        Press(window, PhysicalKey.ArrowDown); await Task.Delay(10); Assert.Equal(Id(editor.Model, 1), editor.Model.Selection.Head.BlockId); Assert.Equal(0, editor.Model.Selection.Head.Offset);
        Press(window, PhysicalKey.ArrowDown); await Task.Delay(10); Assert.Equal(Id(editor.Model, 2), editor.Model.Selection.Head.BlockId); Assert.Equal(5, editor.Model.Selection.Head.Offset);
        Press(window, PhysicalKey.ArrowUp); Press(window, PhysicalKey.ArrowUp); await Task.Delay(10); Assert.Equal(Id(editor.Model), editor.Model.Selection.Head.BlockId); Assert.Equal(5, editor.Model.Selection.Head.Offset); window.Close();
    }
    [AvaloniaFact]
    public async Task RustFormattingShortcutsAndWholeDocumentTypingRemainStructured()
    {
        var editor = new RichNoteEditor { Document = Create("Title\nBody"), WritingFontFamily = FontFamily.Default, QuotesEnabled = true };
        var window = new Window { Width = 800, Height = 600, Content = editor }; window.Show(); editor.FocusWriting();
        Press(window, PhysicalKey.H, RawInputModifiers.Control | RawInputModifiers.Shift); Assert.Equal(2, Number(editor.Model.CurrentBlock, "level"));
        Press(window, PhysicalKey.Q, RawInputModifiers.Control | RawInputModifiers.Shift); Assert.Equal("quote", String(editor.Model.CurrentBlock, "type"));
        Press(window, PhysicalKey.A, RawInputModifiers.Control); window.KeyTextInput("Replacement"); await Task.Delay(30);
        Assert.Null(editor.Error); Assert.Equal("Replacement", editor.Model.Text); Assert.Single(editor.Model.LeafBlocks); editor.Undo(); Assert.Equal("Title\nBody", editor.Model.Text); window.Close();
    }
    [AvaloniaFact]
    public void EvictedEditorViewRestoresExplicitCaretTypingAndStableSelectionWithoutHistory()
    {
        var original = new RichNoteEditor { Document = Create("word"), WritingFontFamily = FontFamily.Default };
        original.Model.Select(4, 4); original.ToggleMark("bold"); original.ToggleMark("underline");
        var state = original.CaptureViewState(); var fresh = new RichNoteEditor { Document = original.Document, WritingFontFamily = FontFamily.Default };
        fresh.RestoreViewState(state);
        Assert.Equal(original.Model.Selection, fresh.Model.Selection); Assert.True(fresh.MarkState("bold")); Assert.True(fresh.MarkState("underline")); Assert.False(fresh.CanUndo);
        fresh.Model.InsertText("x"); var span = fresh.Model.CurrentBlock["spans"]!.AsArray()[^1]!.AsObject();
        Assert.True(HasMark(span, "bold")); Assert.True(HasMark(span, "underline")); original.ReleaseResources(); fresh.ReleaseResources();
    }
    [AvaloniaFact]
    public void QuoteToolRequestsExplicitLibraryUpgradeWithoutMutatingTheDraft()
    {
        var editor = new RichNoteEditor { Document = Create("Retained draft") }; var requests = 0;
        editor.QuoteUpgradeRequested += () => requests++;
        editor.SetBlockKind("quote"); Assert.Equal(1, requests); Assert.Equal("Retained draft", editor.Model.Text); Assert.Equal("paragraph", String(editor.Model.CurrentBlock, "type")); Assert.False(editor.CanUndo);
        editor.QuotesEnabled = true; editor.SetBlockKind("quote"); Assert.Equal(2, Number(editor.Document, "schema")); editor.ReleaseResources();
    }
    [AvaloniaFact]
    public async Task ImageDecodeRunsOffUiAndDetachReattachKeepsTheOwnedPreviewAlive()
    {
        var directory = Path.Combine(Path.GetTempPath(), "avalonia-image-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            using var source = new SKBitmap(32, 24); source.Erase(SKColors.CornflowerBlue);
            using var encoded = SKImage.FromBitmap(source).Encode(SKEncodedImageFormat.Png, 100); var bytes = encoded.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(); var file = Path.Combine(directory, hash + ".png"); File.WriteAllBytes(file, bytes);
            var uiThread = Environment.CurrentManagedThreadId; var resolverThread = uiThread;
            var editor = new RichNoteEditor { WritingFontFamily = FontFamily.Default, AssetPath = _ => { resolverThread = Environment.CurrentManagedThreadId; return file; } };
            editor.InsertSpan(new JsonObject { ["image"] = hash, ["alt"] = "Synthetic blue rectangle", ["unknown"] = 7 });
            var window = new Window { Width = 800, Height = 600, Content = editor }; window.Show();
            var until = DateTime.UtcNow.AddSeconds(3); Image? picture = null;
            while (DateTime.UtcNow < until)
            {
                window.UpdateLayout(); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); picture = window.GetVisualDescendants().OfType<Image>().FirstOrDefault(i => i.Source is not null);
                if (picture is not null) break; await Task.Delay(10);
            }
            Assert.True(picture is not null, $"Preview missing; Images={window.GetVisualDescendants().OfType<Image>().Count()}, resolverThread={resolverThread}, UI={uiThread}, tooltip={string.Join(';', window.GetVisualDescendants().OfType<Image>().Select(ToolTip.GetTip))}"); Assert.NotEqual(uiThread, resolverThread);
            var bitmap = Assert.IsType<global::Avalonia.Media.Imaging.Bitmap>(picture.Source); window.Content = null; window.Content = editor;
            Assert.Same(bitmap, picture.Source); Assert.True(bitmap.PixelSize.Width > 0); Assert.Equal(7, editor.Document["blocks"]![0]!["spans"]![0]!["unknown"]!.GetValue<int>());
            window.Close(); editor.ReleaseResources();
        }
        finally { Directory.Delete(directory, true); }
    }
    [AvaloniaFact]
    public void LightPaperTableHeadersAndHighlightedRunsHaveReadableInkContrast()
    {
        var model = new RichEditorModel(Create("Highlighted words")); model.Select(0, model.Text.Length); model.ToggleMark("highlight"); model.InsertTable(1, 2); model.TableAction("header-row"); model.InsertText("Header cell");
        var paper = Color.Parse("#F6F2E8"); var ink = Color.Parse("#292821");
        var editor = new RichNoteEditor { Foreground = new SolidColorBrush(ink), WritingFontFamily = FontFamily.Default, Document = model.Document };
        var window = new Window { Width = 900, Height = 600, Background = new SolidColorBrush(paper), Content = editor }; window.Show();
        var headers = window.GetVisualDescendants().OfType<Border>().Where(b => global::Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("Row ", StringComparison.Ordinal) == true && b.Background is ISolidColorBrush).ToArray();
        Assert.NotEmpty(headers);
        foreach (var header in headers)
        {
            var tint = ((ISolidColorBrush)header.Background!).Color; var alpha = tint.A / 255d;
            var blended = Color.FromRgb((byte)(tint.R * alpha + paper.R * (1 - alpha)), (byte)(tint.G * alpha + paper.G * (1 - alpha)), (byte)(tint.B * alpha + paper.B * (1 - alpha)));
            Assert.True(Contrast(ink, blended) >= 4.5);
        }
        var highlights = window.GetVisualDescendants().OfType<TextPresenter>().SelectMany(p => p.TextLayout.TextLines).SelectMany(l => l.TextRuns).OfType<ShapedTextRun>().Select(r => r.Properties.BackgroundBrush).OfType<ISolidColorBrush>().ToArray();
        Assert.NotEmpty(highlights); Assert.All(highlights, brush => Assert.True(Contrast(ink, brush.Color) >= 4.5));
        if (Environment.GetEnvironmentVariable("NOTES_EDITOR_SCREENSHOT_DIR") is { } output)
        { Directory.CreateDirectory(output); window.CaptureRenderedFrame()?.Save(Path.Combine(output, "avalonia-editor-light-table-highlight.png"), global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        window.Close(); editor.ReleaseResources();
    }
    private static double Contrast(Color a, Color b)
    {
        static double Linear(byte c) { var v = c / 255d; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        static double L(Color c) => Linear(c.R) * 0.2126 + Linear(c.G) * 0.7152 + Linear(c.B) * 0.0722;
        var x = L(a); var y = L(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
