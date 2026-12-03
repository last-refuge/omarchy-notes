using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Input;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia;

public sealed partial class MainWindow
{
    private sealed record ListAnchor(string Id, double Top);
    private ListAnchor? CaptureListAnchor()
    {
        if (quick) return null;
        return notes.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(item => (Item: item, Point: item.TranslatePoint(default, notes)))
            .Where(v => v.Point is { } p && p.Y + v.Item.Bounds.Height > 0 && p.Y < notes.Bounds.Height)
            .OrderBy(v => v.Point!.Value.Y)
            .Select(v => v.Item.DataContext is NoteSummary n ? new ListAnchor(n.Id, v.Point!.Value.Y) : null).FirstOrDefault();
    }
    private void RestoreListAnchor(ListAnchor? anchor)
    {
        if (anchor == null || quick) return;
        var list = notes;
        void Restore()
        {
            if (list != notes || list.ItemsSource is not IEnumerable<NoteSummary> rows || rows.FirstOrDefault(n => n.Id == anchor.Id) is not { } note) return;
            list.ScrollIntoView(note); list.UpdateLayout();
            var item = list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(c => (c.DataContext as NoteSummary)?.Id == anchor.Id);
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (item?.TranslatePoint(default, list) is { } point && scroll != null)
                scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, scroll.Offset.Y + point.Y - anchor.Top));
        }
        Dispatcher.UIThread.Post(Restore, DispatcherPriority.Loaded);
    }
    private sealed record FolderNavigation(string Key, string? Parent, Button Button, Func<Task> Open, bool HasChildren = false);
    private readonly List<FolderNavigation> folderNavigation = [];
    private string? focusedFolderKey;
    private int folderVersion;
    private int scopeVersion;
    private bool restoreFolderFocus;
    private string? FocusedFolderId => focusedFolderKey?.StartsWith("folder:", StringComparison.Ordinal) == true && folders.IsKeyboardFocusWithin ? focusedFolderKey[7..] : null;
    private Button FolderButton(string text, string key, string? parent, Func<Task> open, string id, bool hasChildren = false)
    {
        var button = Button(text, () => Run(open), id);
        var entry = new FolderNavigation(key, parent, button, open, hasChildren);
        folderNavigation.Add(entry);
        button.GotFocus += (_, _) => focusedFolderKey = key;
        button.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            var index = folderNavigation.FindIndex(v => v.Key == key);
            if (index < 0) return;
            FolderNavigation? target = e.Key switch
            {
                Key.Up => folderNavigation[Math.Max(0, index - 1)],
                Key.Down => folderNavigation[Math.Min(folderNavigation.Count - 1, index + 1)],
                Key.Home => folderNavigation[0], Key.End => folderNavigation[^1], _ => null
            };
            if (target != null) { e.Handled = true; target.Button.Focus(); target.Button.BringIntoView(); return; }
            if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Run(open); return; }
            if (!key.StartsWith("folder:", StringComparison.Ordinal)) return;
            var folderId = key[7..]; var collapsed = preferences.CollapsedFolders.Contains(folderId);
            if (e.Key == Key.Right)
            {
                e.Handled = true;
                if (hasChildren && collapsed) { preferences.CollapsedFolders.Remove(folderId); SavePreferences(); Run(RefreshFolders); }
                else folderNavigation.FirstOrDefault(v => v.Parent == key)?.Button.Focus();
            }
            else if (e.Key == Key.Left)
            {
                e.Handled = true;
                if (hasChildren && !collapsed) { preferences.CollapsedFolders.Add(folderId); SavePreferences(); Run(RefreshFolders); }
                else folderNavigation.FirstOrDefault(v => v.Key == parent)?.Button.Focus();
            }
        };
        return button;
    }
}
