using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace OmarchyNotes.Avalonia.Platform;

internal static class PreferenceFiles
{
    private static void Parents(string path)
    {
        for (var parent = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!); parent != null; parent = parent.Parent)
            if (parent.LinkTarget != null) throw new IOException("Settings paths cannot traverse symbolic links.");
    }
    private static FileStream Open(string path, bool write)
    {
        Parents(path);
        if (OperatingSystem.IsLinux())
        {
            int fd = open(path, (write ? 2 | 64 : 0) | 0x80000 | 0x20000 | 0x800, 0x180);
            if (fd < 0) throw new IOException("The settings file could not be opened safely (missing, linked or inaccessible).");
            var handle = new SafeFileHandle((IntPtr)fd, true);
            try
            {
                var result = new FileStream(handle, write ? FileAccess.ReadWrite : FileAccess.Read);
                if (!result.CanSeek) { result.Dispose(); throw new IOException("Settings must be regular files."); }
                // fstat checks the opened descriptor, not a second path lookup.
                var stat = new byte[256];
                if (statx(fd, "", 0x1000, 1, stat) != 0 || (BitConverter.ToUInt16(stat, 28) & 0xf000) != 0x8000)
                { result.Dispose(); throw new IOException("Settings must be regular files on a supported platform."); }
                return result;
            }
            catch { handle.Dispose(); throw; }
        }
        var info = new FileInfo(path);
        if (info.LinkTarget != null || info.Exists && (info.Attributes & FileAttributes.Directory) != 0) throw new IOException("Settings must be regular files.");
        return new FileStream(path, write ? FileMode.OpenOrCreate : FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
    }
    public static string? Read(string path, int limit)
    {
        Parents(path);
        // LinkTarget also sees a dangling link, which File.Exists deliberately hides.
        if (!Path.Exists(path) && new FileInfo(path).LinkTarget == null) return null;
        using var file = Open(path, false);
        if (file.Length > limit) throw new InvalidDataException("Settings exceed the supported size. The file was preserved.");
        using var buffer = new MemoryStream(); var bytes = new byte[8192]; int count;
        while ((count = file.Read(bytes)) != 0)
        {
            if (buffer.Length + count > limit) throw new InvalidDataException("Settings exceed the supported size.");
            buffer.Write(bytes, 0, count);
        }
        return new UTF8Encoding(false, true).GetString(buffer.ToArray());
    }
    public static IDisposable Lock(string path)
    {
        Parents(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = Open(path + ".lock", true);
        try
        {
            var end = Environment.TickCount64 + 1000;
            while (true)
            {
                if (OperatingSystem.IsLinux())
                {
                    if (flock(file.SafeFileHandle.DangerousGetHandle().ToInt32(), 2 | 4) == 0) break;
                    if (Marshal.GetLastPInvokeError() != 11) throw new IOException("Could not lock settings.");
                }
                else if (OperatingSystem.IsWindows() || OperatingSystem.IsFreeBSD()) { try { file.Lock(0, 1); break; } catch (IOException) { } }
                else throw new PlatformNotSupportedException("Safe settings locking is unavailable on this platform.");
                if (Environment.TickCount64 >= end) throw new IOException("Another process is saving settings. Try again.");
                Thread.Sleep(10);
            }
            return file;
        }
        catch { file.Dispose(); throw; }
    }
    public static void Write(string path, JsonObject value, int limit)
    {
        var bytes = Encoding.UTF8.GetBytes(value.ToJsonString());
        if (bytes.Length > limit) throw new InvalidDataException("Settings exceed the supported size.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { if (OperatingSystem.IsLinux()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite); file.Write(bytes); file.Flush(true); }
            File.Move(temporary, path, true);
            if (OperatingSystem.IsLinux())
            {
                int fd = open(Path.GetDirectoryName(path)!, 0x10000 | 0x80000 | 0x20000, 0);
                if (fd < 0) throw new IOException("Settings were written, but the containing folder could not be opened for synchronization.");
                using var directory = new SafeFileHandle((IntPtr)fd, true);
                if (fsync(fd) != 0) throw new IOException("Settings were written, but the containing folder could not be synchronized.");
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    [DllImport("libc", SetLastError = true)] private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mode);
    [DllImport("libc", SetLastError = true)] private static extern int statx(int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [Out] byte[] result);
    [DllImport("libc", SetLastError = true)] private static extern int flock(int fd, int operation);
    [DllImport("libc", SetLastError = true)] private static extern int fsync(int fd);
}
