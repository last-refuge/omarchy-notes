using System.Security.Cryptography;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia.Platform;

internal static class FilePublication
{
    internal static void WriteNew(string destination, Action<FileStream> write)
    {
        OperationCancellation.Check(); destination = Path.GetFullPath(destination);
        var parent = Path.GetDirectoryName(destination)!;
        var stage = Path.Combine(parent, ".notes-" + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { write(output); OperationCancellation.Check(); output.Flush(true); }
            OperationCancellation.Check(); File.Move(stage, destination, overwrite: false);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
    internal static void CopyNew(string source, string destination, string digest)
    {
        WriteNew(destination, output =>
        {
            using var input = File.OpenRead(source); using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536]; int count;
            while ((count = input.Read(buffer)) != 0) { OperationCancellation.Check(); output.Write(buffer, 0, count); hash.AppendData(buffer, 0, count); }
            if (!Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(digest, StringComparison.Ordinal)) throw new IOException("The source file changed or failed integrity verification. No copy was published.");
        });
    }
}
