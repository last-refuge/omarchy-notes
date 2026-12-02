namespace OmarchyNotes.Core;

public sealed record NoteRevision(string Id,long Revision);
public sealed record TrashToken(string Id,long Revision,long DeletedAt);
public sealed record TrashReceipt(string Id,IReadOnlyList<TrashToken> Entries);
public sealed record FolderDeletion(IReadOnlyList<string> FolderIds,TrashReceipt Trash);

public sealed partial class LibraryStore
{
    private static List<NoteRevision> CheckedNotes(IEnumerable<NoteRevision> source,bool empty=false)
    {
        var result=source.Take(10001).ToList();
        if(result.Count>10000||(!empty&&result.Count==0)||result.Select(n=>n.Id).Distinct(StringComparer.Ordinal).Count()!=result.Count||result.Any(n=>!Guid.TryParseExact(n.Id,"D",out _)||n.Id!=n.Id.ToLowerInvariant()||n.Revision<1||n.Revision==long.MaxValue))
            throw new ArgumentException("Choose at most 10,000 distinct notes with valid acknowledged revisions.");
        return result;
    }
    private List<string> FolderSubtree(string id)
    {
        var folders=ListFolders();if(!folders.Any(f=>f.Id==id))throw new IOException("That folder no longer exists.");
        var visiting=new HashSet<string>();var completed=new HashSet<string>();var order=new List<string>();
        void Visit(string next)
        {
            if(!visiting.Add(next))throw new IOException("Repair the cyclic folder hierarchy before deleting it.");
            if(!completed.Add(next))throw new IOException("The folder hierarchy contains duplicate identities.");
            foreach(var child in folders.Where(f=>f.ParentId==next))Visit(child.Id);
            visiting.Remove(next);order.Add(next);
        }
        Visit(id);return order;
    }
    public List<NoteRevision> FolderDeletionNotes(string id)
    {
        lock(gate)
        {
            Alive();var result=new List<NoteRevision>();
            foreach(string folder in FolderSubtree(id))
                foreach(var row in db.Query("SELECT id,revision FROM notes WHERE folder_id=? AND deleted_at IS NULL ORDER BY id",folder))result.Add(new((string)row["id"]!,(long)row["revision"]!));
            return CheckedNotes(result,true);
        }
    }
    public TrashReceipt TrashChecked(IEnumerable<NoteRevision> source) => RunAtomic(()=>
    {
        Writable();var notes=CheckedNotes(source);long time=Now;var entries=new List<TrashToken>();
        foreach(var expected in notes)
        {
            var note=GetNote(expected.Id)??throw new IOException("The note no longer exists.");
            if(note.DeletedAt is not null||note.Revision!=expected.Revision)throw new InvalidOperationException("The note changed before deletion. Save current drafts and review the deletion again.");
            entries.Add(new(note.Id,checked(note.Revision+1),time));
        }
        foreach(var token in entries)db.Execute("UPDATE notes SET deleted_at=?,revision=? WHERE id=?",time,token.Revision,token.Id);
        return new TrashReceipt(Id(),entries);
    });
    public List<Note> RestoreChecked(IEnumerable<NoteRevision> source) => RestoreCheckedCore(CheckedNotes(source),null);
    public List<Note> UndoTrash(TrashReceipt receipt)
    {
        if(!Guid.TryParseExact(receipt.Id,"D",out _)||receipt.Entries.Any(e=>e.DeletedAt<0))throw new ArgumentException("Invalid deletion receipt.");
        return RestoreCheckedCore(CheckedNotes(receipt.Entries.Select(e=>new NoteRevision(e.Id,e.Revision)),true),receipt);
    }
    private List<Note> RestoreCheckedCore(List<NoteRevision> notes,TrashReceipt? receipt) => RunAtomic(()=>
    {
        Writable();for(int i=0;i<notes.Count;i++)
        {
            var expected=notes[i];var note=GetNote(expected.Id)??throw new IOException("The deleted note no longer exists.");
            if(note.DeletedAt is null||note.Revision!=expected.Revision||(receipt is not null&&note.DeletedAt!=receipt.Entries[i].DeletedAt))throw new InvalidOperationException("This deletion has changed. Refresh Recently Deleted before restoring it.");
        }
        foreach(var note in notes)db.Execute("UPDATE notes SET deleted_at=NULL,revision=revision+1,folder_id=CASE WHEN EXISTS(SELECT 1 FROM folders f WHERE f.id=notes.folder_id AND f.deleted_at IS NULL) THEN folder_id ELSE NULL END WHERE id=?",note.Id);
        return notes.Select(n=>GetNote(n.Id)!).ToList();
    });
    public List<string> PurgeChecked(IEnumerable<NoteRevision> source) => RunAtomic(()=>
    {
        Writable();var notes=CheckedNotes(source);
        foreach(var expected in notes)
        { var note=GetNote(expected.Id)??throw new IOException("The deleted note no longer exists.");if(note.DeletedAt is null||note.Revision!=expected.Revision)throw new InvalidOperationException("The deletion changed before permanent removal. Refresh Recently Deleted."); }
        foreach(var note in notes)db.Execute("DELETE FROM notes WHERE id=?",note.Id);return notes.Select(n=>n.Id).ToList();
    });
    public FolderDeletion DeleteFolderChecked(string id,IEnumerable<NoteRevision> source) => RunAtomic(()=>
    {
        Writable();var expected=CheckedNotes(source,true).ToDictionary(n=>n.Id,n=>n.Revision,StringComparer.Ordinal);var folders=FolderSubtree(id);var current=new List<NoteRevision>();
        foreach(string folder in folders)
        {
            foreach(var row in db.Query("SELECT id,revision FROM notes WHERE folder_id=? AND deleted_at IS NULL",folder))current.Add(new((string)row["id"]!,(long)row["revision"]!));
            if(db.Long("SELECT count(*) FROM notes WHERE folder_id=? AND (revision<1 OR revision>=?)",folder,long.MaxValue)>0)throw new IOException("A note revision is out of range. Preserve the folder for recovery.");
        }
        if(current.Count!=expected.Count||current.Any(n=>!expected.TryGetValue(n.Id,out long revision)||revision!=n.Revision))throw new InvalidOperationException("The folder contents changed before deletion. Save all drafts and review the deletion again.");
        long time=Now;var entries=current.OrderBy(n=>n.Id,StringComparer.Ordinal).Select(n=>new TrashToken(n.Id,checked(n.Revision+1),time)).ToList();
        foreach(string folder in folders)
        { db.Execute("UPDATE notes SET deleted_at=coalesce(deleted_at,?),folder_id=NULL,revision=revision+1 WHERE folder_id=?",time,folder);db.Execute("DELETE FROM folders WHERE id=?",folder); }
        return new FolderDeletion(folders,new TrashReceipt(Id(),entries));
    });
}
