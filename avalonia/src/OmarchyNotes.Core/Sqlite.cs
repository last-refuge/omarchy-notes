using System.Runtime.InteropServices;
using System.Text;

namespace OmarchyNotes.Core;

internal sealed class Sqlite : IDisposable
{
    internal IntPtr Handle;
    internal Sqlite(string path, bool readOnly = false, bool immutable = false)
    {
        if (immutable) path = new Uri(Path.GetFullPath(path)).AbsoluteUri + "?immutable=1";
        int result = sqlite3_open_v2(path, out Handle, (readOnly ? 1 : 2 | 4) | 0x10000 | (immutable ? 0x40 : 0), IntPtr.Zero);
        if (result != 0) { var message = Error; Dispose(); throw new IOException(message); }
        sqlite3_busy_timeout(Handle, 2000);
    }
    internal string Error => Marshal.PtrToStringUTF8(sqlite3_errmsg(Handle)) ?? "SQLite operation failed.";
    internal void Batch(string sql)
    {
        int code = sqlite3_exec(Handle, sql, IntPtr.Zero, IntPtr.Zero, out var error);
        if (code != 0) { string message = Marshal.PtrToStringUTF8(error) ?? Error; sqlite3_free(error); throw new IOException(message); }
    }
    private IntPtr Prepare(string sql, object?[] args)
    {
        Check(sqlite3_prepare_v2(Handle, sql, -1, out var statement, IntPtr.Zero));
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                int code;
                if (args[i] is null) code = sqlite3_bind_null(statement, i + 1);
                else if (args[i] is string text) { var bytes = Encoding.UTF8.GetBytes(text + '\0'); code = sqlite3_bind_text(statement, i + 1, bytes, bytes.Length - 1, new IntPtr(-1)); }
                else code = sqlite3_bind_int64(statement, i + 1, args[i] is bool flag ? flag ? 1 : 0 : Convert.ToInt64(args[i]));
                Check(code);
            }
            return statement;
        }
        catch { sqlite3_finalize(statement); throw; }
    }
    internal int Execute(string sql, params object?[] args)
    {
        var statement = Prepare(sql, args);
        try { int code = sqlite3_step(statement); if (code != 101) Check(code); return sqlite3_changes(Handle); }
        finally { sqlite3_finalize(statement); }
    }
    internal List<Dictionary<string, object?>> Query(string sql, params object?[] args)
    {
        var statement = Prepare(sql, args); var rows = new List<Dictionary<string, object?>>();
        try
        {
            int code;
            while ((code = sqlite3_step(statement)) == 100)
            {
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (int i = 0; i < sqlite3_column_count(statement); i++)
                {
                    string name = Marshal.PtrToStringUTF8(sqlite3_column_name(statement, i))!;
                    int type = sqlite3_column_type(statement, i);
                    row[name] = type == 5 ? null : type == 1 ? sqlite3_column_int64(statement, i) : Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i), sqlite3_column_bytes(statement, i));
                }
                rows.Add(row);
            }
            if (code != 101) Check(code); return rows;
        }
        finally { sqlite3_finalize(statement); }
    }
    internal long Long(string sql, params object?[] args) => Convert.ToInt64(Query(sql, args)[0].Values.First());
    internal string Text(string sql, params object?[] args) => Convert.ToString(Query(sql, args)[0].Values.First()) ?? "";
    internal void SnapshotTo(Sqlite destination)
    {
        OperationCancellation.Check();
        var backup = sqlite3_backup_init(destination.Handle, "main", Handle, "main");
        if (backup == IntPtr.Zero) throw new IOException(destination.Error);
        bool complete=false;var started=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while(true)
            {
                OperationCancellation.Check();int code=sqlite3_backup_step(backup,256);
                if(code==101) { complete=true;break; }
                if(code==0)continue;
                if(code is 5 or 6 && started.Elapsed<TimeSpan.FromSeconds(10)) { Thread.Sleep(10);continue; }
                throw new IOException(destination.Error);
            }
        }
        finally { int code=sqlite3_backup_finish(backup);if(complete)destination.Check(code); }
    }
    private void Check(int code) { if (code != 0) throw new IOException($"SQLite {code}: {Error}"); }
    public void Dispose() { if (Handle != IntPtr.Zero) { sqlite3_close_v2(Handle); Handle = IntPtr.Zero; } }
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr data, out IntPtr error);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern void sqlite3_free(IntPtr value);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int count, out IntPtr statement, IntPtr tail);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_null(IntPtr statement, int index);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr statement, int index, byte[] value, int count, IntPtr destructor);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_changes(IntPtr db);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(IntPtr statement);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_name(IntPtr statement, int column);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_type(IntPtr statement, int column);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(IntPtr statement, int column);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr statement, int column);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_backup_init(IntPtr destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string destinationName, IntPtr source, [MarshalAs(UnmanagedType.LPUTF8Str)] string sourceName);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_backup_step(IntPtr backup, int pages);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_backup_finish(IntPtr backup);
}
