using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Input;
using global::Avalonia.Layout;
using global::Avalonia.Media;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia;

public sealed partial class MainWindow
{
    private Dictionary<string, Folder> foldersById = [];
    private TrashReceipt? deletionReceipt;
    private Button? undoDeletion;
    private bool HasDeletionUndo => deletionReceipt?.Entries.Count > 0;
    private void RememberDeletion(TrashReceipt receipt)
    {
        deletionReceipt = receipt.Entries.Count > 0 ? receipt : null;
        if (undoDeletion != null) undoDeletion.IsVisible = HasDeletionUndo;
    }
    private async Task UndoLastDeletion()
    {
        if (deletionReceipt is not { } receipt || !await SaveEveryWindow()) return;
        var restored = await Task.Run(() => store.UndoTrash(receipt));
        RememberDeletion(new(receipt.Id, [])); scope = "all"; folder = null;
        await RefreshNotes();
        if (restored.FirstOrDefault() is { } first) await OpenNote(first.Id);
        status.Text = "Deletion undone. Notes from removed folders are restored unfiled.";
    }
    internal void InvalidateDeletedSessions(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            if (sessions.Remove(id, out var session))
            {
                if (session.Dirty || session.Saving || session.Editor.IsComposing)
                {
                    sessions[id] = session;
                    status.Text = "This deleted note still has a retained draft. Export the draft before closing.";
                    continue;
                }
                if (ReferenceEquals(active, session)) { active = null; editorHost.Content = null; }
                session.Editor.ReleaseResources();
            }
            dormantViews.Remove(id);
        }
    }
    private async Task SelectScope(string selectedScope, string? selectedFolder = null)
    {
        var intent = ++scopeVersion;
        if (!await SaveAll() || intent != scopeVersion) return;
        if (selectedScope == "trash") await Task.Run(() => store.PurgeExpired());
        if (intent != scopeVersion) return;
        ++queryVersion; scope = selectedScope; folder = selectedFolder; pageSize = 200;
        await RefreshNotes();
    }
    private async Task RefreshFolders()
    {
        if (quick) return;
        var version = ++folderVersion;
        var restoreFocus = folders.IsKeyboardFocusWithin || restoreFolderFocus; var focusKey = focusedFolderKey; restoreFolderFocus = false;
        var all = await Task.Run(store.ListFolders);
        if (version != folderVersion) return;
        if (folders.IsKeyboardFocusWithin) focusKey = focusedFolderKey;
        else if (FocusManager?.GetFocusedElement() is Control current && current != this && current.IsAttachedToVisualTree()) restoreFocus = false;
        foldersById = all.ToDictionary(f => f.Id);
        folders.Children.Clear(); folderNavigation.Clear();
        folders.Children.Add(Label("LIBRARY", 11));
        folders.Children.Add(FolderButton("▤  All notes", "all", null, () => SelectScope("all"), "all-notes"));
        folders.Children.Add(FolderButton("☆  Favorites", "favorites", null, () => SelectScope("favorites"), "favorites"));
        folders.Children.Add(FolderButton("▧  Recently Deleted", "trash", null, () => SelectScope("trash"), "recently-deleted"));
        folders.Children.Add(new Separator { Margin = new(4, 16) });
        var row = Row(); row.Children.Add(Label("FOLDERS", 11)); row.Children.Add(Button("+", () => Run(FolderDialog), "new-folder")); folders.Children.Add(row);
        folders.Children.Add(FolderButton("▱  Notes", "unfiled", null, () => SelectScope("folder"), "unfiled-notes"));
        var visited = new HashSet<string>();
        void Add(string? parent, int depth)
        {
            foreach (var item in all.Where(f => f.ParentId == parent).OrderBy(f => f.SortKey).ThenBy(f => f.Name))
            {
                if (!visited.Add(item.Id) || depth > 64) continue;
                var hasChildren = all.Any(f => f.ParentId == item.Id);
                var collapsed = preferences.CollapsedFolders.Contains(item.Id);
                var itemRow = Row(); itemRow.Margin = new(depth * 13, 0, 0, 0);
                if (hasChildren)
                {
                    var disclosure = Button(collapsed ? "›" : "⌄", () =>
                    {
                        focusedFolderKey = "folder:" + item.Id;
                        folderNavigation.FirstOrDefault(v => v.Key == focusedFolderKey)?.Button.Focus();
                        if (!preferences.CollapsedFolders.Add(item.Id)) preferences.CollapsedFolders.Remove(item.Id);
                        SavePreferences(); Run(RefreshFolders);
                    }, "collapse-folder-" + item.Id);
                    disclosure.Focusable = false; itemRow.Children.Add(disclosure);
                }
                var open = FolderButton("▱  " + item.Name, "folder:" + item.Id, item.ParentId == null ? "unfiled" : "folder:" + item.ParentId, () => SelectScope("folder", item.Id), "folder-" + item.Id, hasChildren);
                var menu = new ContextMenu();
                var rename = new MenuItem { Header = "Rename folder…" }; rename.Click += (_, _) => Run(() => RenameFolder(item));
                var move = new MenuItem { Header = "Move folder…" }; move.Click += (_, _) => Run(() => MoveFolderDialog(item));
                var delete = new MenuItem { Header = "Delete folder…" }; delete.Click += (_, _) => Run(() => DeleteFolderDialog(item));
                var create = new MenuItem { Header = "New subfolder…" }; create.Click += (_, _) => Run(() => CreateSubfolder(item.Id));
                menu.ItemsSource = new[] { create, rename, move, delete }; open.ContextMenu = menu; itemRow.Children.Add(open); folders.Children.Add(itemRow);
                if (!collapsed) Add(item.Id, depth + 1);
            }
        }
        Add(null, 0);
        if (restoreFocus && focusKey != null) Dispatcher.UIThread.Post(() => folderNavigation.FirstOrDefault(v => v.Key == focusKey)?.Button.Focus(), DispatcherPriority.Loaded);
    }
    private Task FolderDialog() => CreateSubfolder(folder);
    private async Task CreateSubfolder(string? parent)
    {
        var name = await Prompt("New folder", "Folder name");
        if (name == null) return;
        var created = await Task.Run(() => store.CreateFolder(name, parent));
        await RefreshFolders(); await SelectScope("folder", created.Id);
    }
    private async Task RenameFolder(Folder item)
    {
        var name = await Prompt("Rename folder", "Folder name", item.Name);
        if (name == null) return;
        await Task.Run(() => store.RenameFolder(item.Id, name)); await RefreshFolders(); await RefreshNotes();
    }
    private async Task MoveFolderDialog(Folder item)
    {
        var destination = await ChooseFolder("Move folder: " + item.Name, item.Id);
        if (destination.cancelled) return;
        await Task.Run(() => store.MoveFolder(item.Id, destination.id)); await RefreshFolders();
    }
    private async Task MoveNoteDialog()
    {
        var session = active;
        if (session?.Note == null || !await SaveAll()) return;
        var note = session.Note;
        var destination = await ChooseFolder("Move note to folder");
        if (destination.cancelled) return;
        await Task.Run(() => store.MoveNote(note.Id, destination.id));
        session.Note = await Task.Run(() => store.GetNote(note.Id)); await RefreshFolders(); await RefreshNotes();
    }
    private async Task DeleteFolderDialog(Folder item)
    {
        if (!await SaveEveryWindow()) return;
        var expected = await Task.Run(() => store.FolderDeletionNotes(item.Id));
        if (await Choice("Delete folder?", $"Move {expected.Count} notes in “{item.Name}” and its subfolders to Recently Deleted. Undo restores the notes unfiled and does not recreate folders.", ["Cancel", "Delete folder"]) != "Delete folder") return;
        var deleted = await App.CurrentNotes!.WithDeletionMutation(this, async () =>
        {
            var result = await Task.Run(() => store.DeleteFolderChecked(item.Id, expected));
            App.CurrentNotes.InvalidateDeletedNotes(this, result.Trash.Entries.Select(n => n.Id));
            return result;
        });
        RememberDeletion(deleted.Trash);
        if (folder != null && deleted.FolderIds.Contains(folder)) { folder = null; scope = "all"; }
        await RefreshFolders(); await RefreshNotes();
        status.Text = "Folder removed. Its notes are in Recently Deleted. Undo restores the notes unfiled.";
    }

    private async Task<(bool cancelled, string? id)> ChooseFolder(string title, string? exclude = null)
    {
        var all = await Task.Run(store.ListFolders);
        bool Allowed(Folder f)
        {
            var seen = new HashSet<string>(); string? cursor = f.Id;
            while (cursor != null)
            {
                if (cursor == exclude || !seen.Add(cursor)) return false;
                cursor = all.FirstOrDefault(x => x.Id == cursor)?.ParentId;
            }
            return true;
        }
        var available = all.Where(Allowed).ToArray();
        var picker = new ComboBox { ItemsSource = new[] { "Notes (unfiled)" }.Concat(available.Select(f => FolderPath(f.Id))), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var dialog = MakeDialog(title); var content = new StackPanel { Spacing = 16, Margin = new(24) }; content.Children.Add(Label(title, 22, true)); content.Children.Add(picker);
        var buttons = Row(); buttons.Children.Add(Button("Cancel", () => dialog.Close((true, (string?)null))));
        buttons.Children.Add(Button("Move here", () => dialog.Close((false, picker.SelectedIndex <= 0 ? null : available[picker.SelectedIndex - 1].Id)))); content.Children.Add(buttons); dialog.Content = content;
        return await dialog.ShowDialog<(bool cancelled, string? id)>(this);
    }
    private string FolderPath(string id)
    {
        var names = new List<string>(); var seen = new HashSet<string>(); string? cursor = id;
        while (cursor != null && seen.Add(cursor) && foldersById.TryGetValue(cursor, out var f)) { names.Insert(0, f.Name); cursor = f.ParentId; }
        return string.Join(" / ", names);
    }
    private async Task DeleteNote(Note note)
    {
        if (!await SaveEveryWindow()) return;
        var receipt = await App.CurrentNotes!.WithDeletionMutation(this, async () =>
        {
            var latest = await Task.Run(() => store.GetNote(note.Id)) ?? throw new IOException("This note is unavailable.");
            var result = await Task.Run(() => store.TrashChecked([new(latest.Id, latest.Revision)]));
            App.CurrentNotes.InvalidateDeletedNotes(this, [note.Id]);
            return result;
        });
        RememberDeletion(receipt); await RefreshNotes();
        status.Text = "Moved to Recently Deleted. Choose Undo deletion or press Ctrl Z in the note list.";
    }

    private async Task TrashPreview(Note note)
    {
        active = null;
        var panel = new StackPanel { Margin = new(24), Spacing = 18 };
        panel.Children.Add(Label("Recently Deleted", 28, true));
        panel.Children.Add(Label("Deleted notes can be restored for 30 days. Restoring a note does not recreate deleted folders."));
        panel.Children.Add(Label(note.Title, 22, true));
        var preview = MakeEditor(note.Body); preview.IsEnabled = false; panel.Children.Add(preview);
        var actions = Row();
        actions.Children.Add(Button("Restore note", () => Run(async () => { await Task.Run(() => store.RestoreChecked([new(note.Id, note.Revision)])); scope = "all"; await RefreshNotes(); await OpenNote(note.Id); }), "restore-note"));
        actions.Children.Add(Button("Delete permanently…", () => Run(async () =>
        {
            if (await Choice("Delete permanently?", "This note cannot be recovered after permanent deletion.", ["Cancel", "Delete permanently"]) != "Delete permanently") return;
            await Task.Run(() => store.PurgeChecked([new(note.Id, note.Revision)])); editorHost.Content = null; await RefreshNotes();
        }), "purge-note"));
        actions.Children.Add(Button("Empty Recently Deleted…", () => Run(async () =>
        {
            var deleted = await Task.Run(() => store.ListNotes(deleted: true, limit: 10000));
            if (deleted.Count == 10000 && (await Task.Run(() => store.ListNotes(deleted: true, limit: 1, offset: 10000))).Count > 0) throw new InvalidOperationException("Remove at most 10,000 deleted notes at a time.");
            var expected = deleted.Select(n => new NoteRevision(n.Id, n.Revision)).ToArray();
            if (await Choice("Empty Recently Deleted?", $"These {expected.Length} deleted notes will be permanently removed.", ["Cancel", "Empty Recently Deleted"]) != "Empty Recently Deleted") return;
            if (expected.Length > 0) await Task.Run(() => store.PurgeChecked(expected));
            editorHost.Content = null; await RefreshNotes();
        }), "empty-trash"));
        panel.Children.Add(actions); editorHost.Content = new ScrollViewer { Content = panel };
    }
    private Window MakeDialog(string title) => new() { Title = title, Width = 560, Height = 280, MinWidth = 420, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = palette.Editor, Foreground = palette.Text, FontFamily = FontFamily, RequestedThemeVariant = RequestedThemeVariant };
    private async Task<string?> Prompt(string title, string label, string value = "")
    {
        var window = MakeDialog(title); var field = new TextBox { Text = value, PlaceholderText = label };
        var panel = new StackPanel { Margin = new(24), Spacing = 14 }; panel.Children.Add(Label(title, 24, true)); panel.Children.Add(Label(label)); panel.Children.Add(field);
        var row = Row(); row.Children.Add(Button("Cancel", () => window.Close())); row.Children.Add(Button("Continue", () => window.Close(field.Text ?? ""))); panel.Children.Add(row); window.Content = panel;
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { window.Close(field.Text ?? ""); e.Handled = true; } };
        window.Opened += (_, _) => { field.Focus(); field.SelectAll(); };
        return await window.ShowDialog<string?>(this);
    }
    private async Task<string?> Choice(string title, string detail, string[] choices)
    {
        var window = MakeDialog(title); var panel = new StackPanel { Margin = new(24), Spacing = 18 };
        panel.Children.Add(Label(title, 23, true)); panel.Children.Add(Label(detail));
        var buttons = new WrapPanel(); foreach (var choice in choices) buttons.Children.Add(Button(choice, () => window.Close(choice))); panel.Children.Add(buttons); window.Content = panel;
        return await window.ShowDialog<string?>(this);
    }
}
