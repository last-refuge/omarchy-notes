using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using OmarchyNotes.Avalonia.Platform;

static void Emit(object value) { Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(value)); Console.Out.Flush(); }
try
{
var source = new DirectoryInfo(AppContext.BaseDirectory);
while (source?.Name != "avalonia") source = source?.Parent ?? throw new IOException("Avalonia-local host required.");
string Owned(string path)
{
    path = LibraryStore.CanonicalLibraryPath(path);
    if (!path.StartsWith(source.FullName + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new IOException("Fault profiles must remain inside avalonia/.");
    return path;
}
string mode = args[0], root = Owned(args[1]);
if (mode == "restore")
{
    using var observer = StorageCheckpoints.Begin(phase =>
    {
        if (phase != args[3]) return;
        Emit(new { ready = phase, pid = Environment.ProcessId }); Thread.Sleep(TimeSpan.FromSeconds(25)); throw new TimeoutException("Controller did not interrupt owned process.");
    });
    LibraryStore.RestoreBackup(root, Owned(args[2])); return;
}
using var store = new LibraryStore(root);
if (mode == "seed")
{
    var note = store.CreateNote(RichDocument.Create("Acknowledged baseline"));
    string asset = Owned(args[2]); File.WriteAllBytes(asset, Enumerable.Range(0, 131072).Select(i => (byte)(i % 251)).ToArray());
    ((JsonArray)note.Body["blocks"]![0]!["spans"]!).Add(store.ImportAsset(note.Id, asset, false)); note = store.Save(note);
    var receipt = store.CaptureCommitted("Idempotent durable seed", args[3]);
    Emit(new { note = note.Id, revision = note.Revision, capture = receipt }); return;
}
if (mode == "ack-writer")
{
    var note = store.GetNote(args[2])!;
    for (int i = 0; i < 100; i++)
    {
        note = store.Save(note with { Body = RichDocument.Create("Acknowledged marker " + i) });
        Emit(new { acknowledged = i, revision = note.Revision, note = note.Id });
        if (i == 4) { Emit(new { ready = "acknowledged", pid = Environment.ProcessId }); Thread.Sleep(TimeSpan.FromSeconds(25)); }
    }
    return;
}
if (mode is "atomic" or "backup")
{
    string watched = args[3];
    using var observer = StorageCheckpoints.Begin(phase =>
    {
        if (phase != watched) return;
        Emit(new { ready = phase, pid = Environment.ProcessId }); Thread.Sleep(TimeSpan.FromSeconds(25)); throw new TimeoutException("Controller did not interrupt owned process.");
    });
    if (mode == "backup") store.Backup(Owned(args[2]));
    else store.RunAtomic(() => store.CreateNote(RichDocument.Create("Unacknowledged transaction must disappear")));
    return;
}
if (mode == "owner")
{
    if (args.Length > 2 && args[2] == "delayed")
    {
        Emit(new { ready = "locked", pid = Environment.ProcessId });
        if (Console.ReadLine() != "start") throw new IOException("Missing endpoint release.");
    }
    using var endpoint = new InstanceServer(root, value => Task.FromResult(value["command"]?.GetValue<string>() switch
    {
        "capture" => new JsonObject { ["ok"] = true, ["receipt"] = store.CaptureCommitted(value["text"]!.GetValue<string>(), value["requestId"]!.GetValue<string>()) },
        "status" => new JsonObject { ["ok"] = true, ["receipt"] = store.CaptureStatus(value["requestId"]!.GetValue<string>()) },
        _ => new JsonObject { ["ok"] = false, ["error"] = "No GUI is present in this storage/IPC host." }
    }));
    Emit(new { ready = "owner", pid = Environment.ProcessId, endpoint = InstanceServer.SocketPath(root) });
    if (Console.ReadLine() != "close") throw new IOException("Missing clean close.");
    return;
}
if (mode == "probe") { Emit(new { notes = store.ListNotes(limit: 10000).Count }); return; }
throw new ArgumentException("Unknown owned fault mode.");

}
catch (Exception error)
{
    Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
    Environment.ExitCode = 1;
}
