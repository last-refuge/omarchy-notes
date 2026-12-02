using global::Avalonia;
using global::Avalonia.Threading;
using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia;

public static class Program
{
    public static LaunchOptions Options { get; private set; } = new();
    public static LibraryStore? Store { get; private set; }
    private static InstanceServer? instance;
    [STAThread]
    public static int Main(string[] args)
    {
        string? demoRoot = null, captureIdentifier = null;
        try
        {
            Options = LaunchOptions.Parse(args);
            if (Options.Help) { Console.WriteLine(Help); return 0; }
            if (Options.Version) { Console.WriteLine("omarchy-notes-avalonia 0.1.0 (Rust 1.1.0 parity implementation)"); return 0; }
            if (Options.InspectBackup is { } inspect) { Console.WriteLine(LibraryStore.InspectBackup(inspect)); return 0; }
            var root = Profiles.SafeLibrary(Options.DataDirectory);
            if (Options.Restore is { } restore) { LibraryStore.RestoreBackup(restore, root); Console.WriteLine(root); return 0; }
            if (Options.CaptureStatus is { } receiptId)
            {
                var receipt = LibraryStore.InspectCaptureStatus(root, receiptId);
                if (receipt["status"]?.GetValue<string>() != "saved") throw new InvalidOperationException($"No committed capture found for {receiptId} at the time of this check. A running request may still finish. Retry only with this request ID and original text.");
                ReportReceipt(receipt); return 0;
            }
            if (Options.NoteId != null && !File.Exists(Path.Combine(root, "library.sqlite3"))) throw new IOException("That library does not exist. No note was opened.");
            if (Options.Demo)
            {
                demoRoot = Path.Combine(Path.GetTempPath(), "omarchy-notes-avalonia-demo-" + Guid.NewGuid().ToString("N"));
                root = demoRoot;
            }
            var text = Options.Capture == "-" ? ReadInput() : Options.Capture;
            captureIdentifier = text != null ? Options.RequestId ?? Guid.NewGuid().ToString() : null;
            if (captureIdentifier != null) Console.Error.WriteLine("Capture request: " + captureIdentifier);
            if (Options.FailSaves && File.Exists(InstanceServer.SocketPath(root))) throw new InvalidOperationException("The running owner's failure mode is unchanged. Close it and start this library with --simulate-save-failure.");
            var request = new JsonObject { ["command"] = text != null ? "capture" : Options.CaptureStatus != null ? "capture-status" : "launch", ["text"] = text, ["requestId"] = captureIdentifier, ["quick"] = Options.Quick, ["new"] = Options.New, ["note"] = Options.NoteId };
            LibraryStore? owned = null;
            var ownershipDeadline = System.Diagnostics.Stopwatch.StartNew();
            while (owned == null)
            {
                if (Options.Backup == null)
                {
                    // Retry only after a definitive "not delivered" result plus owner contention.
                    // Ambiguous transport errors propagate; a capture retry keeps its durable ID.
                    var reply = InstanceServer.TrySend(root, request).GetAwaiter().GetResult();
                    if (reply != null)
                    {
                        if (reply["ok"]?.GetValue<bool>() != true) throw new InvalidOperationException(reply["error"]?.GetValue<string>() ?? "The running app rejected the request.");
                        if (text != null) ReportReceipt(reply["receipt"]!.AsObject());
                        return 0;
                    }
                }
                try { owned = new LibraryStore(root, Options.FailSaves); }
                catch (LibraryBusyException) when (ownershipDeadline.Elapsed < TimeSpan.FromSeconds(3)) { Thread.Sleep(40); }
            }
            using var store = owned; Store = store;
            if (text != null) { ReportReceipt(store.CaptureCommitted(text, captureIdentifier)); return 0; }
            if (Options.Backup is { } backup) { store.Backup(backup); Console.WriteLine(backup); return 0; }
            if (Options.Demo) SeedDemo(store);
            if (Options.NoteId is { } selectedId) { var selected = store.GetNote(selectedId); if (selected == null || selected.DeletedAt != null) throw new InvalidOperationException("That note is unavailable. No window was opened."); }
            instance = new InstanceServer(root, async value =>
            {
                switch (value["command"]?.GetValue<string>())
                {
                    case "capture":
                        var committed = await Task.Run(() => store.CaptureCommitted(value["text"]?.GetValue<string>() ?? "", value["requestId"]?.GetValue<string>()));
                        Dispatcher.UIThread.Post(() => App.CurrentNotes?.RefreshMain());
                        return new JsonObject { ["ok"] = true, ["receipt"] = committed };
                    case "capture-status":
                        var receipt = await Task.Run(() => store.CaptureStatus(value["requestId"]!.GetValue<string>()));
                        return new JsonObject { ["ok"] = true, ["receipt"] = receipt?.DeepClone() };
                    case "launch":
                        var opened = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                        Dispatcher.UIThread.Post(async () =>
                        {
                            try
                            {
                                var app = App.CurrentNotes ?? throw new InvalidOperationException("The application is not ready.");
                                var target = value["quick"]?.GetValue<bool>() == true
                                    ? await app.OpenQuickAsync()
                                    : await app.OpenMainAsync(value["note"]?.GetValue<string>(), value["new"]?.GetValue<bool>() == true);
                                opened.TrySetResult(new JsonObject { ["ok"] = true, ["opened"] = target });
                            }
                            catch (Exception error) { opened.TrySetException(error); }
                        });
                        try { return await opened.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
                        catch (TimeoutException) { throw new InvalidOperationException("The window request was not confirmed before its deadline; it may still complete."); }
                    default: throw new InvalidDataException("Unknown local request.");
                }
            });
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime([]);
        }
        catch (Exception e) { Console.Error.WriteLine("Omarchy Notes (Avalonia): " + e.Message); if (captureIdentifier != null) Console.Error.WriteLine($"Check --capture-status {captureIdentifier} before retrying. Retry the original text with --request-id {captureIdentifier} to avoid duplicates."); return 1; }
        finally
        {
            instance?.Dispose(); instance = null; Store = null;
            if (demoRoot != null) { try { Directory.Delete(demoRoot, true); } catch (IOException) { } }
        }
    }
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().With(new X11PlatformOptions { WmClass = Profiles.ApplicationId, EnableIme = true }).LogToTrace();
    private static void ReportReceipt(JsonObject receipt) => Console.WriteLine($"Saved note {receipt["note_id"]!.GetValue<string>()}\nCapture request {receipt["request_id"]!.GetValue<string>()}");
    private static string ReadInput()
    {
        using var stream = Console.OpenStandardInput(); using var output = new MemoryStream(); var buffer = new byte[8192];
        int length; while ((length = stream.Read(buffer)) > 0) { if (output.Length + length > 32 * 1024 * 1024) throw new InvalidDataException("Capture exceeds 32 MiB."); output.Write(buffer, 0, length); }
        return new System.Text.UTF8Encoding(false, true).GetString(output.ToArray());
    }
    private static void SeedDemo(LibraryStore store)
    {
        var projects = store.CreateFolder("Projects"); store.CreateFolder("Ideas", projects.Id);
        var doc = RichDocument.Create("A quieter place to write\nMake room for the next good idea. Keep the words close and the page clear.\nCapture the thought\nGive it a little shape — then come back");
        if (doc["blocks"] is JsonArray blocks)
        {
            ((JsonObject)blocks[0]!)["type"] = "heading"; ((JsonObject)blocks[0]!)["level"] = 1;
            for (var i = 2; i < blocks.Count; i++) { blocks[i]!["type"] = "list"; blocks[i]!["list"] = "check"; blocks[i]!["indent"] = 0; blocks[i]!["checked"] = i == 2; }
        }
        var note = store.CreateNote(doc); store.SetPinned(note.Id, true);
        store.CreateNote(RichDocument.Create("Small details. Better days.\nKeep the picture and the details together."), projects.Id);
        store.CreateNote(RichDocument.Create("A thought to return to\nPrivate, local and ready when you are."));
    }
    private const string Help = """
Omarchy Notes (C# / Avalonia)

Usage: omarchy-notes-avalonia [OPTIONS]
  --data-dir PATH       Open this implementation’s separate library
  --demo                Disposable sample library
  --new                 Create a note
  --note UUID           Open a note
  --quick-note          Open or activate Quick Note
  --reference | --light Override appearance for this launch
  --capture TEXT        Durable capture (- reads UTF-8 stdin)
  --request-id UUID     Idempotent capture retry
  --capture-status UUID Read a durable capture receipt
  --backup NEW_PATH     Verified library backup (close this app first)
  --inspect-backup PATH Verify a backup
  --restore PATH        Restore to an explicit new --data-dir
  --simulate-save-failure Exercise save recovery in a scratch library
  --version | --help

Default data: $XDG_DATA_HOME/omarchy-notes-avalonia
Default config: $XDG_CONFIG_HOME/omarchy-notes-avalonia
The live Rust profile is never opened. Use a verified copy for comparison.
""";
}
