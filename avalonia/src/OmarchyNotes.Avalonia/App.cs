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
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Program.Store != null)
        {
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            try { preferences = Preferences.Load(); }
            catch (Exception e) { Console.Error.WriteLine("Using default preferences: " + e.Message); }
            try { preferences.LoadLibraryView(Program.Store.Root); } catch (Exception e) { Console.Error.WriteLine("Folder view settings could not be loaded: " + e.Message); }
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
    public void OpenMain(string? id = null, bool create = false)
    {
        if (Program.Store == null) return;
        if (main == null)
        {
            main = new MainWindow(Program.Store, preferences, appearanceOverride: Program.Options.Appearance);
            main.Closed += (_, _) => main = null;
            var opened = main;
            main.Opened += async (_, _) => { try { await opened.Ready; if (create) await opened.NewNote(); else if (id != null) await opened.OpenNote(id); } catch (Exception e) { Console.Error.WriteLine(e.Message); } };
            main.Show();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime) lifetime.MainWindow = main;
        }
        else
        {
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
            main.Activate();
            if (create) _ = main.NewNote(); else if (id != null) _ = main.OpenNote(id);
        }
    }
    public void OpenQuick()
    {
        if (Program.Store == null) return;
        if (quick == null)
        {
            quick = new MainWindow(Program.Store, preferences, true, Program.Options.Appearance);
            quick.Closed += (_, _) => quick = null;
            quick.Show();
        }
        else { if (quick.WindowState == WindowState.Minimized) quick.WindowState = WindowState.Normal; quick.Activate(); }
    }
    public async Task<bool> FlushOtherWindows(MainWindow except)
    {
        foreach (var window in new[] { main, quick }.Where(w => w != null && w != except)) if (!await window!.SaveAll()) return false;
        return true;
    }
    public void RefreshMain() { if (main != null) _ = main.RefreshNotes(); }
}
