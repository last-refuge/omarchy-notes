using System.Security.Cryptography;
using System.Text.Json.Nodes;
using global::Avalonia.Controls;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input.Platform;
using OmarchyNotes.Avalonia.Editor;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using Xunit;

namespace OmarchyNotes.App.Tests;

public sealed class ClipboardLimitTests
{
    sealed class Scratch : IDisposable
    {
        public string Root { get; }
        public Scratch()
        {
            var parent = new DirectoryInfo(AppContext.BaseDirectory);
            while (parent?.Name != "avalonia") parent = parent?.Parent ?? throw new IOException("Isolated test output required.");
            Root = Path.Combine(parent.FullName, ".cache", "clipboard-limits", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Root);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
    static string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    static JsonObject Envelope(string kind, int count, int version = 1)
    {
        var body = RichDocument.Create("An unchanged draft"); var assets = new JsonArray(); var attachments = new JsonArray();
        for (var n = 0; n < count; n++)
        {
            byte[] data = [(byte)n]; var hash = Digest(data);
            if (kind == "assets") assets.Add(new JsonObject { ["hash"] = hash, ["data"] = Convert.ToBase64String(data) });
            else attachments.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["hash"] = hash, ["name"] = "Test.txt", ["mime"] = "text/plain", ["size"] = 1L });
        }
        body["omarchy_clipboard"] = new JsonObject { ["version"] = version, ["assets"] = assets, ["attachments"] = attachments }; return body;
    }
    [Theory]
    [InlineData("assets")]
    [InlineData("attachments")]
    public void Inbound65ResourcesCannotCreatePartialNotesOrFiles(string kind)
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var packet = Envelope(kind, 65); var before = packet.ToJsonString();
        var error = Assert.Throws<InvalidDataException>(() => ClipboardTransfer.Import(store, packet, null));
        Assert.Contains("64", error.Message); Assert.Equal(before, packet.ToJsonString()); Assert.Empty(store.ListNotes());
        Assert.False(Directory.Exists(Path.Combine(store.Root, "blobs"))); Assert.False(Directory.Exists(Path.Combine(store.Root, "staging")));
    }
    [Theory]
    [InlineData("assets", 0)]
    [InlineData("assets", 1)]
    [InlineData("attachments", 1)]
    public void Exact64ItemEnvelopesStayCompatibleWithoutInstallingUnreferencedFiles(string kind, int version)
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var packet = Envelope(kind, 64, version); var result = ClipboardTransfer.Import(store, packet, null);
        Assert.Null(result.CreatedNote); Assert.Equal("An unchanged draft", RichDocument.PlainText(result.Document)); Assert.Empty(store.ListNotes());
        Assert.False(Directory.Exists(Path.Combine(store.Root, "blobs")));
    }
    [Fact]
    public void CombinedAssetByteLimitIs32MiBEvenBelowTheEncoded48MiBLimit()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var packet = Envelope("assets", 0); var assets = packet["omarchy_clipboard"]!["assets"]!.AsArray();
        foreach (var length in new[] { 16 * 1024 * 1024, 16 * 1024 * 1024 + 1 })
        {
            var data = new byte[length]; assets.Add(new JsonObject { ["hash"] = Digest(data), ["data"] = Convert.ToBase64String(data) });
        }
        var error = Assert.Throws<InvalidDataException>(() => ClipboardTransfer.Import(store, packet, null));
        Assert.Contains("32 MiB", error.Message); Assert.Empty(store.ListNotes()); Assert.False(Directory.Exists(Path.Combine(store.Root, "blobs")));
    }
    static Note Attachments(LibraryStore store, Scratch temp, int count)
    {
        var note = store.CreateNote(RichDocument.Create("")); var file = Path.Combine(temp.Root, "tiny.txt"); File.WriteAllText(file, "x");
        var spans = note.Body["blocks"]![0]!["spans"]!.AsArray(); spans.Clear();
        for (var i = 0; i < count; i++) spans.Add(store.ImportAsset(note.Id, file, false));
        return store.Save(note);
    }
    [Fact]
    public void Outbound64AttachmentsAreValidAnd65AreRejectedWithoutMutatingSource()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = Attachments(store, temp, 64); var packet = ClipboardTransfer.Encode(store, note.Body);
        Assert.Equal(64, packet["omarchy_clipboard"]!["attachments"]!.AsArray().Count); Assert.Single(packet["omarchy_clipboard"]!["assets"]!.AsArray());
        note.Body["blocks"]![0]!["spans"]!.AsArray().Add(store.ImportAsset(note.Id, Path.Combine(temp.Root, "tiny.txt"), false));
        var before = note.Body.ToJsonString(); var error = Assert.Throws<InvalidDataException>(() => ClipboardTransfer.Encode(store, note.Body));
        Assert.Contains("64", error.Message); Assert.Equal(before, note.Body.ToJsonString()); Assert.Equal(64, RichDocument.References(store.GetNote(note.Id)!.Body, "attachment").Count());
    }
    [Fact]
    public void Outbound64DistinctImageAssetsAreValidAnd65AreRejected()
    {
        using var temp = new Scratch(); using var store = new LibraryStore(Path.Combine(temp.Root, "library"));
        var note = store.CreateNote(RichDocument.Create("")); var spans = note.Body["blocks"]![0]!["spans"]!.AsArray(); spans.Clear();
        var path = Path.Combine(temp.Root, "tiny.png");
        for (byte index = 0; index < 65; index++)
        {
            using var bitmap = new SkiaSharp.SKBitmap(4, 4); bitmap.Erase(new SkiaSharp.SKColor(index, 50, 100));
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap); using var bytes = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); File.WriteAllBytes(path, bytes.ToArray());
            spans.Add(store.ImportAsset(note.Id, path, true));
            if (index == 63) Assert.Equal(64, ClipboardTransfer.Encode(store, note.Body)["omarchy_clipboard"]!["assets"]!.AsArray().Count);
        }
        var before = note.Body.ToJsonString(); var error = Assert.Throws<InvalidDataException>(() => ClipboardTransfer.Encode(store, note.Body));
        Assert.Contains("64", error.Message); Assert.Equal(before, note.Body.ToJsonString());
    }
    [AvaloniaFact]
    public async Task FailedCopyRetainsTheClipboardAndFailedPasteRetainsTheDraft()
    {
        using var temp = new Scratch(); using var source = new LibraryStore(Path.Combine(temp.Root, "source")); using var target = new LibraryStore(Path.Combine(temp.Root, "target"));
        var note = Attachments(source, temp, 65); var editor = new RichNoteEditor { Document = note.Body, PrepareCopiedFragment = body => Task.FromResult(ClipboardTransfer.Encode(source, body)) };
        var window = new Window { Width = 500, Height = 400, Content = editor }; window.Show();
        try
        {
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("Prior clipboard remains"); editor.Model.SelectAll(); var before = editor.Model.Document.ToJsonString();
            Assert.False(await editor.CopyAsync()); Assert.Equal("Prior clipboard remains", await clipboard.TryGetTextAsync()); Assert.Equal(before, editor.Model.Document.ToJsonString()); Assert.Contains("64", editor.Error);
            var data = new global::Avalonia.Input.DataTransfer(); var item = new global::Avalonia.Input.DataTransferItem();
            item.Set(global::Avalonia.Input.DataFormat.CreateBytesPlatformFormat("application/x-omarchy-notes-fragment+json"), System.Text.Encoding.UTF8.GetBytes(Envelope("assets", 65).ToJsonString())); data.Add(item);
            await clipboard.SetDataAsync(data); editor.PreparePastedFragment = (body, _) => Task.FromResult(ClipboardTransfer.Import(target, body, null).Document);
            await editor.PasteAsync(); Assert.Equal(before, editor.Model.Document.ToJsonString()); Assert.Empty(target.ListNotes()); Assert.Contains("64", editor.Error);
        }
        finally { window.Close(); editor.Dispose(); }
    }
}
