using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Controls.ApplicationLifetimes;
using global::Avalonia.Themes.Fluent;
using global::Avalonia.Threading;
using OmarchyNotes.Avalonia.Platform;

namespace OmarchyNotes.Avalonia;

public sealed class App : Application
{
    public static App? CurrentNotes => Current as App;
    private MainWindow? main, quick;
    private Preferences preferences = new();
    private DispatcherTimer? themeTimer;
    private bool themeReading;
    private string? preferenceWarning;
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Program.Store != null)
        {
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            try { preferences = Preferences.Load(); }
            catch (Exception e) { preferenceWarning = "Using default preferences. The original settings were preserved: " + e.Message; Console.Error.WriteLine(preferenceWarning); }
            try { preferences.LoadLibraryView(Program.Store.Root); } catch (Exception e) { preferenceWarning = "Folder view settings were preserved and could not be loaded: " + e.Message; Console.Error.WriteLine(preferenceWarning); }
            if (Program.Options.Quick) OpenQuick(); else OpenMain(Program.Options.NoteId, Program.Options.New);
            desktop.MainWindow = main ?? quick;
            themeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            themeTimer.Tick += async (_, _) =>
            {
                if (themeReading || main?.FollowsOmarchy != true && quick?.FollowsOmarchy != true) return;
                themeReading = true;
                try { var palette = await Task.Run(() => Palette.Load("omarchy")); if (main?.FollowsOmarchy == true) main.RefreshAppearance(palette); if (quick?.FollowsOmarchy == true) quick.RefreshAppearance(palette); }
                finally { themeReading = false; }
            };
            themeTimer.Start(); desktop.Exit += (_, _) => themeTimer.Stop();
        }
        base.OnFrameworkInitializationCompleted();
    }
    public async void OpenMain(string? id = null, bool create = false)
    {
        try { await OpenMainAsync(id, create); }
        catch (Exception e) { main?.ReportStatus(e.Message); Console.Error.WriteLine(e.Message); }
    }
    public async Task<System.Text.Json.Nodes.JsonObject> OpenMainAsync(string? id = null, bool create = false)
    {
        if (Program.Store == null) throw new InvalidOperationException("The library owner is not ready.");
        if (id != null && quick?.ActiveNoteId == id && quick.HasComposition) throw new InvalidOperationException("Finish text composition in Quick Note before moving it into Notes.");
        if (id != null)
        {
            var note = await Task.Run(() => Program.Store.GetNote(id));
            if (note == null || note.DeletedAt != null) throw new InvalidOperationException("That note is unavailable. No window selection changed.");
        }
        if (main == null)
        {
            var created = new MainWindow(Program.Store, preferences, appearanceOverride: Program.Options.Appearance);
            main = created;
            created.Closed += (_, _) => { if (ReferenceEquals(main, created)) main = null; };
            created.Show();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime) lifetime.MainWindow = created;
        }
        var target = main;
        await target.Ready;
        if (preferenceWarning != null) target.ReportStatus(preferenceWarning);
        if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
        target.Activate();
        if (create)
        {
            var before = target.ActiveNoteId;
            await target.NewNote();
            if (target.ActiveNoteId == null || target.ActiveNoteId == before) throw new InvalidOperationException("A new saved note could not be opened. The existing draft is retained.");
        }
        else if (id != null)
        {
            await target.OpenNote(id);
            if (target.ActiveNoteId != id) throw new InvalidOperationException("The note could not be opened. Resolve the current draft before switching.");
        }
        return new() { ["window"] = "main", ["note_id"] = target.ActiveNoteId };
    }
    public async void OpenQuick()
    {
        try { await OpenQuickAsync(); }
        catch (Exception e) { main?.ReportStatus(e.Message); Console.Error.WriteLine(e.Message); }
    }
    public async Task<System.Text.Json.Nodes.JsonObject> OpenQuickAsync()
    {
        if (Program.Store == null) throw new InvalidOperationException("The library owner is not ready.");
        if (quick == null)
        {
            var created = new MainWindow(Program.Store, preferences, true, Program.Options.Appearance);
            quick = created;
            created.Closed += (_, _) => { if (ReferenceEquals(quick, created)) quick = null; };
            created.Show();
        }
        var target = quick;
        await target.Ready;
        if (preferenceWarning != null) target.ReportStatus(preferenceWarning);
        if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
        target.Activate();
        return new() { ["window"] = "quick", ["note_id"] = target.ActiveNoteId };
    }
    public async Task<bool> HandoffQuickTo(MainWindow destination, string id)
    {
        if (quick == null || ReferenceEquals(quick, destination) || quick.ActiveNoteId != id) return false;
        await quick.MoveEditorTo(destination, id);
        return true;
    }
    public async Task<bool> FlushOtherWindows(MainWindow except)
    {
        foreach (var window in new[] { main, quick }.Where(w => w != null && w != except)) if (!await window!.SaveAll()) return false;
        return true;
    }
    private readonly SemaphoreSlim deletionGate = new(1, 1);
    internal async Task<T> WithDeletionMutation<T>(MainWindow initiating, Func<Task<T>> operation)
    {
        await deletionGate.WaitAsync();
        var windows = new[] { main, quick, initiating }.OfType<MainWindow>().Distinct().ToArray();
        var enabled = windows.Select(w => w.IsEnabled).ToArray();
        try
        {
            foreach (var window in windows) window.IsEnabled = false;
            foreach (var window in windows)
                if (!await window.SaveAll()) throw new InvalidOperationException("Save all writing and finish composition before deleting notes.");
            return await operation();
        }
        finally
        {
            for (var i = 0; i < windows.Length; i++) windows[i].IsEnabled = enabled[i];
            deletionGate.Release();
        }
    }
    internal void InvalidateDeletedNotes(MainWindow initiating, IEnumerable<string> ids)
    {
        var deleted = ids.ToArray();
        foreach (var window in new[] { main, quick, initiating }.OfType<MainWindow>().Distinct()) window.InvalidateDeletedSessions(deleted);
    }
    public void RefreshMain() { if (main != null) _ = main.RefreshNotes(); }
    internal MainWindow[] RecoveryWindows(MainWindow initiating) => new[] { main, quick, initiating }.OfType<MainWindow>().Distinct().ToArray();
    internal void RefreshPresentation(MainWindow initiating)
    {
        foreach (var window in new[] { main, quick }.OfType<MainWindow>().Where(w => w != initiating)) window.ApplyPresentation();
    }
    internal void RefreshQuotationAvailability(MainWindow initiating)
    {
        foreach (var window in new[] { main, quick }.OfType<MainWindow>().Where(w => w != initiating)) window.RefreshQuotationAvailability();
    }
}
