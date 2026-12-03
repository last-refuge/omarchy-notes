using System.Text;
using System.Text.Json.Nodes;

namespace OmarchyNotes.Core;

public sealed partial class LibraryStore
{
    /// <summary>Export exact unsaved bodies and their verified media without changing the library.</summary>
    public JsonObject ExportRecovery(IEnumerable<Note> source, string newDestination)
    {
        var notes = source.Select(n => n with { Body = RichDocument.Clone(n.Body) }).ToArray();
        if (notes.Length == 0) throw new InvalidOperationException("There are no drafts to export.");
        foreach (var note in notes) RichDocument.Validate(note.Body);
        lock (gate)
        {
            Alive(); var (destination, stage) = StageFor(newDestination);
            try
            {
                var attachments = new JsonArray(); var hashes = new SortedDictionary<string, long>(StringComparer.Ordinal); var attachmentIds = new HashSet<string>();
                foreach (var note in notes)
                {
                    OperationCancellation.Check();
                    foreach (var hash in RichDocument.References(note.Body, "image"))
                    {
                        var row = db.Query("SELECT size FROM blobs WHERE hash=?", hash).SingleOrDefault() ?? throw new IOException("A draft references an unregistered image. The recovery export is incomplete.");
                        hashes[hash] = (long)row["size"]!;
                    }
                    foreach (var id in RichDocument.References(note.Body, "attachment"))
                    {
                        var row = db.Query("SELECT * FROM attachments WHERE id=?", id).SingleOrDefault() ?? throw new IOException("A draft attachment is missing. The recovery export is incomplete.");
                        if ((string)row["note_id"]! != note.Id) throw new IOException("A draft references another note's attachment. The recovery export is incomplete.");
                        hashes[(string)row["blob_hash"]!] = (long)row["size"]!;
                        if (!attachmentIds.Add(id)) continue;
                        attachments.Add(new JsonObject { ["id"] = id, ["note_id"] = note.Id, ["blob_hash"] = (string)row["blob_hash"]!, ["file_name"] = (string)row["file_name"]!, ["mime_type"] = (string)row["mime_type"]!, ["size"] = (long)row["size"]!, ["created_at"] = (long)row["created_at"]! });
                    }
                }
                foreach (var (hash, size) in hashes)
                {
                    VerifyBlob(hash, size); var target = BlobPath(stage, hash); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    CopyVerified(BlobPath(Root, hash), target, hash, size); SyncDirectory(Path.GetDirectoryName(target)!);
                }
                var bodies = new JsonArray(notes.Select(n => (JsonNode)new JsonObject { ["id"] = n.Id, ["folder"] = n.FolderId, ["body"] = n.Body.DeepClone(), ["revision"] = n.Revision, ["created_at"] = n.CreatedAt, ["updated_at"] = n.UpdatedAt, ["pinned"] = n.Pinned }).ToArray());
                var manifest = new JsonObject { ["omarchy_notes_recovery"] = 1, ["notes"] = bodies, ["attachments"] = attachments, ["source_library"] = Root };
                using (var file = new FileStream(Path.Combine(stage, "recovery.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(Encoding.UTF8.GetBytes(manifest.ToJsonString(RichDocument.JsonOptions))); file.Flush(true); }
                if (Directory.Exists(Path.Combine(stage, "blobs"))) SyncDirectory(Path.Combine(stage, "blobs"));
                Publish(stage, destination); return new JsonObject { ["path"] = destination, ["notes"] = notes.Length, ["blobs"] = hashes.Count };
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
    }
}
