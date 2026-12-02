using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OmarchyNotes.Core;

public sealed partial class LibraryStore
{
    private static (string Destination,string Stage) StageFor(string destination)
    {
        OperationCancellation.Check();
        destination=Path.GetFullPath(destination);RefuseProductionProfile(destination);SafeAncestors(destination);
        if(Path.Exists(destination))throw new IOException("Choose a new destination folder; existing data will not be replaced.");
        string parent=Path.GetDirectoryName(destination)??throw new IOException("Choose a destination with a parent folder.");Directory.CreateDirectory(parent);
        string stage=Path.Combine(parent,".notes-avalonia-"+Id()+".partial");Directory.CreateDirectory(stage);return(destination,stage);
    }
    private static void Publish(string stage,string destination)
    {
        OperationCancellation.Check();SyncDirectory(stage);StorageCheckpoints.Notify("publish:before");OperationCancellation.Check();
        if(OperatingSystem.IsLinux()) { if(renameat2(-100,stage,-100,destination,1)!=0)throw new IOException("The destination appeared or could not be published; no existing folder was replaced."); }
        else Directory.Move(stage,destination);
        SyncDirectory(Path.GetDirectoryName(destination)!);
        StorageCheckpoints.Notify("publish:after");
    }
    private static void CopyVerified(string source,string destination,string digest,long size)
    {
        OperationCancellation.Check();Regular(source);
        using(var input=File.OpenRead(source))using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        { var buffer=new byte[65536];int count;while((count=input.Read(buffer))>0) { OperationCancellation.Check();output.Write(buffer,0,count);StorageCheckpoints.Notify("copy:chunk"); }OperationCancellation.Check();output.Flush(true); }
        if(new FileInfo(destination).Length!=size||DigestFile(destination)!=digest)throw new IOException("The copied bytes failed verification.");
    }
    private static List<(string Hash,long Size)> Inventory(Sqlite database)
    {
        OperationCancellation.Check();
        ValidateDatabase(database);RichDocument.Require(database.Query("PRAGMA foreign_key_check").Count==0,"The library contains invalid foreign keys.");
        var blobs=database.Query("SELECT hash,size FROM blobs").Select(r=>((string)r["hash"]!,(long)r["size"]!)).ToList();
        foreach(var (hash,size) in blobs)RichDocument.Require(RichDocument.ValidHash(hash)&&size>=0,"Invalid blob metadata.");
        var byHash=blobs.ToDictionary(r=>r.Item1,r=>r.Item2);
        var attachments=database.Query("SELECT id,note_id,blob_hash,size FROM attachments").ToDictionary(r=>(string)r["id"]!);
        foreach(var item in attachments.Values)RichDocument.Require(byHash.TryGetValue((string)item["blob_hash"]!,out var size)&&size==(long)item["size"]!,"Invalid attachment size metadata.");
        foreach(var row in database.Query("SELECT id,body FROM notes UNION ALL SELECT note_id,body FROM note_revisions"))
        {
            OperationCancellation.Check();
            var body=RichDocument.Parse((string)row["body"]!);
            foreach(string hash in RichDocument.References(body,"image"))RichDocument.Require(byHash.ContainsKey(hash),"A note or history references an unregistered image.");
            foreach(string id in RichDocument.References(body,"attachment"))RichDocument.Require(attachments.TryGetValue(id,out var attachment)&&(string)attachment["note_id"]! == (string)row["id"]!,"A note or history references a missing/foreign attachment.");
        }
        return blobs;
    }
    private static JsonObject Revisions(Sqlite database)
    { var result=new JsonObject();foreach(var row in database.Query("SELECT id,revision FROM notes ORDER BY id"))result[(string)row["id"]!]=(long)row["revision"]!;return result; }
    public JsonObject Backup(string newDestination)
    {
        lock(gate)
        {
            Alive();if(transactionDepth!=0)throw new InvalidOperationException("Finish the current import before taking a backup.");
            var(destination,stage)=StageFor(newDestination);
            try
            {
                string path=Path.Combine(stage,"library.sqlite3");
                using(var snapshot=new Sqlite(path)) { db.SnapshotTo(snapshot);snapshot.Batch("PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;");snapshot.Execute("INSERT INTO notes_fts(notes_fts,rank) VALUES('integrity-check',1)"); }
                using(var file=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))file.Flush(true);
                StorageCheckpoints.Notify("backup:snapshot");
                List<(string Hash,long Size)> blobs;JsonObject revisions;long notes;int schema;
                using(var snapshot=new Sqlite(path,true,true)) { blobs=Inventory(snapshot);revisions=Revisions(snapshot);notes=snapshot.Long("SELECT count(*) FROM notes");schema=(int)snapshot.Long("PRAGMA user_version"); }
                foreach(var(hash,size) in blobs) { VerifyBlob(hash,size);string target=BlobPath(stage,hash);Directory.CreateDirectory(Path.GetDirectoryName(target)!);CopyVerified(BlobPath(Root,hash),target,hash,size);SyncDirectory(Path.GetDirectoryName(target)!);StorageCheckpoints.Notify("backup:blob"); }
                var manifest=new JsonObject { ["format"]="omarchy-notes-backup",["formatVersion"]=1,["appVersion"]="0.1.0-avalonia",["schemaVersion"]=schema,["createdAt"]=Now,["notes"]=notes,["blobs"]=blobs.Count,["bytes"]=checked(new FileInfo(path).Length+blobs.Sum(b=>b.Size)),["databaseSha256"]=DigestFile(path),["committedRevisions"]=revisions };
                using(var file=new FileStream(Path.Combine(stage,"manifest.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None)) { file.Write(Encoding.UTF8.GetBytes(manifest.ToJsonString(RichDocument.JsonOptions)));file.Flush(true); }
                InspectBackup(stage);if(Directory.Exists(Path.Combine(stage,"blobs")))SyncDirectory(Path.Combine(stage,"blobs"));StorageCheckpoints.Notify("backup:manifest");Publish(stage,destination);
                return new JsonObject { ["path"]=destination,["manifest"]=manifest };
            }
            finally { if(Directory.Exists(stage))Directory.Delete(stage,true); }
        }
    }
    public static JsonObject InspectBackup(string source)
    {
        OperationCancellation.Check();
        source=Path.GetFullPath(source);SafeAncestors(source);string manifestPath=Path.Combine(source,"manifest.json");Regular(manifestPath);
        if(new FileInfo(manifestPath).Length>1024*1024)throw new InvalidDataException("The backup manifest exceeds 1 MiB.");
        var manifest=JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject??throw new InvalidDataException("Invalid backup manifest.");
        RichDocument.Require(RichDocument.String(manifest,"format")=="omarchy-notes-backup"&&RichDocument.Number(manifest,"formatVersion")==1,"Unsupported backup format.");
        string path=Path.Combine(source,"library.sqlite3");Regular(path);
        foreach(string suffix in new[]{"-wal","-shm","-journal"})RichDocument.Require(!Path.Exists(path+suffix),"A completed backup must be a standalone database.");
        if(manifest["databaseSha256"] is not null)RichDocument.Require(RichDocument.String(manifest,"databaseSha256")==DigestFile(path),"The backup database digest does not match.");
        using var snapshot=new Sqlite(path,true,true);RichDocument.Require(snapshot.Text("PRAGMA journal_mode")=="delete","A backup must use rollback-journal mode.");var blobs=Inventory(snapshot);
        RichDocument.Require(RichDocument.Number(manifest,"schemaVersion")==snapshot.Long("PRAGMA user_version"),"Backup schema mismatch.");
        long notes=manifest["notes"]!.GetValue<long>(),count=manifest["blobs"]!.GetValue<long>(),size=manifest["bytes"]!.GetValue<long>();
        RichDocument.Require(notes==snapshot.Long("SELECT count(*) FROM notes")&&count==blobs.Count&&size==checked(new FileInfo(path).Length+blobs.Sum(b=>b.Size)),"Backup counts or sizes do not match.");
        if(manifest["committedRevisions"] is JsonObject revisions&&revisions.Count>0)RichDocument.Require(JsonNode.DeepEquals(revisions,Revisions(snapshot)),"Backup revision boundary does not match.");
        foreach(var(hash,bytes) in blobs)VerifyBlobAt(source,hash,bytes);
        return new JsonObject { ["path"]=source,["manifest"]=manifest };
    }
    public static JsonObject RestoreBackup(string source,string newRoot)
    {
        OperationCancellation.Check();
        var inspected=InspectBackup(source);source=Path.GetFullPath(source);var(destination,stage)=StageFor(newRoot);
        try
        {
            string from=Path.Combine(source,"library.sqlite3");string digest=DigestFile(from);long size=new FileInfo(from).Length;
            CopyVerified(from,Path.Combine(stage,"library.sqlite3"),digest,size);
            StorageCheckpoints.Notify("restore:database");
            List<(string Hash,long Size)> blobs;using(var snapshot=new Sqlite(Path.Combine(stage,"library.sqlite3"),true,true))blobs=Inventory(snapshot);
            foreach(var(hash,bytes) in blobs) { string target=BlobPath(stage,hash);Directory.CreateDirectory(Path.GetDirectoryName(target)!);CopyVerified(BlobPath(source,hash),target,hash,bytes);SyncDirectory(Path.GetDirectoryName(target)!);StorageCheckpoints.Notify("restore:blob"); }
            if(Directory.Exists(Path.Combine(stage,"blobs")))SyncDirectory(Path.Combine(stage,"blobs"));Publish(stage,destination);
            return new JsonObject { ["path"]=destination,["manifest"]=inspected["manifest"]!.DeepClone() };
        }
        finally { if(Directory.Exists(stage))Directory.Delete(stage,true); }
    }
    public JsonObject UpgradeForQuotes(string backupDir)
    {
        lock(gate)
        {
            Writable();if(Schema==3) { var old=db.Query("SELECT * FROM schema_migrations WHERE version=3").Single();return new JsonObject { ["backup_path"]=(string)old["backup_path"]!,["database_sha256"]=(string)old["database_sha256"]!,["applied_at"]=(long)old["applied_at"]! }; }
            if(Schema!=2)throw new InvalidOperationException("Only schema-2 libraries can enable quotations.");
            var backup=Backup(backupDir);string digest=RichDocument.String((JsonObject)backup["manifest"]!,"databaseSha256");long time=Now;
            return RunAtomic(()=> { db.Batch("CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY,applied_at INTEGER NOT NULL,backup_path TEXT NOT NULL,database_sha256 TEXT NOT NULL);");db.Execute("INSERT INTO schema_migrations VALUES(3,?,?,?)",time,Path.GetFullPath(backupDir),digest);db.Batch("PRAGMA user_version=3;");return new JsonObject { ["backup_path"]=Path.GetFullPath(backupDir),["database_sha256"]=digest,["applied_at"]=time }; });
        }
    }
    [DllImport("libc",SetLastError=true)]private static extern int renameat2(int olddir,[MarshalAs(UnmanagedType.LPUTF8Str)]string oldpath,int newdir,[MarshalAs(UnmanagedType.LPUTF8Str)]string newpath,uint flags);
}
