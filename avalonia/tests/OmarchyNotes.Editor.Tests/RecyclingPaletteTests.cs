using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Media;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using Xunit;

namespace OmarchyNotes.Editor.Tests;

public sealed class RecyclingPaletteTests
{
    [AvaloniaFact]
    public void RecycledParagraphUsesTheCurrentForegroundSelectionAndCaretPalette()
    {
        var editor = new RichNoteEditor
        {
            Foreground = new SolidColorBrush(Color.Parse("#E7E4D9")),
            Document = EditorDocument.Create(string.Join('\n', Enumerable.Range(0, 3000).Select(i => $"Paragraph {i:D4}"))),
        };
        var window = new Window { Width = 700, Height = 600, Content = editor }; window.Show(); editor.FocusWriting();
        static void Draw() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        Draw();
        try
        {
            var old = window.GetVisualDescendants().OfType<TextBox>().ToDictionary(box => box, box => AutomationProperties.GetAutomationId(box));
            var foreground = new SolidColorBrush(Color.Parse("#292821")); editor.Foreground = foreground;
            var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First(); scroll.Offset = new Vector(0, 15_000); Draw();
            var rebound = window.GetVisualDescendants().OfType<TextBox>().Where(box => old.TryGetValue(box, out var id) && id != AutomationProperties.GetAutomationId(box)).ToArray();
            Assert.NotEmpty(rebound);
            foreach (var box in rebound)
            {
                Assert.Equal(foreground.Color, Assert.IsAssignableFrom<ISolidColorBrush>(box.Foreground).Color);
                Assert.Equal(Color.Parse("#E8D7AA"), Assert.IsAssignableFrom<ISolidColorBrush>(box.SelectionBrush).Color);
                Assert.Equal(Color.Parse("#805F22"), Assert.IsAssignableFrom<ISolidColorBrush>(box.CaretBrush).Color);
            }
            Assert.False(editor.CanUndo); Assert.StartsWith("Paragraph 0000", editor.Model.Text);
        }
        finally { window.Close(); editor.ReleaseResources(); }
    }
}
