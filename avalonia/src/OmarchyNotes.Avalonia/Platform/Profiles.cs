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
    private static string Base(string variable, string suffix) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path && Path.IsPathFullyQualified(path) ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), suffix);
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
    private sealed record Values(string Appearance, string Font, int Size, int Sidebar, int List, bool Focus, string Sort);
    private Values? baseline;
    private string? viewSortBaseline;
    private HashSet<string>? viewCollapsedBaseline;
    private readonly object queueGate = new();
    private sealed record Write(Preferences Snapshot, string Root, string GlobalPath, string ViewPath, TaskCompletionSource Completion);
    private Write? queuedWrite;
    private bool writerRunning;
    private Task pendingWrite = Task.CompletedTask;
    private Values Current => new(Appearance, NoteFont, NoteSize, SidebarWidth, ListWidth, FocusMode, Sort);
    private static readonly JsonSerializerOptions Options = new() { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private static string DefaultPath => Path.Combine(Profiles.ConfigDirectory, "preferences.json");
    public static Preferences Load(string? path = null)
    {
        path ??= DefaultPath;
        var raw = PreferenceFiles.Read(path, 65536);
        Preferences result;
        if (raw == null) result = new();
        else
        {
            var node = JsonNode.Parse(raw) as JsonObject ?? throw new InvalidDataException("Invalid preferences document.");
            if (node.ContainsKey("version"))
            {
                Only(node, "version", "preferences");
                if (node["version"]?.GetValue<int>() != 1) throw new InvalidDataException("Preferences are from an unsupported version. The file was preserved.");
                node = node["preferences"] as JsonObject ?? throw new InvalidDataException("Invalid preferences envelope.");
            }
            result = node.Deserialize<Preferences>(Options) ?? throw new InvalidDataException("Invalid preferences.");
        }
        result.Validate(); result.baseline = result.Current; return result;
    }
    public void Validate()
    {
        if (NoteSize is < 14 or > 28 || SidebarWidth is < 220 or > 300 || ListWidth is < 300 or > 440)
            throw new InvalidDataException("Writing size or pane dimensions are outside supported limits.");
        if (Appearance is not ("omarchy" or "reference" or "light") || NoteFont is not ("serif" or "sans" or "mono") || Sort is not ("edited" or "created" or "title"))
            throw new InvalidDataException("Unknown preference value.");
        if (CollapsedFolders == null || CollapsedFolders.Count > 32768 || CollapsedFolders.Any(id => string.IsNullOrEmpty(id) || Encoding.UTF8.GetByteCount(id) > 4096)) throw new InvalidDataException("Invalid saved folder view.");
    }
    public void Save(string? path = null)
    {
        Validate(); path ??= DefaultPath;
        using var lease = PreferenceFiles.Lock(path);
        // Validate the existing file before replacing anything, then merge only
        // locally changed fields. Another library process may have changed others.
        var merged = Load(path); var before = baseline ?? new Preferences().Current;
        if (Appearance != before.Appearance) merged.Appearance = Appearance;
        if (NoteFont != before.Font) merged.NoteFont = NoteFont;
        if (NoteSize != before.Size) merged.NoteSize = NoteSize;
        if (SidebarWidth != before.Sidebar) merged.SidebarWidth = SidebarWidth;
        if (ListWidth != before.List) merged.ListWidth = ListWidth;
        if (FocusMode != before.Focus) merged.FocusMode = FocusMode;
        if (viewSortBaseline == null && Sort != before.Sort) merged.Sort = Sort;
        var data = JsonSerializer.SerializeToNode(merged)!.AsObject(); data.Remove("CollapsedFolders");
        PreferenceFiles.Write(path, new JsonObject { ["version"] = 1, ["preferences"] = data }, 65536);
        baseline = Current;
    }
    private static string Canonical(string root) => OmarchyNotes.Core.LibraryStore.CanonicalLibraryPath(root);
    private static string ViewPath(string root)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(root))));
        return Path.Combine(Profiles.ConfigDirectory, "library-views", hash + ".json");
    }
    private static (string Sort, HashSet<string> Collapsed)? ReadView(string root, string? path = null)
    {
        var raw = PreferenceFiles.Read(path ?? ViewPath(root), 4 * 1024 * 1024);
        if (raw == null) return null;
        var data = JsonNode.Parse(raw) as JsonObject ?? throw new InvalidDataException("Invalid folder view document.");
        JsonObject view = data;
        if (data.ContainsKey("version"))
        {
            Only(data, "version", "library", "view");
            if (data["version"]?.GetValue<int>() != 1) throw new InvalidDataException("Folder view settings are from an unsupported version. The file was preserved.");
            view = data["view"] as JsonObject ?? throw new InvalidDataException("Invalid folder view envelope.");
            Only(view, "sort", "collapsed_folders");
        }
        else Only(data, "library", "sort", "collapsed_folders");
        if (data["library"]?.GetValue<string>() is not { } identity || Canonical(identity) != Canonical(root)) throw new InvalidDataException("Folder view settings belong to another library.");
        var sort = view["sort"]?.GetValue<string>() ?? throw new InvalidDataException("Missing library sort.");
        var collapsed = (view["collapsed_folders"] as JsonArray ?? throw new InvalidDataException("Missing folder expansion state.")).Select(n => n?.GetValue<string>() ?? throw new InvalidDataException("Invalid folder ID.")).ToHashSet();
        new Preferences { Sort = sort, CollapsedFolders = collapsed }.Validate(); return (sort, collapsed);
    }
    public void LoadLibraryView(string root)
    {
        var view = ReadView(root);
        // An absent per-library file inherits the legacy global sort once.
        if (view is { } found) { Sort = found.Sort; CollapsedFolders = found.Collapsed; }
        else CollapsedFolders = [];
        viewSortBaseline = Sort; viewCollapsedBaseline = [.. CollapsedFolders];
    }
    public void SaveLibraryView(string root) => SaveLibraryViewAt(root, ViewPath(root));
    private void SaveLibraryViewAt(string root, string path)
    {
        Validate(); using var lease = PreferenceFiles.Lock(path);
        var existing = ReadView(root, path);
        var sort = existing?.Sort ?? Sort;
        if (viewSortBaseline == null || Sort != viewSortBaseline) sort = Sort;
        var collapsed = existing?.Collapsed ?? [];
        if (viewCollapsedBaseline == null) collapsed = [.. CollapsedFolders];
        else
        {
            collapsed.ExceptWith(viewCollapsedBaseline.Except(CollapsedFolders));
            collapsed.UnionWith(CollapsedFolders.Except(viewCollapsedBaseline));
        }
        var view = new JsonObject { ["sort"] = sort, ["collapsed_folders"] = new JsonArray(collapsed.Order().Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) };
        PreferenceFiles.Write(path, new JsonObject { ["version"] = 1, ["library"] = Canonical(root), ["view"] = view }, 4 * 1024 * 1024);
        viewSortBaseline = Sort; viewCollapsedBaseline = [.. CollapsedFolders];
    }
    public Preferences Copy() => new()
    {
        Appearance = Appearance, NoteFont = NoteFont, NoteSize = NoteSize, SidebarWidth = SidebarWidth, ListWidth = ListWidth,
        FocusMode = FocusMode, Sort = Sort, CollapsedFolders = [.. CollapsedFolders], baseline = baseline,
        viewSortBaseline = viewSortBaseline, viewCollapsedBaseline = viewCollapsedBaseline == null ? null : [.. viewCollapsedBaseline]
    };
    public Task SaveQueued(string root)
    {
        var snapshot = Copy(); var globalPath = DefaultPath; var viewPath = ViewPath(root);
        lock (queueGate)
        {
            var completion = queuedWrite?.Completion ?? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var work = new Write(snapshot, root, globalPath, viewPath, completion);
            pendingWrite = completion.Task;
            if (writerRunning) queuedWrite = work;
            else { writerRunning = true; _ = Task.Run(() => DrainWrites(work)); }
            return completion.Task;
        }
    }
    public Task FlushPendingWrites() { lock (queueGate) return pendingWrite; }
    private void DrainWrites(Write work)
    {
        while (true)
        {
            try
            {
                var snapshot = work.Snapshot;
                snapshot.baseline = baseline; snapshot.viewSortBaseline = viewSortBaseline;
                snapshot.viewCollapsedBaseline = viewCollapsedBaseline == null ? null : [.. viewCollapsedBaseline];
                snapshot.Save(work.GlobalPath); baseline = snapshot.baseline;
                snapshot.SaveLibraryViewAt(work.Root, work.ViewPath); viewSortBaseline = snapshot.viewSortBaseline; viewCollapsedBaseline = snapshot.viewCollapsedBaseline;
                work.Completion.TrySetResult();
            }
            catch (Exception error) { work.Completion.TrySetException(error); }
            lock (queueGate)
            {
                if (queuedWrite == null) { writerRunning = false; return; }
                work = queuedWrite; queuedWrite = null;
            }
        }
    }
    private static void Only(JsonObject value, params string[] keys)
    {
        if (value.Any(p => !keys.Contains(p.Key, StringComparer.Ordinal))) throw new InvalidDataException("Unknown settings fields. The original file was preserved.");
    }
}
