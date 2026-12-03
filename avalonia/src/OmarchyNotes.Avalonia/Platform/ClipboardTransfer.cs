using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia.Platform;

/// <summary>Same inert, self-contained rich clipboard envelope as the frozen Rust implementation.</summary>
public static class ClipboardTransfer
{
    private const int Maximum = 48 * 1024 * 1024;
    private const int MaximumFiles = 64;
    private const int MaximumAssetBytes = 32 * 1024 * 1024;
    public static JsonObject Encode(LibraryStore store, JsonObject source)
    {
        var document = RichDocument.Clone(source); document.Remove("omarchy_clipboard"); RichDocument.Validate(document);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal); var attachments = new JsonArray();
        foreach (var span in Spans(document))
        {
            if (span["image"]?.GetValue<string>() is { } hash) Add(hash, store.AssetPath(hash));
            if (span["attachment"]?.GetValue<string>() is { } id && !attachments.OfType<JsonObject>().Any(a => a["id"]?.GetValue<string>() == id))
            {
                if (attachments.Count >= MaximumFiles) throw new InvalidDataException("Copy up to 64 distinct attachments at once. Select fewer files and copy again.");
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
            if (assets.Count >= MaximumFiles) throw new InvalidDataException("Copy up to 64 distinct files at once. Select fewer files and copy again.");
            if (new FileInfo(path).Length > MaximumAssetBytes) throw new InvalidDataException("One clipboard file exceeds 32 MiB.");
            var bytes = File.ReadAllBytes(path);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash) throw new InvalidDataException("A clipboard file failed its SHA-256 check.");
            if (assets.Values.Sum(b => (long)b.Length) + bytes.Length > MaximumAssetBytes) throw new InvalidDataException("Copy up to 32 MiB of files at once. Select fewer files and copy again.");
            assets.Add(hash, bytes);
        }
    }
    public sealed record Imported(JsonObject Document, Note? CreatedNote);
    public static Imported Import(LibraryStore store, JsonObject source, string? destinationNote)
    {
        if (Encoding.UTF8.GetByteCount(source.ToJsonString()) > Maximum) throw new InvalidDataException("Clipboard content exceeds 48 MiB.");
        var document = RichDocument.Clone(source);
        var hasBundle = document.ContainsKey("omarchy_clipboard");
        var bundle = document["omarchy_clipboard"] as JsonObject; document.Remove("omarchy_clipboard"); RichDocument.Validate(document);
        var media = Spans(document).Where(s => s.ContainsKey("image") || s.ContainsKey("attachment")).ToArray();
        if (bundle == null)
        {
            if (hasBundle || media.Length != 0) throw new InvalidDataException("Media clipboard data is missing its verified file bundle. Copy the selection again.");
            return new(document, null);
        }
        JsonArray assetItems, attachmentItems;
        try
        {
            if (bundle["version"]?.GetValue<int>() is not (0 or 1) || bundle["assets"] is not JsonArray incomingAssets || bundle["attachments"] is not JsonArray incomingAttachments)
                throw new InvalidDataException("Unsupported or malformed clipboard bundle. Copy the selection again.");
            assetItems = incomingAssets; attachmentItems = incomingAttachments;
        }
        catch (InvalidOperationException error) { throw new InvalidDataException("Unsupported clipboard bundle version. Copy the selection again.", error); }
        if (assetItems.Count > MaximumFiles || attachmentItems.Count > MaximumFiles)
            throw new InvalidDataException("Paste up to 64 distinct files and 64 attachments at once. Copy a smaller selection; your draft is unchanged.");
        if (assetItems.Any(item => item is not JsonObject) || attachmentItems.Any(item => item is not JsonObject))
            throw new InvalidDataException("Clipboard file metadata is malformed. Copy the selection again.");
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var item in assetItems.OfType<JsonObject>())
        {
            var hash = RequiredString(item, "hash"); var data = RequiredString(item, "data");
            if (data.Length > 32 * 1024 * 1024 * 4 / 3 + 4) throw new InvalidDataException("Clipboard file exceeds 32 MiB.");
            var bytes = Convert.FromBase64String(data); total += bytes.Length;
            if (total > MaximumAssetBytes || bytes.Length > MaximumAssetBytes) throw new InvalidDataException("Paste up to 32 MiB of files at once. Copy a smaller selection; your draft is unchanged.");
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash || !assets.TryAdd(hash, bytes)) throw new InvalidDataException("Clipboard asset checksum or identity is invalid.");
        }
        var attachments = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var item in attachmentItems.OfType<JsonObject>())
        {
            var id = RequiredString(item, "id"); RequiredString(item, "hash"); RequiredString(item, "name"); RequiredString(item, "mime");
            try
            {
                if (item["size"] is null || item["size"]!.GetValueKind() != System.Text.Json.JsonValueKind.Number)
                    throw new InvalidDataException("Clipboard attachment size is missing or malformed.");
                _ = System.Text.Json.JsonSerializer.Deserialize<ulong>(item["size"]!.ToJsonString());
            }
            catch (System.Text.Json.JsonException error) { throw new InvalidDataException("Clipboard attachment size is invalid.", error); }
            if (!attachments.TryAdd(id, item)) throw new InvalidDataException("Clipboard attachment identity is duplicated. Copy the selection again.");
        }
        if (media.Length == 0) return new(document, null);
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
    private static string RequiredString(JsonObject item, string key) => item[key] is JsonValue value && value.TryGetValue<string>(out var text)
        ? text : throw new InvalidDataException("Clipboard file metadata is missing or malformed. Copy the selection again.");
    private static IEnumerable<JsonObject> Spans(JsonObject document) => RichDocument.Leaves(document).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>());
}
