using System.Text.Json.Nodes;

namespace OmarchyNotes.Core;

public sealed partial class LibraryStore
{
    /// <summary>Validate an existing copied library without creating a database or taking writer ownership.</summary>
    public static JsonObject InspectLibrary(string root)
    {
        OperationCancellation.Check();
        root = CanonicalLibraryPath(root); RefuseProductionProfile(root); SafeAncestors(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Choose an existing notes library folder.");
        if (Path.Exists(Path.Combine(root, ".lock")) || new FileInfo(Path.Combine(root, ".lock")).LinkTarget != null) throw new IOException("This library has an owner lock. Close its owning application before opening it separately.");
        var path = Path.Combine(root, "library.sqlite3"); Regular(path);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (Path.Exists(path + suffix)) Regular(path + suffix);
        // Even SQLITE_OPEN_READONLY can create WAL/SHM siblings. Probe a private
        // copy instead; include WAL bytes rather than ignoring committed changes
        // with immutable=1. Opening the selected source never changes its files.
        var stage = Path.Combine(Path.GetTempPath(), ".omarchy-notes-inspect-" + Id());
        if (OperatingSystem.IsLinux()) Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(stage);
        try
        {
            var copied = new Dictionary<string, string>();
            foreach (var suffix in new[] { "", "-wal", "-journal" })
            {
                var source = path + suffix; if (!Path.Exists(source)) continue;
                Regular(source); var before = new FileInfo(source); long size = before.Length; var modified = before.LastWriteTimeUtc;
                using (var input = File.OpenRead(source)) using (var output = new FileStream(Path.Combine(stage, "library.sqlite3" + suffix), FileMode.CreateNew, FileAccess.Write))
                {
                    var buffer = new byte[65536]; int count;
                    while ((count = input.Read(buffer)) != 0) { OperationCancellation.Check(); output.Write(buffer, 0, count); }
                }
                var after = new FileInfo(source);
                if (after.Length != size || after.LastWriteTimeUtc != modified) throw new IOException("The selected library changed during validation. Close its owner and try again.");
                copied[suffix] = DigestFile(Path.Combine(stage, "library.sqlite3" + suffix));
            }
            foreach (var suffix in new[] { "", "-wal", "-journal" })
            {
                var source = path + suffix;
                if (Path.Exists(source) != copied.ContainsKey(suffix) || copied.TryGetValue(suffix, out var digest) && DigestFile(source) != digest)
                    throw new IOException("The database or WAL changed while preparing validation. Close its owner and try again. The source was preserved.");
            }
            using var snapshot = new Sqlite(Path.Combine(stage, "library.sqlite3"), readOnly: true);
            var blobs = Inventory(snapshot);
            foreach (var (hash, size) in blobs) VerifyBlobAt(root, hash, size);
            return new JsonObject { ["path"] = root, ["schema"] = snapshot.Long("PRAGMA user_version"), ["notes"] = snapshot.Long("SELECT count(*) FROM notes"), ["blobs"] = blobs.Count };
        }
        finally { Directory.Delete(stage, true); }
    }
}
