using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Primitives;
using global::Avalonia.Controls.Templates;
using global::Avalonia.Data;
using global::Avalonia.Styling;
using global::Avalonia.Input;
using global::Avalonia.Interactivity;
using global::Avalonia.Layout;
using global::Avalonia.Media;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using System.Text.Json.Nodes;
using OmarchyNotes.Core;
using OmarchyNotes.Avalonia.Editor;
using OmarchyNotes.Avalonia.Platform;

namespace OmarchyNotes.Avalonia;

public sealed partial class MainWindow : Window
{
    private readonly LibraryStore store;
    private readonly Preferences preferences;
    private readonly bool quick;
    private readonly string? appearanceOverride;
    private Palette palette;
    private readonly Dictionary<string, Session> sessions = [];
    private readonly Dictionary<string, JsonObject> dormantViews = [];
    private long editorClock;
    public int RetainedEditorCount => sessions.Count;
    public string? ActiveNoteId => active?.Note?.Id;
    public bool HasComposition => sessions.Values.Append(active).Any(s => s?.Editor.IsComposing == true);
    public void ReportStatus(string message) => status.Text = message;
    private Session? active;
    private TextBox search = null!;
    private ListBox notes = null!;
    private StackPanel folders = null!;
    private ContentControl editorHost = new();
    private TextBlock status = null!, listTitle = null!, count = null!;
    private Border sidebar = null!, listPane = null!;
    private Grid workspace = null!;
    private string scope = "all";
    private string? folder;
    private bool refreshing, allowClose;
    private readonly SemaphoreSlim queryGate = new(1, 1);
    private Button? moreResults;
    private readonly SemaphoreSlim saveGate = new(1, 1);
    private readonly TaskCompletionSource<bool> initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Ready => initialized.Task;
    private int queryVersion, navigationVersion, pageSize = 200;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private sealed class Session(Note? note, RichNoteEditor editor)
    {
        public Note? Note = note;
        public string? DraftFolderId = note?.FolderId;
        public RichNoteEditor Editor = editor;
        public long Generation, LastOpened;
        public bool Dirty, Saving;
        public string? Error;
    }
    public MainWindow(LibraryStore store, Preferences preferences, bool quick = false, string? appearanceOverride = null)
    {
        this.store = store; this.preferences = preferences; this.quick = quick; this.appearanceOverride = appearanceOverride;
        palette = Palette.Load(appearanceOverride ?? preferences.Appearance);
        Title = quick ? "Quick Note — Omarchy Notes (Avalonia)" : "Omarchy Notes (Avalonia)";
        Width = quick ? 680 : 1440; Height = quick ? 660 : 960; MinWidth = 420; MinHeight = 420;
        WindowDecorations = global::Avalonia.Controls.WindowDecorations.None;
        AutomationProperties.SetAutomationId(this, quick ? "quick-note-window" : "notes-window");
        FontFamily = new FontFamily("avares://omarchy-notes-avalonia/Assets/Fonts#Noto Sans");
        FontSize = 14;
        RenderShell();
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Run(async () => { if (await SaveAll()) await RefreshNotes(); }); };
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); Run(RefreshNotes); };
        KeyDown += OnWindowKey;
        Closing += OnClosing;
        Closed += (_, _) => { saveTimer.Stop(); searchTimer.Stop(); foreach (var session in sessions.Values.Append(active).Where(s => s != null).Distinct()) session!.Editor.ReleaseResources(); };
        SizeChanged += (_, _) => ApplyResponsive();
        Opened += async (_, _) =>
        {
            try
            {
                if (quick) SetActive(new(null, MakeEditor(RichDocument.Create())));
                else { await RefreshFolders(); await RefreshNotesCore(); }
                initialized.TrySetResult(true);
            }
            catch (Exception error) { status.Text = error.Message; initialized.TrySetException(error); }
        };
    }
    private void RenderShell()
    {
        editorHost.Content = null;
        Background = palette.Editor; Foreground = palette.Text;
        RequestedThemeVariant = palette.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        var root = new Grid { RowDefinitions = new("54,*,36") };
        var title = new Grid { ColumnDefinitions = new(quick ? "*,Auto" : "248,*,Auto"), Background = palette.Navigation };
        var heading = Label(quick ? "▤  Quick Note" : "▤  Notes", quick ? 25 : 22, true);
        heading.Margin = new(22, 10); heading.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        title.Children.Add(heading);
        var windowButtons = Row();
        if (quick) windowButtons.Children.Add(Button("Open in Notes", () => Run(OpenInMain), "open-in-notes"));
        windowButtons.Children.Add(Button("−", () => WindowState = WindowState.Minimized, "minimize"));
        if (!quick) windowButtons.Children.Add(Button("□", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, "maximize"));
        windowButtons.Children.Add(Button("×", Close, "close"));
        Grid.SetColumn(windowButtons, quick ? 1 : 2); title.Children.Add(windowButtons);
        if (!quick)
        {
            search = new TextBox { PlaceholderText = "Search notes                   Ctrl K", Name = "SearchNotes", MaxWidth = 560, Height = 36, Margin = new(12, 8), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(search, "search-notes"); AutomationProperties.SetName(search, "Search notes");
            search.TextChanged += (_, _) => { if (refreshing) return; ++queryVersion; pageSize = 200; searchTimer.Stop(); searchTimer.Start(); };
            Grid.SetColumn(search, 1); title.Children.Add(search);
        }
        root.Children.Add(title);
        status = Label("Saved on this device", 12); status.Foreground = palette.Muted; status.Margin = new(22, 8);
        var footer = new DockPanel();
        undoDeletion = Button("Undo deletion", () => Run(UndoLastDeletion), "undo-deletion");
        undoDeletion.IsVisible = HasDeletionUndo; undoDeletion.Margin = new(6, 0, 16, 0);
        DockPanel.SetDock(undoDeletion, Dock.Right); footer.Children.Add(undoDeletion); footer.Children.Add(status);
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        workspace = new Grid { ColumnDefinitions = new(quick ? "*" : $"{preferences.SidebarWidth},5,{preferences.ListWidth},5,*") };
        Grid.SetRow(workspace, 1); root.Children.Add(workspace);
        editorHost = new ContentControl();
        var writing = new DockPanel();
        var bar = new WrapPanel { Margin = new(15, 8), Orientation = Orientation.Horizontal };
        var format = new ComboBox { Width = 115, ItemsSource = new[] { "Body", "Title", "Heading", "Subheading", "Bullet list", "Numbered list", "Checklist", "Quotation" }, PlaceholderText = "Format", Margin = new(2) };
        var kinds = new[] { "paragraph", "h1", "h2", "h3", "bullet", "ordered", "check", "quote" };
        format.SelectionChanged += (_, _) => { if (format.SelectedIndex >= 0 && active != null) { active.Editor.SetBlockKind(kinds[format.SelectedIndex]); active.Editor.FocusWriting(); format.SelectedIndex = -1; } };
        bar.Children.Add(format);
        foreach (var (label, mark) in new[] { ("B", "bold"), ("I", "italic"), ("U", "underline") }) bar.Children.Add(Button(label, () => active?.Editor.ToggleMark(mark), "format-" + mark));
        bar.Children.Add(Button("Undo", () => active?.Editor.Undo(), "undo"));
        bar.Children.Add(Button("Redo", () => active?.Editor.Redo(), "redo"));
        bar.Children.Add(Button("Table", () => Run(TableTools), "table"));
        bar.Children.Add(Button("Image", () => Run(() => InsertAsset(true)), "insert-image"));
        bar.Children.Add(Button("Attach", () => Run(() => InsertAsset(false)), "attach-file"));
        bar.Children.Add(Button("Link", () => Run(LinkDialog), "insert-link"));
        bar.Children.Add(Button("Find", () => Run(FindDialog), "find-note"));
        bar.Children.Add(Button("⋯", () => Run(EditorTools), "format-tools"));
        if (!quick)
        {
            var noteBar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new(14, 8) };
            backFromLink = Button("← Back", () => Run(BackFromLinkedNote), "back-from-link"); backFromLink.IsVisible = linkedViews.Count > 0; noteBar.Children.Add(backFromLink);
            noteBar.Children.Add(Button("PDF", () => Run(() => ExportSelected("pdf")), "export-pdf"));
            noteBar.Children.Add(Button("Move", () => Run(MoveNoteDialog), "move-note"));
            noteBar.Children.Add(Button("Pin", () => Run(TogglePin), "pin-note"));
            noteBar.Children.Add(Button("Focus", () => { preferences.FocusMode = !preferences.FocusMode; ApplyResponsive(); SavePreferences(); }, "focus-mode"));
            noteBar.Children.Add(Button("Duplicate", () => Run(Duplicate), "duplicate-note"));
            DockPanel.SetDock(noteBar, Dock.Top); writing.Children.Add(noteBar);
        }
        DockPanel.SetDock(bar, Dock.Top); writing.Children.Add(bar);
        writing.Children.Add(editorHost);
        Grid.SetColumn(writing, quick ? 0 : 4); workspace.Children.Add(writing);
        if (!quick)
        {
            folders = new StackPanel { Spacing = 4, Margin = new(14, 18) };
            var sideDock = new DockPanel { Background = palette.Navigation };
            var setting = Button("☼  Settings", () => Run(SettingsPage), "settings"); setting.Margin = new(14, 12); DockPanel.SetDock(setting, Dock.Bottom); sideDock.Children.Add(setting);
            sideDock.Children.Add(new ScrollViewer { Content = folders, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            sidebar = new Border { Background = palette.Navigation, Child = sideDock };
            workspace.Children.Add(sidebar);
            var divider = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = palette.Border };
            Grid.SetColumn(divider, 1); workspace.Children.Add(divider);
            divider.AddHandler(PointerReleasedEvent, (_, _) => { preferences.SidebarWidth = (int)Math.Clamp(workspace.ColumnDefinitions[0].ActualWidth, 220, 300); SavePreferences(); }, RoutingStrategies.Tunnel, handledEventsToo: true);
            var listDock = new DockPanel { Background = palette.List };
            var listHead = new StackPanel { Margin = new(22, 22), Spacing = 8 };
            listTitle = Label("All notes", 25, true); count = Label("0 notes", 12); count.Foreground = palette.Muted;
            listHead.Children.Add(listTitle); listHead.Children.Add(count);
            var actions = Row();
            actions.Children.Add(Button("+ New", () => Run(NewNote), "new-note"));
            var sortButton = Button("Sort: " + preferences.Sort, () => { }, "sort-notes");
            sortButton.Click += (_, _) => { preferences.Sort = preferences.Sort switch { "edited" => "created", "created" => "title", _ => "edited" }; sortButton.Content = "Sort: " + preferences.Sort; AutomationProperties.SetName(sortButton, (string)sortButton.Content); ++queryVersion; SavePreferences(); Run(RefreshNotes); };
            actions.Children.Add(sortButton);
            listHead.Children.Add(actions);
            DockPanel.SetDock(listHead, Dock.Top); listDock.Children.Add(listHead);
            var more = Button("Show more", () => { pageSize = checked(pageSize + 200); Run(RefreshNotes); }, "more-results"); moreResults = more;
            DockPanel.SetDock(more, Dock.Bottom); listDock.Children.Add(more);
            notes = new ListBox { Background = palette.List, BorderThickness = new(0), Margin = new(10, 0) };
            notes.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(AutomationProperties.NameProperty, new Binding("Title")) } });
            notes.ItemTemplate = new FuncDataTemplate<NoteSummary>((note, _) =>
            {
                if (note == null) return new TextBlock();
                var item = new StackPanel { Margin = new(12, 14), Spacing = 9 };
                item.Children.Add(Label((note.Pinned ? "★  " : "") + (string.IsNullOrWhiteSpace(note.Title) ? "Untitled note" : note.Title), 18, true));
                var snippet = Label(note.Snippet, 12); snippet.Foreground = palette.Muted; snippet.TextTrimming = TextTrimming.CharacterEllipsis; item.Children.Add(snippet);
                return item;
            });
            notes.SelectionChanged += (_, _) => { if (!refreshing && notes.SelectedItem is NoteSummary n) Run(() => OpenNote(n.Id)); };
            notes.KeyDown += async (_, e) => { if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control) && HasDeletionUndo) { e.Handled = true; Run(UndoLastDeletion); return; } if (e.Key == Key.Delete && notes.SelectedItem is NoteSummary n) { e.Handled = true; var selected = await Task.Run(() => store.GetNote(n.Id)); if (selected != null) await DeleteNote(selected); } };
            listDock.Children.Add(notes); listPane = new Border { Background = palette.List, Child = listDock }; Grid.SetColumn(listPane, 2); workspace.Children.Add(listPane);
            var divider2 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = palette.Border }; Grid.SetColumn(divider2, 3); workspace.Children.Add(divider2);
            divider2.AddHandler(PointerReleasedEvent, (_, _) => { preferences.ListWidth = (int)Math.Clamp(workspace.ColumnDefinitions[2].ActualWidth, 300, 440); SavePreferences(); }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        Content = root;
        if (active != null) editorHost.Content = active.Editor;
        ApplyResponsive();
    }
    public bool FollowsOmarchy => (appearanceOverride ?? preferences.Appearance) == "omarchy";
    public void RefreshAppearance(Palette? next = null)
    {
        next ??= Palette.Load(appearanceOverride ?? preferences.Appearance); if (next == palette) return;
        var query = quick ? "" : search.Text;
        var focused = FocusManager?.GetFocusedElement() as Control;
        var focusId = focused == null ? null : AutomationProperties.GetAutomationId(focused);
        restoreFolderFocus = !quick && folders.IsKeyboardFocusWithin;
        var writingFocused = active?.Editor.IsKeyboardFocusWithin == true;
        var rows = quick ? null : notes.ItemsSource;
        var selectedId = quick ? null : (notes.SelectedItem as NoteSummary)?.Id;
        var anchor = quick ? null : CaptureListAnchor();
        palette = next;
        foreach (var session in sessions.Values.Append(active).Where(s => s != null).Distinct())
        {
            session!.Editor.Foreground = palette.Text; session.Editor.Background = palette.Editor;
            session.Editor.WritingFontSize = preferences.NoteSize;
        }
        RenderShell();
        if (!quick)
        {
            refreshing = true; notes.ItemsSource = rows; notes.SelectedItem = (rows as IEnumerable<NoteSummary>)?.FirstOrDefault(n => n.Id == selectedId); search.Text = query; refreshing = false;
            RestoreListAnchor(anchor); Run(RefreshFolders); Run(RefreshNotes);
        }
        if (writingFocused) active?.Editor.FocusWriting();
        else if (focusId != null) this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == focusId)?.Focus();
    }
    internal void ApplyPresentation()
    {
        foreach (var session in sessions.Values.Append(active).OfType<Session>().Distinct())
        {
            session.Editor.WritingFontSize = preferences.NoteSize;
            session.Editor.WritingFontFamily = new FontFamily(preferences.NoteFont switch { "sans" => "avares://omarchy-notes-avalonia/Assets/Fonts#Noto Sans", "mono" => "monospace", _ => "avares://omarchy-notes-avalonia/Assets/Fonts#Noto Serif" });
        }
        RefreshAppearance(); ApplyResponsive();
    }
    private void ApplyResponsive()
    {
        if (quick) return;
        var hidden = preferences.FocusMode || Bounds.Width < 880;
        sidebar.IsVisible = !hidden;
        workspace.ColumnDefinitions[0].Width = hidden ? new(0) : new(preferences.SidebarWidth);
        workspace.ColumnDefinitions[1].Width = hidden ? new(0) : new(5);
        var hideList = preferences.FocusMode || Bounds.Width < 640;
        listPane.IsVisible = !hideList;
        workspace.ColumnDefinitions[2].Width = hideList ? new(0) : new(preferences.ListWidth);
        workspace.ColumnDefinitions[3].Width = hideList ? new(0) : new(5);
    }
    private RichNoteEditor MakeEditor(JsonObject document)
    {
        var editor = new RichNoteEditor { Document = RichDocument.Clone(document), WritingFontSize = preferences.NoteSize, Foreground = palette.Text, Background = palette.Editor, Margin = new(24, 18), AssetPath = store.AssetPath, AttachmentPath = store.AttachmentPath, QuotesEnabled = store.Schema >= 3 };
        editor.WritingFontFamily = new FontFamily(preferences.NoteFont switch { "sans" => "avares://omarchy-notes-avalonia/Assets/Fonts#Noto Sans", "mono" => "monospace", _ => "avares://omarchy-notes-avalonia/Assets/Fonts#Noto Serif" });
        editor.Tag = this;
        MainWindow Owner() => editor.Tag as MainWindow ?? this;
        editor.DocumentChanged += (_, _) =>
        {
            var owner = Owner();
            var session = owner.sessions.Values.FirstOrDefault(s => s.Editor == editor) ?? (owner.active?.Editor == editor ? owner.active : null);
            if (session == null) return;
            session.Generation++; session.Dirty = true; session.Error = null;
            owner.status.Text = "Unsaved changes"; owner.saveTimer.Stop(); owner.saveTimer.Start();
        };
        editor.LibraryIdentity = store.Root;
        editor.ImportHtml = html => { var import = OmarchyNotes.Exchange.DocumentExchange.FromHtmlReviewed(html); if (import.Warnings.Count > 0) Owner().status.Text = string.Join("; ", import.Warnings); return import.Body; };
        editor.ExportHtml = doc => OmarchyNotes.Exchange.DocumentExchange.ToHtml(doc);
        editor.PrepareCopiedFragment = doc => Task.Run(() => ClipboardTransfer.Encode(store, doc));
        editor.PreparePastedFragment = async (doc, source) =>
        {
            var owner = Owner();
            if (doc["schema"]?.GetValue<int>() == 2 && store.Schema < 3 && !await owner.EnableQuotations(owner)) throw new InvalidOperationException("Enable quotations before pasting this fragment.");
            var session = owner.sessions.Values.FirstOrDefault(s => s.Editor == editor) ?? owner.active;
            if (session?.Editor != editor) throw new InvalidOperationException("Choose this note before pasting.");
            var imported = await Task.Run(() => ClipboardTransfer.Import(store, doc, session.Note?.Id));
            if (imported.CreatedNote != null) { session.Note = imported.CreatedNote; owner.sessions[imported.CreatedNote.Id] = session; }
            return imported.Document;
        };
        editor.QuoteUpgradeRequested += () => Owner().Run(async () => { var owner = Owner(); var intent = owner.CaptureEditorIntent(); if (intent.Session.Editor != editor) return; if (await owner.EnableQuotations(owner)) { owner.ValidateEditorIntent(intent); editor.SetBlockKind("quote"); } });
        editor.TableToolsRequested += () => Owner().Run(Owner().TableTools);
        editor.LinkAddressRequested += () => Owner().Run(Owner().LinkDialog);
        editor.LinkRequested += () => Owner().Run(Owner().NoteLinkDialog);
        editor.FormatToolsRequested += () => Owner().Run(Owner().EditorTools);
        editor.SelectionToolsRequested += () => Owner().Run(Owner().EditorTools);
        editor.RelatedNotesRequested += () => Owner().Run(Owner().RelatedNotes);
        editor.FindRequested += () => Owner().Run(Owner().FindDialog);
        editor.AssetRequested += image => Owner().Run(() => Owner().InsertAsset(image));
        editor.SaveMediaRequested += () => Owner().Run(Owner().SaveSelectedMedia);
        editor.LinkActivated += href => Owner().Run(() => Owner().ActivateLink(href));
        editor.MediaOpened += path => Owner().Run(() => Owner().OpenExternalFile(path));
        return editor;
    }
    public async Task MoveEditorTo(MainWindow destination, string id)
    {
        await Ready; await destination.Ready;
        var moving = active;
        if (moving?.Note?.Id != id || HasComposition) throw new InvalidOperationException("Finish Quick Note composition before moving this editor.");
        if (!await SaveAll() || !await destination.SaveAll()) throw new InvalidOperationException("Save the current drafts before moving Quick Note into Notes.");
        if (!ReferenceEquals(active, moving) || HasComposition) throw new InvalidOperationException("Quick Note changed while preparing the move. Try again after composition finishes.");
        editorHost.Content = null; sessions.Remove(id); active = null;
        if (destination.sessions.Remove(id, out var previous)) previous.Editor.ReleaseResources();
        destination.sessions[id] = moving; destination.SetActive(moving);
        // Close the empty source before yielding; another draft cannot be typed
        // into Quick Note and then bypass its close/save barrier during refresh.
        allowClose = true; Close();
        await destination.RefreshNotes();
    }
    private void SetActive(Session session)
    {
        active = session; session.Editor.Tag = this; session.LastOpened = ++editorClock; editorHost.Content = null; editorHost.Content = session.Editor;
        TrimIdleEditors();
        status.Text = session.Error ?? (session.Dirty ? "Unsaved changes" : "Saved on this device");
        session.Editor.FocusWriting();
    }
    private void TrimIdleEditors()
    {
        var idle = sessions.Where(p => p.Value != active && !p.Value.Dirty && !p.Value.Saving && p.Value.Error == null && !p.Value.Editor.IsComposing).OrderByDescending(p => p.Value.LastOpened).Skip(4).ToArray();
        foreach (var pair in idle)
        {
            dormantViews[pair.Key] = pair.Value.Editor.CaptureViewState(); pair.Value.Editor.ReleaseResources(); sessions.Remove(pair.Key);
        }
        while (dormantViews.Count > 32768) dormantViews.Remove(dormantViews.Keys.First());
    }
    public async Task RefreshNotes() { await Ready; await RefreshNotesCore(); }
    private async Task RefreshNotesCore()
    {
        if (quick) return;
        var version = ++queryVersion; var text = search.Text ?? "";
        count.Text = "Searching…";
        var selectedFolder = folder; var pinned = scope == "favorites"; var deleted = scope == "trash"; var unfiled = scope == "folder" && folder == null; var sorting = preferences.Sort; var limit = pageSize;
        List<NoteSummary> result = []; bool more = false;
        await queryGate.WaitAsync();
        try
        {
            if (version != queryVersion) return;
            for (var offset = 0; offset < limit; offset += 200)
            {
                var pageOffset = offset;
                var page = await Task.Run(() => store.QueryNotes(text, selectedFolder, pinned, deleted, sorting, Math.Min(200, limit - pageOffset), pageOffset, unfiled));
                if (version != queryVersion) return;
                result.AddRange(page.Rows); more = page.HasMore;
                if (!more) break;
            }
        }
        finally { queryGate.Release(); }
        if (version != queryVersion || text != (search.Text ?? "") || selectedFolder != folder || pinned != (scope == "favorites") || deleted != (scope == "trash") || unfiled != (scope == "folder" && folder == null) || sorting != preferences.Sort || limit != pageSize) return;
        var anchor = CaptureListAnchor();
        var selected = active?.Note?.Id;
        refreshing = true;
        notes.ItemsSource = result; notes.SelectedItem = result.FirstOrDefault(n => n.Id == selected);
        count.Text = result.Count + (result.Count == 1 ? " note" : " notes") + (more ? " shown" : "");
        if (moreResults != null) moreResults.IsVisible = more;
        listTitle.Text = scope switch { "favorites" => "Favorites", "trash" => "Recently Deleted", "folder" => foldersById.GetValueOrDefault(folder ?? "")?.Name ?? "Notes", _ => "All notes" };
        refreshing = false;
        RestoreListAnchor(anchor);
        if (active == null && result.FirstOrDefault() is { } first) await OpenNoteCore(first.Id);
        else if (active == null) ShowEmpty();
    }
    private void ShowEmpty()
    {
        var panel = new StackPanel { Margin = new(48), Spacing = 16 };
        panel.Children.Add(Label("A quieter place to write", 28, true));
        panel.Children.Add(Label(scope == "trash" ? "Deleted notes wait here for 30 days." : "Capture a thought, then make it yours.", 15));
        if (scope != "trash") panel.Children.Add(Button("Create a note", () => Run(NewNote), "empty-new-note"));
        editorHost.Content = panel;
    }
    public async Task OpenNote(string id) { await Ready; if (App.CurrentNotes != null && await App.CurrentNotes.HandoffQuickTo(this, id)) return; await OpenNoteCore(id); }
    private async Task OpenNoteCore(string id)
    {
        var intent = ++navigationVersion;
        if (active?.Note?.Id == id) return;
        if (!await SaveAll() || intent != navigationVersion) return;
        var note = await Task.Run(() => store.GetNote(id));
        if (intent != navigationVersion) return;
        if (note == null) { status.Text = "This note is unavailable."; return; }
        if (note.DeletedAt != null) { await TrashPreview(note); return; }
        if (!sessions.TryGetValue(id, out var session))
        {
            session = new(note, MakeEditor(note.Body)); sessions.Add(id, session);
            if (dormantViews.Remove(id, out var view)) session.Editor.RestoreViewState(view);
        }
        SetActive(session);
        if (!quick) { refreshing = true; notes.SelectedItem = (notes.ItemsSource as IEnumerable<NoteSummary>)?.FirstOrDefault(n => n.Id == id); refreshing = false; }
    }
    public async Task NewNote()
    {
        await Ready;
        var intent = ++navigationVersion;
        if (!await SaveAll() || intent != navigationVersion) return;
        // Show the destination editor before the first I/O yield. Fast typing or
        // paste after Ctrl N must belong to this new draft, even while creation saves.
        var draft = new Session(null, MakeEditor(RichDocument.Create())) { Dirty = true, DraftFolderId = folder };
        SetActive(draft);
        if (!await SaveAll() && draft.Error != null) status.Text = "The new note is kept as an unsaved draft: " + draft.Error;
        if (!quick) await RefreshNotes();
    }

    private async Task<bool> SaveSession(Session session)
    {
        if (!session.Dirty || session.Saving) return !session.Saving && session.Error == null;
        session.Saving = true; var generation = session.Generation; var body = RichDocument.Clone(session.Editor.Document);
        try
        {
            status.Text = "Saving…";
            var snapshot = session.Note is { } note ? note with { Body = body } : null;
            var saved = await Task.Run(() => snapshot == null ? store.CreateNote(body, session.DraftFolderId) : store.Save(snapshot));
            session.Note = saved; sessions[saved.Id] = session;
            if (session.Generation == generation) session.Dirty = false;
            session.Error = null;
            status.Text = session.Dirty ? "Unsaved changes" : "Saved on this device";
            return !session.Dirty;
        }
        catch (Exception e) { session.Error = e.Message; status.Text = "Save failed — " + e.Message + ". Use Ctrl S to retry, or Settings → Save draft as a new note / Export draft."; return false; }
        finally { session.Saving = false; }
    }
    public async Task<bool> SaveAll()
    {
        await saveGate.WaitAsync();
        try
        {
            var all = sessions.Values.Append(active).Where(s => s != null).Distinct().Cast<Session>().ToArray();
            if (all.Any(s => s.Editor.IsComposing)) { status.Text = "Finish text composition before saving or leaving this note."; return false; }
            var ok = true;
            foreach (var session in all) if (session.Dirty && !await SaveSession(session)) ok = false;
            return ok;
        }
        finally { saveGate.Release(); }
    }
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (allowClose) return;
        if (currentOperation != null) { e.Cancel = true; currentOperation.Cancel(); status.Text = "Cancelling the current operation before closing. Close again when it finishes."; return; }
        if (sessions.Values.Append(active).Any(s => s?.Editor.IsComposing == true)) { e.Cancel = true; status.Text = "Finish or cancel text composition before closing."; return; }
        var writingPreferences = preferences.FlushPendingWrites();
        if (!writingPreferences.IsCompleted)
        {
            e.Cancel = true;
            try { await writingPreferences; } catch (Exception error) { status.Text = "Preferences could not be saved: " + error.Message; }
            Close(); return;
        }
        var dirty = sessions.Values.Append(active).Any(s => s is { Dirty: true } or { Saving: true });
        if (!dirty) return;
        e.Cancel = true;
        if (await SaveAll()) { allowClose = true; Close(); return; }
        var choices = new List<string> { "Keep writing", "Retry save", "Save a copy", "Export draft" };
        if (CanCloseWithRecovery) choices.Add("Close with recovery saved");
        choices.Add("Discard and close");
        var choice = await Choice("Your writing has not been saved", "Retry saving, save a new note, export a recovery bundle with files, or deliberately discard this window’s unsaved draft.", choices.ToArray());
        if (choice == "Retry save" && await SaveAll()) { allowClose = true; Close(); }
        if (choice == "Export draft") await ExportDraft();
        if (choice == "Save a copy") await SaveDraftCopy();
        if (choice == "Close with recovery saved" && CanCloseWithRecovery) { allowClose = true; Close(); }
        if (choice == "Discard and close") { allowClose = true; Close(); }
    }
    private async void OnWindowKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && FocusedFolderId is { } focusedFolder && foldersById.TryGetValue(focusedFolder, out var selectedFolder)) { e.Handled = true; Run(() => RenameFolder(selectedFolder)); return; }
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        try
        {
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift); var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.N when alt: e.Handled = true; await FolderDialog(); break;
            case Key.N when shift: e.Handled = true; App.CurrentNotes?.OpenQuick(); break;
            case Key.N: e.Handled = true; await NewNote(); break;
            case Key.S: e.Handled = true; await SaveAll(); await RefreshNotes(); break;
            case Key.K when !shift: e.Handled = true; if (!quick) search.Focus(); break;
            case Key.F when shift: e.Handled = true; if (!quick) search.Focus(); break;
            case Key.F: e.Handled = true; await FindDialog(); break;
            case Key.O when shift && quick: e.Handled = true; await OpenInMain(); break;
            case Key.P when shift: e.Handled = true; await ExportSelected("pdf"); break;
            case Key.M when alt: e.Handled = true; await MoveNoteDialog(); break;
            case Key.OemComma: e.Handled = true; await SettingsPage(); break;
            case Key.OemBackslash: e.Handled = true; preferences.FocusMode = !preferences.FocusMode; ApplyResponsive(); SavePreferences(); break;
            case Key.Q: e.Handled = true; Close(); break;
        }
        } catch (Exception error) { status.Text = error.Message; }
    }
    private async Task OpenInMain()
    {
        if (!await SaveAll()) return;
        if (App.CurrentNotes != null) await App.CurrentNotes.OpenMainAsync(active?.Note?.Id);
        allowClose = true; Close();
    }
    private async Task TogglePin()
    {
        var session = active;
        if (session?.Note == null || !await SaveAll()) return;
        var note = session.Note;
        await Task.Run(() => store.SetPinned(note.Id, !note.Pinned));
        session.Note = await Task.Run(() => store.GetNote(note.Id)); await RefreshNotes();
    }
    private async Task Duplicate()
    {
        if (active?.Note is not { } note || !await SaveAll()) return;
        var copy = await Task.Run(() => store.Duplicate(note.Id)); await RefreshNotes(); await OpenNote(copy.Id);
    }
    private async void SavePreferences()
    {
        try { await preferences.SaveQueued(store.Root); }
        catch (Exception e) { status.Text = "Preferences could not be saved: " + e.Message; }
    }
    private async void Run(Func<Task> operation)
    {
        try { await operation(); } catch (OperationCanceledException) { status.Text = "Operation cancelled."; } catch (Exception e) { status.Text = e.Message; }
    }
    private Button Button(string text, Action action, string? id = null)
    {
        var button = new Button { Content = text, Margin = new(2), Padding = new(10, 7), Background = Brushes.Transparent, Foreground = palette.Text, BorderThickness = new(0), CornerRadius = new(6) };
        if (id != null) AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action(); return button;
    }
    private TextBlock Label(string text, double size = 14, bool serif = false) => new() { Text = text, FontSize = size, Foreground = palette.Text, FontFamily = serif ? new FontFamily("avares://omarchy-notes-avalonia/Assets/Fonts#Noto Serif") : FontFamily, FontWeight = serif ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
}
