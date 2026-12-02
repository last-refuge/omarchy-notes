using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia.Platform;

/// <summary>Versioned same-user IPC; only the library's verified owner receives requests.</summary>
public sealed class InstanceServer:IDisposable
{
    private readonly Socket listener;
    private readonly CancellationTokenSource cancellation=new();
    private readonly SemaphoreSlim slots=new(16);
    private readonly string path;
    private readonly Entry identity;
    private readonly Func<JsonObject,Task<JsonObject>> handle;
    private int disposed;
    private readonly record struct Entry(uint DeviceMajor,uint DeviceMinor,ulong Inode,uint Uid,ushort Mode);
    private static uint User=>OperatingSystem.IsLinux()?geteuid():0;
    private static string Runtime=>Path.GetFullPath(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")??Path.Combine(Path.GetTempPath(),"notes-avalonia-"+Environment.UserName));
    /// <summary>Pure lookup: absence never creates or changes the runtime/profile.</summary>
    public static string SocketPath(string root)
    {
        string key=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(LibraryStore.CanonicalLibraryPath(root))))[..24];
        return Path.Combine(Runtime,"omarchy-notes-avalonia",key+".sock");
    }
    private static Entry? Stat(string file)
    {
        if(!OperatingSystem.IsLinux())
        {
            if(!Path.Exists(file))return null;var info=new FileInfo(file);
            if((info.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("An IPC path is a symbolic link.");
            return new(0,0,(ulong)info.CreationTimeUtc.Ticks,0,(ushort)((info.Attributes&FileAttributes.Directory)!=0?0x4000:0xc000));
        }
        var data=new byte[256];
        if(statx(-100,file,0x100,0x7ff,data)!=0)
        { int error=Marshal.GetLastPInvokeError();if(error is 2 or 20)return null;throw new IOException($"The IPC path cannot be inspected (errno {error})."); }
        return new(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(136)),BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(140)),BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(32)),BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20)),BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(28)));
    }
    private static void PrivateDirectory(string directory,bool create)
    {
        for(var part=new DirectoryInfo(directory);part is not null;part=part.Parent)if(part.LinkTarget is not null)throw new IOException("IPC runtime paths must not traverse symbolic links.");
        var entry=Stat(directory);
        if(entry is null&&create)
        {
            if(OperatingSystem.IsLinux())Directory.CreateDirectory(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            else Directory.CreateDirectory(directory);
            entry=Stat(directory);
        }
        if(entry is null)throw new IOException("The private IPC runtime is missing.");
        if((entry.Value.Mode&0xf000)!=0x4000||entry.Value.Uid!=User||(OperatingSystem.IsLinux()&&(entry.Value.Mode&0x1ff)!=0x1c0))throw new IOException("The IPC runtime must be a private directory owned by this user (0700).");
    }
    private static Entry? SocketEntry(string file)
    {
        var value=Stat(file);if(value is null)return null;
        if((value.Value.Mode&0xf000)!=0xc000||value.Value.Uid!=User||(OperatingSystem.IsLinux()&&(value.Value.Mode&0x1ff)!=0x180))throw new IOException("The IPC endpoint is not this user's private socket; it was preserved.");
        return value;
    }
    private static void Peer(Socket socket,int? expectedPid=null)
    {
        if(!OperatingSystem.IsLinux())return;
        var credentials=new byte[12];uint length=12;
        if(getsockopt(socket.Handle,1,17,credentials,ref length)!=0||length!=12||BinaryPrimitives.ReadUInt32LittleEndian(credentials.AsSpan(4))!=User||(expectedPid.HasValue&&BinaryPrimitives.ReadInt32LittleEndian(credentials)!=expectedPid.Value))
            throw new IOException("The IPC peer is not the verified same-user library owner. No request was sent.");
    }
    public InstanceServer(string root,Func<JsonObject,Task<JsonObject>> handler)
    {
        if(LibraryStore.OwnerProcessId(root)!=Environment.ProcessId)throw new IOException("Hold this library's exclusive lock before starting its endpoint.");
        handle=handler;path=SocketPath(root);PrivateDirectory(Runtime,true);PrivateDirectory(Path.GetDirectoryName(path)!,true);
        if(SocketEntry(path) is { } previous)
        {
            using var probe=new Socket(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);bool stale=false;
            try { probe.Connect(new UnixDomainSocketEndPoint(path)); }
            catch(SocketException e) when(e.SocketErrorCode is SocketError.ConnectionRefused or SocketError.AddressNotAvailable) { stale=true; }
            if(!stale)throw new IOException("This library already has a live endpoint.");
            if(Stat(path)!=previous)throw new IOException("The stale endpoint changed during startup.");File.Delete(path);
        }
        listener=BindOwnedSocket(path);
        try
        {
            if(OperatingSystem.IsLinux())File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            identity=SocketEntry(path)??throw new IOException("The endpoint disappeared during startup.");listener.Listen(8);_=Serve();
        }
        catch { listener.Dispose();throw; }
    }
    private static Socket BindOwnedSocket(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { socket.Bind(new UnixDomainSocketEndPoint(path)); return socket; }
            catch { socket.Dispose(); throw; }
        }
        // Socket.Bind records the pathname and unlinks it unconditionally on Dispose.
        // Bind the descriptor directly so only our inode-checked cleanup owns the path.
        var encoded = Encoding.UTF8.GetBytes(path);
        if (encoded.Length >= 108) throw new IOException("The private IPC runtime path is too long.");
        int descriptor = socket_native(1, 1 | 0x80000, 0);
        if (descriptor < 0) throw new SocketException(Marshal.GetLastPInvokeError());
        var handle = new SafeSocketHandle((IntPtr)descriptor, ownsHandle: true);
        try
        {
            var address = new byte[110]; BitConverter.TryWriteBytes(address.AsSpan(0, 2), (ushort)1); encoded.CopyTo(address, 2);
            if (bind_native(descriptor, address, (uint)(encoded.Length + 3)) != 0) throw new SocketException(Marshal.GetLastPInvokeError());
            return new Socket(handle);
        }
        catch { handle.Dispose(); throw; }
    }
    private async Task Serve()
    {
        try
        {
            while(!cancellation.IsCancellationRequested)
            {
                await slots.WaitAsync(cancellation.Token);Socket socket;
                try { socket=await listener.AcceptAsync(cancellation.Token); }
                catch { slots.Release();throw; }
                _=Receive(socket);
            }
        }
        catch(OperationCanceledException) { }
        catch(ObjectDisposedException) { }
        catch(SocketException) when(cancellation.IsCancellationRequested) { }
    }
    private async Task Receive(Socket socket)
    {
        using(socket)
        using(var stream=new NetworkStream(socket,ownsSocket:false))
        using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                Peer(socket);var envelope=await Read(stream,timeout.Token);
                if(envelope["version"]?.GetValue<int>()!=1||envelope["id"] is not JsonValue idNode||!idNode.TryGetValue<string>(out var id)||!Guid.TryParseExact(id,"D",out _)||envelope["request"] is not JsonObject request)throw new InvalidDataException("Unsupported or malformed local protocol.");
                JsonObject response;
                try { response=await handle(request); }
                catch(Exception e) { response=new JsonObject { ["ok"]=false,["error"]=e.Message }; }
                await Write(stream,new JsonObject { ["version"]=1,["id"]=id,["response"]=response },timeout.Token);
            }
            catch(Exception e) when(e is IOException or OperationCanceledException or SocketException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or ObjectDisposedException)
            { /* Disconnected callers query/retry the same durable capture ID. */ }
            finally { slots.Release(); }
        }
    }
    public static async Task<JsonObject?> TrySend(string root,JsonObject request)
    {
        string socketPath=SocketPath(root);
        if(!Directory.Exists(Runtime)||!Directory.Exists(Path.GetDirectoryName(socketPath)))return null;
        PrivateDirectory(Runtime,false);PrivateDirectory(Path.GetDirectoryName(socketPath)!,false);
        if(SocketEntry(socketPath) is null)return null;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));using var socket=new Socket(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);
        try { await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath),timeout.Token); }
        catch(SocketException e) when(e.SocketErrorCode is SocketError.ConnectionRefused or SocketError.AddressNotAvailable) { return null; }
        int owner=LibraryStore.OwnerProcessId(root)??throw new IOException("The endpoint has no verifiable library owner. No request was sent.");Peer(socket,owner);
        using var stream=new NetworkStream(socket,ownsSocket:false);string id=Guid.NewGuid().ToString();
        await Write(stream,new JsonObject { ["version"]=1,["id"]=id,["request"]=request.DeepClone() },timeout.Token);
        var envelope=await Read(stream,timeout.Token);
        if(envelope["version"]?.GetValue<int>()!=1||envelope["id"]?.GetValue<string>()!=id||envelope["response"] is not JsonObject response)throw new IOException("The IPC reply has the wrong protocol or request identity. Its outcome is unconfirmed.");
        if(response["ok"]?.GetValue<bool>()==true)
        {
            if(request["command"]?.GetValue<string>()=="capture")
            {
                var receipt=response["receipt"] as JsonObject;
                if(receipt is null||receipt["request_id"]?.GetValue<string>()!=request["requestId"]?.GetValue<string>()||!Guid.TryParseExact(receipt["note_id"]?.GetValue<string>(),"D",out _)||receipt["committed_at"] is not JsonValue time||!time.TryGetValue<long>(out long committed)||committed<0)throw new IOException("The capture acknowledgement is invalid or belongs to another request.");
            }
            if(request["command"]?.GetValue<string>()=="launch")
            {
                var opened=response["opened"] as JsonObject;string expected=request["quick"]?.GetValue<bool>()==true?"quick":"main";
                if(opened?["window"]?.GetValue<string>()!=expected||(request["note"]?.GetValue<string>() is { } note&&opened["note_id"]?.GetValue<string>()!=note))throw new IOException("No matching opened-window receipt confirmed this launch.");
            }
        }
        return response;
    }
    private static async Task<JsonObject> Read(Stream stream,CancellationToken token)
    {
        var header=new byte[4];await stream.ReadExactlyAsync(header,token);int length=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(length is <2 or >34*1024*1024)throw new InvalidDataException("Invalid local request size.");
        var bytes=new byte[length];await stream.ReadExactlyAsync(bytes,token);return JsonNode.Parse(bytes) as JsonObject??throw new InvalidDataException("Local request must be an object.");
    }
    private static async Task Write(Stream stream,JsonObject value,CancellationToken token)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(value.ToJsonString());if(bytes.Length>34*1024*1024)throw new InvalidDataException("Local response too large.");
        var header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,bytes.Length);await stream.WriteAsync(header,token);await stream.WriteAsync(bytes,token);await stream.FlushAsync(token);
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        cancellation.Cancel();listener.Dispose();if(Stat(path)==identity)File.Delete(path);
        // Receivers own their linked sources and may still be returning an acknowledgement.
    }
    [DllImport("libc",EntryPoint="socket",SetLastError=true)]private static extern int socket_native(int domain,int type,int protocol);
    [DllImport("libc",EntryPoint="bind",SetLastError=true)]private static extern int bind_native(int descriptor,byte[] address,uint length);
    [DllImport("libc",SetLastError=true)]private static extern int statx(int fd,[MarshalAs(UnmanagedType.LPUTF8Str)]string path,int flags,uint mask,[Out]byte[] bytes);
    [DllImport("libc")]private static extern uint geteuid();
    [DllImport("libc",SetLastError=true)]private static extern int getsockopt(IntPtr socket,int level,int option,[Out]byte[] value,ref uint length);
}
