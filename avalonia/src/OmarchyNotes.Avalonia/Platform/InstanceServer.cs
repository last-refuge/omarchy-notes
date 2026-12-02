using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OmarchyNotes.Avalonia.Platform;

/// <summary>A private per-library local socket. Every capture acknowledgement follows a database commit.</summary>
public sealed class InstanceServer : IDisposable
{
    private readonly Socket listener;
    private readonly CancellationTokenSource cancellation = new();
    private readonly string path;
    private readonly Func<JsonObject, Task<JsonObject>> handle;
    public static string SocketPath(string root)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root)))).ToLowerInvariant()[..24];
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? Path.Combine(Path.GetTempPath(), "notes-avalonia-" + Environment.UserName);
        var directory = Path.Combine(runtime, "omarchy-notes-avalonia");
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return Path.Combine(directory, hash + ".sock");
    }
    public InstanceServer(string root, Func<JsonObject, Task<JsonObject>> handler)
    {
        handle = handler;
        path = SocketPath(root);
        // Caller already holds the exclusive library lock, so a previous endpoint is stale.
        if (File.Exists(path)) File.Delete(path);
        listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen(8);
        _ = Serve();
    }
    private async Task Serve()
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var socket = await listener.AcceptAsync(cancellation.Token);
                _ = Receive(socket);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }
    private async Task Receive(Socket socket)
    {
        using (socket)
        using (var stream = new NetworkStream(socket, ownsSocket: false))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var request = await Read(stream, timeout.Token);
                JsonObject response;
                try { response = await handle(request); }
                catch (Exception e) { response = new JsonObject { ["ok"] = false, ["error"] = e.Message }; }
                await Write(stream, response, timeout.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or InvalidDataException or System.Text.Json.JsonException)
            { /* The caller can retry the same durable capture request ID after a disconnected response. */ }
        }
    }
    public static async Task<JsonObject?> TrySend(string root, JsonObject request)
    {
        var socketPath = SocketPath(root);
        if (!File.Exists(socketPath)) return null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeout.Token); }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionRefused or SocketError.AddressNotAvailable) { return null; }
        using var stream = new NetworkStream(socket, ownsSocket: false);
        await Write(stream, request, timeout.Token);
        return await Read(stream, timeout.Token);
    }
    private static async Task<JsonObject> Read(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 2 or > 34 * 1024 * 1024) throw new InvalidDataException("Invalid local request size.");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("Local request must be an object.");
    }
    private static async Task Write(Stream stream, JsonObject value, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(value.ToJsonString());
        if (bytes.Length > 34 * 1024 * 1024) throw new InvalidDataException("Local response too large.");
        var header = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
    }
    public void Dispose()
    {
        cancellation.Cancel(); listener.Dispose();
        if (File.Exists(path)) File.Delete(path);
        cancellation.Dispose();
    }
}
