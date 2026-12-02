using System.Text;
using System.Text.Json.Nodes;

namespace OmarchyNotes.Core;

public sealed partial class LibraryStore
{
    private static void RequestId(string id)
    { if(id.Length!=36||!Guid.TryParseExact(id,"D",out _)||id!=id.ToLowerInvariant())throw new ArgumentException("A capture request ID must be a lowercase UUID."); }
    private static Dictionary<string,object?>? CaptureReceipt(Sqlite database,string id)
    {
        RequestId(id);if(database.Long("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='rust_capture_requests_v1'")==0)return null;
        var receipt=database.Query("SELECT note_id,payload_sha256,committed_at FROM rust_capture_requests_v1 WHERE request_id=?",id).SingleOrDefault();
        if(receipt is not null)
        {
            if(receipt["note_id"] is not string noteId||noteId.Length!=36||!Guid.TryParseExact(noteId,"D",out _)||noteId!=noteId.ToLowerInvariant()||receipt["payload_sha256"] is not string digest||!RichDocument.ValidHash(digest)||receipt["committed_at"] is not long time||time<0)
                throw new InvalidDataException("The capture receipt is invalid. Preserve this library for recovery; no new note was created.");
        }
        return receipt;
    }
    private static JsonObject ReceiptJson(string requestId,Dictionary<string,object?> receipt) => new() { ["request_id"]=requestId,["note_id"]=(string)receipt["note_id"]!,["committed_at"]=(long)receipt["committed_at"]! };
    private static JsonObject StatusJson(Sqlite database,string requestId)
    {
        var receipt=CaptureReceipt(database,requestId);
        if(receipt is null)return new JsonObject { ["status"]="not_found",["request_id"]=requestId };
        var result=ReceiptJson(requestId,receipt);result["status"]="saved";return result;
    }
    /// <summary>Read a committed receipt without creating/migrating a library or acquiring its owner lock.</summary>
    public static JsonObject InspectCaptureStatus(string root,string requestId)
    {
        RequestId(requestId);string path=Path.Combine(Path.GetFullPath(root),"library.sqlite3");
        try { File.GetAttributes(path); }
        catch(FileNotFoundException) { return new JsonObject { ["status"]="not_found",["request_id"]=requestId }; }
        catch(DirectoryNotFoundException) { return new JsonObject { ["status"]="not_found",["request_id"]=requestId }; }
        Regular(path);using var database=new Sqlite(path,true);
        RichDocument.Require(database.Long("PRAGMA user_version") is >=1 and <=3,"Unsupported database schema; no capture lookup was performed.");
        return StatusJson(database,requestId);
    }
    public JsonObject CaptureStatus(string requestId)
    {
        lock(gate) { Alive();return StatusJson(db,requestId); }
    }
    /// <summary>Acknowledges the original commit, even if its note has since been permanently deleted.</summary>
    public JsonObject CaptureCommitted(string text,string? requestId=null)
    {
        lock(gate)
        {
            Alive();if(transactionDepth!=0)throw new InvalidOperationException("Capture acknowledgements require their own committed transaction boundary.");
            requestId??=Id();RequestId(requestId);
            if(string.IsNullOrWhiteSpace(text)||Encoding.UTF8.GetByteCount(text)>32*1024*1024)throw new ArgumentException("Enter nonempty text of at most 32 MiB.");
            string normalized=text.Replace("\r\n","\n").Replace('\r','\n');string hash=Digest(Encoding.UTF8.GetBytes(normalized));var prior=CaptureReceipt(db,requestId);
            if(prior is not null)
            { if((string)prior["payload_sha256"]! != hash)throw new InvalidOperationException("That request ID belongs to different text. Use the original text or a new ID.");return ReceiptJson(requestId,prior); }
            return RunAtomic(()=>
            {
                Writable();var note=CreateCore(Id(),RichDocument.Create(normalized),null,false);long committed=Now;
                db.Batch("CREATE TABLE IF NOT EXISTS rust_capture_requests_v1(request_id TEXT PRIMARY KEY NOT NULL,payload_sha256 TEXT NOT NULL,note_id TEXT NOT NULL,committed_at INTEGER NOT NULL) WITHOUT ROWID;");
                db.Execute("INSERT INTO rust_capture_requests_v1 VALUES(?,?,?,?)",requestId,hash,note.Id,committed);
                return new JsonObject { ["request_id"]=requestId,["note_id"]=note.Id,["committed_at"]=committed };
            });
        }
    }
    /// <summary>Convenience for live notes. CLI/RPC acknowledgements use CaptureCommitted.</summary>
    public Note Capture(string text,string? requestId=null)
    {
        lock(gate)
        {
            var receipt=CaptureCommitted(text,requestId);
            return GetNote(receipt["note_id"]!.GetValue<string>())??throw new InvalidOperationException("This capture was already committed and removed. Use its durable capture receipt; no new note was created.");
        }
    }
}
