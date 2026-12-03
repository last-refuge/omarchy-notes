using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Interactivity;
using global::Avalonia.Media;
using global::Avalonia.Styling;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia;
using OmarchyNotes.Avalonia.Editor;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using OmarchyNotes.Exchange;
using Xunit;

namespace OmarchyNotes.App.Tests;

public sealed class NonEditorParityTests
{
    private sealed class Scratch : IDisposable
    {
        private readonly string? oldConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "avalonia-non-editor-" + Guid.NewGuid().ToString("N"));
        public Scratch() { Directory.CreateDirectory(Root); Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(Root, "config")); }
        public void Dispose() { Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", oldConfig); try { Directory.Delete(Root, true); } catch (IOException) { } }
    }
    private static RichNoteEditor Editor(MainWindow w) => Assert.Single(w.GetVisualDescendants().OfType<RichNoteEditor>());
    private static ListBox List(MainWindow w) => (ListBox)typeof(MainWindow).GetField("notes", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
    private static Task Invoke(MainWindow w, string name, params object?[] args) => (Task)typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, args)!;
    private static Button Button(MainWindow w, string id) => w.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == id);
    private static void Press(Window w, PhysicalKey key) { w.KeyPressQwerty(key, RawInputModifiers.None); w.KeyReleaseQwerty(key, RawInputModifiers.None); Dispatcher.UIThread.RunJobs(); }
    private static void Draw(Window w) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
    private static async Task Wait(Func<bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!done() && DateTime.UtcNow < end) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"version\":99,\"preferences\":{}}")]
    [InlineData("{\"UnknownFutureChoice\":true}")]
    public void DamagedOrFuturePreferencesAreNeverOverwritten(string original)
    {
        using var temp = new Scratch(); string path = Path.Combine(temp.Root, "preferences.json"); File.WriteAllText(path, original);
        Assert.ThrowsAny<Exception>(() => Preferences.Load(path));
        Assert.ThrowsAny<Exception>(() => new Preferences { NoteSize = 22 }.Save(path));
        Assert.Equal(original, File.ReadAllText(path)); Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }
    [Fact]
    public void IndependentPreferenceChangesMergeAndSymlinkTargetsStayUntouched()
    {
        using var temp = new Scratch(); string path = Path.Combine(temp.Root, "preferences.json"); new Preferences().Save(path);
        var a = Preferences.Load(path); var b = Preferences.Load(path);
        a.NoteFont = "mono"; a.Save(path); b.NoteSize = 25; b.Save(path);
        Assert.Equal("mono", Preferences.Load(path).NoteFont); Assert.Equal(25, Preferences.Load(path).NoteSize);
        if (!OperatingSystem.IsLinux()) return;
        string link = Path.Combine(temp.Root, "linked.json"); File.CreateSymbolicLink(link, path); var original = File.ReadAllBytes(path);
        Assert.Throws<IOException>(() => Preferences.Load(link));
        Assert.Throws<IOException>(() => new Preferences { NoteSize = 22 }.Save(link)); Assert.Equal(original, File.ReadAllBytes(path));
    }
    [Fact]
    public async Task QueuedPreferencesKeepNewestToggleAndLibrarySortAndRejectForeignView()
    {
        using var temp = new Scratch(); var prior = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", temp.Root);
        try
        {
            string library = Path.Combine(temp.Root, "library"); Directory.CreateDirectory(library);
            var prefs = new Preferences(); prefs.LoadLibraryView(library);
            prefs.FocusMode = true; var first = prefs.SaveQueued(library);
            prefs.FocusMode = false; prefs.Sort = "title"; prefs.CollapsedFolders.Add("folder-1"); var last = prefs.SaveQueued(library);
            await Task.WhenAll(first, last);
            var loaded = Preferences.Load(); Assert.False(loaded.FocusMode); Assert.Equal("edited", loaded.Sort);
            loaded.LoadLibraryView(library); Assert.Equal("title", loaded.Sort); Assert.Contains("folder-1", loaded.CollapsedFolders);
            string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(LibraryStore.CanonicalLibraryPath(library))));
            var path = Path.Combine(Profiles.ConfigDirectory, "library-views", key + ".json");
            var wrong = JsonNode.Parse(File.ReadAllText(path))!.AsObject(); wrong["library"] = Path.Combine(temp.Root, "other"); File.WriteAllText(path, wrong.ToJsonString());
            var preserved = File.ReadAllText(path);
            Assert.Throws<InvalidDataException>(() => loaded.LoadLibraryView(library));
            Assert.Throws<InvalidDataException>(() => loaded.SaveLibraryView(library)); Assert.Equal(preserved, File.ReadAllText(path));
        }
        finally { Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", prior); }
    }
    [Fact]
    public void ExistingLibraryValidationDoesNotCreateLibrariesAndChecksAssetBytes()
    {
        using var temp = new Scratch(); string empty = Path.Combine(temp.Root, "empty"); Directory.CreateDirectory(empty);
        Assert.Throws<IOException>(() => LibraryStore.InspectLibrary(empty)); Assert.Empty(Directory.GetFileSystemEntries(empty));
        string library = Path.Combine(temp.Root, "library"), assetPath;
        using (var store = new LibraryStore(library))
        {
            var note = store.CreateNote(); var source = Path.Combine(temp.Root, "file.txt"); File.WriteAllText(source, "verified attachment");
            var span = store.ImportAsset(note.Id, source, false); note.Body["blocks"]![0]!["spans"]!.AsArray().Add(span); store.Save(note);
            assetPath = store.AttachmentPath(span["attachment"]!.GetValue<string>());
            Assert.Throws<IOException>(() => LibraryStore.InspectLibrary(library));
        }
        var before = Directory.GetFiles(library, "*", SearchOption.AllDirectories).Order().ToArray();
        Assert.Equal(1, LibraryStore.InspectLibrary(library)["notes"]!.GetValue<long>());
        Assert.Equal(before, Directory.GetFiles(library, "*", SearchOption.AllDirectories).Order().ToArray());
        File.WriteAllText(assetPath, "corrupt"); Assert.Throws<IOException>(() => LibraryStore.InspectLibrary(library));
    }
    [Fact]
    public void BoundedSearchUsesHitContextAndLiveScopesInsteadOfLeadingBodyText()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var target = store.CreateNote(RichDocument.Create("Context note\n" + new string('x', 360) + " searchableuniqueterm final context"));
        var trash = store.CreateNote(RichDocument.Create("searchableuniqueterm deleted")); store.TrashChecked([new(trash.Id, trash.Revision)]);
        var page = store.QueryNotes("searchableunique"); var row = Assert.Single(page.Rows);
        Assert.Equal(target.Id, row.Id); Assert.Contains("searchableuniqueterm", row.Snippet); Assert.InRange(row.Snippet.Length, 1, 160);
        Assert.Equal(trash.Id, Assert.Single(store.QueryNotes("searchableunique", deleted: true).Rows).Id);
        Assert.Throws<ArgumentOutOfRangeException>(() => store.QueryNotes(limit: 201));
    }
    [AvaloniaFact]
    public async Task StaleInFlightSearchCannotReplaceRowsDuringTheNextDebounce()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        store.CreateNote(RichDocument.Create("alpha needle")); var beta = store.CreateNote(RichDocument.Create("beta needle"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.Ready;
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var blocking = Task.Run(() => store.RunAtomic(() => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); return true; }));
        await Task.Run(() => Assert.True(entered.Wait(TimeSpan.FromSeconds(5))));
        var search = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetAutomationId(t) == "search-notes");
        search.Text = "alpha"; var stale = window.RefreshNotes(); search.Text = "beta"; release.Set(); await blocking; await stale;
        Assert.NotEqual(new[] { "alpha needle" }, (List(window).ItemsSource as IEnumerable<NoteSummary>)!.Select(n => n.Title).ToArray());
        await window.RefreshNotes(); Assert.Equal(beta.Id, Assert.Single((IEnumerable<NoteSummary>)List(window).ItemsSource!).Id); window.Close();
    }
    [AvaloniaFact]
    public async Task PagingBackfillsAllRowsAndSortLabelTracksTheChosenSort()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        store.RunAtomic(() => { for (int i = 0; i < 405; i++) store.CreateNote(RichDocument.Create("Row " + i.ToString("D3"))); return true; });
        var prefs = new Preferences { Appearance = "reference", Sort = "title" }; var window = new MainWindow(store, prefs); window.Show(); await window.Ready;
        Assert.Equal(200, List(window).ItemCount);
        Button(window, "more-results").RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent)); await Wait(() => List(window).ItemCount == 400);
        Button(window, "more-results").RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent)); await Wait(() => List(window).ItemCount == 405);
        Assert.False(Button(window, "more-results").IsVisible);
        var sort = Button(window, "sort-notes"); sort.RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent)); Assert.Equal("Sort: edited", sort.Content); await prefs.FlushPendingWrites(); window.Close();
    }
    [AvaloniaFact]
    public async Task FolderTreeKeysExpandCollapseAndNavigateWithoutChangingTheEditor()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var parent = store.CreateFolder("Parent"); var child = store.CreateFolder("Child", parent.Id); store.CreateNote(RichDocument.Create("Existing writing"));
        var prefs = new Preferences { Appearance = "reference" }; prefs.CollapsedFolders.Add(parent.Id);
        var window = new MainWindow(store, prefs); window.Show(); await window.Ready; Draw(window); var original = Editor(window);
        Button(window, "folder-" + parent.Id).Focus(); Press(window, PhysicalKey.ArrowRight); await Wait(() => window.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "folder-" + child.Id)); Draw(window);
        Press(window, PhysicalKey.ArrowRight); Assert.Equal("folder-" + child.Id, AutomationProperties.GetAutomationId((Control)window.FocusManager!.GetFocusedElement()!));
        Press(window, PhysicalKey.ArrowLeft); Assert.Equal("folder-" + parent.Id, AutomationProperties.GetAutomationId((Control)window.FocusManager.GetFocusedElement()!));
        Press(window, PhysicalKey.ArrowLeft); await Wait(() => !window.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "folder-" + child.Id)); Draw(window);
        Press(window, PhysicalKey.Home); Assert.Equal("all-notes", AutomationProperties.GetAutomationId((Control)window.FocusManager.GetFocusedElement()!));
        Press(window, PhysicalKey.End); Assert.Equal("folder-" + parent.Id, AutomationProperties.GetAutomationId((Control)window.FocusManager.GetFocusedElement()!));
        var disclosure = Button(window, "collapse-folder-" + parent.Id); Assert.False(disclosure.Focusable);
        disclosure.RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent)); await Wait(() => window.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "folder-" + child.Id)); Draw(window);
        Assert.Equal("folder-" + parent.Id, AutomationProperties.GetAutomationId((Control)window.FocusManager.GetFocusedElement()!));
        Assert.Same(original, Editor(window)); await prefs.FlushPendingWrites(); window.Close();
    }
    [AvaloniaFact]
    public async Task PinAcknowledgementCannotReidentifyAnEditorMovedFromQuickNote()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var a = store.CreateNote(RichDocument.Create("Pin original")); var b = store.CreateNote(RichDocument.Create("Quick destination"));
        var main = new MainWindow(store, new Preferences { Appearance = "reference" }); var quick = new MainWindow(store, new Preferences { Appearance = "reference" }, quick: true);
        main.Show(); quick.Show(); await main.OpenNote(a.Id); await quick.OpenNote(b.Id);
        using var release = new ManualResetEventSlim(); var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int seen = 0;
        using var checkpoint = StorageCheckpoints.Begin(phase => { if (phase == "atomic:before-commit" && Interlocked.Increment(ref seen) == 1) { reached.TrySetResult(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); } });
        var pinning = Invoke(main, "TogglePin"); await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task moving;
        try { moving = quick.MoveEditorTo(main, b.Id); Assert.Equal(b.Id, main.ActiveNoteId); }
        finally { release.Set(); }
        await Task.WhenAll(pinning, moving); Assert.Equal(b.Id, main.ActiveNoteId);
        Editor(main).Model.InsertText(" retained", autoformat: false); Assert.True(await main.SaveAll());
        Assert.True(store.GetNote(a.Id)!.Pinned); Assert.Equal("Pin original", RichDocument.PlainText(store.GetNote(a.Id)!.Body)); Assert.Contains("retained", RichDocument.PlainText(store.GetNote(b.Id)!.Body)); main.Close();
    }
    [AvaloniaFact]
    public async Task LinkDialogRefusesASelectionRedirectedByLaunchNavigation()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var a = store.CreateNote(RichDocument.Create("Origin")); var b = store.CreateNote(RichDocument.Create("Destination"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(a.Id);
        var linking = Invoke(window, "LinkDialog"); var dialog = Assert.Single(window.OwnedWindows);
        await window.OpenNote(b.Id); dialog.Close("https://example.com");
        await Assert.ThrowsAsync<InvalidOperationException>(() => linking);
        Assert.Equal(b.Id, window.ActiveNoteId); Assert.DoesNotContain("href", Editor(window).Document.ToJsonString()); Assert.Equal("Origin", RichDocument.PlainText(store.GetNote(a.Id)!.Body)); window.Close();
    }
    [AvaloniaFact]
    public async Task SuppliedLightPaletteKeepsSearchAndEditorSelectionWithoutReloadingReference()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library")); store.CreateNote(RichDocument.Create("A selected document"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.Ready;
        var editor = Editor(window); editor.Model.Select(2, 7); var selection = editor.Model.Selection;
        var search = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetAutomationId(t) == "search-notes"); search.Text = "selected"; search.Focus();
        var next = new Palette(0xfffef0, 0x252525, 0x663399); window.RefreshAppearance(next); Draw(window);
        Assert.Equal(ThemeVariant.Light, window.RequestedThemeVariant); Assert.Equal(Color.FromRgb(255, 254, 240), Assert.IsType<SolidColorBrush>(window.Background).Color);
        Assert.Same(editor, Editor(window)); Assert.Equal(selection, editor.Model.Selection);
        var replacement = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetAutomationId(t) == "search-notes"); Assert.Equal("selected", replacement.Text); Assert.True(replacement.IsFocused); window.Close();
    }
    [AvaloniaFact]
    public async Task ActualLeafMouseFocusAndTypingSurviveAutosaveAndListRefresh()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library")); var note = store.CreateNote();
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.Ready; Draw(window);
        var editor = Editor(window); var box = Assert.Single(editor.GetVisualDescendants().OfType<TextBox>());
        var point = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Draw(window); Assert.True(box.IsFocused);
        window.KeyTextInput("n"); var caret = editor.Model.Selection;
        await Wait(() => RichDocument.PlainText(store.GetNote(note.Id)!.Body) == "n"); await window.RefreshNotes(); Draw(window);
        Assert.Same(editor, Editor(window)); Assert.True(box.IsFocused); Assert.Equal(caret, editor.Model.Selection);
        window.KeyTextInput("ihao"); Assert.Equal("nihao", editor.Model.Text); Assert.True(await window.SaveAll()); window.Close();
    }
    [AvaloniaFact]
    public async Task SaveCopyPreservesConflictedOriginalAndRemapsAttachmentOwnership()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = store.CreateNote(RichDocument.Create("Original")); var file = Path.Combine(temp.Root, "asset.txt"); File.WriteAllText(file, "recovery asset bytes");
        var attachment = store.ImportAsset(note.Id, file, false); note.Body["blocks"]![0]!["spans"]!.AsArray().Add(attachment); note.Body["future"] = new JsonObject { ["kept"] = 7 }; note = store.Save(note);
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(note.Id);
        var editor = Editor(window); editor.Model.InsertText(" unsaved", autoformat: false);
        var external = store.GetNote(note.Id)!; external.Body["external"] = true; store.Save(external);
        Assert.False(await window.SaveAll()); await Invoke(window, "SaveDraftCopy");
        Assert.NotEqual(note.Id, window.ActiveNoteId); Assert.True(await window.SaveAll());
        var copy = store.GetNote(window.ActiveNoteId!)!; Assert.Contains("unsaved", RichDocument.PlainText(copy.Body)); Assert.Equal(7, copy.Body["future"]!["kept"]!.GetValue<int>());
        Assert.True(store.GetNote(note.Id)!.Body["external"]!.GetValue<bool>()); Assert.DoesNotContain("unsaved", RichDocument.PlainText(store.GetNote(note.Id)!.Body));
        var copiedId = Assert.Single(RichDocument.References(copy.Body, "attachment")); Assert.NotEqual(attachment["attachment"]!.GetValue<string>(), copiedId);
        Assert.Equal("recovery asset bytes", File.ReadAllText(store.AttachmentPath(copiedId)));
        editor.Model.InsertText(" after copy", autoformat: false); Assert.True(await window.SaveAll()); Assert.Contains("after copy", RichDocument.PlainText(store.GetNote(copy.Id)!.Body)); window.Close();
    }
    [AvaloniaFact]
    public async Task SaveCopyAcknowledgementDoesNotClearNewerTyping()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = store.CreateNote(RichDocument.Create("Original")); var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(note.Id);
        var editor = Editor(window); editor.Model.InsertText(" snapshot", autoformat: false);
        using var release = new ManualResetEventSlim(); var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int seen = 0;
        using var checkpoint = StorageCheckpoints.Begin(phase => { if (phase == "atomic:before-commit" && Interlocked.Increment(ref seen) == 1) { reached.TrySetResult(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); } });
        var copying = Invoke(window, "SaveDraftCopy");
        try { await reached.Task.WaitAsync(TimeSpan.FromSeconds(5)); editor.Model.InsertText(" newer", autoformat: false); }
        finally { release.Set(); }
        await copying; Assert.Equal(note.Id, window.ActiveNoteId); Assert.Contains("newer", editor.Model.Text);
        var snapshot = Assert.Single(store.ListNotes(), n => n.Id != note.Id); Assert.Contains("snapshot", RichDocument.PlainText(snapshot.Body)); Assert.DoesNotContain("newer", RichDocument.PlainText(snapshot.Body));
        Assert.True(await window.SaveAll()); Assert.Contains("newer", RichDocument.PlainText(store.GetNote(note.Id)!.Body)); window.Close();
    }
    [Fact]
    public void RecoveryBundleKeepsExactUnsavedUnknownDataAndMediaAndCleansCancelledPublication()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = store.CreateNote(RichDocument.Create("Saved")); var file = Path.Combine(temp.Root, "asset.txt"); File.WriteAllText(file, "unsaved recovery asset");
        var attachment = store.ImportAsset(note.Id, file, false); var draft = RichDocument.Clone(note.Body); draft["future"] = new JsonObject { ["kept"] = "unknown" }; draft["blocks"]![0]!["spans"]!.AsArray().Add(attachment);
        string output = Path.Combine(temp.Root, "recovery"); store.ExportRecovery([note with { Body = draft }], output);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "recovery.json")))!;
        Assert.True(JsonNode.DeepEquals(draft, manifest["notes"]![0]!["body"])); Assert.Equal(1, manifest["omarchy_notes_recovery"]!.GetValue<int>());
        var metadata = Assert.Single(manifest["attachments"]!.AsArray()); string hash = metadata!["blob_hash"]!.GetValue<string>();
        Assert.Equal("unsaved recovery asset", File.ReadAllText(Path.Combine(output, "blobs", hash[..2], hash))); Assert.DoesNotContain("future", store.GetNote(note.Id)!.Body.ToJsonString());
        var original = File.ReadAllBytes(Path.Combine(output, "recovery.json")); Assert.Throws<IOException>(() => store.ExportRecovery([note], output)); Assert.Equal(original, File.ReadAllBytes(Path.Combine(output, "recovery.json")));
        using var cancellation = new CancellationTokenSource(); string cancelled = Path.Combine(temp.Root, "cancelled");
        using var context = OperationCancellation.Begin(cancellation.Token);
        using var checkpoint = StorageCheckpoints.Begin(phase => { if (phase == "publish:before") cancellation.Cancel(); });
        Assert.Throws<OperationCanceledException>(() => store.ExportRecovery([note with { Body = draft }], cancelled)); Assert.False(Directory.Exists(cancelled)); Assert.Empty(Directory.GetDirectories(temp.Root, "*.partial"));
    }

    [Fact]
    public void ExistingLibraryInspectionIncludesCopiedWalWithoutCreatingSourceSidecars()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "owner"));
        var note = store.CreateNote(RichDocument.Create("Only committed in WAL")); string copy = Path.Combine(temp.Root, "copied"); Directory.CreateDirectory(copy);
        store.RunAtomic(() => { foreach (var suffix in new[] { "", "-wal" }) File.Copy(Path.Combine(store.Root, "library.sqlite3" + suffix), Path.Combine(copy, "library.sqlite3" + suffix)); return true; });
        var before = Directory.GetFiles(copy).ToDictionary(p => p, p => SHA256.HashData(File.ReadAllBytes(p)));
        Assert.Equal(1, LibraryStore.InspectLibrary(copy)["notes"]!.GetValue<long>());
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(copy).Order()); foreach (var (path, hash) in before) Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
        Assert.False(File.Exists(Path.Combine(copy, "library.sqlite3-shm"))); Assert.Equal(note.Id, store.GetNote(note.Id)!.Id);
    }
    [Fact]
    public void LibraryExportBoundsUnicodeFilenamesByBytesAndDeduplicatesAssetsByHash()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var title = string.Concat(Enumerable.Repeat("🙂", 70)); var a = store.CreateNote(RichDocument.Create(title)); var b = store.CreateNote(RichDocument.Create("Second attachment name"));
        foreach (var (note, extension) in new[] { (a, ".txt"), (b, ".bin") })
        {
            string source = Path.Combine(temp.Root, "same-bytes" + extension); File.WriteAllText(source, "shared immutable bytes");
            var span = store.ImportAsset(note.Id, source, false); note.Body["blocks"]![0]!["spans"]!.AsArray().Add(span); store.Save(note);
        }
        var destination = Path.Combine(temp.Root, "export"); DocumentExchange.ExportLibrary(store, destination);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(destination, "manifest.json")))!;
        var rows = manifest["notes"]!.AsArray(); Assert.Equal(2, rows.Count);
        foreach (var row in rows) { string name = row!["file"]!.GetValue<string>(); Assert.InRange(Encoding.UTF8.GetByteCount(name), 1, 181); Assert.True(File.Exists(Path.Combine(destination, name))); }
        var asset = Assert.Single(Directory.GetFiles(Path.Combine(destination, "assets"))); Assert.Equal("shared immutable bytes", File.ReadAllText(asset));
        foreach (var row in rows) Assert.Contains(Path.GetFileName(asset), File.ReadAllText(Path.Combine(destination, row!["file"]!.GetValue<string>())));
        Assert.Equal(title, store.GetNote(a.Id)!.Title);
    }

    [AvaloniaFact]
    public async Task LinkedNavigationReturnsToTheOriginalSelectionAndSavesTheDestinationDraft()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var origin = store.CreateNote(RichDocument.Create("Alpha original")); var destination = store.CreateNote(RichDocument.Create("Beta destination"));
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(origin.Id);
        var first = Editor(window); first.Model.Select(2, 6); var selection = first.Model.Selection;
        await Invoke(window, "ActivateLink", "note://" + destination.Id); Assert.Equal(destination.Id, window.ActiveNoteId); Assert.True(Button(window, "back-from-link").IsVisible);
        Editor(window).Model.InsertText(" destination draft", autoformat: false); await Invoke(window, "BackFromLinkedNote");
        Assert.Equal(origin.Id, window.ActiveNoteId); Assert.Same(first, Editor(window)); Assert.Equal(selection, first.Model.Selection); Assert.False(Button(window, "back-from-link").IsVisible);
        Assert.Contains("destination draft", RichDocument.PlainText(store.GetNote(destination.Id)!.Body)); window.Close();
    }
    [AvaloniaFact]
    public async Task NoteLinkChooserPagesPastTwoHundredAndSearchesFolderAndTitleSubstrings()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library")); var folder = store.CreateFolder("Études Archive");
        var origin = store.CreateNote(RichDocument.Create("Source"));
        store.RunAtomic(() => { for (int i = 0; i < 207; i++) store.CreateNote(RichDocument.Create("World plan " + i), folder.Id); return true; });
        Assert.Equal(200, store.QueryLinkTargets("orld").Rows.Count); Assert.True(store.QueryLinkTargets("ÉTUDES").HasMore); Assert.Equal(7, store.QueryLinkTargets("archive", offset: 200).Rows.Count);
        var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(origin.Id);
        var choosing = Invoke(window, "NoteLinkDialog"); var dialog = Assert.Single(window.OwnedWindows); var list = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>());
        await Wait(() => list.ItemCount == 200);
        var more = dialog.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "more-note-links"); Assert.True(more.IsVisible);
        more.RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent)); await Wait(() => list.ItemCount == 207); Assert.False(more.IsVisible); dialog.Close(); await choosing;
        Assert.DoesNotContain("href", Editor(window).Document.ToJsonString()); window.Close();
    }
    [AvaloniaFact]
    public async Task UnavailableRelatedLinkSelectsAndRepairsOnlyItsOriginalTextWithUndo()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library")); var missing = Guid.NewGuid().ToString();
        var body = RichDocument.Create(); body["blocks"]![0]!["spans"] = new JsonArray(new JsonObject { ["text"] = "missing", ["href"] = "note://" + missing, ["future"] = "keep" }, new JsonObject { ["text"] = "neighbor", ["href"] = "https://example.com" });
        var note = store.CreateNote(body); var window = new MainWindow(store, new Preferences { Appearance = "reference" }); window.Show(); await window.OpenNote(note.Id);
        var related = Invoke(window, "RelatedNotes"); await Wait(() => window.OwnedWindows.Count == 1); var dialog = window.OwnedWindows[0];
        dialog.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "related-note-" + missing).RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent)); await related;
        await Wait(() => window.OwnedWindows.Any(w => w.Title == "Unavailable note link")); var repair = window.OwnedWindows.Single(w => w.Title == "Unavailable note link");
        Assert.Equal((0, 7), Editor(window).Model.Range);
        repair.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Remove link").RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
        await Wait(() => Editor(window).Document["blocks"]![0]!["spans"]![0]!["href"] == null);
        var spans = Editor(window).Document["blocks"]![0]!["spans"]!.AsArray(); Assert.Equal("https://example.com", spans[1]!["href"]!.GetValue<string>()); Assert.Equal("keep", spans[0]!["future"]!.GetValue<string>());
        Editor(window).Undo(); Assert.True(JsonNode.DeepEquals(body, Editor(window).Document)); Assert.True(await window.SaveAll()); window.Close();
    }

    [AvaloniaFact]
    public async Task SettingsApplyUpdatesBothWindowsPersistsChoicesAndRestoresWritingFocus()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library")); store.CreateNote(RichDocument.Create("Presentation keeps this writing"));
        var prefs = new Preferences { Appearance = "reference" }; prefs.LoadLibraryView(store.Root);
        var main = new MainWindow(store, prefs, appearanceOverride: "reference"); var quick = new MainWindow(store, prefs, quick: true);
        main.Show(); quick.Show(); await main.Ready; await quick.Ready; Draw(main); Draw(quick); main.Activate(); Editor(main).FocusWriting(); Draw(main);
        Assert.True(Editor(main).IsKeyboardFocusWithin, "The initial writing focus must be established before opening Settings.");
        var app = global::OmarchyNotes.Avalonia.App.CurrentNotes!; var mainField = typeof(global::OmarchyNotes.Avalonia.App).GetField("main", BindingFlags.NonPublic | BindingFlags.Instance)!; var quickField = typeof(global::OmarchyNotes.Avalonia.App).GetField("quick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var oldMain = mainField.GetValue(app); var oldQuick = quickField.GetValue(app); mainField.SetValue(app, main); quickField.SetValue(app, quick);
        try
        {
            var editing = Invoke(main, "SettingsPage"); var dialog = Assert.Single(main.OwnedWindows);
            Control Setting(string id) => dialog.GetVisualDescendants().OfType<Control>().Single(c => AutomationProperties.GetAutomationId(c) == "setting-" + id);
            ((ComboBox)Setting("appearance")).SelectedIndex = 2; ((ComboBox)Setting("writing-font")).SelectedIndex = 2; ((NumericUpDown)Setting("writing-size")).Value = 23;
            ((NumericUpDown)Setting("sidebar-width")).Value = 280; ((NumericUpDown)Setting("note-list-width")).Value = 400;
            dialog.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "apply-preferences").RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
            Draw(main); Draw(quick);
            Assert.Equal(23, Editor(main).WritingFontSize); Assert.Equal(23, Editor(quick).WritingFontSize); Assert.Contains("monospace", Editor(quick).WritingFontFamily.ToString());
            Assert.Equal(ThemeVariant.Dark, main.RequestedThemeVariant); Assert.Equal(ThemeVariant.Light, quick.RequestedThemeVariant);
            await prefs.FlushPendingWrites(); var saved = Preferences.Load(); Assert.Equal("light", saved.Appearance); Assert.Equal("mono", saved.NoteFont); Assert.Equal(23, saved.NoteSize); Assert.Equal(280, saved.SidebarWidth); Assert.Equal(400, saved.ListWidth);
            dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Done").RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent)); await editing; Draw(main);
            Assert.True(Editor(main).IsKeyboardFocusWithin); Assert.Equal("Presentation keeps this writing", Editor(main).Model.Text);
        }
        finally { mainField.SetValue(app, oldMain); quickField.SetValue(app, oldQuick); foreach (var dialog in main.OwnedWindows.ToArray()) dialog.Close(); quick.Close(); main.Close(); }
    }

}
