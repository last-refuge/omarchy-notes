using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia.Platform;

/// <summary>Same inert, self-contained rich clipboard envelope as the frozen Rust implementation.</summary>
public static class ClipboardTransfer
{
    private const int Maximum = 48 * 1024 * 1024;
    public static JsonObject Encode(LibraryStore store, JsonObject source)
    {
        var document = RichDocument.Clone(source); document.Remove("omarchy_clipboard"); RichDocument.Validate(document);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal); var attachments = new JsonArray();
        foreach (var span in Spans(document))
        {
            if (span["image"]?.GetValue<string>() is { } hash) Add(hash, store.AssetPath(hash));
            if (span["attachment"]?.GetValue<string>() is { } id && !attachments.OfType<JsonObject>().Any(a => a["id"]?.GetValue<string>() == id))
            {
                var metadata = store.AttachmentInfo(id); var digest = metadata["hash"]!.GetValue<string>();
                Add(digest, store.AttachmentPath(id)); attachments.Add(metadata);
            }
        }
        var bundle = new JsonObject { ["version"] = 1, ["assets"] = new JsonArray(assets.Select(a => (JsonNode)new JsonObject { ["hash"] = a.Key, ["data"] = Convert.ToBase64String(a.Value) }).ToArray()), ["attachments"] = attachments };
        document["omarchy_clipboard"] = bundle;
        if (Encoding.UTF8.GetByteCount(document.ToJsonString()) > Maximum) throw new InvalidDataException("This selection exceeds the 48 MiB clipboard limit.");
        return document;
        void Add(string hash, string path)
        {
            if (assets.ContainsKey(hash)) return;
            if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("One clipboard file exceeds 32 MiB.");
            var bytes = File.ReadAllBytes(path);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash) throw new InvalidDataException("A clipboard file failed its SHA-256 check.");
            if (assets.Values.Sum(b => (long)b.Length) + bytes.Length > 35 * 1024 * 1024) throw new InvalidDataException("Copy a smaller media selection.");
            assets.Add(hash, bytes);
        }
    }
    public sealed record Imported(JsonObject Document, Note? CreatedNote);
    public static Imported Import(LibraryStore store, JsonObject source, string? destinationNote)
    {
        if (Encoding.UTF8.GetByteCount(source.ToJsonString()) > Maximum) throw new InvalidDataException("Clipboard content exceeds 48 MiB.");
        var document = RichDocument.Clone(source);
        var bundle = document["omarchy_clipboard"] as JsonObject; document.Remove("omarchy_clipboard"); RichDocument.Validate(document);
        var media = Spans(document).Where(s => s.ContainsKey("image") || s.ContainsKey("attachment")).ToArray();
        if (media.Length == 0) return new(document, null);
        if (bundle == null || bundle["version"]?.GetValue<int>() != 1) throw new InvalidDataException("Media clipboard data is missing its verified file bundle. Copy the selection again.");
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var item in (bundle["assets"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var hash = item["hash"]?.GetValue<string>() ?? ""; var data = item["data"]?.GetValue<string>() ?? "";
            if (data.Length > 32 * 1024 * 1024 * 4 / 3 + 4) throw new InvalidDataException("Clipboard file exceeds 32 MiB.");
            var bytes = Convert.FromBase64String(data); total += bytes.Length;
            if (total > Maximum || bytes.Length > 32 * 1024 * 1024 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash || !assets.TryAdd(hash, bytes)) throw new InvalidDataException("Clipboard asset checksum, size or identity is invalid.");
        }
        var attachments = (bundle["attachments"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(a => a["id"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var span in media)
        {
            if (span["image"]?.GetValue<string>() is { } hash && !assets.ContainsKey(hash)) throw new InvalidDataException("Clipboard image bytes are missing.");
            if (span["attachment"]?.GetValue<string>() is { } id && (!attachments.TryGetValue(id, out var item) || !assets.TryGetValue(item["hash"]!.GetValue<string>(), out var bytes) || bytes.Length != item["size"]?.GetValue<long>())) throw new InvalidDataException("Clipboard attachment bytes or metadata are missing.");
        }
        var stage = Path.Combine(store.Root, "staging", "clipboard-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(stage);
        try
        {
            return store.RunAtomic(() =>
            {
                Note? created = destinationNote == null ? store.CreateNote() : null;
                var destination = destinationNote ?? created!.Id;
                var mappedImages = new Dictionary<string, string>(); var mappedAttachments = new Dictionary<string, string>();
                foreach (var span in media)
                {
                    if (span["image"]?.GetValue<string>() is { } hash)
                    {
                        if (!mappedImages.TryGetValue(hash, out var replacement))
                        {
                            var file = Path.Combine(stage, "image-" + hash); File.WriteAllBytes(file, assets[hash]);
                            replacement = store.ImportAsset(destination, file, true)["image"]!.GetValue<string>(); mappedImages.Add(hash, replacement);
                        }
                        span["image"] = replacement;
                    }
                    if (span["attachment"]?.GetValue<string>() is { } id)
                    {
                        if (!mappedAttachments.TryGetValue(id, out var replacement))
                        {
                            var item = attachments[id]; var fileName = Path.GetFileName(item["name"]?.GetValue<string>() ?? "Attachment"); if (fileName is "" or "." or "..") fileName = "Attachment";
                            var directory = Path.Combine(stage, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); var path = Path.Combine(directory, fileName);
                            File.WriteAllBytes(path, assets[item["hash"]!.GetValue<string>()]); replacement = store.ImportAsset(destination, path, false)["attachment"]!.GetValue<string>(); mappedAttachments.Add(id, replacement);
                        }
                        span["attachment"] = replacement;
                    }
                }
                return new Imported(document, created);
            });
        }
        finally { Directory.Delete(stage, true); }
    }
    private static IEnumerable<JsonObject> Spans(JsonObject document) => RichDocument.Leaves(document).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>());
}
