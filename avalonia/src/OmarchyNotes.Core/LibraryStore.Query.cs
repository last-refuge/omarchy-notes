using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace OmarchyNotes.Core;

public sealed record NoteSummary(string Id, string? FolderId, string Title, string Snippet, long Revision, bool Pinned, long? DeletedAt);
public sealed record NotePage(IReadOnlyList<NoteSummary> Rows, bool HasMore);

public sealed partial class LibraryStore
{
    public NotePage QueryLinkTargets(string query = "", int limit = 200, int offset = 0)
    {
        if (limit is < 1 or > 200 || offset < 0 || Encoding.UTF8.GetByteCount(query) > 4096) throw new ArgumentOutOfRangeException(nameof(limit));
        lock (gate)
        {
            Alive(); var folders = ListFolders().ToDictionary(f => f.Id); var wanted = query.ToLowerInvariant();
            string FolderPath(string? id)
            {
                var names = new List<string>(); var seen = new HashSet<string>();
                while (id != null && seen.Add(id) && folders.TryGetValue(id, out var folder)) { names.Add(folder.Name); id = folder.ParentId; }
                names.Reverse(); return names.Count == 0 ? "Notes" : string.Join(" / ", names);
            }
            var matches = new List<NoteSummary>(); int skipped = 0;
            for (int pageOffset = 0; ; pageOffset += 200)
            {
                OperationCancellation.Check(); var page = QueryNotes(limit: 200, offset: pageOffset);
                foreach (var row in page.Rows)
                {
                    if (!row.Title.ToLowerInvariant().Contains(wanted, StringComparison.Ordinal) && !FolderPath(row.FolderId).ToLowerInvariant().Contains(wanted, StringComparison.Ordinal)) continue;
                    if (skipped++ < offset) continue;
                    matches.Add(row); if (matches.Count > limit) return new(matches.Take(limit).ToArray(), true);
                }
                if (!page.HasMore) return new(matches, false);
            }
        }
    }
    /// <summary>Bounded metadata-only FTS page. Call from the serialized background query path.</summary>
    public NotePage QueryNotes(string query = "", string? folderId = null, bool pinnedOnly = false, bool deleted = false, string sort = "edited", int limit = 200, int offset = 0, bool unfiledOnly = false)
    {
        if (limit is < 1 or > 200 || offset < 0) throw new ArgumentOutOfRangeException(nameof(limit), "Query pages contain at most 200 rows.");
        var terms = Regex.Split(query.Trim(), @"\s+").Where(s => s.Length > 0).ToArray();
        if (Encoding.UTF8.GetByteCount(query) > 4096 || terms.Length > 32) throw new ArgumentException("Search is limited to 4 KiB and 32 terms.");
        var words = terms.Select(s => s.Replace("\"", "")).Where(s => s.EnumerateRunes().Any(r => Rune.IsLetter(r) || Rune.IsNumber(r))).ToArray();
        if (!string.IsNullOrWhiteSpace(query) && words.Length == 0) return new([], false);
        lock (gate)
        {
            Alive();
            bool searching = words.Length > 0;
            string where = deleted ? "n.deleted_at IS NOT NULL" : "n.deleted_at IS NULL";
            var args = new List<object?>();
            if (unfiledOnly) { if (folderId != null) throw new ArgumentException("Choose a folder or Unfiled."); where += " AND n.folder_id IS NULL"; }
            if (folderId != null) { where += " AND n.folder_id=?"; args.Add(folderId); }
            if (pinnedOnly) where += " AND n.pinned!=0";
            if (searching) { where += " AND notes_fts MATCH ?"; args.Add(string.Join(" AND ", words.Select(w => "\"" + w + "\"*"))); }
            string order = deleted ? "n.deleted_at DESC,n.id" : sort switch
            {
                "edited" => "n.pinned DESC,n.updated_at DESC,n.id",
                "created" => "n.pinned DESC,n.created_at DESC,n.id",
                "title" => "n.pinned DESC,n.title='',n.title COLLATE NOCASE,n.updated_at DESC,n.id",
                _ => throw new ArgumentException("Unknown note sort.")
            };
            if (searching) order = "bm25(notes_fts,4.0,1.0)," + order;
            // Center before bounding: FTS tokens can themselves be hundreds of
            // characters long, so truncating the prefix can remove every hit.
            const string marked = "snippet(notes_fts,-1,char(30),char(31),'…',12)";
            var snippet = searching ? $"substr({marked},max(1,instr({marked},char(30))-40),256)" : "substr(n.snippet,1,512)";
            var join = searching ? " JOIN notes_fts ON notes_fts.rowid=n.rowid" : "";
            args.Add(limit + 1); args.Add(offset);
            var started = Stopwatch.StartNew(); int checks = 0;
            QueryProgress progress = _ => ++checks >= 2000 || started.ElapsedMilliseconds >= 150 ? 1 : 0;
            sqlite3_progress_handler(db.Handle, 1000, progress, IntPtr.Zero);
            try
            {
                var rows = db.Query($"SELECT n.id,n.folder_id,substr(n.title,1,512) AS title,{snippet} AS snippet,n.revision,n.pinned,n.deleted_at FROM notes n{join} WHERE {where} ORDER BY {order} LIMIT ? OFFSET ?", args.ToArray());
                bool more = rows.Count > limit;
                return new(rows.Take(limit).Select(r => new NoteSummary((string)r["id"]!, r["folder_id"] as string, Bound((string)r["title"]!), Bound(((string)r["snippet"]!).Replace("\u001e", "").Replace("\u001f", "")), (long)r["revision"]!, (long)r["pinned"]! != 0, r["deleted_at"] as long?)).ToArray(), more);
            }
            catch (IOException error) { throw new IOException("Could not finish this bounded query. Narrow the search or scope and retry.", error); }
            finally { sqlite3_progress_handler(db.Handle, 0, null, IntPtr.Zero); GC.KeepAlive(progress); }
        }
    }
    private static string Bound(string text)
    {
        if (text.Length <= 160) return text;
        int end = char.IsHighSurrogate(text[158]) ? 158 : 159;
        return text[..end] + "…";
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int QueryProgress(IntPtr context);
    [DllImport("sqlite3", CallingConvention = CallingConvention.Cdecl)] private static extern void sqlite3_progress_handler(IntPtr database, int operations, QueryProgress? callback, IntPtr context);
}
