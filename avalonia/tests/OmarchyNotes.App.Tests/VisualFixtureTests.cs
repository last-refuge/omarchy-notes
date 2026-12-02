using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Threading;
using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using Xunit;

namespace OmarchyNotes.App.Tests;

public sealed class VisualFixtureTests
{
    [AvaloniaTheory]
    [InlineData("reference", "dark")]
    [InlineData("light", "light")]
    public async Task FrozenSampleDocumentsRenderWithoutChangingStoredJson(string appearance, string name)
    {
        var path = Path.Combine(Path.GetTempPath(), "avalonia-visual-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new LibraryStore(path);
            var projects = store.CreateFolder("Projects"); store.CreateFolder("Ideas", projects.Id);
            var body = RichDocument.Create("A quieter place to write\nMake room for the next good idea. Keep the words close and the page clear.\nCapture the thought\nGive it a little shape — then come back");
            var blocks = body["blocks"]!.AsArray(); blocks[0]!["type"] = "heading"; blocks[0]!["level"] = 1;
            blocks[1]!["spans"] = new JsonArray(new JsonObject { ["text"] = "Make room for the next " }, new JsonObject { ["text"] = "good idea", ["marks"] = new JsonArray("bold") }, new JsonObject { ["text"] = ". Keep the words close and the page clear." });
            for (var i = 2; i < 4; i++) { blocks[i]!["type"] = "list"; blocks[i]!["list"] = "check"; blocks[i]!["indent"] = 0; blocks[i]!["checked"] = i == 2; }
            var note = store.CreateNote(body); store.CreateNote(RichDocument.Create("Another thought\nA little room for what comes next."), projects.Id);
            var frozen = body.ToJsonString();
            var window = new MainWindow(store, new Preferences { Appearance = appearance }); window.Show();
            await window.OpenNote(note.Id); await window.RefreshNotes(); await Task.Delay(80);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var output = Environment.GetEnvironmentVariable("NOTES_SCREENSHOT_DIR");
            using var frame = window.CaptureRenderedFrame(); Assert.NotNull(frame);
            if (output != null) { Directory.CreateDirectory(output); frame.Save(Path.Combine(output, "avalonia-sample-" + name + ".png"), global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
            Assert.Equal(frozen, store.GetNote(note.Id)!.Body.ToJsonString());
            window.Close();
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
