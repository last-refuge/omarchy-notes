using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using Xunit;

namespace OmarchyNotes.Editor.Tests;

public sealed class ViewportSelectionTests
{
    private static void Draw()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    [AvaloniaFact]
    public void RecycledViewportRetainsReversedDocumentSelectionWithoutEditing()
    {
        var editor = new RichNoteEditor { Document = EditorDocument.Create(string.Join('\n', Enumerable.Range(0, 3000).Select(i => $"Paragraph {i:D4} — é 日本語"))) };
        var window = new Window { Width = 700, Height = 600, Content = editor };
        window.Show(); editor.Model.Select(editor.Model.Text.Length - 2, 2); editor.FocusWriting(); Draw();
        var selection = editor.Model.Selection; var revision = editor.Model.Revision;
        try
        {
            var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            foreach (var y in new[] { 0, 1000, 5000, 10_000, 20_000, 1000, 0 })
            {
                scroll.Offset = new Vector(0, y); Draw();
                var boxes = window.GetVisualDescendants().OfType<TextBox>().ToArray();
                Assert.InRange(boxes.Length, 1, 100);
                foreach (var box in boxes)
                {
                    var id = AutomationProperties.GetAutomationId(box)!["note-block-".Length..];
                    var start = editor.Model.Global(new EditorPosition(id, 0));
                    var range = editor.Model.Range; var length = box.Text?.Length ?? 0;
                    var a = Math.Clamp(range.Start - start, 0, length);
                    var b = Math.Clamp(range.End - start, 0, length);
                    Assert.Equal(b, box.SelectionStart);
                    Assert.Equal(a, box.SelectionEnd);
                }
                Assert.Equal(selection, editor.Model.Selection);
                Assert.Equal(revision, editor.Model.Revision);
                Assert.False(editor.CanUndo);
            }
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void RecycledTextInputEditsItsNewParagraphAndKeepsTheOldParagraphUnchanged()
    {
        var editor = new RichNoteEditor { Document = EditorDocument.Create(string.Join('\n', Enumerable.Range(0, 3000).Select(i => $"Paragraph {i:D4}"))) };
        var window = new Window { Width = 700, Height = 600, Content = editor };
        window.Show(); editor.FocusWriting(); Draw();
        try
        {
            var before = window.GetVisualDescendants().OfType<TextBox>().ToDictionary(b => b, b => AutomationProperties.GetAutomationId(b));
            var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, 15_000); Draw();
            var box = window.GetVisualDescendants().OfType<TextBox>().First(b => before.TryGetValue(b, out var previous) && previous != AutomationProperties.GetAutomationId(b));
            var originalId = before[box]!["note-block-".Length..]; var reboundId = AutomationProperties.GetAutomationId(box)!["note-block-".Length..];
            var originalText = EditorDocument.Text(editor.Model.Block(originalId)); var reboundText = box.Text!;
            editor.Model.Select(new EditorPosition(reboundId, reboundText.Length), new EditorPosition(reboundId, reboundText.Length)); editor.FocusWriting();
            window.KeyTextInput("!");
            Assert.Equal(reboundText + "!", EditorDocument.Text(editor.Model.Block(reboundId)));
            Assert.Equal(originalText, EditorDocument.Text(editor.Model.Block(originalId)));
            editor.Undo(); Assert.Equal(reboundText, EditorDocument.Text(editor.Model.Block(reboundId)));
            Assert.Equal(originalText, EditorDocument.Text(editor.Model.Block(originalId)));
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void ScrollingDoesNotRetargetAnActiveCompositionToARecycledParagraph()
    {
        var editor = new RichNoteEditor { Document = EditorDocument.Create(string.Join('\n', Enumerable.Range(0, 3000).Select(i => $"Paragraph {i:D4}"))) };
        var window = new Window { Width = 700, Height = 600, Content = editor };
        window.Show(); editor.FocusWriting(); Draw();
        try
        {
            var box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), b => b.IsFocused);
            var id = AutomationProperties.GetAutomationId(box); var selection = editor.Model.Selection;
            var presenter = Assert.Single(box.GetVisualDescendants().OfType<global::Avalonia.Controls.Presenters.TextPresenter>());
            presenter.PreeditText = "ni"; Draw(); Assert.True(editor.IsComposing);
            var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First(); scroll.Offset = new Vector(0, 15_000); Draw();
            Assert.Equal(id, AutomationProperties.GetAutomationId(box)); Assert.Equal("Paragraph 0000", box.Text);
            Assert.Equal(selection, editor.Model.Selection);
            // The native input client may cancel preedit when it leaves the
            // visual tree. It must never commit it or rebind it to another leaf.
            Assert.Equal("Paragraph 0000", EditorDocument.Text(editor.Model.Block(selection.Head.BlockId)));
            presenter.PreeditText = null; Draw(); Assert.False(editor.IsComposing);
            Assert.Equal("Paragraph 0000", EditorDocument.Text(editor.Model.Block(selection.Head.BlockId)));
            Assert.False(editor.CanUndo);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }

    [AvaloniaFact]
    public void ParagraphMenuIsCreatedOnRequestAndStillFormatsTheSelectedText()
    {
        var editor = new RichNoteEditor { Document = EditorDocument.Create("Keep rich formatting") };
        var window = new Window { Width = 700, Height = 600, Content = editor };
        window.Show(); editor.Model.SelectAll(); editor.FocusWriting(); Draw();
        try
        {
            var box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>());
            Assert.Null(box.ContextMenu);
            box.RaiseEvent(new ContextRequestedEventArgs()); Draw();
            var menu = Assert.IsType<ContextMenu>(box.ContextMenu);
            Assert.True(menu.IsOpen);
            var bold = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Bold"));
            bold.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(EditorDocument.HasMark(editor.Model.CurrentBlock["spans"]![0]!.AsObject(), "bold"));
            Assert.Equal("Keep rich formatting", editor.Model.Text);
            menu.Close();
            box.RaiseEvent(new ContextRequestedEventArgs()); Draw();
            Assert.Same(menu, box.ContextMenu); Assert.True(menu.IsOpen); menu.Close();
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
}
