using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Interactivity;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia;
using OmarchyNotes.Avalonia.Editor;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(OmarchyNotes.App.Tests.TestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace OmarchyNotes.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<global::OmarchyNotes.Avalonia.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
public sealed class AppTests
{
    [Theory]
    [InlineData("--request-id", "b6f7e9cc-3589-4e5c-86e0-3da97b19724a")]
    [InlineData("--restore", "/tmp/backup")]
    [InlineData("--unknown", "value")]
    public void InvalidCliCombinationsAreRejected(string arg, string value) => Assert.Throws<ArgumentException>(() => LaunchOptions.Parse([arg, value]));
    [Fact]
    public void CliParsesDistinctProfileAndDurableCapture()
    {
        var options = LaunchOptions.Parse(["--data-dir", "/tmp/avalonia-copy", "--capture", "A thought", "--request-id", "b6f7e9cc-3589-4e5c-86e0-3da97b19724a"]);
        Assert.Equal("/tmp/avalonia-copy", options.DataDirectory); Assert.Equal("A thought", options.Capture);
        Assert.Contains("omarchy-notes-avalonia", Profiles.DefaultLibrary);
        Assert.Throws<InvalidOperationException>(() => Profiles.SafeLibrary(Profiles.DefaultLibrary.Replace("omarchy-notes-avalonia", "omarchy-notes-gpui")));
    }
    [Theory]
    [InlineData("https://example.com/test")]
    [InlineData("mailto:person@example.com")]
    [InlineData("note://ABC-123_4")]
    public void SafeLinksAccepted(string href) => Assert.NotNull(MainWindow.ValidateLink(href));
    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("note://../../escape")]
    [InlineData("https://example.com/\nattack")]
    public void ActiveAndMalformedLinksRejected(string href) => Assert.Throws<InvalidDataException>(() => MainWindow.ValidateLink(href));
    [Fact]
    public void PreferencesRoundTripAndInvalidValuesAreRejected()
    {
        using var temp = new Scratch(); var file = Path.Combine(temp.Root, "config", "preferences.json");
        var prefs = new Preferences { NoteSize = 22, Appearance = "light", Sort = "title" }; prefs.Save(file);
        var saved = Preferences.Load(file); Assert.Equal(22, saved.NoteSize); Assert.Equal("light", saved.Appearance);
        saved.NoteSize = 100; Assert.Throws<InvalidDataException>(() => saved.Save(file)); Assert.Equal(22, Preferences.Load(file).NoteSize);
    }
    [AvaloniaFact]
    public async Task MainShellAndRichWritingPersistToSeparateLibrary()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" });
        window.Show(); await window.NewNote();
        var editor = Assert.Single(window.GetVisualDescendants().OfType<RichNoteEditor>());
        editor.FocusWriting(); window.KeyTextInput("A thought from Avalonia");
        await Task.Delay(50);
        Assert.True(await window.SaveAll()); await window.RefreshNotes();
        var note = Assert.Single(store.ListNotes()); Assert.Contains("A thought from Avalonia", RichDocument.PlainText(note.Body));
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "new-note");
        var screenshot = Environment.GetEnvironmentVariable("NOTES_SCREENSHOT_DIR");
        if (screenshot != null)
        {
            Directory.CreateDirectory(screenshot); window.UpdateLayout(); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.CaptureRenderedFrame()?.Save(Path.Combine(screenshot, "avalonia-writing-dark.png"), global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        window.Close();
    }
    [AvaloniaFact]
    public async Task QuickNoteDoesNotCreateAnEmptyNoteOnOpen()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var window = new MainWindow(store, new Preferences { Appearance = "light" }, quick: true);
        window.Show(); await Task.Delay(40); Assert.Empty(store.ListNotes()); window.Close();
    }
    [AvaloniaFact]
    public async Task NativeShellRendersAtNarrowWidths()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        store.CreateNote(RichDocument.Create("A smaller window\nThe same local library."));
        var window = new MainWindow(store, new Preferences { Appearance = "light" }) { Width = 640, Height = 720 };
        window.Show(); await window.RefreshNotes();
        Assert.True(window.Bounds.Width <= 640); Assert.NotNull(window.CaptureRenderedFrame()); window.Close();
    }
    [AvaloniaFact]
    public async Task SavedIdleEditorsAreBoundedAndRestoreTypingSelection()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var ids = Enumerable.Range(0, 9).Select(i => store.CreateNote(RichDocument.Create("Note " + i)).Id).ToArray();
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show();
        await window.OpenNote(ids[0]);
        var first = Assert.Single(window.GetVisualDescendants().OfType<RichNoteEditor>());
        first.Model.Select(first.Model.Text.Length, first.Model.Text.Length); first.ToggleMark("bold");
        foreach (var id in ids.Skip(1)) await window.OpenNote(id);
        Assert.InRange(window.RetainedEditorCount, 1, 5);
        await window.OpenNote(ids[0]);
        var restored = Assert.Single(window.GetVisualDescendants().OfType<RichNoteEditor>());
        Assert.Equal(restored.Model.Text.Length, restored.Model.Selection.Head.Offset); Assert.True(restored.MarkState("bold"));
        Assert.InRange(window.RetainedEditorCount, 1, 5); window.Close();
    }
    [AvaloniaFact]
    public async Task PinningThenTypingUsesTheNewCommittedRevision()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.NewNote();
        var editor = Assert.Single(window.GetVisualDescendants().OfType<RichNoteEditor>()); editor.Model.InsertText("Pin this note"); Assert.True(await window.SaveAll());
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "pin-note");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (!store.ListNotes()[0].Pinned && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(store.ListNotes()[0].Pinned); await Task.Delay(25);
        editor.Model.InsertText(" with another edit", autoformat: false); Assert.True(await window.SaveAll());
        Assert.Contains("another edit", RichDocument.PlainText(store.ListNotes()[0].Body)); Assert.True(store.ListNotes()[0].Pinned); window.Close();
    }
    private sealed class Scratch : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "avalonia-app-tests-" + Guid.NewGuid().ToString("N"));
        public Scratch() => Directory.CreateDirectory(Root);
        public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
    }
}
