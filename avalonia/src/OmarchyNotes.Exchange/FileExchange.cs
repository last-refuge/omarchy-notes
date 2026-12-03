using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OmarchyNotes.Core;

namespace OmarchyNotes.Exchange;

public sealed record ImportAssetSnapshot(string Token, byte[] Bytes, string Sha256, bool Image, string FileName);
public sealed record ImportPreview(string Path, string Title, JsonObject Body, IReadOnlyList<string> Warnings)
{
    public string RelativeFolder { get; init; } = "";
    public IReadOnlyList<ImportAssetSnapshot> Assets { get; init; } = [];
}

public static partial class DocumentExchange
{
    const long MaxImportBytes = 64 * 1024 * 1024;
    const int MaxImportFiles = 1000;
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Reads and freezes selected source bytes. Does not mutate the library or fetch remote resources.</summary>
    public static List<ImportPreview> PreviewImport(IEnumerable<string> paths)
    {
        OperationCancellation.Check();
        var sources = new Dictionary<string, (string Root, string Folder)>(StringComparer.Ordinal);
        foreach (var value in paths)
        {
            OperationCancellation.Check();
            var path = Path.GetFullPath(value); RejectLinks(path);
            if (Directory.Exists(path))
            {
                var pending = new Stack<(string Path, int Depth)>(); pending.Push((path, 0)); var entries = 0;
                while (pending.TryPop(out var current))
                {
                    OperationCancellation.Check();
                    if (current.Depth > 64) throw new InvalidDataException("Import folders exceed 64 levels.");
                    foreach (var entry in Directory.EnumerateFileSystemEntries(current.Path).Select(entry => { OperationCancellation.Check(); if (++entries > 20000) throw new InvalidDataException("Import exceeds 20,000 directory entries."); return entry; }).Order(StringComparer.Ordinal))
                    {
                        OperationCancellation.Check();
                        RejectLinks(entry);
                        if (Directory.Exists(entry)) pending.Push((entry, current.Depth + 1));
                        else if (IsNote(entry)) sources[entry] = (path, Path.GetRelativePath(Path.GetDirectoryName(path)!, Path.GetDirectoryName(entry)!));
                        if (sources.Count > MaxImportFiles) throw new InvalidDataException("Select at most 1000 Markdown/text notes.");
                    }
                }
            }
            else if (File.Exists(path) && IsNote(path)) sources[path] = (Path.GetDirectoryName(path)!, "");
            else throw new InvalidDataException("Select regular Markdown (.md/.markdown) or UTF-8 text files, or folders containing them.");
        }
        if (sources.Count == 0) throw new InvalidDataException("No Markdown/text notes were found.");
        long bytes = 0; var results = new List<ImportPreview>(); var resources = 0;
        foreach (var (source, location) in sources.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            OperationCancellation.Check();
            var data = Snapshot(source, MaxTextBytes); bytes += data.Length; CheckTotal(bytes);
            var warnings = new List<string>(); var text = StrictUtf8.GetString(data).TrimStart('\uFEFF');
            var document = System.IO.Path.GetExtension(source).Equals(".txt", StringComparison.OrdinalIgnoreCase) ? FromText(text) : ParseMarkdown(text, warnings);
            var assets = new List<ImportAssetSnapshot>();
            foreach (var span in Spans(document))
            {
                OperationCancellation.Check();
                if (span["resourceTarget"] is null) continue;
                if (++resources > 4096) throw new InvalidDataException("Import exceeds 4096 resource references.");
                var target = S(span, "resourceTarget"); var image = B(span, "resourceImage"); span.Remove("resourceTarget"); span.Remove("resourceImage");
                try
                {
                    var local = ResolveLocal(target, source, location.Root);
                    if (!image && sources.ContainsKey(local)) { span["importNotePath"] = local; continue; }
                    var resourceBytes = Snapshot(local, 32 * 1024 * 1024); bytes += resourceBytes.Length; CheckTotal(bytes);
                    if (image) { using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(resourceBytes, false)); if (codec is null || codec.Info.Width > 12000 || codec.Info.Height > 12000 || (long)codec.Info.Width * codec.Info.Height > 24_000_000) throw new InvalidDataException("Image is invalid or exceeds 24 megapixels / 12,000 pixels per side."); }
                    var token = Guid.NewGuid().ToString(); span["importToken"] = token;
                    assets.Add(new ImportAssetSnapshot(token, resourceBytes, Convert.ToHexStringLower(SHA256.HashData(resourceBytes)), image, System.IO.Path.GetFileName(local)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or UriFormatException or InvalidDataException)
                { warnings.Add($"{target}: {e.Message} The visible label is retained."); }
            }
            if (N(document, "schema", 1) == 2) warnings.Add("This note contains quotations and requires document schema 2 / Rust-compatible quotation support.");
            if (warnings.Count > 1000) throw new InvalidDataException("Too many import warnings; select a smaller batch.");
            RichDocument.Validate(document);
            results.Add(new ImportPreview(source, RichDocument.Title(document), document, warnings.Distinct(StringComparer.Ordinal).ToArray()) { RelativeFolder = location.Folder, Assets = assets });
        }
        return results;
    }
    static bool IsNote(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown" or ".txt";
    static void CheckTotal(long bytes) { if (bytes > MaxImportBytes) throw new InvalidDataException("Prepared source text and resource bytes exceed 64 MiB."); }
    static byte[] Snapshot(string path, long maximum)
    {
        OperationCancellation.Check();
        RejectLinks(path); var before = new FileInfo(path); if (!before.Exists || before.Length > maximum) throw new InvalidDataException($"File is missing or exceeds {maximum / (1024 * 1024)} MiB.");
        using var stream = OpenSnapshot(path);
        if (!stream.CanSeek) throw new IOException("Choose a regular source file, not a pipe/device.");
        if (stream.Length > maximum) throw new InvalidDataException("File changed beyond its size limit.");
        using var output = new MemoryStream(); var buffer = new byte[65536]; int n;
        while (true) { OperationCancellation.Check(); n = stream.Read(buffer); if (n == 0) break; if (output.Length + n > maximum) throw new InvalidDataException("File exceeds its snapshot size limit."); output.Write(buffer, 0, n); }
        RejectLinks(path); var after = new FileInfo(path);
        if (after.Length != before.Length || after.LastWriteTimeUtc != before.LastWriteTimeUtc) throw new IOException("File changed while preparing the import; retry the preview.");
        return output.ToArray();
    }
    static FileStream OpenSnapshot(string path)
    {
        if (!OperatingSystem.IsLinux()) return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        var descriptor = OpenNoFollow(path, 0x800 | 0x20000 | 0x80000);
        if (descriptor < 0) throw new IOException("Source cannot be opened without following links.");
        return new FileStream(new SafeFileHandle((IntPtr)descriptor, true), FileAccess.Read);
    }
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int OpenNoFollow([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    static void RejectLinks(string path)
    {
        var current = new DirectoryInfo(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Symbolic links/reparse points are not imported.");
        while (current is not null) { if ((current.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("A parent path is a symbolic link/reparse point."); current = current.Parent; }
    }
    static string ResolveLocal(string target, string source, string root)
    {
        var uri = new Uri(new Uri(source), target);
        if (!uri.IsFile || (uri.Host.Length != 0 && uri.Host != "localhost") || uri.Query.Length != 0) throw new InvalidDataException("Remote/active resources and local queries are not imported.");
        var path = System.IO.Path.GetFullPath(uri.LocalPath);
        var relative = System.IO.Path.GetRelativePath(root, path);
        if (relative == ".." || relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative)) throw new InvalidDataException("Resource is outside the selected import root.");
        RejectLinks(path); return path;
    }

    /// <summary>Passing reviewed previews accepts their displayed limitations. SQL changes are one atomic batch.</summary>
    public static List<Note> Import(LibraryStore store, IEnumerable<ImportPreview> previews)
    {
        OperationCancellation.Check();
        var selected = previews.ToArray(); if (selected.Length is 0 or > MaxImportFiles) throw new InvalidDataException("Import requires 1–1000 reviewed notes.");
        long total = 0;
        foreach (var preview in selected) { OperationCancellation.Check(); RichDocument.Validate(preview.Body); total += Encoding.UTF8.GetByteCount(preview.Body.ToJsonString()); foreach (var asset in preview.Assets) { OperationCancellation.Check(); total += asset.Bytes.Length; if (asset.Sha256 != Convert.ToHexStringLower(SHA256.HashData(asset.Bytes))) throw new InvalidDataException("Prepared asset bytes changed after review."); } CheckTotal(total); }
        return store.RunAtomic(() =>
        {
            var folders = new Dictionary<string, string>(StringComparer.Ordinal); var notes = new Dictionary<string, Note>(StringComparer.Ordinal); var existingFolders = store.ListFolders();
            foreach (var preview in selected)
            {
                OperationCancellation.Check();
                string? parent = null; var accumulated = "";
                foreach (var part in preview.RelativeFolder.Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part is "." or "..") throw new InvalidDataException("Invalid prepared folder path."); accumulated = accumulated.Length == 0 ? part : accumulated + "/" + part;
                    if (!folders.TryGetValue(accumulated, out var folder))
                    {
                        var stem = string.Concat(part.EnumerateRunes().Take(150).Select(r => r.ToString())); var name = stem; var suffix = 1;
                        while (existingFolders.Any(f => f.ParentId == parent && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = stem + " (" + ++suffix + ")";
                        var created = store.CreateFolder(name, parent); existingFolders.Add(created); folder = created.Id; folders[accumulated] = folder;
                    }
                    parent = folder;
                }
                notes.Add(preview.Path, store.CreateNote(folderId: parent));
            }
            var result = new List<Note>();
            foreach (var preview in selected)
            {
                OperationCancellation.Check();
                var note = notes[preview.Path]; var document = (JsonObject)preview.Body.DeepClone();
                foreach (var span in Spans(document).ToArray())
                {
                    OperationCancellation.Check();
                    if (span["importNotePath"] is not null) { var target = S(span, "importNotePath"); span.Remove("importNotePath"); if (notes.TryGetValue(target, out var other)) span["href"] = "note://" + other.Id; }
                    if (span["importToken"] is null) continue;
                    var asset = preview.Assets.Single(a => a.Token == S(span, "importToken"));
                    var temporaryDirectory = Directory.CreateTempSubdirectory("omarchy-import-");
                    var temporary = System.IO.Path.Combine(temporaryDirectory.FullName, System.IO.Path.GetFileName(asset.FileName));
                    JsonObject replacement;
                    try { using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { for (var offset = 0; offset < asset.Bytes.Length; offset += 65536) { OperationCancellation.Check(); output.Write(asset.Bytes.AsSpan(offset, Math.Min(65536, asset.Bytes.Length - offset))); } } replacement = store.ImportAsset(note.Id, temporary, asset.Image); }
                    finally { temporaryDirectory.Delete(true); }
                    replacement["alt"] = S(span, "text", asset.FileName); replacement["name"] = asset.FileName;
                    var parent = (JsonArray)span.Parent!; var index = parent.IndexOf(span); parent[index] = replacement;
                }
                OperationCancellation.Check();
                result.Add(store.Save(note with { Body = document }));
            }
            OperationCancellation.Check(); return result;
        });
    }

    public static void ExportLibrary(LibraryStore store, string newDirectory)
    {
        OperationCancellation.Check();
        var destination = System.IO.Path.GetFullPath(newDirectory); if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Choose a new library export directory.");
        var staging = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(destination)!, ".notes-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            // One atomic store view prevents pagination drift while another thread edits or sorts.
            store.RunAtomic(() =>
            {
                var notes = new List<Note>();
                for (var offset = 0; ; offset += 200) { OperationCancellation.Check(); var page = store.ListNotes(limit: 200, offset: offset); notes.AddRange(page); if (page.Count < 200) break; }
                var names = notes.ToDictionary(n => { OperationCancellation.Check(); return n.Id; }, n => FileStem(n.Title) + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(n.Id)))[..16] + ".md", StringComparer.Ordinal);
                var manifest = new JsonArray(); var assetNames = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var note in notes)
                {
                    OperationCancellation.Check();
                    var document = PortableDocument(store, note.Body, staging, "assets", names, assetNames);
                    File.WriteAllText(System.IO.Path.Combine(staging, names[note.Id]), ToMarkdown(document), new UTF8Encoding(false));
                    manifest.Add(new JsonObject { ["id"] = note.Id, ["file"] = names[note.Id], ["folderId"] = note.FolderId, ["revision"] = note.Revision, ["createdAt"] = note.CreatedAt, ["updatedAt"] = note.UpdatedAt, ["pinned"] = note.Pinned, ["body"] = note.Body.DeepClone() });
                }
                var root = new JsonObject { ["format"] = "omarchy-notes-portable-v1", ["limitations"] = "Live notes and referenced files only. This is not a lossless library backup; history, trash and capture receipts require a library backup.", ["notes"] = manifest, ["folders"] = JsonSerializer.SerializeToNode(store.ListFolders()) };
                File.WriteAllText(System.IO.Path.Combine(staging, "manifest.json"), root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                return 0;
            });
            OperationCancellation.Check(); Directory.Move(staging, destination);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    public static void ExportNote(LibraryStore store, Note note, string path, string format, string paper = "a4")
    {
        OperationCancellation.Check();
        format = format.TrimStart('.').ToLowerInvariant(); RichDocument.Validate(note.Body);
        if (format == "pdf") { PublishFile(path, temporary => PdfWriter.Write(note.Body, temporary, note.Title, paper, span => span["image"] is not null ? store.AssetPath(S(span, "image")) : null, span => span["attachment"] is not null ? store.AttachmentInfo(S(span, "attachment")) : null)); return; }
        if (format is not ("md" or "markdown" or "html" or "htm" or "txt" or "text")) throw new ArgumentException("Choose Markdown, HTML, text or PDF.", nameof(format));
        if (format is "txt" or "text") { PublishFile(path, temporary => File.WriteAllText(temporary, RichDocument.PlainText(note.Body), new UTF8Encoding(false))); return; }
        var destination = System.IO.Path.GetFullPath(path); var assetsName = FileStem(System.IO.Path.GetFileNameWithoutExtension(path)) + ".assets"; var finalAssets = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(destination)!, assetsName);
        if (File.Exists(destination) || Directory.Exists(destination) || Directory.Exists(finalAssets) || File.Exists(finalAssets)) throw new IOException("Choose a new export path and assets directory.");
        var staging = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(destination)!, ".notes-export-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(staging); var publishedAssets = false;
        try
        {
            var document = PortableDocument(store, note.Body, staging, assetsName, null);
            var text = format is "md" or "markdown" ? ToMarkdown(document) : ToHtml(document, note.Title); var stagedFile = System.IO.Path.Combine(staging, "note"); File.WriteAllText(stagedFile, text, new UTF8Encoding(false));
            OperationCancellation.Check();
            if (Directory.Exists(System.IO.Path.Combine(staging, assetsName))) { Directory.Move(System.IO.Path.Combine(staging, assetsName), finalAssets); publishedAssets = true; }
            try { OperationCancellation.Check(); File.Move(stagedFile, destination, false); } catch { if (publishedAssets) Directory.Delete(finalAssets, true); throw; }
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
    static JsonObject PortableDocument(LibraryStore store, JsonObject source, string root, string assetsName, IReadOnlyDictionary<string, string>? links, Dictionary<string, string>? assetNames = null)
    {
        var document = (JsonObject)source.DeepClone(); assetNames ??= new(StringComparer.Ordinal);
        foreach (var span in Spans(document))
        {
            OperationCancellation.Check();
            string? hash = span["image"] is not null ? S(span, "image") : span["attachment"] is not null ? store.AttachmentInfo(S(span, "attachment"))["hash"]!.GetValue<string>() : null;
            if (hash is not null)
            {
                if (!assetNames.TryGetValue(hash, out var name))
                {
                    var path = span["image"] is not null ? store.AssetPath(hash) : store.AttachmentPath(S(span, "attachment"));
                    var bytes = Snapshot(path, int.MaxValue);
                    if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash) throw new IOException("An export asset changed while reading it. No export was published.");
                    var extension = ImageExtension(bytes); if (extension == ".image") extension = SafeExtension(S(span, "name", "file.bin"));
                    name = hash + extension;
                    var directory = System.IO.Path.Combine(root, assetsName); Directory.CreateDirectory(directory); var target = System.IO.Path.Combine(directory, name);
                    using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) for (var offset = 0; offset < bytes.Length; offset += 65536) { OperationCancellation.Check(); output.Write(bytes.AsSpan(offset, Math.Min(65536, bytes.Length - offset))); }
                    assetNames.Add(hash, name);
                }
                span["portablePath"] = Uri.EscapeDataString(assetsName) + "/" + Uri.EscapeDataString(name);
            }
            var href = S(span, "href"); if (links is not null && href.StartsWith("note://", StringComparison.Ordinal) && links.TryGetValue(href[7..].TrimEnd('/'), out var file)) span["portableHref"] = Uri.EscapeDataString(file);
        }
        return document;
    }
    static string ImageExtension(byte[] bytes) => bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71 }) ? ".png" : bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? ".jpg" : bytes.AsSpan().StartsWith("GIF"u8) ? ".gif" : bytes.AsSpan().StartsWith("RIFF"u8) ? ".webp" : ".image";
    static string SafeExtension(string value) { var ext = System.IO.Path.GetExtension(value).ToLowerInvariant(); return ext.Length is > 1 and <= 12 && ext.Skip(1).All(char.IsAsciiLetterOrDigit) ? ext : ".bin"; }
    static string FileStem(string value)
    {
        var result = new StringBuilder(); int bytes = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var part = rune.IsAscii && !char.IsLetterOrDigit((char)rune.Value) && rune.Value is not '-' and not '_' ? "-" : rune.ToString();
            int count = Encoding.UTF8.GetByteCount(part); if (bytes + count > 160) break; result.Append(part); bytes += count;
        }
        var name = result.ToString().Trim('-', '.', ' '); return name.Length == 0 ? "Note" : name;
    }
}
