using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Layout;
using global::Avalonia.Media;
using global::Avalonia.Platform.Storage;
using global::Avalonia.VisualTree;
using System.Diagnostics;
using System.Text.Json.Nodes;
using OmarchyNotes.Avalonia.Platform;
using OmarchyNotes.Core;
using OmarchyNotes.Exchange;

namespace OmarchyNotes.Avalonia;

public sealed partial class MainWindow
{
    private async Task SettingsPage()
    {
        var window = MakeDialog("Settings — Omarchy Notes (Avalonia)"); window.Width = 880; window.Height = 740; window.SizeToContent = SizeToContent.Manual;
        var panel = new StackPanel { Margin = new(28), Spacing = 16 };
        panel.Children.Add(Label("Settings", 30, true));
        panel.Children.Add(Label("Appearance and writing", 22, true));
        if (appearanceOverride != null) panel.Children.Add(Label("Appearance is set by a launch option for this window. Your preference changes apply on the next normal launch.", 12));
        var appearance = new ComboBox { ItemsSource = new[] { "Omarchy theme", "Graphite", "Warm paper" }, SelectedIndex = preferences.Appearance switch { "reference" => 1, "light" => 2, _ => 0 } };
        var font = new ComboBox { ItemsSource = new[] { "Serif", "Sans", "Monospace" }, SelectedIndex = preferences.NoteFont switch { "sans" => 1, "mono" => 2, _ => 0 } };
        var size = new NumericUpDown { Minimum = 14, Maximum = 28, Value = preferences.NoteSize, Increment = 1 };
        var sideWidth = new NumericUpDown { Minimum = 220, Maximum = 300, Value = preferences.SidebarWidth, Increment = 4 };
        var listWidth = new NumericUpDown { Minimum = 300, Maximum = 440, Value = preferences.ListWidth, Increment = 4 };
        Add("Appearance", appearance); Add("Writing font", font); Add("Writing size", size); Add("Sidebar width", sideWidth); Add("Note list width", listWidth);
        panel.Children.Add(Button("Apply presentation", () =>
        {
            preferences.Appearance = new[] { "omarchy", "reference", "light" }[Math.Max(appearance.SelectedIndex, 0)];
            preferences.NoteFont = new[] { "serif", "sans", "mono" }[Math.Max(font.SelectedIndex, 0)];
            preferences.NoteSize = (int)(size.Value ?? 19); preferences.SidebarWidth = (int)(sideWidth.Value ?? 248); preferences.ListWidth = (int)(listWidth.Value ?? 352);
            foreach (var s in sessions.Values.Append(active).Where(s => s != null).Distinct())
            {
                s!.Editor.WritingFontSize = preferences.NoteSize;
                s.Editor.WritingFontFamily = new FontFamily(preferences.NoteFont switch { "sans" => "avares://omarchy-notes-avalonia/Assets/Fonts#Noto Sans", "mono" => "monospace", _ => "avares://omarchy-notes-avalonia/Assets/Fonts#Noto Serif" });
            }
            SavePreferences(); RefreshAppearance(); ApplyResponsive();
            window.Background = palette.Editor; window.Foreground = palette.Text; window.RequestedThemeVariant = RequestedThemeVariant;
            foreach (var label in window.GetVisualDescendants().OfType<TextBlock>()) label.Foreground = palette.Text;
            Run(RefreshFolders); Run(RefreshNotes);
        }, "apply-preferences"));
        panel.Children.Add(new Separator());
        panel.Children.Add(Label("Your notes and files", 22, true));
        panel.Children.Add(Label("Import, export & backups", 17, true));
        panel.Children.Add(Label("Imports make copies. Note exports capture the current draft. Exact backups include saved notes, attachments, Recently Deleted and revision history. Every backup or library export destination must be a new folder.", 13));
        var data = new WrapPanel();
        data.Children.Add(Button("Import files…", () => Run(() => ImportFiles(window, false)), "import-files"));
        data.Children.Add(Button("Import folder…", () => Run(() => ImportFiles(window, true)), "import-folder"));
        data.Children.Add(Button("Export Markdown…", () => Run(() => ExportSelected("md", window)), "export-markdown"));
        data.Children.Add(Button("Export HTML…", () => Run(() => ExportSelected("html", window)), "export-html"));
        data.Children.Add(Button("Export library…", () => Run(() => LibraryCopy(window, false)), "export-library"));
        data.Children.Add(Button("Back Up Library…", () => Run(() => LibraryCopy(window, true)), "backup-library"));
        data.Children.Add(Button("Inspect Backup…", () => Run(() => InspectBackup(window)), "inspect-backup"));
        data.Children.Add(Button("Restore Backup…", () => Run(() => RestoreBackup(window)), "restore-backup"));
        data.Children.Add(Button("Open Library…", () => Run(() => OpenLibrary(window)), "open-library"));
        data.Children.Add(Button("Enable quotations…", () => Run(() => EnableQuotations(window)), "upgrade-quotations"));
        data.Children.Add(Button("Export draft…", () => Run(ExportDraft), "export-recovery"));
        panel.Children.Add(data);
        var path = Label("Library: " + store.Root + "\nConfiguration: " + Profiles.ConfigDirectory, 12); path.TextWrapping = TextWrapping.Wrap; panel.Children.Add(path);
        panel.Children.Add(Button("Done", window.Close));
        window.Content = new ScrollViewer { Content = panel }; await window.ShowDialog(this);
        void Add(string text, Control control) { var row = new Grid { ColumnDefinitions = new("220,*") }; row.Children.Add(Label(text)); Grid.SetColumn(control, 1); row.Children.Add(control); panel.Children.Add(row); }
    }
    private async Task<bool> EnableQuotations(Window owner)
    {
        if (store.Schema >= 3) { status.Text = "Quotations are already enabled."; return true; }
        if (!await SaveAll()) return false;
        var result = await Choice("Enable quotations?", "This upgrades the copied library to schema 3. First choose a new backup folder. The verified backup remains compatible with the previous schema and excludes any later edits.", ["Cancel", "Choose backup and upgrade"]);
        if (result != "Choose backup and upgrade") return false;
        var destination = await NewDirectory(owner, "Back up before enabling quotations"); if (destination == null) return false;
        await WithProgress(owner, "Enabling quotations", () => store.UpgradeForQuotes(destination));
        foreach (var session in sessions.Values.Append(active).Where(s => s != null).Distinct()) session!.Editor.QuotesEnabled = true;
        status.Text = "Quotations enabled. Pre-upgrade backup: " + destination; return true;
    }
    private async Task InsertAsset(bool image)
    {
        if (active == null) return;
        var paths = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = image ? "Insert images" : "Attach files", AllowMultiple = true });
        foreach (var path in paths)
        {
            var local = path.TryGetLocalPath() ?? throw new IOException("Choose a local file.");
            // Commit an empty Quick Note only when the user has actually chosen content.
            if (active.Note == null) { active.Dirty = true; if (!await SaveAll()) return; }
            var note = active.Note!;
            var span = await Task.Run(() => store.ImportAsset(note.Id, local, image));
            active.Editor.InsertSpan(span);
        }
    }
    private async Task LinkDialog()
    {
        if (active == null) return;
        var href = await Prompt("Insert link", "Use https://, http://, mailto: or note://NOTE-ID", active.Editor.SelectedLink ?? "https://");
        if (href == null) return;
        ValidateLink(href); active.Editor.InsertLink(href); active.Editor.FocusWriting();
    }
    private async Task TableTools()
    {
        if (active == null) return;
        if (active.Editor.TableContext == null)
        {
            var window = MakeDialog("Insert table"); var panel = new StackPanel { Margin = new(24), Spacing = 14 };
            var rows = new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 3 }; var columns = new NumericUpDown { Minimum = 1, Maximum = 64, Value = 3 };
            panel.Children.Add(Label("Insert table", 24, true)); panel.Children.Add(Label("Rows")); panel.Children.Add(rows); panel.Children.Add(Label("Columns")); panel.Children.Add(columns);
            var buttons = Row(); buttons.Children.Add(Button("Cancel", window.Close)); buttons.Children.Add(Button("Insert", () => window.Close(true))); panel.Children.Add(buttons); window.Content = panel;
            if (await window.ShowDialog<bool>(this)) active.Editor.InsertTable((int)(rows.Value ?? 3), (int)(columns.Value ?? 3));
            return;
        }
        var chosen = await Choice("Table options", $"Row {active.Editor.TableContext.Row + 1}, column {active.Editor.TableContext.Column + 1}", ["Cancel", "Row below", "Column right", "Row above", "Column left", "Delete row", "Delete column", "Split merged cell", "Remove table"]);
        var action = chosen switch { "Row below" => "row-after", "Column right" => "column-after", "Row above" => "row-before", "Column left" => "column-before", "Delete row" => "row-delete", "Delete column" => "column-delete", "Split merged cell" => "split-cell", "Remove table" => "remove", _ => null };
        if (action != null) active.Editor.TableAction(action);
    }
    private async Task NoteLinkDialog()
    {
        if (active == null) return;
        var window = MakeDialog("Link to a note"); window.Height = 520; window.SizeToContent = SizeToContent.Manual;
        var panel = new DockPanel { Margin = new(22) }; var field = new TextBox { PlaceholderText = "Search notes", Margin = new(0, 0, 0, 14) }; DockPanel.SetDock(field, Dock.Top); panel.Children.Add(field);
        var list = new ListBox(); list.ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<Note>((n, _) => Label(n?.Title ?? "Untitled note"));
        var actions = Row(); actions.Children.Add(Button("Cancel", window.Close)); actions.Children.Add(Button("Insert link", () => window.Close(list.SelectedItem as Note))); DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions); panel.Children.Add(list); window.Content = panel;
        var version = 0;
        async Task Search()
        {
            var token = ++version; var query = field.Text ?? "";
            var results = await Task.Run(() => store.ListNotes(query));
            if (token == version) { list.ItemsSource = results.Where(n => n.Id != active.Note?.Id).ToArray(); list.SelectedIndex = 0; }
        }
        field.TextChanged += async (_, _) => await Search();
        window.Opened += async (_, _) => { field.Focus(); await Search(); };
        list.DoubleTapped += (_, _) => window.Close(list.SelectedItem as Note);
        var chosen = await window.ShowDialog<Note?>(this); if (chosen != null) active.Editor.InsertLink("note://" + chosen.Id, chosen.Title);
    }
    private async Task SaveSelectedMedia()
    {
        if (active == null) return;
        var media = RichDocument.Leaves(active.Editor.Document).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>()).Where(s => s.ContainsKey("image") || s.ContainsKey("attachment")).ToArray();
        if (media.Length == 0) { status.Text = "This note has no image or attached file."; return; }
        var picker = new ComboBox { ItemsSource = media.Select(s => s.ContainsKey("image") ? "Image " + s["image"]!.GetValue<string>()[..12] : store.AttachmentInfo(s["attachment"]!.GetValue<string>())["name"]!.GetValue<string>()).ToArray(), SelectedIndex = 0 };
        var window = MakeDialog("Save a copy of a file"); var panel = new StackPanel { Margin = new(24), Spacing = 14 }; panel.Children.Add(Label("Save a copy", 24, true)); panel.Children.Add(picker); panel.Children.Add(Button("Choose destination", () => window.Close(true))); window.Content = panel;
        if (!await window.ShowDialog<bool>(this)) return;
        var span = media[Math.Max(picker.SelectedIndex, 0)]; var hash = span["image"]?.GetValue<string>(); var id = span["attachment"]?.GetValue<string>();
        var source = await Task.Run(() => hash != null ? store.AssetPath(hash) : store.AttachmentPath(id!));
        var name = hash != null ? "Image.png" : (await Task.Run(() => store.AttachmentInfo(id!)))["name"]!.GetValue<string>();
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save a copy", SuggestedFileName = name });
        if (target?.TryGetLocalPath() is not { } path) return;
        await Task.Run(() => { using var input = File.OpenRead(source); using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); input.CopyTo(output); output.Flush(true); });
        status.Text = "Saved a copy: " + path;
    }
    private async Task FindDialog()
    {
        if (active == null) return;
        var find = await Prompt("Find in note", "Text to find"); if (find != null) active.Editor.Find(find);
    }
    private async Task EditorTools()
    {
        if (active == null) return;
        var choice = await Choice("Writing tools", "Format the selection or current block.", ["Cancel", "Strikethrough", "Highlight", "Monospace", "Quotation", "Checklist", "Related notes", "Delete note"]);
        if (choice == "Strikethrough") active.Editor.ToggleMark("strikethrough");
        if (choice == "Highlight") active.Editor.ToggleMark("highlight");
        if (choice == "Monospace") active.Editor.ToggleMark("code");
        if (choice == "Quotation") active.Editor.SetBlockKind("quote");
        if (choice == "Checklist") active.Editor.SetBlockKind("check");
        if (choice == "Related notes") await RelatedNotes();
        if (choice == "Delete note" && active.Note != null) await DeleteNote(active.Note);
    }
    private async Task RelatedNotes()
    {
        if (active == null) return;
        var ids = RichDocument.Leaves(active.Editor.Document).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>()).Select(s => s["href"]?.GetValue<string>()).Where(h => h?.StartsWith("note://", StringComparison.Ordinal) == true).Select(h => h![7..]).Distinct().ToArray();
        if (ids.Length == 0) { await Choice("Related notes", "This note has no explicit links to other notes.", ["Back"]); return; }
        var window = MakeDialog("Related notes"); var panel = new StackPanel { Margin = new(24), Spacing = 8 }; panel.Children.Add(Label("Related notes", 25, true));
        foreach (var id in ids)
        {
            var note = await Task.Run(() => store.GetNote(id));
            panel.Children.Add(Button(note?.Title ?? "Unavailable note", () => { window.Close(); Run(() => OpenNote(id)); }));
        }
        window.Content = panel; await window.ShowDialog(this);
    }
    public static Uri ValidateLink(string href)
    {
        if (href.Length > 8192 || href.Any(char.IsControl)) throw new InvalidDataException("This link is too long or contains control characters.");
        if (!Uri.TryCreate(href.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto" or "note")) throw new InvalidDataException("Use https://, http://, mailto: or a note link.");
        if (uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.Host)) throw new InvalidDataException("Enter a complete web address.");
        if (uri.Scheme == "note" && (!href.StartsWith("note://", StringComparison.Ordinal) || href[7..].Length == 0 || href[7..].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))) throw new InvalidDataException("Choose a note in this library.");
        return uri;
    }
    private Task ActivateLink(string href)
    {
        var uri = ValidateLink(href);
        if (uri.Scheme == "note") return OpenNote(href[7..]);
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); return Task.CompletedTask;
    }
    private Task OpenExternalFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The attached file is unavailable.", path);
        Process.Start(new ProcessStartInfo(Path.GetFullPath(path)) { UseShellExecute = true }); return Task.CompletedTask;
    }
    private async Task ExportSelected(string format, Window? owner = null)
    {
        if (active == null) return;
        owner ??= this;
        var snapshot = RichDocument.Clone(active.Editor.Document);
        var paper = "a4";
        if (format == "pdf")
        {
            var choice = await Choice("Export PDF", "Export the current draft with embedded Unicode fonts. Choose the paper size.", ["Cancel", "A4", "US Letter"]);
            if (choice == null || choice == "Cancel") return;
            paper = choice == "US Letter" ? "letter" : "a4";
        }
        var target = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export note", SuggestedFileName = SafeFilename(RichDocument.Title(snapshot)) + "." + format, DefaultExtension = format, FileTypeChoices = [new FilePickerFileType(format.ToUpperInvariant()) { Patterns = ["*." + format] }] });
        var path = target?.TryGetLocalPath(); if (path == null) return;
        var note = active.Note is { } existing ? existing with { Body = snapshot } : new Note(Guid.NewGuid().ToString(), null, snapshot, 0, 0, 0, false);
        await WithProgress(owner, "Exporting note", () => DocumentExchange.ExportNote(store, note, path, format, paper)); status.Text = "Exported note: " + path;
        if (format == "pdf" && await Choice("PDF exported", path, ["Done", "Open PDF"]) == "Open PDF") await OpenExternalFile(path);
    }
    private async Task ExportDraft()
    {
        if (active == null) return;
        var snapshot = RichDocument.Clone(active.Editor.Document);
        var path = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export recovery draft", SuggestedFileName = "Recovery-" + SafeFilename(RichDocument.Title(snapshot)) + ".json" });
        if (path?.TryGetLocalPath() is not { } local) return;
        await Task.Run(() => { using var file = new FileStream(local, FileMode.CreateNew, FileAccess.Write, FileShare.None); using var writer = new StreamWriter(file, leaveOpen: true); writer.Write(snapshot.ToJsonString()); writer.Flush(); file.Flush(true); });
        status.Text = "Recovery draft exported. The save error is still visible until storage succeeds.";
    }
    private async Task ImportFiles(Window owner, bool directory)
    {
        if (!await SaveAll()) return;
        IEnumerable<string> paths;
        if (directory)
        {
            var chosen = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose import folder", AllowMultiple = false });
            if (chosen.FirstOrDefault()?.TryGetLocalPath() is not { } local) return;
            paths = [local];
        }
        else
        {
            var chosen = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Markdown or plain text", AllowMultiple = true, FileTypeFilter = [new FilePickerFileType("Notes") { Patterns = ["*.md", "*.markdown", "*.txt"] }] });
            paths = chosen.Select(p => p.TryGetLocalPath() ?? throw new IOException("Choose local files.")).ToArray();
        }
        var preview = await WithProgress(owner, "Preparing import", () => DocumentExchange.PreviewImport(paths));
        if (preview.Count == 0) { status.Text = "No supported documents were found."; return; }
        var review = MakeDialog("Review import"); review.Width = 760; review.Height = 580; review.SizeToContent = SizeToContent.Manual;
        var panel = new StackPanel { Margin = new(24), Spacing = 14 };
        panel.Children.Add(Label("Review import", 26, true)); panel.Children.Add(Label($"{preview.Count} documents will be copied into this library. Review conversion warnings before continuing."));
        foreach (var item in preview) { panel.Children.Add(Label(item.Title, 17, true)); foreach (var warning in item.Warnings) panel.Children.Add(Label("• " + warning, 12)); }
        var buttons = Row(); buttons.Children.Add(Button("Cancel", review.Close)); buttons.Children.Add(Button("Import reviewed copies", () => review.Close(true), "accept-import")); panel.Children.Add(buttons); review.Content = new ScrollViewer { Content = panel };
        if (!await review.ShowDialog<bool>(owner)) return;
        if (preview.Any(p => p.Body["schema"]?.GetValue<int>() == 2) && store.Schema < 3 && !await EnableQuotations(owner)) return;
        var imported = await WithProgress(owner, "Importing reviewed copies", () => DocumentExchange.Import(store, preview));
        await RefreshFolders(); scope = "all"; folder = null; await RefreshNotes(); if (imported.FirstOrDefault() is { } first) await OpenNote(first.Id);
        status.Text = $"Imported {imported.Count} copies. Source files were preserved.";
    }
    private async Task<string?> NewDirectory(Window owner, string operation)
    {
        var chosen = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose parent folder for " + operation, AllowMultiple = false });
        if (chosen.FirstOrDefault()?.TryGetLocalPath() is not { } parent) return null;
        var name = await Prompt(operation, "New folder name", "Notes-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss"));
        if (name == null) return null;
        if (Path.GetFileName(name) != name || string.IsNullOrWhiteSpace(name) || name is "." or "..") throw new InvalidDataException("Choose one new folder name.");
        return Path.Combine(parent, name);
    }
    private async Task LibraryCopy(Window owner, bool backup)
    {
        if (!await SaveEveryWindow()) return;
        var path = await NewDirectory(owner, backup ? "Back up library" : "Export library"); if (path == null) return;
        if (backup) await WithProgress(owner, "Backing up library", () => store.Backup(path)); else await WithProgress(owner, "Exporting library", () => DocumentExchange.ExportLibrary(store, path));
        status.Text = "Completed copy: " + path;
    }
    private async Task InspectBackup(Window owner)
    {
        var selected = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Inspect a completed backup" });
        if (selected.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        var receipt = await WithProgress(owner, "Inspecting backup", () => LibraryStore.InspectBackup(path));
        await Choice("Backup verified", receipt?.ToString() ?? path, ["Done"]);
    }
    private async Task RestoreBackup(Window owner)
    {
        var selected = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose completed backup" });
        if (selected.FirstOrDefault()?.TryGetLocalPath() is not { } source) return;
        await WithProgress(owner, "Inspecting backup", () => LibraryStore.InspectBackup(source));
        var destination = await NewDirectory(owner, "Restore into a new library"); if (destination == null) return;
        destination = Profiles.SafeLibrary(destination);
        var final = destination; await WithProgress(owner, "Restoring a new library", () => LibraryStore.RestoreBackup(source, final));
        status.Text = "Restored into a separate library: " + destination;
    }
    private async Task OpenLibrary(Window owner)
    {
        var selected = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open a separate library" });
        if (selected.FirstOrDefault()?.TryGetLocalPath() is not { } raw) return;
        var path = Profiles.SafeLibrary(raw);
        var executable = Environment.ProcessPath ?? throw new IOException("Could not locate app executable.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable) == "dotnet") info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--data-dir"); info.ArgumentList.Add(path); Process.Start(info);
    }
    private static string SafeFilename(string title)
    {
        var value = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c));
        return string.IsNullOrWhiteSpace(value) ? "Untitled note" : value[..Math.Min(value.Length, 100)];
    }
}
