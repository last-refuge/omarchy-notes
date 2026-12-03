using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Media;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using Xunit;

namespace OmarchyNotes.Editor.Tests;

public sealed class DirectPresenterTests
{
    [AvaloniaFact]
    public async Task WrappedCaretRevealAndCompositionUseTheOuterDocumentViewport()
    {
        var original = string.Join(' ', Enumerable.Repeat("wrapped é words", 100));
        var editor = new RichNoteEditor { Document = EditorDocument.Create(original), WritingFontFamily = new FontFamily("monospace") };
        var window = new Window { Width = 360, Height = 220, Content = editor }; window.Show();
        static void Draw() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
        try
        {
            editor.FocusWriting(); Draw();
            window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.Control); window.KeyReleaseQwerty(PhysicalKey.End, RawInputModifiers.Control); Draw();
            var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            var presenter = Assert.Single(editor.GetVisualDescendants().OfType<TextPresenter>());
            Assert.True(presenter.TextLayout.TextLines.Count > 10, $"Expected wrapped lines, actual {presenter.TextLayout.TextLines.Count}");
            Assert.True(scroll.Offset.Y > 0, $"Caret reveal missing: offset {scroll.Offset}, extent {scroll.Extent}, viewport {scroll.Viewport}, cursor {presenter.CursorRectangle}");
            void CheckVisibleCaret()
            {
                var cursor = presenter.CursorRectangle; var point = presenter.TranslatePoint(cursor.Position, scroll)!.Value;
                Assert.InRange(point.Y, -.1, scroll.Viewport.Height - cursor.Height + .1);
            }
            CheckVisibleCaret();
            window.KeyTextInput(" wrapped tail"); Draw(); Assert.Equal(original + " wrapped tail", editor.Model.Text);
            var committed = editor.Model.Text;
            presenter.PreeditText = "ni"; Assert.True(editor.IsComposing); Assert.Equal(committed, editor.Model.Text);
            window.KeyTextInput("你"); Dispatcher.UIThread.RunJobs(); await Task.Delay(20); Draw();
            Assert.False(editor.IsComposing); Assert.Equal(committed + "你", editor.Model.Text);
            CheckVisibleCaret(); editor.Undo(); Assert.Equal(committed, editor.Model.Text);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
}
