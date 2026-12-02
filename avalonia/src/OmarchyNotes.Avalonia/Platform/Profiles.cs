using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;

namespace OmarchyNotes.Avalonia.Platform;

public static class Profiles
{
    public const string ApplicationId = "org.omarchy.Notes.Avalonia";
    public static string DefaultLibrary => Path.Combine(Base("XDG_DATA_HOME", ".local/share"), "omarchy-notes-avalonia");
    public static string ConfigDirectory => Path.Combine(Base("XDG_CONFIG_HOME", ".config"), "omarchy-notes-avalonia");
    private static string Base(string variable, string suffix) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), suffix);
    public static string SafeLibrary(string raw)
    {
        var path = OmarchyNotes.Core.LibraryStore.CanonicalLibraryPath(raw);
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach(string basePath in new[]{Base("XDG_DATA_HOME",".local/share"),Path.Combine(home,".local/share")})
        foreach(string name in new[]{"omarchy-notes-gpui","omarchy-notes"})
        {
            string existing=OmarchyNotes.Core.LibraryStore.CanonicalLibraryPath(Path.Combine(basePath,name));
            if(path==existing||path.StartsWith(existing+Path.DirectorySeparatorChar,StringComparison.Ordinal))throw new InvalidOperationException("Use a verified copy of the Rust/Qt library. Its live profile cannot be opened by this implementation.");
        }
        return path;
    }
}

public sealed class Preferences
{
    public string Appearance { get; set; } = "omarchy";
    public string NoteFont { get; set; } = "serif";
    public int NoteSize { get; set; } = 19;
    public int SidebarWidth { get; set; } = 248;
    public int ListWidth { get; set; } = 352;
    public bool FocusMode { get; set; }
    public string Sort { get; set; } = "edited";
    public HashSet<string> CollapsedFolders { get; set; } = [];
    public static Preferences Load(string? path = null)
    {
        path ??= Path.Combine(Profiles.ConfigDirectory, "preferences.json");
        if (!File.Exists(path)) return new();
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("Preferences exceed the supported size.");
        var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new();
        p.Validate();
        return p;
    }
    public void Validate()
    {
        if (NoteSize is < 14 or > 28 || SidebarWidth is < 220 or > 300 || ListWidth is < 300 or > 440)
            throw new InvalidDataException("Writing size or pane dimensions are outside supported limits.");
        if (Appearance is not ("omarchy" or "reference" or "light") || NoteFont is not ("serif" or "sans" or "mono") || Sort is not ("edited" or "created" or "title"))
            throw new InvalidDataException("Unknown preference value.");
    }
    public void Save(string? path = null)
    {
        Validate();
        path ??= Path.Combine(Profiles.ConfigDirectory, "preferences.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, this, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static string ViewPath(string root)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root))));
        return Path.Combine(Profiles.ConfigDirectory, "library-views", hash + ".json");
    }
    public void LoadLibraryView(string root)
    {
        var path = ViewPath(root);
        if (!File.Exists(path)) { Sort = "edited"; CollapsedFolders = []; return; }
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("Folder view settings exceed 4 MiB.");
        var data = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Sort = data["sort"]?.GetValue<string>() ?? "edited";
        CollapsedFolders = (data["collapsed_folders"] as JsonArray ?? []).Select(n => n!.GetValue<string>()).ToHashSet();
        if (CollapsedFolders.Count > 32768 || CollapsedFolders.Any(id => id.Length == 0 || id.Length > 4096)) throw new InvalidDataException("Invalid saved folder view.");
        Validate();
    }
    public void SaveLibraryView(string root)
    {
        var path = ViewPath(root); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new JsonObject { ["library"] = Path.GetFullPath(root), ["sort"] = Sort, ["collapsed_folders"] = new JsonArray(CollapsedFolders.Order().Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) };
        var temp = path + "." + Guid.NewGuid() + ".tmp";
        try { using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(Encoding.UTF8.GetBytes(data.ToJsonString())); file.Flush(true); } File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public Preferences Copy() => JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(this))!;
}
