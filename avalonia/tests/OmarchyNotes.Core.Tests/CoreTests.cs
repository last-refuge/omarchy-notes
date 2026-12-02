using System.Security.Cryptography;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using Xunit;

namespace OmarchyNotes.Core.Tests;

public sealed class CoreTests : IDisposable
{
    private readonly string root;
    public CoreTests()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null && directory.Name!="avalonia")directory=directory.Parent;
        if(directory is null)throw new IOException("Tests must run from the isolated Avalonia tree.");
        root=Path.Combine(directory.FullName,".cache","core-tests",Guid.NewGuid().ToString());Directory.CreateDirectory(root);
    }
    private string PathFor(string name)=>Path.Combine(root,name);
    private static string Hash(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    private static void CopyTree(string from,string to)
    { Directory.CreateDirectory(to);foreach(string file in Directory.GetFiles(from))File.Copy(file,Path.Combine(to,Path.GetFileName(file)));foreach(string directory in Directory.GetDirectories(from))CopyTree(directory,Path.Combine(to,Path.GetFileName(directory))); }
    public void Dispose() { if(Directory.Exists(root))Directory.Delete(root,true); }

    [Fact] public void SharedFixturesAndUnknownPropertiesRemainLossless()
    {
        var documents=(JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"RustFixture","documents.json")))!;
        foreach(var item in documents.OfType<JsonObject>())
        {
            var doc=(JsonObject)item["body"]!;RichDocument.Validate(doc);
            Assert.True(JsonNode.DeepEquals(doc,RichDocument.Parse(doc.ToJsonString())));
            Assert.Equal(item["title"]!.GetValue<string>(),RichDocument.Title(doc));
        }
        var table=RichDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"merged-table.json")));
        table["unknown"] = new JsonObject { ["unicode"]="日本語 é 👩‍👩‍👧‍👦",["number"]=23 };
        ((JsonObject)((JsonArray)table["blocks"]!)[0]!)["future"] = new JsonArray(1,true,"x");
        Assert.True(JsonNode.DeepEquals(table,RichDocument.Parse(table.ToJsonString())));
        var clone=RichDocument.Clone(table);clone["unknown"]!["number"]=42;Assert.Equal(23,table["unknown"]!["number"]!.GetValue<int>());
    }
    [Fact] public void ValidationRefusesFutureKindsBadReferencesAndDuplicateIds()
    {
        foreach(string json in new[]{"{\"schema\":4,\"blocks\":[]}","{\"schema\":1,\"blocks\":[{\"id\":\"a\",\"type\":\"quote\"}]}","{\"schema\":1,\"blocks\":[{\"id\":\"a\",\"type\":\"future\"}]}","{\"schema\":1,\"blocks\":[{\"id\":\"a\",\"type\":\"paragraph\",\"spans\":[{\"image\":\"../../etc/passwd\"}]}]}"})Assert.Throws<InvalidDataException>(()=>RichDocument.Parse(json));
        var duplicate=RichDocument.Create("two\nblocks");duplicate["blocks"]![1]!["id"]=duplicate["blocks"]![0]!["id"]!.GetValue<string>();Assert.Throws<InvalidDataException>(()=>RichDocument.Validate(duplicate));
        var bad=RichDocument.Create();((JsonArray)bad["blocks"]![0]!["spans"]!).Add(new JsonObject { ["text"]="x",["attachment"]=Guid.NewGuid().ToString() });Assert.Throws<InvalidDataException>(()=>RichDocument.Validate(bad));
    }
    [Fact] public void SummaryUsesQtUtf16AndMultilineRules()
    {
        var doc=RichDocument.Create(" \n  Hello \nworld\n\tnext\n line ");Assert.Equal("Hello",RichDocument.Title(doc));Assert.Equal("world next line",RichDocument.Snippet(doc));
        doc=RichDocument.Create(string.Concat(Enumerable.Repeat("😀",101))+"\n"+string.Concat(Enumerable.Repeat("😀",80)));Assert.Equal(200,RichDocument.Title(doc).Length);Assert.Equal(160,RichDocument.Snippet(doc).Length);
        ((JsonArray)doc["blocks"]!).Add(RichDocument.Block("more"));Assert.Equal(string.Concat(Enumerable.Repeat("😀",79))+"…",RichDocument.Snippet(doc));
    }
    [Fact] public void RustSqliteCopyRoundTripsWithoutLosingMetadataOrHistory()
    {
        string copy=PathFor("copied-library");CopyTree(Path.Combine(AppContext.BaseDirectory,"RustFixture"),copy);
        using(var original=new Sqlite(Path.Combine(copy,"library.sqlite3"),true))
        {
            var baseline=original.Query("SELECT * FROM notes ORDER BY id");
            using var store=new LibraryStore(copy);Assert.Equal(2,store.Schema);Assert.Equal(baseline.Count,store.ListNotes().Count);
            foreach(var row in baseline)
            {
                var note=store.GetNote((string)row["id"]!)!;Assert.True(JsonNode.DeepEquals(RichDocument.Parse((string)row["body"]!),note.Body));
                Assert.Equal((long)row["revision"]!,note.Revision);Assert.Equal((long)row["created_at"]!,note.CreatedAt);
            }
            var first=store.ListNotes()[0];var body=RichDocument.Clone(first.Body);body["future-document"] = new JsonObject { ["keep"]=true };((JsonArray)body["blocks"]!).Add(RichDocument.Block("A C# edit #Tödo"));
            var saved=store.Save(first with { Body=body });Assert.Equal(first.Revision+1,saved.Revision);Assert.Equal(first.CreatedAt,saved.CreatedAt);Assert.True(JsonNode.DeepEquals(body,saved.Body));
        }
        using var reopen=new LibraryStore(copy);Assert.Contains(reopen.ListNotes(),n=>n.Body.ContainsKey("future-document"));
    }
    [Fact] public void RevisionConflictsAndFilingCannotOverwriteCommittedContent()
    {
        using var store=new LibraryStore(PathFor("library"));var note=store.CreateNote(RichDocument.Create("First\nOriginal"));var folder=store.CreateFolder(" Work ");store.MoveNote(note.Id,folder.Id);
        var saved=store.Save(note with { Body=RichDocument.Create("Edited\n#work/sub") });Assert.Equal(folder.Id,saved.FolderId);
        Assert.Throws<RevisionConflictException>(()=>store.Save(note with { Body=RichDocument.Create("Stale") }));Assert.Equal("Edited",store.GetNote(note.Id)!.Title);
        Assert.Single(store.ListNotes("edi",folder.Id));Assert.Empty(store.ListNotes("dit",folder.Id));Assert.Empty(store.ListNotes("* \" + -"));Assert.Throws<ArgumentException>(()=>store.ListNotes(string.Join(' ',Enumerable.Repeat("word",33))));store.SetPinned(note.Id,true);Assert.Single(store.ListNotes(pinnedOnly:true));
        store.Trash(note.Id);Assert.Throws<IOException>(()=>store.Save(saved));Assert.Empty(store.ListNotes());Assert.Single(store.ListNotes(deleted:true));store.Restore(note.Id);Assert.Single(store.ListNotes());
    }
    [Fact] public void FolderCycleSiblingAndDeletionRulesAreAtomic()
    {
        using var store=new LibraryStore(PathFor("library"));var work=store.CreateFolder("Work");var client=store.CreateFolder("Client",work.Id);store.CreateFolder("Client");
        Assert.Throws<InvalidOperationException>(()=>store.CreateFolder("client",work.Id));Assert.Throws<InvalidOperationException>(()=>store.MoveFolder(work.Id,client.Id));
        var note=store.CreateNote(RichDocument.Create("Inside"),client.Id);store.DeleteFolder(work.Id);Assert.Single(store.ListFolders());Assert.NotNull(store.GetNote(note.Id)!.DeletedAt);Assert.Null(store.GetNote(note.Id)!.FolderId);
        store.Restore(note.Id);Assert.Null(store.GetNote(note.Id)!.FolderId);
    }
    [Fact] public void CaptureReceiptsAreAtomicIdempotentAndSurviveDeletion()
    {
        using var store=new LibraryStore(PathFor("library"));string request=Guid.NewGuid().ToString();var note=store.Capture("Hello\r\nworld",request);var same=store.Capture("Hello\nworld",request);
        Assert.Equal(note.Id,same.Id);Assert.Single(store.ListNotes());Assert.Equal("saved",store.CaptureStatus(request)["status"]!.GetValue<string>());
        var receipt=store.CaptureCommitted("Hello\nworld",request);Assert.Throws<InvalidOperationException>(()=>store.CaptureCommitted("Different",request));store.Trash(note.Id);store.Purge(note.Id);
        Assert.True(JsonNode.DeepEquals(receipt,store.CaptureCommitted("Hello\nworld",request)));Assert.Empty(store.ListNotes());Assert.Equal(note.Id,store.CaptureStatus(request)["note_id"]!.GetValue<string>());
    }
    [Fact] public void CaptureStatusInspectionNeverCreatesOrMigratesAndReadsActiveWal()
    {
        string id=Guid.NewGuid().ToString(),missing=PathFor("not-created");Assert.Equal("not_found",LibraryStore.InspectCaptureStatus(missing,id)["status"]!.GetValue<string>());Assert.False(Directory.Exists(missing));
        string empty=PathFor("empty-folder");Directory.CreateDirectory(empty);Assert.Equal("not_found",LibraryStore.InspectCaptureStatus(empty,id)["status"]!.GetValue<string>());Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
        string library=PathFor("library");JsonObject committed;
        using(var store=new LibraryStore(library))
        {
            committed=store.CaptureCommitted("Read the WAL 日本語",id);string owner=Path.Combine(library,".lock");var lockTime=File.GetLastWriteTimeUtc(owner);long lockLength=new FileInfo(owner).Length;
            var receipt=LibraryStore.InspectCaptureStatus(library,id);Assert.Equal("saved",receipt["status"]!.GetValue<string>());Assert.Equal(committed["note_id"]!.ToString(),receipt["note_id"]!.ToString());Assert.True(File.Exists(owner));Assert.Equal(lockTime,File.GetLastWriteTimeUtc(owner));Assert.Equal(lockLength,new FileInfo(owner).Length);
        }
        string database=Path.Combine(library,"library.sqlite3");using(var raw=new Sqlite(database))raw.Batch("PRAGMA user_version=1;");string before=Hash(database);
        Assert.Equal("saved",LibraryStore.InspectCaptureStatus(library,id)["status"]!.GetValue<string>());Assert.False(File.Exists(Path.Combine(library,".lock")));Assert.Equal(before,Hash(database));
        using(var raw=new Sqlite(database))Assert.Equal(1,raw.Long("PRAGMA user_version"));
    }
    [Fact] public void DurableCaptureRetriesWorkWithFailedWriterAndCorruptReceiptsAreRefused()
    {
        string library=PathFor("library"),id=Guid.NewGuid().ToString();JsonObject receipt;
        using(var store=new LibraryStore(library)) { receipt=store.CaptureCommitted("Already committed",id);store.Trash(receipt["note_id"]!.GetValue<string>());store.Purge(receipt["note_id"]!.GetValue<string>()); }
        using(var failed=new LibraryStore(library,true)) { Assert.True(JsonNode.DeepEquals(receipt,failed.CaptureCommitted("Already committed",id)));Assert.Empty(failed.ListNotes());Assert.Throws<IOException>(()=>failed.CaptureCommitted("New request")); }
        using(var raw=new Sqlite(Path.Combine(library,"library.sqlite3")))raw.Execute("UPDATE rust_capture_requests_v1 SET payload_sha256='invalid' WHERE request_id=?",id);
        Assert.Throws<InvalidDataException>(()=>LibraryStore.InspectCaptureStatus(library,id));
    }
    [Fact] public void AtomicImportAndNestedFailureDoNotLeavePartialSqlMetadata()
    {
        using var store=new LibraryStore(PathFor("library"));
        Assert.Throws<InvalidOperationException>(()=>store.RunAtomic<bool>(()=> { var folder=store.CreateFolder("Rollback");store.CreateNote(RichDocument.Create("Never committed"),folder.Id);throw new InvalidOperationException("Injected boundary failure"); }));
        Assert.Empty(store.ListNotes());Assert.Empty(store.ListFolders());
        var note=store.RunAtomic(()=> { var folder=store.CreateFolder("Committed");return store.CreateNote(RichDocument.Create("Together"),folder.Id); });Assert.Equal("Together",note.Title);Assert.Single(store.ListFolders());
    }
    [Fact] public void CancellationBeforeWorkOrCommitCannotPublishNotesOrBackups()
    {
        using var store=new LibraryStore(PathFor("library"));using var cancel=new CancellationTokenSource();cancel.Cancel();
        using(OperationCancellation.Begin(cancel.Token))
        {
            Assert.Throws<OperationCanceledException>(()=>store.CreateNote(RichDocument.Create("Never started")));
            Assert.Throws<OperationCanceledException>(()=>store.Backup(PathFor("cancelled-backup")));
        }
        Assert.Empty(store.ListNotes());Assert.False(Directory.Exists(PathFor("cancelled-backup")));
        using var during=new CancellationTokenSource();
        using(OperationCancellation.Begin(during.Token))
            Assert.Throws<OperationCanceledException>(()=>store.RunAtomic(()=> { store.CreateFolder("Rolled back");var note=store.CreateNote(RichDocument.Create("Not acknowledged"));during.Cancel();return note; }));
        Assert.Empty(store.ListNotes());Assert.Empty(store.ListFolders());
        store.CreateNote(RichDocument.Create("Still usable"));store.Backup(PathFor("complete-backup"));
        using(OperationCancellation.Begin(cancel.Token))Assert.Throws<OperationCanceledException>(()=>LibraryStore.RestoreBackup(PathFor("complete-backup"),PathFor("cancelled-restore")));
        Assert.False(Directory.Exists(PathFor("cancelled-restore")));Assert.Empty(Directory.GetDirectories(root,"*.partial",SearchOption.AllDirectories));
    }
    [Fact] public void AssetsDuplicateBackupAndRestoreRetainExactBytesAndFreshIdentity()
    {
        string library=PathFor("library"),file=PathFor("Report.pdf");File.WriteAllBytes(file,"%PDF-synthetic attachment"u8.ToArray());string backup=PathFor("backup"),restored=PathFor("restored");
        string noteId,duplicateId,firstAttachment,secondAttachment;
        using(var store=new LibraryStore(library))
        {
            var note=store.CreateNote(RichDocument.Create("Document"));var span=store.ImportAsset(note.Id,file,false);firstAttachment=span["attachment"]!.GetValue<string>();
            ((JsonArray)note.Body["blocks"]![0]!["spans"]!).Add(span);note=store.Save(note);var duplicate=store.Duplicate(note.Id);noteId=note.Id;duplicateId=duplicate.Id;secondAttachment=RichDocument.References(duplicate.Body,"attachment").Single();
            Assert.NotEqual(firstAttachment,secondAttachment);Assert.NotEqual(note.Body["blocks"]![0]!["id"]!.ToString(),duplicate.Body["blocks"]![0]!["id"]!.ToString());Assert.Equal(Hash(file),Hash(store.AttachmentPath(secondAttachment)));
            var receipt=store.Backup(backup);var manifest=(JsonObject)receipt["manifest"]!;Assert.Equal("omarchy-notes-backup",manifest["format"]!.GetValue<string>());Assert.Equal("0.1.0-avalonia",manifest["appVersion"]!.GetValue<string>());Assert.Equal(1,manifest["formatVersion"]!.GetValue<int>());Assert.Equal(note.Revision,manifest["committedRevisions"]![note.Id]!.GetValue<long>());
            Assert.Throws<IOException>(()=>store.Backup(backup));Assert.True(JsonNode.DeepEquals(receipt,LibraryStore.InspectBackup(backup)));
            LibraryStore.RestoreBackup(backup,restored);
        }
        using(var store=new LibraryStore(restored)) { Assert.Equal(2,store.ListNotes().Count);Assert.Equal(Hash(file),Hash(store.AttachmentPath(firstAttachment)));Assert.NotNull(store.GetNote(noteId));Assert.NotNull(store.GetNote(duplicateId)); }
        File.AppendAllText(Path.Combine(backup,"library.sqlite3"),"corrupt");Assert.Throws<InvalidDataException>(()=>LibraryStore.InspectBackup(backup));Assert.Throws<InvalidDataException>(()=>LibraryStore.RestoreBackup(backup,PathFor("refused")));Assert.False(Directory.Exists(PathFor("refused")));
    }
    [Fact] public void QuoteUpgradeRequiresVerifiedBackupAndPreservesOriginalHistory()
    {
        using var store=new LibraryStore(PathFor("library"));var note=store.CreateNote(RichDocument.Create("Original"));var quote=RichDocument.Create("Words");quote["schema"]=2;quote["blocks"]![0]!["type"]="quote";
        Assert.Throws<InvalidOperationException>(()=>store.Save(note with { Body=quote }));var receipt=store.UpgradeForQuotes(PathFor("pre-upgrade"));Assert.Equal(3,store.Schema);Assert.True(Path.IsPathFullyQualified(receipt["backup_path"]!.GetValue<string>()));Assert.Equal(1,RichDocument.Number(store.GetNote(note.Id)!.Body,"schema"));
        var saved=store.Save(note with { Body=quote });Assert.Equal(2,RichDocument.Number(saved.Body,"schema"));Assert.Equal(2,LibraryStore.InspectBackup(PathFor("pre-upgrade"))["manifest"]!["schemaVersion"]!.GetValue<int>());
    }
    [Fact] public void ForeignAttachmentsAndChangedBytesCannotEnterAcknowledgedSaves()
    {
        using var store=new LibraryStore(PathFor("library"));string file=PathFor("file.txt");File.WriteAllText(file,"original bytes");
        var source=store.CreateNote(RichDocument.Create("Source"));var span=store.ImportAsset(source.Id,file,false);string attachment=span["attachment"]!.GetValue<string>();
        ((JsonArray)source.Body["blocks"]![0]!["spans"]!).Add(span);source=store.Save(source);
        var destination=store.CreateNote(RichDocument.Create("Destination"));var body=RichDocument.Clone(destination.Body);((JsonArray)body["blocks"]![0]!["spans"]!).Add(span.DeepClone());
        Assert.Throws<IOException>(()=>store.Save(destination with { Body=body }));Assert.Equal(destination.Revision,store.GetNote(destination.Id)!.Revision);
        File.WriteAllText(store.AttachmentPath(attachment),"tampered bytes");Assert.Throws<IOException>(()=>store.Save(source));Assert.Equal(source.Revision,store.GetNote(source.Id)!.Revision);
    }
    [Fact] public void UnfiledPaginationAndExplicitThirtyDayPurgeKeepOtherNotes()
    {
        string library=PathFor("library");using var store=new LibraryStore(library);var folder=store.CreateFolder("Filed");store.CreateNote(RichDocument.Create("Filed note"),folder.Id);
        var first=store.CreateNote(RichDocument.Create("A"));var second=store.CreateNote(RichDocument.Create("B"));var third=store.CreateNote(RichDocument.Create("C"));
        Assert.Equal(2,store.ListNotes(sort:"title",limit:2,unfiledOnly:true).Count);Assert.Equal(third.Id,Assert.Single(store.ListNotes(sort:"title",limit:2,offset:2,unfiledOnly:true)).Id);
        store.Trash(first.Id);store.Trash(second.Id);long time=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();long cutoff=time-30L*24*60*60*1000;
        using(var raw=new Sqlite(Path.Combine(library,"library.sqlite3"))) { raw.Execute("UPDATE notes SET deleted_at=? WHERE id=?",cutoff,first.Id);raw.Execute("UPDATE notes SET deleted_at=? WHERE id=?",cutoff+1,second.Id); }
        Assert.Equal(1,store.PurgeExpired(time));Assert.Null(store.GetNote(first.Id));Assert.NotNull(store.GetNote(second.Id));Assert.NotNull(store.GetNote(third.Id));
    }
    [Fact] public void UnknownSchemaFailedSavesAndLiveOwnershipNeverModifyNotes()
    {
        string path=PathFor("library");using(var store=new LibraryStore(path)) { store.CreateNote(RichDocument.Create("Safe"));Assert.Throws<LibraryBusyException>(()=>new LibraryStore(path)); }
        using(var failed=new LibraryStore(path,true)) { Assert.Throws<IOException>(()=>failed.CreateNote(RichDocument.Create("Not saved")));Assert.Single(failed.ListNotes()); }
        string database=Path.Combine(path,"library.sqlite3");using(var raw=new Sqlite(database))raw.Batch("PRAGMA user_version=99;");string before=Hash(database);Assert.Throws<InvalidDataException>(()=>new LibraryStore(path));Assert.Equal(before,Hash(database));
    }
}
