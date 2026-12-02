using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OmarchyNotes.Core;

/// <summary>One serialized writer. Call synchronous operations from a storage task, never render.</summary>
public sealed partial class LibraryStore : IDisposable
{
    private readonly object gate = new();
    private Sqlite db = null!;
    private FileStream? ownership;
    private bool ownershipAcquired;
    private string ownershipText = "";
    private bool disposed;
    private int transactionDepth;
    private readonly bool failSaves;
    public string Root { get; }
    public int Schema { get { lock (gate) { Alive(); return (int)db.Long("PRAGMA user_version"); } } }
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static string Id() => Guid.NewGuid().ToString();
    public LibraryStore(string root, bool failSaves = false)
    {
        Root = CanonicalLibraryPath(root); this.failSaves = failSaves;
        RefuseProductionProfile(Root); SafeAncestors(Root); Directory.CreateDirectory(Root);
        try
        {
            AcquireOwnership();
            string database = Path.Combine(Root, "library.sqlite3");
            if (File.Exists(database))
            { Regular(database); using var probe = new Sqlite(database, true); ValidateDatabase(probe); }
            db = new Sqlite(database);
            db.Batch("PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
            int version = (int)db.Long("PRAGMA user_version");
            if (version < 2)
            {
                RunAtomic(() =>
                {
                    if (version == 0) db.Batch(Resource("Schema1.sql"));
                    db.Batch(Resource("Schema2.sql"));
                    foreach (var row in db.Query("SELECT id,body FROM notes")) Derive((string)row["id"]!, RichDocument.Parse((string)row["body"]!));
                    db.Batch("PRAGMA user_version=2;"); return true;
                });
            }
        }
        catch { Dispose(); throw; }
    }
    private static string Resource(string name)
    { using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OmarchyNotes.Core." + name)!; using var reader = new StreamReader(stream); return reader.ReadToEnd(); }
    /// <summary>Resolve existing ancestors without creating a directory or opening a database.</summary>
    public static string CanonicalLibraryPath(string path)
    {
        string full=Path.GetFullPath(path);if(!OperatingSystem.IsLinux())return full;
        var missing=new Stack<string>();string current=full;
        while(!Path.Exists(current))
        {
            if(new DirectoryInfo(current).LinkTarget is not null)throw new IOException("The selected library has a dangling symbolic link.");
            missing.Push(Path.GetFileName(current));current=Path.GetDirectoryName(current)??throw new IOException("The selected path cannot be resolved.");
        }
        IntPtr pointer=realpath(current,IntPtr.Zero);if(pointer==IntPtr.Zero)throw new IOException("The selected library path cannot be resolved safely.");
        try { current=Marshal.PtrToStringUTF8(pointer)!; }finally { free(pointer); }
        while(missing.Count>0)current=Path.Combine(current,missing.Pop());return current;
    }
    public static int? OwnerProcessId(string root)
    {
        string path=Path.Combine(CanonicalLibraryPath(root),".lock");if(!Path.Exists(path))return null;
        Regular(path);var lines=ReadLock(path).TrimEnd('\n').Split('\n');
        if(lines.Length<6||lines[5]!="omarchy-notes-avalonia-lock-v1"||lines[2]!=Environment.MachineName||!int.TryParse(lines[0],out int pid)||pid<=0)return null;
        return OperatingSystem.IsLinux()&&!Directory.Exists("/proc/"+pid)?null:pid;
    }
    private static void RefuseProductionProfile(string root)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share");
        foreach (string basePath in new[] { data, Path.Combine(home, ".local", "share") })
        foreach (string name in new[] { "omarchy-notes-gpui", "omarchy-notes" })
        { string protectedPath = CanonicalLibraryPath(Path.Combine(basePath, name)); if (root == protectedPath || root.StartsWith(protectedPath + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new IOException("Use a copied library in the Avalonia profile; the existing Rust/Qt profile is protected."); }
    }
    private static void SafeAncestors(string path)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(path)); current is not null; current = current.Parent)
            if (current.LinkTarget is not null) throw new IOException("Library paths cannot traverse symbolic links.");
    }
    private static void Regular(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.Directory) != 0) throw new IOException("A required regular file is missing or is a symbolic link.");
    }
    private void AcquireOwnership()
    {
        string path = Path.Combine(Root, ".lock");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                ownership = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                if (OperatingSystem.IsLinux() && flock(ownership.SafeFileHandle.DangerousGetHandle().ToInt32(), 2 | 4) != 0)
                { if(Marshal.GetLastPInvokeError()==11)throw new LibraryBusyException();throw new IOException("The library could not be locked."); }
                ownershipAcquired=true;
                ownershipText = $"{Environment.ProcessId}\n{Path.GetFileName(Environment.ProcessPath)}\n{Environment.MachineName}\n{ReadOptional("/etc/machine-id")}\n{ReadOptional("/proc/sys/kernel/random/boot_id")}\nomarchy-notes-avalonia-lock-v1\n";
                var bytes = Encoding.UTF8.GetBytes(ownershipText); ownership.Write(bytes); ownership.Flush(true); return;
            }
            catch (IOException) when (ownership is null && File.Exists(path))
            {
                Regular(path);
                FileStream stale;
                if(OperatingSystem.IsLinux()) { int fd=open(path,2|0x20000|0x800);if(fd<0)throw new IOException("The library lock cannot be opened safely.");stale=new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)fd,true),FileAccess.ReadWrite); }
                else stale=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete);
                using var staleOwner=stale;
                if (OperatingSystem.IsLinux() && flock(stale.SafeFileHandle.DangerousGetHandle().ToInt32(), 2 | 4) != 0)
                { if(Marshal.GetLastPInvokeError()==11)throw new LibraryBusyException();throw new IOException("The library lock could not be verified."); }
                var lines = ReadLock(path).TrimEnd('\n').Split('\n');
                bool known = lines.Length >= 6 && lines[5] is "omarchy-notes-avalonia-lock-v1" or "omarchy-notes-rust-lock-v1";
                if (!known || lines[2] != Environment.MachineName || !int.TryParse(lines[0], out int pid))throw new IOException("The library lock is unrecognized. Preserve it and close its owner first.");
                if(Directory.Exists("/proc/"+pid))throw new LibraryBusyException();
                if (SameLock(stale,path) && ReadLock(path).TrimEnd('\n').Split('\n').SequenceEqual(lines)) File.Delete(path); else throw new IOException("The library owner changed.");
            }
        }
        throw new IOException("The library is being opened by another process.");
    }
    private static string ReadLock(string path)
    {
        if(new FileInfo(path).Length>8192)throw new IOException("The library lock is unrecognized.");
        if(!OperatingSystem.IsLinux())return File.ReadAllText(path);
        int fd=open(path,0x20000|0x800);if(fd<0)throw new IOException("The library lock cannot be read safely.");
        using var file=new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)fd,true),FileAccess.Read);
        using var reader=new StreamReader(file);return reader.ReadToEnd();
    }
    private static bool SameLock(FileStream file,string path)
    {
        if(!OperatingSystem.IsLinux())return File.Exists(path);
        int other=open(path,0x20000|0x800);if(other<0)return false;
        try { var held=new byte[256];var current=new byte[256];return fstat(file.SafeFileHandle.DangerousGetHandle().ToInt32(),held)==0&&fstat(other,current)==0&&held.AsSpan(0,16).SequenceEqual(current.AsSpan(0,16)); }
        finally { close(other); }
    }
    private static string ReadOptional(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    private void Alive() { ObjectDisposedException.ThrowIf(disposed, this); OperationCancellation.Check(); }
    private void Writable() { Alive(); if (failSaves) throw new IOException("Simulated storage failure. Your unsaved work is unchanged."); }
    public T RunAtomic<T>(Func<T> operation)
    {
        lock (gate)
        {
            Alive(); int depth = transactionDepth++; string savepoint = "avalonia_" + depth;
            try
            {
                db.Batch(depth == 0 ? "BEGIN IMMEDIATE" : "SAVEPOINT " + savepoint);
                T result = operation();if(depth==0)StorageCheckpoints.Notify("atomic:before-commit");OperationCancellation.Check();db.Batch(depth == 0 ? "COMMIT" : "RELEASE " + savepoint);return result;
            }
            catch
            {
                try { db.Batch(depth == 0 ? "ROLLBACK" : "ROLLBACK TO " + savepoint + "; RELEASE " + savepoint); } catch (IOException) { }
                throw;
            }
            finally { transactionDepth--; }
        }
    }
    private static Note NoteFrom(Dictionary<string, object?> row) => new((string)row["id"]!, row["folder_id"] as string,
        RichDocument.Parse((string)row["body"]!), (long)row["revision"]!, (long)row["created_at"]!, (long)row["updated_at"]!, (long)row["pinned"]! != 0, row["deleted_at"] as long?);
    public Note? GetNote(string id) { lock (gate) { Alive(); var rows = db.Query("SELECT * FROM notes WHERE id=?", id); return rows.Count == 0 ? null : NoteFrom(rows[0]); } }
    public List<Note> ListNotes(string query = "", string? folderId = null, bool pinnedOnly = false, bool deleted = false, string sort = "edited", int limit = 200, int offset = 0, bool unfiledOnly = false)
    {
        lock (gate)
        {
            Alive(); limit = Math.Clamp(limit, 1, 10000); offset = Math.Max(offset, 0);
            string where = deleted ? "n.deleted_at IS NOT NULL" : "n.deleted_at IS NULL";
            var args = new List<object?>();
            if(unfiledOnly) { if(folderId is not null)throw new ArgumentException("Choose either a folder or Unfiled.");where+=" AND n.folder_id IS NULL"; }
            if (folderId is not null) { where += " AND n.folder_id=?"; args.Add(folderId); }
            if (pinnedOnly) where += " AND n.pinned=1";
            var terms=Regex.Split(query.Trim(),@"\s+").Where(s=>s.Length>0).ToArray();
            if(Encoding.UTF8.GetByteCount(query)>4096||terms.Length>32)throw new ArgumentException("Search is limited to 4 KiB and 32 terms.");
            var words=terms.Select(s=>s.Replace("\"","")).Where(s=>s.EnumerateRunes().Any(r=>Rune.IsLetter(r)||Rune.IsNumber(r))).ToArray();
            if(!string.IsNullOrWhiteSpace(query)&&words.Length==0)return [];
            string join = "";
            if (words.Length > 0) { join = " JOIN notes_fts ON notes_fts.rowid=n.rowid"; where += " AND notes_fts MATCH ?"; args.Add(string.Join(" AND ", words.Take(32).Select(w => "\"" + w.Replace("\"", "\"\"") + "\"*"))); }
            string order = sort.ToLowerInvariant() switch { "title" => "n.title='',n.title COLLATE NOCASE ASC,n.updated_at DESC,n.id", "created" => "n.created_at DESC,n.id", _ => "n.updated_at DESC,n.id" };
            args.Add(limit); args.Add(offset);
            return db.Query($"SELECT n.* FROM notes n{join} WHERE {where} ORDER BY n.pinned DESC,{order} LIMIT ? OFFSET ?", args.ToArray()).Select(NoteFrom).ToList();
        }
    }
    public Note CreateNote(JsonObject? body = null, string? folderId = null) => RunAtomic(() => { Writable(); return CreateCore(Id(), body ?? RichDocument.Create(), folderId, false); });
    private Note CreateCore(string id, JsonObject source, string? folder, bool pinned)
    {
        var body = RichDocument.Clone(source); RichDocument.Validate(body); CheckDocumentSchema(body); CheckParent(folder);
        // Creating/duplicating a note never shares attachment identities.
        var attachments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string old in RichDocument.References(body, "attachment"))
        {
            var info = db.Query("SELECT * FROM attachments WHERE id=?", old).SingleOrDefault() ?? throw new IOException("An attachment is not available in this library.");
            string hash = (string)info["blob_hash"]!; VerifyBlob(hash, (long)info["size"]!);
            string fresh = Id(); attachments.Add(old, fresh);
        }
        foreach (var span in Spans(body)) if (attachments.TryGetValue(RichDocument.String(span, "attachment"), out var replacement)) span["attachment"] = replacement;
        VerifyImages(body);
        long now = Now;
        db.Execute("INSERT INTO notes(id,folder_id,title,snippet,plain_text,body,body_schema,has_attachments,has_checklist,pinned,created_at,updated_at,revision) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,1)", id, folder, RichDocument.Title(body), RichDocument.Snippet(body), RichDocument.PlainText(body), body.ToJsonString(RichDocument.JsonOptions), RichDocument.Number(body,"schema"), HasMedia(body), HasChecklist(body), pinned, now, now);
        foreach (var pair in attachments) db.Execute("INSERT INTO attachments(id,note_id,blob_hash,file_name,mime_type,size,created_at) SELECT ?,?,blob_hash,file_name,mime_type,size,? FROM attachments WHERE id=?", pair.Value, id, now, pair.Key);
        Derive(id, body); return GetNote(id)!;
    }
    public Note Save(Note note) => RunAtomic(() =>
    {
        Writable(); RichDocument.Validate(note.Body);
        if (note.Revision == 0) return CreateCore(note.Id, note.Body, note.FolderId, note.Pinned);
        var current = GetNote(note.Id) ?? throw new IOException("The note no longer exists. Save the draft as a new note.");
        if (current.DeletedAt is not null) throw new IOException("This note was deleted. Restore it or save the draft as a new note.");
        if (note.Revision != current.Revision) throw new RevisionConflictException(note.Revision, current.Revision);
        var body = RichDocument.Clone(note.Body); CheckDocumentSchema(body); VerifyImages(body);
        foreach (string attachment in RichDocument.References(body, "attachment"))
        {
            var info=db.Query("SELECT a.note_id,a.blob_hash,a.size,b.size AS registered_size FROM attachments a JOIN blobs b ON b.hash=a.blob_hash WHERE a.id=?",attachment).SingleOrDefault();
            if(info is null || (string)info["note_id"]! != note.Id || (long)info["size"]! != (long)info["registered_size"]!)throw new IOException("An attachment is missing, belongs to another note, or has inconsistent metadata. Copy it with its bytes before saving.");
            VerifyBlob((string)info["blob_hash"]!,(long)info["size"]!);
        }
        long next = checked(current.Revision + 1), time = Now;
        db.Execute("UPDATE notes SET title=?,snippet=?,plain_text=?,body=?,body_schema=?,has_attachments=?,has_checklist=?,pinned=?,updated_at=?,revision=? WHERE id=?", RichDocument.Title(body), RichDocument.Snippet(body), RichDocument.PlainText(body), body.ToJsonString(RichDocument.JsonOptions), RichDocument.Number(body,"schema"), HasMedia(body), HasChecklist(body), note.Pinned, time, next, note.Id);
        Derive(note.Id, body);
        long last = db.Long("SELECT coalesce(max(created_at),0) FROM note_revisions WHERE note_id=?", note.Id);
        if (last == 0 || time - last >= 600000) db.Execute("INSERT INTO note_revisions(note_id,revision,body,body_schema,created_at) VALUES(?,?,?,?,?)", note.Id, next, body.ToJsonString(RichDocument.JsonOptions), RichDocument.Number(body,"schema"), time);
        return GetNote(note.Id)!;
    });
    private void CheckDocumentSchema(JsonObject body)
    {
        int schema = Schema;
        if (RichDocument.Number(body, "schema") == 2 && schema < 3) throw new InvalidOperationException("Enable quotes with a verified backup before saving a schema-2 document.");
        if (schema == 3) body["schema"] = 2;
    }
    public void SetPinned(string id, bool pinned) { lock (gate) { Writable(); var note = GetNote(id) ?? throw new IOException("The note no longer exists."); Save(note with { Pinned = pinned }); } }
    public Note Duplicate(string id) => RunAtomic(() =>
    {
        Writable(); var source = GetNote(id) ?? throw new IOException("The note no longer exists."); if (source.DeletedAt is not null) throw new IOException("Restore this note before duplicating it.");
        var body = RichDocument.Clone(source.Body);
        void Fresh(JsonArray blocks) { foreach (var b in blocks.OfType<JsonObject>()) { b["id"] = Id(); foreach (var c in (b["cells"] as JsonArray ?? []).OfType<JsonObject>()) Fresh(c["blocks"] as JsonArray ?? []); } }
        Fresh((JsonArray)body["blocks"]!); return CreateCore(Id(), body, source.FolderId, false);
    });
    public void Trash(string id) { lock(gate) { var note=GetNote(id)??throw new IOException("The note no longer exists.");TrashChecked([new(note.Id,note.Revision)]); } }
    public void Restore(string id) { lock(gate) { var note=GetNote(id)??throw new IOException("The deleted note no longer exists.");RestoreChecked([new(note.Id,note.Revision)]); } }
    public void Purge(string id) { lock(gate) { var note=GetNote(id)??throw new IOException("The deleted note no longer exists.");PurgeChecked([new(note.Id,note.Revision)]); } }
    public void EmptyTrash() => RunAtomic(() => { Writable(); return db.Execute("DELETE FROM notes WHERE deleted_at IS NOT NULL"); });
    public int PurgeExpired(long? at=null) => RunAtomic(()=> { Writable();long time=at??Now;if(time<0)throw new ArgumentOutOfRangeException(nameof(at));return db.Execute("DELETE FROM notes WHERE deleted_at IS NOT NULL AND deleted_at<=?",time-30L*24*60*60*1000); });
    public List<Folder> ListFolders() { lock (gate) { Alive(); return db.Query("SELECT id,parent_id,name,sort_key FROM folders WHERE deleted_at IS NULL ORDER BY sort_key,name,id").Select(r => new Folder((string)r["id"]!,r["parent_id"] as string,(string)r["name"]!,(long)r["sort_key"]!)).ToList(); } }
    private static string FolderName(string raw)
    { string value = Regex.Replace(raw.Trim(), @"\s+", " "); if (value.Length is 0 or > 200 || value.Any(char.IsControl)) throw new ArgumentException("Use a nonempty folder name of at most 200 UTF-16 units, without control characters."); return value; }
    private void CheckParent(string? parent, string? moving = null)
    {
        var folders = ListFolders().ToDictionary(f => f.Id); var seen = new HashSet<string>();
        while (parent is not null) { if (parent == moving || !seen.Add(parent)) throw new InvalidOperationException("A folder cannot be moved into itself or a descendant."); if (!folders.TryGetValue(parent, out var folder)) throw new IOException("That folder no longer exists."); parent = folder.ParentId; }
    }
    private void UniqueFolder(string name, string? parent, string id = "")
    { if (db.Long("SELECT count(*) FROM folders WHERE name=? COLLATE NOCASE AND parent_id IS ? AND id!=?",name,parent,id) != 0) throw new InvalidOperationException("There is already a folder with that name in this location."); }
    public Folder CreateFolder(string name, string? parentId = null) => RunAtomic(() => { Writable(); name = FolderName(name); CheckParent(parentId); UniqueFolder(name,parentId); string id = Id(); db.Execute("INSERT INTO folders(id,parent_id,name,sort_key,created_at,updated_at) VALUES(?,?,?,0,?,?)",id,parentId,name,Now,Now); return new Folder(id,parentId,name); });
    public void RenameFolder(string id, string name) => RunAtomic(() => { Writable(); var folder = ListFolders().SingleOrDefault(f => f.Id == id) ?? throw new IOException("That folder no longer exists."); name = FolderName(name); UniqueFolder(name,folder.ParentId,id); return db.Execute("UPDATE folders SET name=?,updated_at=? WHERE id=?",name,Now,id); });
    public void MoveFolder(string id, string? parentId) => RunAtomic(() => { Writable(); var folder = ListFolders().SingleOrDefault(f => f.Id == id) ?? throw new IOException("That folder no longer exists."); CheckParent(parentId,id); UniqueFolder(folder.Name,parentId,id); return db.Execute("UPDATE folders SET parent_id=?,updated_at=? WHERE id=?",parentId,Now,id); });
    public void MoveNote(string id, string? folderId) => RunAtomic(() => { Writable(); CheckParent(folderId); if (db.Execute("UPDATE notes SET folder_id=? WHERE id=? AND deleted_at IS NULL",folderId,id) != 1) throw new IOException("The note is no longer available."); return true; });
    public void DeleteFolder(string id) { lock(gate)DeleteFolderChecked(id,FolderDeletionNotes(id)); }
    private static IEnumerable<JsonObject> Spans(JsonObject body) => RichDocument.Leaves(body).SelectMany(b=>(b["spans"] as JsonArray ?? []).OfType<JsonObject>());
    private static bool HasMedia(JsonObject body) => RichDocument.References(body,"image").Any() || RichDocument.References(body,"attachment").Any();
    private static bool HasChecklist(JsonObject body) => RichDocument.Leaves(body).Any(b=>RichDocument.String(b,"type")=="list" && RichDocument.String(b,"list")=="check");
    private void Derive(string id, JsonObject body)
    {
        db.Execute("DELETE FROM note_tags WHERE note_id=?",id); foreach(string tag in RichDocument.Tags(body)) db.Execute("INSERT INTO note_tags(note_id,tag) VALUES(?,?)",id,tag);
        db.Execute("DELETE FROM note_blob_refs WHERE note_id=?",id); foreach(string hash in RichDocument.References(body,"image")) db.Execute("INSERT OR IGNORE INTO note_blob_refs(note_id,blob_hash) SELECT ?,hash FROM blobs WHERE hash=?",id,hash);
        db.Execute("DELETE FROM note_attachment_refs WHERE note_id=?",id); foreach(string attachment in RichDocument.References(body,"attachment")) db.Execute("INSERT OR IGNORE INTO note_attachment_refs(note_id,attachment_id) SELECT ?,id FROM attachments WHERE id=?",id,attachment);
        db.Execute("UPDATE notes SET thumbnail=(SELECT hash FROM blobs WHERE hash=?) WHERE id=?",RichDocument.References(body,"image").FirstOrDefault(),id);
    }
    internal static void ValidateDatabase(Sqlite database)
    {
        int schema=(int)database.Long("PRAGMA user_version"); RichDocument.Require(schema is >=1 and <=3,"Unsupported database version; original data is unchanged.");
        RichDocument.Require(database.Text("PRAGMA quick_check")=="ok","The database is damaged; preserve it for recovery.");
        foreach(var row in database.Query("SELECT body,body_schema FROM notes UNION ALL SELECT body,body_schema FROM note_revisions"))
        { var body=RichDocument.Parse((string)row["body"]!); int version=RichDocument.Number(body,"schema");RichDocument.Require(version==Convert.ToInt32(row["body_schema"])&&(schema==3||version==1),"Inconsistent document/database schema."); }
        if(schema==3)
        { var receipt=database.Query("SELECT backup_path,database_sha256 FROM schema_migrations WHERE version=3").SingleOrDefault();RichDocument.Require(receipt is not null && Path.IsPathFullyQualified((string)receipt["backup_path"]!)&&RichDocument.ValidHash((string)receipt["database_sha256"]!),"The schema-3 migration receipt is invalid."); }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;disposed=true;db?.Dispose();
            if(ownership is not null)
            { string path=Path.Combine(Root,".lock");try { if(ownershipAcquired&&SameLock(ownership,path)&&ReadLock(path)==ownershipText)File.Delete(path); }catch(IOException) { /* A replaced/unremovable lock is preserved, never guessed away. */ }finally { ownership.Dispose();ownership=null; } }
        }
    }
    [DllImport("libc", SetLastError=true)]private static extern int flock(int fd,int operation);
    [DllImport("libc", SetLastError=true)]private static extern int fstat(int fd,[Out]byte[] data);
    [DllImport("libc", SetLastError=true)]private static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)]string path,IntPtr buffer);
    [DllImport("libc")]private static extern void free(IntPtr pointer);
}
