using global::Avalonia.Media;
using System.Text.RegularExpressions;
using OmarchyNotes.Avalonia.Platform;

namespace OmarchyNotes.Avalonia;

public sealed record Palette(uint Background, uint Foreground, uint Accent)
{
    public bool IsDark => Luminance(Background) < .4;
    public IBrush Editor => Brush(Background);
    public IBrush Navigation => Brush(Mix(Background, Extreme, .10));
    public IBrush List => Brush(Mix(Background, Extreme, .04));
    public IBrush Selection => Brush(Mix(Background, Accent, .13));
    public IBrush Overlay => Brush(Mix(Background, Foreground, .06));
    public IBrush Border => Brush(Mix(Background, Foreground, .16));
    public IBrush Text => Brush(Readable(Foreground, Background));
    public IBrush Muted => Brush(Readable(Mix(Background, Foreground, .64), Background));
    public IBrush Highlight => Brush(Readable(Accent, Background));
    private uint Extreme => Luminance(Background) < .4 ? 0u : 0xffffff;
    public static IBrush Brush(uint value) => new SolidColorBrush(Color.FromUInt32(value | 0xff000000));
    public static Palette Load(string appearance)
    {
        if (appearance == "light") return new(0xfaf8f2, 0x292821, 0x856323);
        if (appearance == "omarchy")
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var candidates = new[] {
                Environment.GetEnvironmentVariable("OMARCHY_NOTES_THEME_DIR"),
                Path.Combine(Environment.GetEnvironmentVariable("XDG_STATE_HOME") ?? Path.Combine(home,".local/state"),"omarchy/current/theme"),
                Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? Path.Combine(home,".config"),"omarchy/current/theme") };
            foreach (var path in candidates)
            {
                try
                {
                    var file = Path.Combine(path ?? "", "colors.toml");
                    if (path == null || !File.Exists(file) || new FileInfo(file).Length > 65536) continue;
                    var text = File.ReadAllText(file);
                    uint? Color(string key)
                    {
                        var match = Regex.Match(text, "(?m)^\\s*" + key + "\\s*=\\s*['\"](?:#|0x)?([0-9a-fA-F]{6})['\"]");
                        return match.Success ? Convert.ToUInt32(match.Groups[1].Value, 16) : null;
                    }
                    if (Color("background") is uint b && Color("foreground") is uint f) return new(b, f, Color("accent") ?? 0xe7ca84);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return new(0x202225, 0xf3eee5, 0xe7ca84);
    }
    private static uint Mix(uint a, uint b, double n)
    {
        uint result = 0;
        foreach (var shift in new[] { 16, 8, 0 }) result |= (uint)Math.Round(((a >> shift) & 255) * (1 - n) + ((b >> shift) & 255) * n) << shift;
        return result;
    }
    private static double Luminance(uint c)
    {
        double Channel(int shift) { var n = ((c >> shift) & 255) / 255.0; return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4); }
        return Channel(16) * .2126 + Channel(8) * .7152 + Channel(0) * .0722;
    }
    private static double Contrast(uint a, uint b) { var x = Luminance(a); var y = Luminance(b); return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05); }
    private static uint Readable(uint c, uint background)
    {
        var target = Contrast(0xffffff, background) > Contrast(0, background) ? 0xffffffu : 0u;
        for (var i = 0; i <= 100; i++) { var candidate = Mix(c, target, i / 100.0); if (Contrast(candidate, background) >= 4.5) return candidate; }
        return target;
    }
}
