using System.Reflection;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using Xunit;

namespace OmarchyNotes.Core.Tests;

public sealed class StorageParityTests:IDisposable
{
    private readonly string root;
    public StorageParityTests()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory?.Name!="avalonia")directory=directory?.Parent??throw new IOException("Isolated Avalonia output required.");
        root=Path.Combine(directory.FullName,".cache","storage-parity",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
    }
    private string PathFor(string name)=>Path.Combine(root,name);
    private static Sqlite Database(LibraryStore store)=>(Sqlite)typeof(LibraryStore).GetField("db",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(store)!;
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public void DescendantDeletionReceiptRestoresOnlyNewlyTrashedNotesUnfiled()
    {
        using var store=new LibraryStore(PathFor("library"));var parent=store.CreateFolder("Work");var child=store.CreateFolder("Nested",parent.Id);var leaf=store.CreateFolder("Deep",child.Id);var outside=store.CreateFolder("Outside");
        var first=store.CreateNote(RichDocument.Create("Parent note"),parent.Id);var second=store.CreateNote(RichDocument.Create("Child note"),leaf.Id);var old=store.CreateNote(RichDocument.Create("Older trash"),child.Id);store.Trash(old.Id);old=store.GetNote(old.Id)!;
        var unrelated=store.CreateNote(RichDocument.Create("Unaffected"),outside.Id);
        var receipt=store.DeleteFolderChecked(parent.Id,store.FolderDeletionNotes(parent.Id));
        Assert.Equal(new[]{leaf.Id,child.Id,parent.Id},receipt.FolderIds);Assert.Equal(2,receipt.Trash.Entries.Count);Assert.DoesNotContain(receipt.Trash.Entries,t=>t.Id==old.Id);
        Assert.Single(store.ListFolders());var oldAfter=store.GetNote(old.Id)!;Assert.Equal(old.DeletedAt,oldAfter.DeletedAt);Assert.Equal(old.Revision+1,oldAfter.Revision);Assert.Null(oldAfter.FolderId);
        Assert.Equal(unrelated.Revision,store.GetNote(unrelated.Id)!.Revision);
        var restored=store.UndoTrash(receipt.Trash);Assert.Equal(2,restored.Count);Assert.All(restored,n=> { Assert.Null(n.DeletedAt);Assert.Null(n.FolderId); });
        Assert.Equal(first.UpdatedAt,store.GetNote(first.Id)!.UpdatedAt);Assert.True(JsonNode.DeepEquals(second.Body,store.GetNote(second.Id)!.Body));Assert.NotNull(store.GetNote(old.Id)!.DeletedAt);Assert.Single(store.ListFolders());
        Assert.Throws<InvalidOperationException>(()=>store.UndoTrash(receipt.Trash));
    }
    [Fact] public void StaleFolderSnapshotAndStaleUndoCannotPartiallyChangeOtherNotes()
    {
        using var store=new LibraryStore(PathFor("library"));var folder=store.CreateFolder("Folder");var first=store.CreateNote(RichDocument.Create("One"),folder.Id);var second=store.CreateNote(RichDocument.Create("Two"),folder.Id);
        var preview=store.FolderDeletionNotes(folder.Id);second=store.Save(second with { Body=RichDocument.Create("Changed during confirmation") });
        Assert.Throws<InvalidOperationException>(()=>store.DeleteFolderChecked(folder.Id,preview));Assert.Single(store.ListFolders());Assert.Null(store.GetNote(first.Id)!.DeletedAt);
        var receipt=store.TrashChecked([new(first.Id,first.Revision),new(second.Id,second.Revision)]);
        store.RestoreChecked([new(second.Id,store.GetNote(second.Id)!.Revision)]);store.Trash(second.Id);
        Assert.Throws<InvalidOperationException>(()=>store.UndoTrash(receipt));Assert.NotNull(store.GetNote(first.Id)!.DeletedAt);Assert.NotNull(store.GetNote(second.Id)!.DeletedAt);
        Assert.Throws<InvalidOperationException>(()=>store.PurgeChecked([new(first.Id,receipt.Entries[0].Revision),new(second.Id,receipt.Entries[1].Revision)]));Assert.NotNull(store.GetNote(first.Id));
    }
    [Fact] public void SqlFailureDuringSubtreeMutationRollsBackFoldersAndAllNotes()
    {
        using var store=new LibraryStore(PathFor("library"));var parent=store.CreateFolder("Parent");var child=store.CreateFolder("Child",parent.Id);var one=store.CreateNote(RichDocument.Create("One"),child.Id);var two=store.CreateNote(RichDocument.Create("Two"),parent.Id);
        Database(store).Batch("CREATE TRIGGER fail_parent_delete BEFORE DELETE ON folders WHEN old.id='"+parent.Id+"' BEGIN SELECT RAISE(ABORT,'injected deletion boundary'); END;");
        Assert.Throws<IOException>(()=>store.DeleteFolderChecked(parent.Id,store.FolderDeletionNotes(parent.Id)));Assert.Equal(2,store.ListFolders().Count);
        Assert.Null(store.GetNote(one.Id)!.DeletedAt);Assert.Equal(one.Revision,store.GetNote(one.Id)!.Revision);Assert.Equal(child.Id,store.GetNote(one.Id)!.FolderId);Assert.Equal(parent.Id,store.GetNote(two.Id)!.FolderId);
    }
    [Fact] public void SqlitePageExhaustionDoesNotAcknowledgeOrOverwriteLastGoodSave()
    {
        using var store=new LibraryStore(PathFor("library"));var note=store.CreateNote(RichDocument.Create("Acknowledged content"));var database=Database(store);
        database.Long("PRAGMA max_page_count="+(database.Long("PRAGMA page_count")+1));
        var error=Assert.Throws<IOException>(()=>store.Save(note with { Body=RichDocument.Create(new string('x',4*1024*1024)) }));Assert.Contains("full",error.Message,StringComparison.OrdinalIgnoreCase);
        var saved=store.GetNote(note.Id)!;Assert.Equal(note.Revision,saved.Revision);Assert.True(JsonNode.DeepEquals(note.Body,saved.Body));
    }
    [Theory]
    [InlineData("backup:snapshot")]
    [InlineData("backup:manifest")]
    [InlineData("publish:before")]
    public void CancelledBackupStagesNeverBecomeCompletedDestinations(string phase)
    {
        using var store=new LibraryStore(PathFor("library"));store.CreateNote(RichDocument.Create("Preserved source"));using var cancel=new CancellationTokenSource();bool reached=false;
        using(OperationCancellation.Begin(cancel.Token))using(StorageCheckpoints.Begin(p=> { if(p==phase){reached=true;cancel.Cancel();} }))
            Assert.Throws<OperationCanceledException>(()=>store.Backup(PathFor("cancelled")));
        Assert.True(reached);Assert.False(Directory.Exists(PathFor("cancelled")));Assert.Empty(Directory.GetDirectories(root,"*.partial"));Assert.Single(store.ListNotes());
    }
    [Fact] public void LateCancellationKeepsThePublishedCompletionReceipt()
    {
        using var store=new LibraryStore(PathFor("library"));store.CreateNote(RichDocument.Create("Complete"));using var cancel=new CancellationTokenSource();JsonObject completed;
        using(OperationCancellation.Begin(cancel.Token))using(StorageCheckpoints.Begin(p=> { if(p=="publish:after")cancel.Cancel(); }))completed=store.Backup(PathFor("complete"));
        Assert.True(cancel.IsCancellationRequested);Assert.True(Directory.Exists(completed["path"]!.GetValue<string>()));LibraryStore.InspectBackup(PathFor("complete"));
    }
    [Fact] public void CanonicalAliasSharesLibraryIdentityAndNeverBypassesLiveOwner()
    {
        using var store=new LibraryStore(PathFor("library"));string alias=PathFor("alias");Directory.CreateSymbolicLink(alias,store.Root);
        Assert.Equal(store.Root,LibraryStore.CanonicalLibraryPath(alias));Assert.Throws<LibraryBusyException>(()=>new LibraryStore(alias));Assert.Equal(Environment.ProcessId,LibraryStore.OwnerProcessId(alias));
    }
}
