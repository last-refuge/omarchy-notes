using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia;

public sealed partial class MainWindow
{
    private readonly Dictionary<Session, long> recoveredDrafts = [];
    private bool CanCloseWithRecovery => sessions.Values.Append(active).OfType<Session>().Distinct().Where(s => s.Dirty || s.Saving || s.Error != null)
        .All(s => !s.Saving && !s.Editor.IsComposing && recoveredDrafts.TryGetValue(s, out var generation) && generation == s.Generation);
    private async Task SaveDraftCopy()
    {
        var session = active; if (session == null) return;
        RequireCommittedComposition(session);
        await saveGate.WaitAsync();
        MainWindow? refreshedOwner = null;
        try
        {
            RequireCommittedComposition(session); session.Saving = true;
            long generation = session.Generation; var body = RichDocument.Clone(session.Editor.Document);
            var copy = await Task.Run(() => store.CreateNote(body, session.Note?.FolderId ?? session.DraftFolderId));
            var owner = session.Editor.Tag as MainWindow ?? this;
            if (session.Generation == generation && !session.Editor.IsComposing)
            {
                var view = session.Editor.CaptureViewState();
                foreach (var key in owner.sessions.Where(p => p.Value == session).Select(p => p.Key).ToArray()) owner.sessions.Remove(key);
                session.Editor.Document = RichDocument.Clone(copy.Body); session.Editor.RestoreViewState(view);
                session.Note = copy; session.DraftFolderId = copy.FolderId; session.Dirty = false; session.Error = null;
                owner.sessions[copy.Id] = session;
                owner.status.Text = "Draft saved as a new note. The original note was preserved.";
            }
            else owner.status.Text = "A snapshot was saved as a new note. Newer writing remains in the original unsaved draft; save a copy again to preserve it.";
            refreshedOwner = owner;
        }
        finally { session.Saving = false; saveGate.Release(); }
        if (refreshedOwner is { quick: false }) await refreshedOwner.RefreshNotes();
    }
    private sealed record RecoveryDraft(MainWindow Owner, Session Session, long Generation, Note Note);
    private RecoveryDraft[] CaptureRecoveryDrafts()
    {
        var windows = App.CurrentNotes?.RecoveryWindows(this) ?? [this];
        if (windows.Any(w => w.HasComposition)) throw new InvalidOperationException("Finish or cancel composition before exporting a recovery bundle.");
        var drafts = windows.SelectMany(w => w.sessions.Values.Append(w.active).OfType<Session>().Distinct().Where(s => s.Dirty || s.Saving || s.Error != null).Select(s => (Owner: w, Session: s))).ToList();
        if (drafts.Count == 0 && active != null) drafts.Add((this, active));
        return drafts.Select(d =>
        {
            var body = RichDocument.Clone(d.Session.Editor.Document);
            var note = d.Session.Note is { } stored ? stored with { Body = body } : new Note(Guid.NewGuid().ToString(), d.Session.DraftFolderId, body, 0, 0, 0, false);
            return new RecoveryDraft(d.Owner, d.Session, d.Session.Generation, note);
        }).ToArray();
    }
}
