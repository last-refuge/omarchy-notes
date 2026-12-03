using global::Avalonia.Controls;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia;

public sealed partial class MainWindow
{
    private sealed record LinkedView(string Id, JsonObject View);
    private readonly List<LinkedView> linkedViews = [];
    private Button? backFromLink;
    private async Task FollowNoteLink(string id)
    {
        var source = active; if (source == null || source.Note?.Id == id) return;
        RequireCommittedComposition(source);
        var target = await Task.Run(() => store.GetNote(id));
        if (target == null || target.DeletedAt != null) throw new InvalidOperationException("This linked note is unavailable. Use Related notes to edit or remove its stored link.");
        if (active != source) throw new InvalidOperationException("The source note changed while following this link. Try again.");
        var previous = source.Note is { } note ? new LinkedView(note.Id, source.Editor.CaptureViewState()) : null;
        await OpenNote(id);
        if (ActiveNoteId == id && previous != null)
        {
            linkedViews.Add(previous); if (linkedViews.Count > 100) linkedViews.RemoveAt(0);
            if (backFromLink != null) backFromLink.IsVisible = true;
        }
    }
    private async Task BackFromLinkedNote()
    {
        while (linkedViews.LastOrDefault() is { } previous)
        {
            var note = await Task.Run(() => store.GetNote(previous.Id));
            if (note == null || note.DeletedAt != null) { linkedViews.RemoveAt(linkedViews.Count - 1); continue; }
            await OpenNote(previous.Id);
            if (ActiveNoteId != previous.Id) return;
            active!.Editor.RestoreViewState(previous.View); active.Editor.FocusWriting();
            linkedViews.RemoveAt(linkedViews.Count - 1); break;
        }
        if (backFromLink != null) backFromLink.IsVisible = linkedViews.Count > 0;
    }
    private async Task RepairRelatedLink(string id, EditorIntent intent)
    {
        ValidateEditorIntent(intent);
        foreach (var block in RichDocument.Leaves(intent.Session.Editor.Document))
        {
            int offset = 0;
            foreach (var span in (block["spans"] as JsonArray ?? []).OfType<JsonObject>())
            {
                int length = span["text"] is JsonValue text ? text.GetValue<string>().Length : 1;
                if (span["text"] != null && span["href"]?.GetValue<string>() == "note://" + id)
                {
                    var blockId = block["id"]!.GetValue<string>();
                    intent.Session.Editor.Model.Select(new OmarchyNotes.Avalonia.Editor.EditorPosition(blockId, offset), new OmarchyNotes.Avalonia.Editor.EditorPosition(blockId, offset + length));
                    var repair = CaptureEditorIntent();
                    var choice = await Choice("Unavailable note link", "The original stored link is selected. Edit its destination or remove the link while keeping its text.", ["Cancel", "Edit link", "Remove link"]);
                    if (choice == "Edit link") { ValidateEditorIntent(repair); await LinkDialog(); }
                    if (choice == "Remove link") { ValidateEditorIntent(repair); intent.Session.Editor.RemoveLink(); }
                    intent.Session.Editor.FocusWriting(); return;
                }
                offset += length;
            }
        }
        throw new InvalidOperationException("The original note link is no longer present.");
    }
}
