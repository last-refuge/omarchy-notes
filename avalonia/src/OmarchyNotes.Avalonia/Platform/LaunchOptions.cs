namespace OmarchyNotes.Avalonia.Platform;

public sealed record LaunchOptions
{
    public string DataDirectory { get; init; } = Profiles.DefaultLibrary;
    public bool Quick { get; init; }
    public bool New { get; init; }
    public bool Demo { get; init; }
    public bool FailSaves { get; init; }
    public string? NoteId { get; init; }
    public string? Appearance { get; init; }
    public string? Capture { get; init; }
    public string? RequestId { get; init; }
    public string? CaptureStatus { get; init; }
    public string? Backup { get; init; }
    public string? InspectBackup { get; init; }
    public string? Restore { get; init; }
    public bool Help { get; init; }
    public bool Version { get; init; }
    public static LaunchOptions Parse(string[] args)
    {
        var o = new LaunchOptions();
        var explicitDirectory = false;
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} requires a value.");
            o = args[i] switch
            {
                "--data-dir" => o with { DataDirectory = DirectoryValue() },
                "--quick-note" => o with { Quick = true },
                "--new" => o with { New = true },
                "--demo" => o with { Demo = true },
                "--note" => o with { NoteId = Value() },
                "--reference" => o with { Appearance = "reference" },
                "--light" => o with { Appearance = "light" },
                "--capture" => o with { Capture = Value() },
                "--request-id" => o with { RequestId = Value() },
                "--capture-status" => o with { CaptureStatus = Value() },
                "--backup" => o with { Backup = Value() },
                "--inspect-backup" => o with { InspectBackup = Value() },
                "--restore" => o with { Restore = Value() },
                "--simulate-save-failure" => o with { FailSaves = true },
                "--help" or "-h" => o with { Help = true },
                "--version" or "-V" => o with { Version = true },
                _ => throw new ArgumentException($"Unknown argument: {args[i]}")
            };
            string DirectoryValue() { explicitDirectory = true; return Value(); }
        }
        if (o.Restore != null && !explicitDirectory) throw new ArgumentException("Restore requires an explicit new --data-dir.");
        if (o.RequestId != null && o.Capture == null) throw new ArgumentException("--request-id requires --capture.");
        if (o.RequestId != null && !Guid.TryParse(o.RequestId, out _)) throw new ArgumentException("Request ID must be a UUID.");
        if (o.CaptureStatus != null && !Guid.TryParse(o.CaptureStatus, out _)) throw new ArgumentException("Capture receipt ID must be a UUID.");
        if (new[] { o.Quick, o.New, o.NoteId != null }.Count(v => v) > 1) throw new ArgumentException("Choose one window action: --quick-note, --new or --note.");
        var actions = new[] { o.Capture != null, o.CaptureStatus != null, o.Backup != null, o.InspectBackup != null, o.Restore != null }.Count(v => v);
        if (actions > 1 || actions > 0 && (o.Quick || o.New || o.NoteId != null || o.Demo)) throw new ArgumentException("Choose one capture, backup, restore or window action.");
        if (o.Demo && explicitDirectory) throw new ArgumentException("Demo creates its own temporary library; omit --data-dir.");
        return o;
    }
}
