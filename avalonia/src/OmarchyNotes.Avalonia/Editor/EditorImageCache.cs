using System.Security.Cryptography;
using global::Avalonia.Controls;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Threading;
using SkiaSharp;

namespace OmarchyNotes.Avalonia.Editor;

/// <summary>Owned, bounded previews. All file I/O, validation and decoding run off the UI thread.</summary>
internal sealed class EditorImageCache : IDisposable
{
    private const long MaximumDecodedBytes = 96L * 1024 * 1024;
    private const long MaximumSourceBytes = 96L * 1024 * 1024;
    private const int MaximumEntries = 128;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _workers = new(2, 2);
    private readonly CancellationTokenSource _lifetime = new();
    private HashSet<string> _used = [];
    private long _bytes, _clock;
    private bool _disposed;
    private sealed class Entry
    {
        public Bitmap? Bitmap;
        public long Bytes, LastUsed;
        public string? Error;
        public readonly List<WeakReference<Image>> Waiting = [];
    }
    public void SetUsed(IEnumerable<string> hashes) => _used = hashes.ToHashSet(StringComparer.Ordinal);
    private void EvictUnused(long requiredBytes = 0)
    {
        foreach (var item in _entries.Where(e => !_used.Contains(e.Key)).OrderBy(e => e.Value.LastUsed).ToArray())
        {
            if (_entries.Count < MaximumEntries && _bytes + requiredBytes <= MaximumDecodedBytes) break;
            item.Value.Bitmap?.Dispose(); _bytes -= item.Value.Bytes; _entries.Remove(item.Key);
        }
    }
    public void Request(string hash, Image image, Func<string, string>? resolver)
    {
        if (_disposed || resolver is null) return;
        if (_entries.TryGetValue(hash, out var existing))
        {
            existing.LastUsed = ++_clock;
            if (existing.Bitmap is not null) image.Source = existing.Bitmap;
            else if (existing.Error is not null) ToolTip.SetTip(image, existing.Error);
            else if (existing.Waiting.Count < 512) existing.Waiting.Add(new(image));
            return;
        }
        EvictUnused();
        if (_entries.Count >= MaximumEntries) { ToolTip.SetTip(image, "Preview cache limit reached; open the original image to view it."); return; }
        var entry = new Entry { LastUsed = ++_clock }; entry.Waiting.Add(new(image)); _entries.Add(hash, entry);
        var cancellation = _lifetime.Token;
        var dispatcher = image.Dispatcher;
        _ = Task.Run(async () =>
        {
            Bitmap? bitmap = null; string? error = null; var entered = false;
            try
            {
                await _workers.WaitAsync(cancellation); entered = true; cancellation.ThrowIfCancellationRequested();
                var path = resolver(hash);
                using (var file = File.OpenRead(path))
                {
                    if (file.Length > MaximumSourceBytes) throw new InvalidDataException("This image exceeds the preview source limit; open its original instead.");
                    var digest = await SHA256.HashDataAsync(file, cancellation);
                    if (!Convert.ToHexString(digest).Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Image hash verification failed; the reference is retained.");
                }
                int targetWidth;
                using (var file = File.OpenRead(path))
                using (var codec = SKCodec.Create(file))
                {
                    if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0) throw new InvalidDataException("Unsupported image preview format.");
                    if ((long)codec.Info.Width * codec.Info.Height > MaximumDecodedBytes / 4) throw new InvalidDataException("Image dimensions exceed the preview pixel limit; open the original instead.");
                    var scale = Math.Min(1d, Math.Min(1000d / codec.Info.Width, 600d / codec.Info.Height));
                    targetWidth = Math.Max(1, (int)Math.Floor(codec.Info.Width * scale));
                    if ((long)codec.Info.Height * targetWidth / codec.Info.Width > 600) throw new InvalidDataException("Image aspect ratio exceeds the preview limit; open the original instead.");
                }
                cancellation.ThrowIfCancellationRequested();
                using (var file = File.OpenRead(path)) bitmap = Bitmap.DecodeToWidth(file, targetWidth);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            { error = exception.Message; }
            finally { if (entered) _workers.Release(); }
            dispatcher.Post(() =>
            {
                if (_disposed || !_entries.TryGetValue(hash, out var current) || !ReferenceEquals(current, entry)) { bitmap?.Dispose(); return; }
                if (!_used.Contains(hash)) { _entries.Remove(hash); bitmap?.Dispose(); entry.Waiting.Clear(); return; }
                var bytes = bitmap is null ? 0 : bitmap.PixelSize.Width * (long)bitmap.PixelSize.Height * 4;
                EvictUnused(bytes);
                if (_bytes + bytes > MaximumDecodedBytes)
                { bitmap?.Dispose(); bitmap = null; error = "Decoded preview cache limit reached; open the original instead."; }
                entry.Bitmap = bitmap; entry.Bytes = bitmap is null ? 0 : bytes; entry.Error = error; _bytes += entry.Bytes;
                foreach (var weak in entry.Waiting)
                    if (weak.TryGetTarget(out var target)) { target.Source = bitmap; if (error is not null) ToolTip.SetTip(target, error); }
                entry.Waiting.Clear();
            });
        }, cancellation);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _lifetime.Cancel();
        foreach (var entry in _entries.Values) entry.Bitmap?.Dispose();
        _entries.Clear(); _bytes = 0;
    }
}
