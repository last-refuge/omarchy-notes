using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace OmarchyNotes.Core;

public sealed partial class LibraryStore
{
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string DigestFile(string path)
    { OperationCancellation.Check();Regular(path);using var file=File.OpenRead(path);using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[65536];int count;while((count=file.Read(buffer))>0) { OperationCancellation.Check();hash.AppendData(buffer,0,count); }OperationCancellation.Check();return Convert.ToHexStringLower(hash.GetHashAndReset()); }
    private static string BlobPath(string root,string hash)
    { if(!RichDocument.ValidHash(hash))throw new ArgumentException("Invalid content hash.");string directory=Path.Combine(root,"blobs",hash[..2]);SafeAncestors(directory);return Path.Combine(directory,hash); }
    private void VerifyBlob(string hash,long? size=null) => VerifyBlobAt(Root,hash,size);
    private static void VerifyBlobAt(string root,string hash,long? size=null)
    {
        string path=BlobPath(root,hash);Regular(path);
        if((size.HasValue&&new FileInfo(path).Length!=size.Value)||DigestFile(path)!=hash)throw new IOException("Stored file failed its size/SHA-256 check. Preserve the library and restore a verified backup.");
    }
    private void VerifyImages(JsonObject document)
    { foreach(string hash in RichDocument.References(document,"image")) { var row=db.Query("SELECT size FROM blobs WHERE hash=?",hash).SingleOrDefault()??throw new IOException("The note references an unregistered image.");VerifyBlob(hash,(long)row["size"]!); } }
    public string AssetPath(string hash) { lock(gate) { Alive();VerifyBlob(hash);return BlobPath(Root,hash); } }
    public string AttachmentPath(string id)
    { lock(gate) { Alive();var row=db.Query("SELECT blob_hash,size FROM attachments WHERE id=?",id).SingleOrDefault()??throw new IOException("That attachment is unavailable.");string hash=(string)row["blob_hash"]!;VerifyBlob(hash,(long)row["size"]!);return BlobPath(Root,hash); } }
    public JsonObject AttachmentInfo(string id)
    { lock(gate) { Alive();var r=db.Query("SELECT * FROM attachments WHERE id=?",id).SingleOrDefault()??throw new IOException("That attachment is unavailable.");return new JsonObject { ["id"]=id,["hash"]=(string)r["blob_hash"]!,["name"]=(string)r["file_name"]!,["mime"]=(string)r["mime_type"]!,["size"]=(long)r["size"]! }; } }
    private static byte[] ReadImport(string path)
    {
        Regular(path);if(new FileInfo(path).Length>32*1024*1024)throw new IOException("Choose a file of at most 32 MiB.");
        Stream stream;
        if(OperatingSystem.IsLinux())
        { int descriptor=open(path,0x800|0x20000);if(descriptor<0)throw new IOException("The selected file cannot be opened.");stream=new FileStream(new SafeFileHandle((IntPtr)descriptor,true),FileAccess.Read); }
        else stream=File.OpenRead(path);
        using(stream)
        {
            if(!stream.CanSeek)throw new IOException("Choose a regular file.");
            using var bytes=new MemoryStream();var buffer=new byte[65536];int count;
            while((count=stream.Read(buffer))>0) { OperationCancellation.Check();if(bytes.Length+count>32*1024*1024)throw new IOException("The selected file grew beyond 32 MiB.");bytes.Write(buffer,0,count); }
            return bytes.ToArray();
        }
    }
    public JsonObject ImportAsset(string noteId,string path,bool image) => RunAtomic(() =>
    {
        Writable();var note=GetNote(noteId)??throw new IOException("The destination note does not exist.");if(note.DeletedAt is not null)throw new IOException("Restore the note before adding files.");
        byte[] bytes=ReadImport(path);string hash=Digest(bytes);string mime=Mime(path,bytes);int width=0,height=0;
        if(image)
        {
            (width,height)=ImageSize(bytes);
            if(width<=0||height<=0||width>12000||height>12000||(long)width*height>24000000)throw new IOException("Choose a supported image up to 24 megapixels and 12,000 pixels per side.");
        }
        string target=BlobPath(Root,hash);Directory.CreateDirectory(Path.GetDirectoryName(target)!);string staging=Path.Combine(Root,"staging");SafeAncestors(staging);Directory.CreateDirectory(staging);
        if(File.Exists(target))VerifyBlob(hash,bytes.Length);
        else
        {
            string temp=Path.Combine(staging,Id()+".part");
            try { using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { file.Write(bytes);file.Flush(true); } File.Move(temp,target,false);SyncDirectory(Path.GetDirectoryName(target)!);SyncDirectory(Path.Combine(Root,"blobs")); }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }
        db.Execute("INSERT OR IGNORE INTO blobs(hash,size,created_at) VALUES(?,?,?)",hash,bytes.Length,Now);
        string id=Id();string name=Path.GetFileName(path);name=new string(name.Where(c=>!char.IsControl(c)&&c!='/'&&c!='\\').Take(180).ToArray());if(string.IsNullOrEmpty(name)||name is "." or "..")name="Attachment";
        if(image)return new JsonObject { ["image"]=hash,["width"]=width,["height"]=height,["alt"]=name };
        db.Execute("INSERT INTO attachments(id,note_id,blob_hash,file_name,mime_type,size,created_at) VALUES(?,?,?,?,?,?,?)",id,noteId,hash,name,mime,bytes.Length,Now);
        return new JsonObject { ["attachment"]=id };
    });
    private static string Mime(string name,byte[] bytes)
    {
        if(bytes.AsSpan().StartsWith("%PDF-"u8))return "application/pdf";
        if(bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10}))return "image/png";
        if(bytes.Length>2&&bytes[0]==255&&bytes[1]==216)return "image/jpeg";
        if(bytes.AsSpan().StartsWith("GIF8"u8))return "image/gif";
        if(bytes.Length>=12&&bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)&&bytes.AsSpan(8,4).SequenceEqual("WEBP"u8))return "image/webp";
        return Path.GetExtension(name).ToLowerInvariant() switch { ".txt"=>"text/plain",".md"=>"text/markdown",".html"=>"text/html",".json"=>"application/json",_=>"application/octet-stream" };
    }
    private static (int Width,int Height) ImageSize(byte[] b)
    {
        if(b.Length>=24&&b.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10}))return(BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(16,4)),BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(20,4)));
        if(b.Length>=10&&b.AsSpan().StartsWith("GIF8"u8))return(BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(6,2)),BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(8,2)));
        if(b.Length>=30&&b.AsSpan(0,4).SequenceEqual("RIFF"u8)&&b.AsSpan(8,8).SequenceEqual("WEBPVP8X"u8))return(1+b[24]+(b[25]<<8)+(b[26]<<16),1+b[27]+(b[28]<<8)+(b[29]<<16));
        if(b.Length>=30&&b.AsSpan(0,4).SequenceEqual("RIFF"u8)&&b.AsSpan(8,8).SequenceEqual("WEBPVP8 "u8)&&b.AsSpan(23,3).SequenceEqual(new byte[]{0x9d,0x01,0x2a}))return(BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(26,2))&0x3fff,BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(28,2))&0x3fff);
        if(b.Length>=25&&b.AsSpan(0,4).SequenceEqual("RIFF"u8)&&b.AsSpan(8,8).SequenceEqual("WEBPVP8L"u8)&&b[20]==0x2f)
        { uint bits=BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(21,4));if((bits>>29)!=0)throw new IOException("Unsupported lossless WebP version.");return(1+(int)(bits&0x3fff),1+(int)((bits>>14)&0x3fff)); }
        if(b.Length>=10&&b[0]==255&&b[1]==216)
        {
            for(int i=2;i+4<b.Length;)
            {
                if(b[i++]!=255)continue;int marker=b[i++];if(marker is 0xd8 or 0xd9)continue;
                int length=BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i,2));if(length<2||i+length>b.Length)break;
                if(marker is >=0xc0 and <=0xc3 or >=0xc5 and <=0xc7 or >=0xc9 and <=0xcb or >=0xcd and <=0xcf)
                { if(length<7)break;return(BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i+5,2)),BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i+3,2))); }i+=length;
            }
        }
        throw new IOException("This image format is unsupported or damaged. Use PNG, JPEG, GIF or WebP.");
    }
    private static void SyncDirectory(string path)
    { if(!OperatingSystem.IsLinux())return;int fd=open(path,0x10000|0x20000);if(fd<0)throw new IOException("Could not open the containing directory for durability.");try { if(fsync(fd)!=0)throw new IOException("Could not synchronize the containing directory."); }finally { close(fd); } }
    [DllImport("libc",SetLastError=true)]private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)]string path,int flags);
    [DllImport("libc",SetLastError=true)]private static extern int fsync(int descriptor);
    [DllImport("libc",SetLastError=true)]private static extern int close(int descriptor);
}
