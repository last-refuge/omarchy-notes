using global::Avalonia.Controls;
using global::Avalonia.Automation;
using global::Avalonia.Interactivity;
using System.Reflection;
using System.Diagnostics;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia;
using OmarchyNotes.Avalonia.Editor;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using Xunit;

namespace OmarchyNotes.App.Tests;

public sealed class AckAndHandoffTests
{
    private sealed class Scratch : IDisposable
    {
        public string Root { get; }
        public Scratch()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory?.Name != "avalonia") directory = directory?.Parent ?? throw new IOException("Isolated Avalonia output required.");
            Root = Path.Combine(directory.FullName, ".cache", "ack-handoff", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
    private static RichNoteEditor Editor(MainWindow window) => Assert.Single(window.GetVisualDescendants().OfType<RichNoteEditor>());

    [AvaloniaFact]
    public async Task NewNoteReceivesImmediateTypingBeforeItsInitialSaveAcknowledgement()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var old = store.CreateNote(RichDocument.Create("Previous note remains unchanged"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(old.Id);
        Assert.True(await window.SaveAll());
        var previous = Editor(window); using var release = new ManualResetEventSlim();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var observed = 0;
        string origin = "unreached";
        using var checkpoint = StorageCheckpoints.Begin(phase =>
        {
            if (phase != "atomic:before-commit" || Interlocked.Increment(ref observed) != 1) return;
            origin = new StackTrace(false).ToString(); reached.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Initial note-save checkpoint was not released.");
        });
        var creating = window.NewNote();
        var immediateId = window.ActiveNoteId;
        var immediateEditor = Editor(window);
        var immediateVersion = typeof(MainWindow).GetField("navigationVersion", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window);
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            var diagnostic = $"old={old.Id}; immediate={immediateId ?? "null"}; precommit={window.ActiveNoteId ?? "null"}; navigationVersion={immediateVersion}; immediateOldVisual={ReferenceEquals(previous, immediateEditor)}; origin={origin}";
            Assert.True(window.ActiveNoteId == null, diagnostic);
            window.UpdateLayout();
            var destination = Editor(window); Assert.NotSame(previous, destination);
            destination.Model.InsertText("Immediate paste belongs to the new note", autoformat: false);
        }
        finally { release.Set(); }
        await creating; Assert.True(await window.SaveAll());
        Assert.Equal("Previous note remains unchanged", RichDocument.PlainText(store.GetNote(old.Id)!.Body));
        Assert.NotEqual(old.Id, window.ActiveNoteId);
        Assert.Equal("Immediate paste belongs to the new note", RichDocument.PlainText(store.GetNote(window.ActiveNoteId!)!.Body));
        Assert.Equal(2, store.ListNotes().Count); window.Close();
    }

    [AvaloniaFact]
    public async Task VisibleDeletionUndoRestoresTheExactTrashedNote()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = store.CreateNote(RichDocument.Create("Delete and recover"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(note.Id);
        var delete = typeof(MainWindow).GetMethod("DeleteNote", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)delete.Invoke(window, [note])!;
        Assert.NotNull(store.GetNote(note.Id)!.DeletedAt);
        var undo = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "undo-deletion");
        Assert.True(undo.IsVisible); undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((store.GetNote(note.Id)!.DeletedAt != null || window.ActiveNoteId != note.Id) && DateTime.UtcNow < deadline)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Null(store.GetNote(note.Id)!.DeletedAt); Assert.Equal(note.Id, window.ActiveNoteId); Assert.False(undo.IsVisible);
        Assert.Equal("Delete and recover", Editor(window).Model.Text); window.Close();
    }

    [AvaloniaFact]
    public async Task NewTypingDuringCommittedSaveKeepsDirtyDraftUntilItsOwnAcknowledgement()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = store.CreateNote(RichDocument.Create("Start"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(note.Id);
        var editor = Editor(window); editor.Model.Select(editor.Model.Text.Length, editor.Model.Text.Length); editor.Model.InsertText(" first", autoformat: false);
        using var release = new ManualResetEventSlim();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var observed = 0;
        using var checkpoint = StorageCheckpoints.Begin(phase =>
        {
            if (phase != "atomic:before-commit" || Interlocked.Increment(ref observed) != 1) return;
            reached.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Save acknowledgement test was not released.");
        });
        var saving = window.SaveAll();
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            editor.Model.InsertText(" second", autoformat: false);
        }
        finally { release.Set(); }
        Assert.False(await saving);
        Assert.Equal("Start first", RichDocument.PlainText(store.GetNote(note.Id)!.Body));
        Assert.Equal("Start first second", editor.Model.Text);
        Assert.True(await window.SaveAll());
        Assert.Equal("Start first second", RichDocument.PlainText(store.GetNote(note.Id)!.Body));
        Assert.Equal(note.Revision + 2, store.GetNote(note.Id)!.Revision);
        window.Close();
    }

    [AvaloniaFact]
    public async Task QuickHandoffMovesTheActualEditorWithSelectionHistoryAndNewSaveOwner()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = store.CreateNote(RichDocument.Create("Original"));
        var main = new MainWindow(store, new Preferences { Appearance = "reference" });
        var quick = new MainWindow(store, new Preferences { Appearance = "reference" }, quick: true);
        main.Show(); quick.Show(); await main.Ready; await quick.OpenNote(note.Id);
        var original = Editor(quick); original.Model.Select(original.Model.Text.Length, original.Model.Text.Length);
        original.Model.InsertText(" before move", timestamp: 1, autoformat: false); original.Model.Select(3, 6);
        var selection = original.Model.Selection; var history = original.Model.History;
        Assert.True(original.Model.CanUndo);
        await quick.MoveEditorTo(main, note.Id);
        var moved = Editor(main); Assert.Same(original, moved); Assert.Equal(selection, moved.Model.Selection); Assert.Equal(history, moved.Model.History);
        Assert.Same(main, moved.Tag); Assert.False(quick.IsVisible); Assert.Equal(note.Id, main.ActiveNoteId);
        moved.Model.Select(moved.Model.Text.Length, moved.Model.Text.Length); moved.Model.BreakTyping();
        moved.Model.InsertText(" after move", timestamp: 5000, autoformat: false);
        Assert.True(await main.SaveAll());
        Assert.Equal("Original before move after move", RichDocument.PlainText(store.GetNote(note.Id)!.Body));
        moved.Undo(); Assert.Equal("Original before move", moved.Model.Text); Assert.True(await main.SaveAll());
        moved.Redo(); Assert.Equal("Original before move after move", moved.Model.Text); Assert.True(await main.SaveAll());
        main.Close();
        store.Dispose();
        using var durable = new LibraryStore(Path.Combine(temp.Root, "library"));
        Assert.Equal("Original before move after move", RichDocument.PlainText(durable.GetNote(note.Id)!.Body));
    }
}
