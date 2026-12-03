using global::Avalonia.Controls;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Media;
using global::Avalonia.Media.TextFormatting;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using Xunit;

namespace OmarchyNotes.Editor.Tests;

public sealed class ShapingCacheTests
{
    [AvaloniaFact]
    public void MovingThePreeditInsertionCaretInvalidatesTheActualShapedRuns()
    {
        var model = new RichEditorModel(EditorDocument.Create("ab"));
        // Exercise the actual rich presenter. A caret move cancels preedit;
        // restarting the same preedit text before the next layout must still
        // invalidate glyphs cached for its previous insertion position.
        var type = typeof(RichNoteEditor).Assembly.GetType("OmarchyNotes.Avalonia.Editor.RichRunPresenter", throwOnError: true)!;
        var presenter = (TextPresenter)Activator.CreateInstance(type, nonPublic: true)!;
        type.GetProperty("BlockProvider")!.SetValue(presenter, new Func<System.Text.Json.Nodes.JsonObject>(() => model.CurrentBlock));
        presenter.Text = "ab"; presenter.FontFamily = new FontFamily("monospace"); presenter.FontSize = 18;
        var window = new Window { Width = 700, Height = 500, Content = presenter }; window.Show(); window.UpdateLayout();
        static string Shaped(TextPresenter text) => string.Concat(text.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().Select(run => run.Text.ToString()));
        try
        {
            presenter.CaretIndex = 0; presenter.PreeditText = "X";
            Assert.Equal("Xab", Shaped(presenter));
            presenter.CaretIndex = 1; presenter.PreeditText = "X";
            Assert.Equal("aXb", Shaped(presenter));
            Assert.Equal("ab", model.Text); Assert.False(model.CanUndo);
            presenter.PreeditText = null; Dispatcher.UIThread.RunJobs();
            Assert.Equal("ab", Shaped(presenter)); Assert.Equal("ab", model.Text); Assert.False(model.CanUndo);
        }
        finally { presenter.PreeditText = null; Dispatcher.UIThread.RunJobs(); window.Close(); }
    }
}
