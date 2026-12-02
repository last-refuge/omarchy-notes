using System.Security.Cryptography;
using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using Xunit;

namespace OmarchyNotes.App.Tests;

public sealed class TransferTests
{
    private const string ImageHash="bdec1de53e3c856d6973c7324a5d719d6f6169e01a6f75ae3b4453f419d625e2";
    private const string PdfHash="d7449961543b028f75a5778a6cbcfb8d3b7ea2dfe66da1efc60d9747f4fc4803";
    private static string AvaloniaRoot()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null&&directory.Name!="avalonia")directory=directory.Parent;
        return directory?.FullName??throw new IOException("Test output must remain in the isolated Avalonia project.");
    }
    private static byte[] Fixture(string hash)=>File.ReadAllBytes(Path.Combine(AvaloniaRoot(),"fixtures","qt-v1","blobs",hash[..2],hash));
    private static string Digest(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    private sealed class Scratch:IDisposable
    {
        public string Root { get; }=Path.Combine(AvaloniaRoot(),".cache","transfer-tests",Guid.NewGuid().ToString("N"));
        public Scratch()=>Directory.CreateDirectory(Root);
        public string PathFor(string name)=>Path.Combine(Root,name);
        public void Dispose(){if(Directory.Exists(Root))Directory.Delete(Root,true);}
    }
    private static Note SourceNote(LibraryStore store,Scratch temp)
    {
        string image=temp.PathFor("photo.png"),file=temp.PathFor("Report.pdf");File.WriteAllBytes(image,Fixture(ImageHash));File.WriteAllBytes(file,Fixture(PdfHash));
        var note=store.CreateNote(RichDocument.Create("Portable source\nUnicode é 日本語 and family 👩‍👩‍👧‍👦"));
        note.Body["future-document"]=new JsonObject { ["opaque"]=new JsonArray("keep",23,true) };
        var imageSpan=store.ImportAsset(note.Id,image,true);imageSpan["future-media"]=new JsonObject { ["keep"]=true };
        var attachment=store.ImportAsset(note.Id,file,false);attachment["future-label"]="Original styled metadata";
        ((JsonArray)note.Body["blocks"]![1]!["spans"]!).Add(imageSpan);((JsonArray)note.Body["blocks"]![1]!["spans"]!).Add(attachment);
        return store.Save(note);
    }
    [Fact] public void ClipboardBetweenAndWithinLibrariesPreservesBytesAndUnknownsWithFreshAttachments()
    {
        using var temp=new Scratch();using var source=new LibraryStore(temp.PathFor("source"));using var destination=new LibraryStore(temp.PathFor("destination"));
        var note=SourceNote(source,temp);string originalAttachment=RichDocument.References(note.Body,"attachment").Single();
        var encoded=ClipboardTransfer.Encode(source,note.Body);Assert.False(note.Body.ContainsKey("omarchy_clipboard"));Assert.Equal(1,encoded["omarchy_clipboard"]!["version"]!.GetValue<int>());
        Assert.Equal(2,((JsonArray)encoded["omarchy_clipboard"]!["assets"]!).Count);
        foreach(var targetStore in new[]{destination,source})
        {
            var target=targetStore.CreateNote(RichDocument.Create("Target"));var imported=ClipboardTransfer.Import(targetStore,encoded,target.Id);
            Assert.Null(imported.CreatedNote);Assert.False(imported.Document.ContainsKey("omarchy_clipboard"));RichDocument.Validate(imported.Document);
            string mapped=RichDocument.References(imported.Document,"attachment").Single();Assert.NotEqual(originalAttachment,mapped);
            Assert.Equal(Fixture(PdfHash),File.ReadAllBytes(targetStore.AttachmentPath(mapped)));Assert.Equal(Fixture(ImageHash),File.ReadAllBytes(targetStore.AssetPath(ImageHash)));
            Assert.True(JsonNode.DeepEquals(note.Body["future-document"],imported.Document["future-document"]));
            var spans=RichDocument.Leaves(imported.Document).SelectMany(b=>(b["spans"] as JsonArray??[]).OfType<JsonObject>()).ToArray();
            Assert.True(spans.Single(s=>s.ContainsKey("image"))["future-media"]!["keep"]!.GetValue<bool>());Assert.Equal("Original styled metadata",spans.Single(s=>s.ContainsKey("attachment"))["future-label"]!.GetValue<string>());
            var saved=targetStore.Save(target with { Body=imported.Document });Assert.Equal(target.Revision+1,saved.Revision);
            var roundtrip=ClipboardTransfer.Encode(targetStore,saved.Body);Assert.Equal(2,((JsonArray)roundtrip["omarchy_clipboard"]!["assets"]!).Count);
        }
        Assert.Equal(originalAttachment,RichDocument.References(source.GetNote(note.Id)!.Body,"attachment").Single());
    }
    [Fact] public void CorruptedAndMissingClipboardAssetsCannotCreatePartialNotes()
    {
        using var temp=new Scratch();using var source=new LibraryStore(temp.PathFor("source"));using var destination=new LibraryStore(temp.PathFor("destination"));
        var note=SourceNote(source,temp);var encoded=ClipboardTransfer.Encode(source,note.Body);
        var corrupt=RichDocument.Clone(encoded);corrupt["omarchy_clipboard"]!["assets"]![0]!["data"]=Convert.ToBase64String("wrong bytes"u8);
        Assert.Throws<InvalidDataException>(()=>ClipboardTransfer.Import(destination,corrupt,null));Assert.Empty(destination.ListNotes());
        var missing=RichDocument.Clone(encoded);((JsonArray)missing["omarchy_clipboard"]!["assets"]!).Clear();Assert.Throws<InvalidDataException>(()=>ClipboardTransfer.Import(destination,missing,null));Assert.Empty(destination.ListNotes());
        var duplicate=RichDocument.Clone(encoded);var assets=(JsonArray)duplicate["omarchy_clipboard"]!["assets"]!;assets.Add(assets[0]!.DeepClone());Assert.Throws<InvalidDataException>(()=>ClipboardTransfer.Import(destination,duplicate,null));Assert.Empty(destination.ListNotes());
        Assert.False(Directory.Exists(Path.Combine(destination.Root,"blobs")));
    }
    [Fact] public void FrozenRustEnvelopeShapeImportsWithoutASecondClipboardFormat()
    {
        using var temp=new Scratch();using var store=new LibraryStore(temp.PathFor("destination"));byte[] image=Fixture(ImageHash),pdf=Fixture(PdfHash);string attachment=Guid.NewGuid().ToString();
        // Exact Rust Bundle field names/types, built independently of Encode.
        var payload=new JsonObject
        {
            ["schema"]=1,["future-top"]=new JsonObject { ["value"]="preserve" },
            ["blocks"]=new JsonArray(new JsonObject { ["id"]="rust-block",["type"]="paragraph",["future-block"]=17,["spans"]=new JsonArray(new JsonObject { ["text"]="Rust portable media",["marks"]=new JsonArray("bold"),["future-span"]=true },new JsonObject { ["image"]=ImageHash,["alt"]="Picture" },new JsonObject { ["attachment"]=attachment }) }),
            ["omarchy_clipboard"]=new JsonObject { ["version"]=1,["assets"]=new JsonArray(new JsonObject { ["hash"]=ImageHash,["data"]=Convert.ToBase64String(image) },new JsonObject { ["hash"]=PdfHash,["data"]=Convert.ToBase64String(pdf) }),["attachments"]=new JsonArray(new JsonObject { ["id"]=attachment,["hash"]=PdfHash,["name"]="Report.pdf",["mime"]="application/pdf",["size"]=(long)pdf.Length }) }
        };
        var imported=ClipboardTransfer.Import(store,payload,null);Assert.NotNull(imported.CreatedNote);Assert.Equal("preserve",imported.Document["future-top"]!["value"]!.GetValue<string>());
        var note=store.Save(imported.CreatedNote! with { Body=imported.Document });string mapped=RichDocument.References(note.Body,"attachment").Single();Assert.NotEqual(attachment,mapped);Assert.Equal("Report.pdf",store.AttachmentInfo(mapped)["name"]!.GetValue<string>());Assert.Equal(PdfHash,Digest(File.ReadAllBytes(store.AttachmentPath(mapped))));
    }
    [Fact] public async Task PrivateInstanceCaptureAcknowledgesCommittedAndIdempotentRequests()
    {
        using var temp=new Scratch();using var store=new LibraryStore(temp.PathFor("library"));
        string runtime=Path.Combine(AvaloniaRoot(),".r",Guid.NewGuid().ToString("N")[..6]);Directory.CreateDirectory(runtime);if(OperatingSystem.IsLinux())File.SetUnixFileMode(runtime,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        string? prior=Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR",runtime);
        try
        {
            string socket;
            using(var server=new InstanceServer(store.Root,request=>
            {
                string id=request["request_id"]!.GetValue<string>();store.Capture(request["text"]!.GetValue<string>(),id);
                return Task.FromResult(new JsonObject { ["ok"]=true,["receipt"]=store.CaptureStatus(id) });
            }))
            {
                socket=InstanceServer.SocketPath(store.Root);Assert.True(File.Exists(socket));string request=Guid.NewGuid().ToString();
                var command=new JsonObject { ["request_id"]=request,["text"]="Private IPC 日本語\nCommitted once" };
                var first=await InstanceServer.TrySend(store.Root,command).WaitAsync(TimeSpan.FromSeconds(5),TestContext.Current.CancellationToken);Assert.True(first!["ok"]!.GetValue<bool>());Assert.Equal("saved",first["receipt"]!["status"]!.GetValue<string>());
                var second=await InstanceServer.TrySend(store.Root,command).WaitAsync(TimeSpan.FromSeconds(5),TestContext.Current.CancellationToken);Assert.True(second!["ok"]!.GetValue<bool>());Assert.Equal(first["receipt"]!["note_id"]!.ToString(),second["receipt"]!["note_id"]!.ToString());Assert.Single(store.ListNotes());
                var mismatch=(JsonObject)command.DeepClone();mismatch["text"]="Different";var failed=await InstanceServer.TrySend(store.Root,mismatch).WaitAsync(TimeSpan.FromSeconds(5),TestContext.Current.CancellationToken);Assert.False(failed!["ok"]!.GetValue<bool>());Assert.Single(store.ListNotes());
            }
            Assert.False(File.Exists(socket));
        }
        finally { Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR",prior);Directory.Delete(runtime,true); }
    }
}
