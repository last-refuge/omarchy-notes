using System.Text.Json.Nodes;
using System.Text;
using global::Avalonia;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Primitives;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.Controls.Templates;
using global::Avalonia.Input;
using global::Avalonia.Input.Platform;
using global::Avalonia.Interactivity;
using global::Avalonia.Layout;
using global::Avalonia.Media;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Media.TextFormatting;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Avalonia.Editor;

/// <summary>
/// Rich block editor with native editable text peers in paragraphs and table cells.
/// JSON remains structured; native committed text is spliced into formatting runs.
/// </summary>
public sealed partial class RichNoteEditor : UserControl, IDisposable
{
    private const string ClipboardFormat = "application/x-omarchy-notes-fragment+json";
    private const string LegacyClipboardFormat = "application/x-omarchy-notes-document+json";
    private static readonly DataFormat<byte[]> RichClipboardData = DataFormat.CreateBytesPlatformFormat(ClipboardFormat);
    private static readonly DataFormat<byte[]> LegacyClipboardData = DataFormat.CreateBytesPlatformFormat(LegacyClipboardFormat);
    private static readonly DataFormat<byte[]> HtmlClipboardData = DataFormat.CreateBytesPlatformFormat("text/html");
    private sealed record BlockView(int Index, int Ordinal);
    private sealed record ParagraphReuse(RichLeafTextBox Box, Action<JsonObject> Bind);
    private static readonly Color LightSelectionColor = Color.Parse("#E8D7AA"), DarkSelectionColor = Color.Parse("#67593C"),
        LightCaretColor = Color.Parse("#805F22"), DarkCaretColor = Color.Parse("#C7AC6F");
    private sealed class BlockTemplate(RichNoteEditor editor) : IRecyclingDataTemplate
    {
        public bool Match(object? data) => data is BlockView;
        public Control? Build(object? data) => Build(data, null);
        public Control? Build(object? data, Control? existing)
        {
            if (data is not BlockView item || Blocks(editor.Model.CurrentDocument)[item.Index] is not JsonObject block) return null;
            if (CanRecycleParagraph(block) && existing is Border { Child: StackPanel { Tag: ParagraphReuse reuse } } &&
                !reuse.Box.AutomationPeerCreated && !reuse.Box.IsComposing && !ReferenceEquals(editor._compositionBox, reuse.Box) && !reuse.Box.IsKeyboardFocusWithin && reuse.Box.ContextMenu?.IsOpen != true)
            { reuse.Bind(block); return existing; }
            return new Border { Margin = new Thickness(0, 0, 0, 8), Child = String(block, "type") == "table" ? editor.BuildTable(block) : editor.BuildParagraph(block, item.Ordinal) };
        }
    }
    private static bool CanRecycleParagraph(JsonObject block) => String(block, "type") == "paragraph" &&
        (block["spans"] as JsonArray ?? []).OfType<JsonObject>().All(span => span.ContainsKey("text") && String(span, "href").Length == 0);
    private sealed class BlockContainer : Decorator { }
    private sealed class BlockItemsControl : ItemsControl
    {
        protected override Type StyleKeyOverride => typeof(ItemsControl);
        protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        { recycleKey = typeof(BlockContainer); return true; }
        protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new BlockContainer();
        protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
        {
            if (container is BlockContainer block && ItemTemplate is IRecyclingDataTemplate template)
            {
                block.Child = template.Build(item, block.Child);
                block.DataContext = item;
            }
            else base.PrepareContainerForItemOverride(container, item, index);
        }
        protected override void ClearContainerForItemOverride(Control container)
        {
            // Keep the bounded pooled container's visual for the next binding.
            if (container is not BlockContainer) base.ClearContainerForItemOverride(container);
        }
        protected override void OnGotFocus(FocusChangedEventArgs e)
        {
            base.OnGotFocus(e);
            if (e.Source is Visual visual && visual.FindAncestorOfType<BlockContainer>() is { } container)
                KeyboardNavigation.SetTabOnceActiveElement(this, container);
        }
    }
    private readonly ItemsControl _blocks = new BlockItemsControl();
    private readonly Dictionary<string, int> _topLevelIndex = new(StringComparer.Ordinal);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange, Margin = new Thickness(4) };
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<string, RichLeafTextBox> _views = new(StringComparer.Ordinal);
    private readonly EditorImageCache _images = new();
    private readonly HashSet<string> _selectionQueued = [];
    private string _structure = "";
    private string? _focusedId;
    private bool _synchronizing, _nativeChanging, _load;
    private RichLeafTextBox? _compositionBox;
    private bool _compositionCommit;
    private EditorSelection _compositionSelection;
    private string _compositionText = "";
    private double _writingSize = 18;
    private FontFamily _writingFont = new("avares://omarchy-notes-avalonia/Assets/Fonts#Noto Serif");
    private string _findText = "";
    private double? _verticalGoalX;
    private EditorPosition? _pointerAnchor;
    private string? _pointerBlock;
    private bool _pointerCrossed;
    private (Vector Offset, string? Anchor, double Delta)? _pendingScroll;
    private bool _retainReadingUntilEdit;
    public RichEditorModel Model { get; } = new();
    public event EventHandler? DocumentChanged;
    public event EventHandler? FormattingChanged;
    public event Action<string>? LinkActivated;
    public event Action<string>? MediaOpened;
    public event Action? LinkRequested;
    public event Action? FindRequested;
    public event Action<bool>? AssetRequested;
    public event Action? SaveMediaRequested;
    public event Action? TableToolsRequested;
    public event Action? LinkAddressRequested;
    public event Action? FormatToolsRequested;
    public event Action? SelectionToolsRequested;
    public event Action? RelatedNotesRequested;
    public event Action? QuoteUpgradeRequested;
    public Func<string, string>? AssetPath { get; set; }
    public Func<string, string>? AttachmentPath { get; set; }
    public Func<string, JsonObject>? ImportHtml { get; set; }
    public Func<JsonObject, string>? ExportHtml { get; set; }
    public Func<JsonObject, Task<JsonObject>>? PrepareCopiedFragment { get; set; }
    public Func<JsonObject, string?, Task<JsonObject>>? PreparePastedFragment { get; set; }
    public string? LibraryIdentity { get; set; }
    public bool QuotesEnabled { get => Model.QuotesEnabled; set => Model.QuotesEnabled = value; }
    public bool CanUndo => Model.CanUndo;
    public bool CanRedo => Model.CanRedo;
    public bool IsComposing => _compositionBox is not null || _views.Values.Any(v => v.IsComposing);
    public string? SelectedLink => Model.SelectedLink;
    public string? Error => string.IsNullOrWhiteSpace(_status.Text) ? null : _status.Text;
    public string SelectedText => Model.SelectedText;
    public EditorTableContext? TableContext => Model.TableContext;
    public double WritingFontSize { get => _writingSize; set { var state = CaptureViewState(); _writingSize = Math.Clamp(value, 10, 48); RenderDocument(); RestoreViewState(state); } }
    public FontFamily WritingFontFamily { get => _writingFont; set { var state = CaptureViewState(); _writingFont = value; RenderDocument(); RestoreViewState(state); } }
    public JsonObject Document
    {
        get => Model.Document;
        set
        {
            if (IsComposing) throw new InvalidOperationException("Finish text composition before replacing this draft.");
            _load = true;
            try { Model.Load(value); _focusedId = null; _status.Text = ""; }
            finally { _load = false; }
        }
    }
    public RichNoteEditor()
    {
        Focusable = false;
        AutomationProperties.SetName(this, "Rich note document");
        _blocks.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { CacheLength = .5 });
        _blocks.ItemTemplate = new BlockTemplate(this);
        _scroll = new ScrollViewer { Content = _blocks, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var layout = new DockPanel(); DockPanel.SetDock(_status, Dock.Bottom); layout.Children.Add(_status); layout.Children.Add(_scroll); Content = layout;
        Model.Changed += OnDocumentChanged;
        Model.SelectionChanged += (_, _) => { if (!_nativeChanging) SynchronizeSelection(); FormattingChanged?.Invoke(this, EventArgs.Empty); };
        AddHandler(KeyDownEvent, KeyDownInDocument, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => { ApplyPendingScroll(); if (IsKeyboardFocusWithin) FocusSelection(); }, DispatcherPriority.Loaded);
        AddHandler(PointerMovedEvent, DocumentPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_pointerCrossed) { e.Handled = true; e.Pointer.Capture(null); FocusSelection(); }
            _pointerAnchor = null; _pointerBlock = null; _pointerCrossed = false;
        }, RoutingStrategies.Tunnel);
        RenderDocument();
    }
    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        var structure = Structure(Blocks(Model.CurrentDocument));
        if (_structure != structure)
        {
            if (_nativeChanging) Dispatcher.UIThread.Post(RenderDocument); else RenderDocument();
        }
        else SynchronizeText();
        if (!_load) DocumentChanged?.Invoke(this, EventArgs.Empty);
        FormattingChanged?.Invoke(this, EventArgs.Empty);
        if (Model.History.LimitReached) _status.Text = "Older undo steps were released to keep history within 32 MiB and 100 steps.";
    }
    private static string Structure(JsonArray blocks)
    {
        return string.Join("|", blocks.OfType<JsonObject>().Select(b =>
            String(b, "id") + ":" + String(b, "type") + ":" + Number(b, "level") + ":" + String(b, "list") + ":" + Number(b, "indent") + ":" + Boolean(b, "checked") + ":" + Number(b, "rows") + ":" + Number(b, "columns") + ":" + Number(b, "headerRows") + ":" + Number(b, "headerColumns") +
            (String(b, "type") == "table" ? string.Join(";", (b["cells"] as JsonArray ?? []).OfType<JsonObject>().Select(c => $"{Number(c, "row")},{Number(c, "col")},{Number(c, "rowSpan", 1)},{Number(c, "colSpan", 1)}:" + Structure(c["blocks"] as JsonArray ?? [])))
                : string.Join(";", (b["spans"] as JsonArray ?? []).OfType<JsonObject>().Where(s => !s.ContainsKey("text") || String(s, "href").Length > 0).Select(s => s.ToJsonString())))));
    }
    private void RenderDocument()
    {
        if (IsComposing) return;
        _synchronizing = true;
        try
        {
            _images.SetUsed(Leaves(Model.CurrentDocument).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>()).Select(s => String(s, "image")).Where(h => h.Length > 0));
            _views.Clear(); _topLevelIndex.Clear();
            var items = new List<BlockView>(); var ordinal = 0;
            foreach (var block in Blocks(Model.CurrentDocument).OfType<JsonObject>())
            {
                ordinal = String(block, "list") == "ordered" ? ordinal + 1 : 0;
                var index = items.Count;
                if (String(block, "type") != "table") _topLevelIndex[String(block, "id")] = index;
                else foreach (var cell in (block["cells"] as JsonArray ?? []).OfType<JsonObject>())
                    foreach (var leaf in LeafBlocks(cell["blocks"] as JsonArray ?? [])) _topLevelIndex[String(leaf, "id")] = index;
                items.Add(new(index, ordinal));
            }
            _blocks.ItemsSource = items;
            _structure = Structure(Blocks(Model.CurrentDocument));
        }
        finally { _synchronizing = false; }
        if (_focusedId is not null) FocusSelection();
    }
    private IEnumerable<Control> BuildBlocks(JsonArray blocks)
    {
        var ordinal = 0;
        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (String(block, "type") == "table") { ordinal = 0; yield return BuildTable(block); continue; }
            if (String(block, "list") == "ordered") ordinal++; else ordinal = 0;
            yield return BuildParagraph(block, ordinal);
        }
    }
    private Control BuildTable(JsonObject table)
    {
        var rows = Number(table, "rows"); var columns = Number(table, "columns");
        var grid = new EditorAutomationTable(rows, columns) { Margin = new Thickness(0, 6), HorizontalAlignment = HorizontalAlignment.Stretch };
        for (var y = 0; y < rows; y++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var x = 0; x < columns; x++) grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        AutomationProperties.SetName(grid, $"Table with {rows} rows and {columns} columns");
        foreach (var cell in (table["cells"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var body = new StackPanel { Spacing = 4 };
            foreach (var child in BuildBlocks(cell["blocks"] as JsonArray ?? [])) body.Children.Add(child);
            var row = Number(cell, "row"); var col = Number(cell, "col");
            var border = new EditorAutomationCell(grid, row, col, Number(cell, "rowSpan", 1), Number(cell, "colSpan", 1), rowHeader: col < Number(table, "headerColumns"), columnHeader: row < Number(table, "headerRows")) { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.Parse("#716F68")), Padding = new Thickness(6), Child = body,
                Background = row < Number(table, "headerRows") || col < Number(table, "headerColumns") ? EditorPalette.Header(Foreground) : Brushes.Transparent };
            Grid.SetRow(border, row); Grid.SetColumn(border, col); Grid.SetRowSpan(border, Number(cell, "rowSpan", 1)); Grid.SetColumnSpan(border, Number(cell, "colSpan", 1));
            AutomationProperties.SetName(border, $"Row {row + 1}, column {col + 1}, spans {Number(cell, "rowSpan", 1)} rows and {Number(cell, "colSpan", 1)} columns");
            grid.Children.Add(border);
        }
        return grid;
    }
    private Control BuildParagraph(JsonObject block, int ordinal)
    {
        var id = String(block, "id"); var type = String(block, "type"); var list = String(block, "list"); var indent = Number(block, "indent");
        var box = new RichLeafTextBox
        {
            BlockProvider = () => Model.Block(id), Text = EditorDocument.Text(block),
            FontFamily = _writingFont, FontSize = type == "heading" ? _writingSize * (Number(block, "level") switch { 1 => 1.7, 2 => 1.4, _ => 1.16 }) : _writingSize,
            FontWeight = type == "heading" ? FontWeight.Bold : FontWeight.Normal,
            Foreground = Foreground ?? new SolidColorBrush(Color.Parse("#E7E4D9")),
            SelectionBrush = new SolidColorBrush(Color.Parse(EditorPalette.DarkInk(Foreground) ? "#E8D7AA" : "#67593C")), CaretBrush = new SolidColorBrush(Color.Parse(EditorPalette.DarkInk(Foreground) ? "#805F22" : "#C7AC6F")),
        };
        _views[id] = box;
        box.AttachedToVisualTree += (_, _) => { _views[id] = box; SynchronizeSelection(box, id); };
        box.DetachedFromVisualTree += (_, _) => { if (_views.TryGetValue(id, out var existing) && ReferenceEquals(existing, box)) _views.Remove(id); };
        AutomationProperties.SetName(box, type switch { "heading" => $"Heading level {Number(block, "level")}", "quote" => "Quotation", "list" => list == "check" ? "Checklist item text" : "List item", _ => "Note paragraph" });
        AutomationProperties.SetAutomationId(box, "note-block-" + id);
        box.GotFocus += (_, _) =>
        {
            _focusedId = id;
            if (_topLevelIndex.TryGetValue(id, out var index) && _blocks.ContainerFromIndex(index) is { } container)
                KeyboardNavigation.SetTabOnceActiveElement(_blocks, container);
            NativeSelection(box, id);
        };
        box.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.SelectionStartProperty || change.Property == TextBox.SelectionEndProperty || change.Property == TextBox.CaretIndexProperty) NativeSelection(box, id);
        };
        box.TextChanging += (_, _) => NativeTextChanged(box, id);
        box.CompositionChanged += (_, _) => CompositionChanged(box, id);
        box.AddHandler(TextInputEvent, (_, e) =>
        {
            _verticalGoalX = null;
            _retainReadingUntilEdit = false;
            if (_compositionBox == box || box.IsComposing) { _compositionCommit = true; return; }
            if (Model.Selection.Anchor.BlockId != Model.Selection.Head.BlockId)
            { e.Handled = true; Execute(() => Model.InsertText(e.Text ?? "")); return; }
            Model.Select(new EditorPosition(id, box.SelectionStart), new EditorPosition(id, box.SelectionEnd));
        }, RoutingStrategies.Tunnel);
        box.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(box).Properties.IsLeftButtonPressed || box.IsComposing) return;
            _verticalGoalX = null;
            _retainReadingUntilEdit = false;
            var at = box.RichPresenter is { } presenter ? presenter.TextLayout.HitTestPoint(e.GetPosition(presenter)).TextPosition : 0;
            var position = new EditorPosition(id, RichEditorModel.Clip(box.Text ?? "", at));
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                var offset = 0;
                foreach (var span in (Model.Block(id)["spans"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var end = offset + SpanText(span).Length;
                    // A pointer at a link's exclusive end hits the following
                    // text; caret link-editing rules intentionally differ.
                    if (span.ContainsKey("text") && position.Offset >= offset && position.Offset < end && String(span, "href") is { Length: > 0 } href)
                    { _pointerAnchor = null; _pointerBlock = null; e.Handled = true; LinkActivated?.Invoke(href); return; }
                    offset = end;
                }
            }
            _pointerAnchor = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? Model.Selection.Anchor : position;
            _pointerBlock = id; _pointerCrossed = false;
            if (e.ClickCount == 1 && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                // The native leaf knows only its local selection. Preserve the
                // document anchor when extending into a different paragraph.
                e.Handled = true; _pointerCrossed = true; e.Pointer.Capture(box);
                Model.Select(_pointerAnchor.Value, position); FocusSelection();
            }
        }, RoutingStrategies.Tunnel);
        box.PastingFromClipboard += (_, e) => { e.Handled = true; _ = PasteAsync(); };
        box.CopyingToClipboard += (_, e) => { e.Handled = true; _ = CopyAsync(); };
        box.CuttingToClipboard += (_, e) => { e.Handled = true; _ = CutAsync(); };
        // Menus are needed only when requested. Eager per-leaf menu creation
        // otherwise adds hundreds of controls to each viewport realization.
        box.ContextRequested += (_, request) =>
        {
            if (box.ContextMenu is { } existing) { existing.Open(box); request.Handled = true; return; }
            var menu = new ContextMenu();
            foreach (var (name, run) in new (string, Action)[] { ("Undo", Undo), ("Redo", Redo), ("Cut", () => _ = CutAsync()), ("Copy", () => _ = CopyAsync()), ("Paste", () => _ = PasteAsync()), ("Bold", () => ToggleMark("bold")), ("Italic", () => ToggleMark("italic")), ("Insert link…", () => LinkRequested?.Invoke()), ("Find…", () => FindRequested?.Invoke()) })
            { var item = new MenuItem { Header = name }; item.Click += (_, _) => run(); menu.Items.Add(item); }
            box.ContextMenu = menu;
            menu.Open(box); request.Handled = true;
        };
        var content = new StackPanel { Spacing = 3 }; content.Children.Add(box);
        foreach (var span in (block["spans"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (!span.ContainsKey("text")) content.Children.Add(BuildMedia(span));
            else if (String(span, "href") is { Length: > 0 } href)
            {
                var link = new Button { Content = "↗ " + String(span, "text"), Padding = new Thickness(4, 1), Background = Brushes.Transparent, Foreground = EditorPalette.Link(Foreground) };
                AutomationProperties.SetName(link, "Open link " + String(span, "text")); link.Click += (_, _) => LinkActivated?.Invoke(href); content.Children.Add(link);
            }
        }
        if (CanRecycleParagraph(block)) content.Tag = new ParagraphReuse(box, fresh =>
        {
            var previousId = id;
            if (_views.TryGetValue(previousId, out var previous) && ReferenceEquals(previous, box)) _views.Remove(previousId);
            var synchronizing = _synchronizing; _synchronizing = true;
            try
            {
                id = String(fresh, "id");
                AutomationProperties.SetAutomationId(box, "note-block-" + id);
                box.CaretIndex = 0; box.Text = EditorDocument.Text(fresh); box.AutomationRebound();
                box.FontFamily = _writingFont; box.FontSize = _writingSize;
                var foreground = Foreground ?? new SolidColorBrush(Color.Parse("#E7E4D9"));
                if (!Equals(box.Foreground, foreground)) box.Foreground = foreground;
                var darkInk = EditorPalette.DarkInk(foreground);
                var selectionColor = darkInk ? LightSelectionColor : DarkSelectionColor;
                var caretColor = darkInk ? LightCaretColor : DarkCaretColor;
                if (box.SelectionBrush is not ISolidColorBrush selection || selection.Color != selectionColor) box.SelectionBrush = new SolidColorBrush(selectionColor);
                if (box.CaretBrush is not ISolidColorBrush caret || caret.Color != caretColor) box.CaretBrush = new SolidColorBrush(caretColor);
                _views[id] = box; box.RefreshRuns(); SynchronizeSelection(box, id);
            }
            finally { _synchronizing = synchronizing; }
        });
        if (type == "quote") return new Border { BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = new SolidColorBrush(Color.Parse("#B8A16A")), Padding = new Thickness(14, 2), Margin = new Thickness(0, 5), Child = content };
        if (type != "list") return content;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("32,*"), Margin = new Thickness(indent * 24, 0, 0, 0) };
        Control marker;
        if (list == "check")
        {
            var check = new CheckBox { IsChecked = Boolean(block, "checked"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
            AutomationProperties.SetName(check, "Complete " + EditorDocument.Text(block)); check.Click += (_, _) => Execute(() => Model.ToggleChecked(id)); marker = check;
        }
        else marker = new TextBlock { Text = list == "ordered" ? ordinal + "." : "•", FontSize = _writingSize, Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetColumn(content, 1); row.Children.Add(marker); row.Children.Add(content); return row;
    }
    private Control BuildMedia(JsonObject span)
    {
        var image = String(span, "image"); var attachment = String(span, "attachment");
        var name = String(span, "name", image.Length > 0 ? "Image" : "Attachment"); var panel = new StackPanel { Spacing = 4 };
        if (image.Length > 0)
        {
            var picture = new Image { MaxHeight = 420, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(picture, String(span, "alt", name)); panel.Children.Add(picture); _images.Request(image, picture, AssetPath);
        }
        var open = new Button { Content = (image.Length > 0 ? "▧ " : "📎 ") + name, HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += async (_, _) =>
        {
            try { var path = await Task.Run(() => image.Length > 0 ? AssetPath?.Invoke(image) : AttachmentPath?.Invoke(attachment)); MediaOpened?.Invoke(path ?? (image.Length > 0 ? image : attachment)); }
            catch (Exception error) { _status.Text = "Couldn’t open this media reference. " + error.Message; }
        };
        AutomationProperties.SetName(open, "Open " + name); panel.Children.Add(open); return panel;
    }
    private void NativeSelection(RichLeafTextBox box, string id)
    {
        if (_synchronizing || _nativeChanging || box.IsComposing || _compositionBox is not null || !box.IsFocused) return;
        if (!_selectionQueued.Add(id)) return;
        Dispatcher.UIThread.Post(() =>
        {
            _selectionQueued.Remove(id);
            if (_synchronizing || _nativeChanging || box.IsComposing || _compositionBox is not null || !box.IsFocused || !_views.TryGetValue(id, out var current) || !ReferenceEquals(current, box)) return;
            try { Model.Select(new EditorPosition(id, box.SelectionStart), new EditorPosition(id, box.SelectionEnd)); } catch (InvalidOperationException) { }
        });
    }
    private void NativeTextChanged(RichLeafTextBox box, string id)
    {
        if (_synchronizing) return;
        if (box.IsComposing || _compositionBox == box) { BeginComposition(box); return; }
        _nativeChanging = true;
        try { Model.ApplyNativeText(id, EditorDocument.Text(Model.Block(id)), box.Text ?? "", box.CaretIndex); _status.Text = ""; }
        catch (Exception error) { _status.Text = error.Message; _synchronizing = true; box.Text = EditorDocument.Text(Model.Block(id)); _synchronizing = false; }
        finally { _nativeChanging = false; }
        box.RefreshRuns();
        RevealCaret(box, id);
    }
    private void BeginComposition(RichLeafTextBox box)
    {
        if (_compositionBox is not null) return;
        _compositionBox = box; _compositionSelection = Model.Selection; _compositionText = EditorDocument.Text(box.BlockProvider()); _compositionCommit = false;
        FormattingChanged?.Invoke(this, EventArgs.Empty);
    }
    private void CompositionChanged(RichLeafTextBox box, string id)
    {
        if (box.IsComposing) { BeginComposition(box); return; }
        Dispatcher.UIThread.Post(() =>
        {
            if (_compositionBox != box || box.IsComposing) return;
            var committed = _compositionCommit; _compositionBox = null; _nativeChanging = true;
            try
            {
                Model.Select(_compositionSelection.Anchor, _compositionSelection.Head);
                if (committed)
                {
                    if (_compositionSelection.Anchor.BlockId != _compositionSelection.Head.BlockId)
                    {
                        var final = box.Text ?? ""; var prefix = 0; while (prefix < _compositionText.Length && prefix < final.Length && _compositionText[prefix] == final[prefix]) prefix++;
                        var suffix = 0; while (suffix < _compositionText.Length - prefix && suffix < final.Length - prefix && _compositionText[^(suffix + 1)] == final[^(suffix + 1)]) suffix++;
                        Model.InsertText(final[prefix..(final.Length - suffix)], autoformat: false);
                    }
                    else Model.ApplyNativeText(id, _compositionText, box.Text ?? "", box.CaretIndex);
                }
                else { _synchronizing = true; box.Text = _compositionText; box.SelectionStart = _compositionSelection.Anchor.Offset; box.SelectionEnd = _compositionSelection.Head.Offset; }
            }
            catch (Exception error) { _status.Text = error.Message; }
            finally { _nativeChanging = false; _synchronizing = false; }
            SynchronizeText(); if (committed) RevealCaret(box, id); FormattingChanged?.Invoke(this, EventArgs.Empty);
        });
    }
    private void SynchronizeText()
    {
        _synchronizing = true;
        try
        {
            foreach (var (id, box) in _views)
            {
                if (box.IsComposing) continue;
                var text = EditorDocument.Text(Model.Block(id)); if (box.Text != text) box.Text = text;
                box.RefreshRuns();
            }
        }
        finally { _synchronizing = false; }
        if (!_nativeChanging) SynchronizeSelection();
    }
    private void SynchronizeSelection()
    {
        _synchronizing = true;
        try
        {
            var range = Model.Range;
            var reversed = Model.Global(Model.Selection.Anchor) > Model.Global(Model.Selection.Head);
            // Only realized paragraphs have a native selection to synchronize.
            // A viewport attachment must not walk every leaf of a long document.
            foreach (var (id, box) in _views) SynchronizeSelection(box, id, range, reversed);
        }
        finally { _synchronizing = false; }
    }
    private void SynchronizeSelection(RichLeafTextBox box, string id)
    {
        if (box.IsComposing) return;
        _synchronizing = true;
        try { SynchronizeSelection(box, id, Model.Range, Model.Global(Model.Selection.Anchor) > Model.Global(Model.Selection.Head)); }
        finally { _synchronizing = false; }
    }
    private void SynchronizeSelection(RichLeafTextBox box, string id, (int Start, int End) range, bool reversed)
    {
        // Selection notification precedes the structural visual replacement.
        // Old realized controls may still belong to leaves removed by this edit.
        if (box.IsComposing || !Model.HasBlock(id)) return;
        var offset = Model.Global(new EditorPosition(id, 0));
        var length = box.Text?.Length ?? 0;
        if (range.Start == range.End && Model.Selection.Head.BlockId == id)
        { box.CaretIndex = Model.Selection.Head.Offset; box.SelectionStart = box.SelectionEnd = box.CaretIndex; }
        else if (range.Start < offset + length && range.End > offset)
        {
            var a = Math.Clamp(range.Start - offset, 0, length); var b = Math.Clamp(range.End - offset, 0, length);
            // Avalonia's CaretIndex setter collapses its native selection.
            // Set the caret first, then restore the directed document range.
            if (Model.Selection.Head.BlockId == id) box.CaretIndex = Model.Selection.Head.Offset;
            box.SelectionStart = reversed ? b : a; box.SelectionEnd = reversed ? a : b;
        }
        else box.SelectionStart = box.SelectionEnd = 0;
    }
    private void FocusSelection()
    {
        EnsureRealized(Model.Selection.Head.BlockId);
        if (_views.TryGetValue(Model.Selection.Head.BlockId, out var box))
        {
            _focusedId = Model.Selection.Head.BlockId; _synchronizing = true; try { box.Focus(); } finally { _synchronizing = false; } SynchronizeSelection();
            if (!_retainReadingUntilEdit)
                RevealCaret(box, Model.Selection.Head.BlockId);
            else Dispatcher.UIThread.Post(ApplyPendingScroll, DispatcherPriority.Loaded);
        }
    }
    private void RevealCaret(RichLeafTextBox box, string id)
    {
        void Reveal()
        {
            if (_retainReadingUntilEdit || !box.IsFocused || Model.Selection.Head.BlockId != id || !_views.TryGetValue(id, out var current) || !ReferenceEquals(current, box) || box.RichPresenter is not { } presenter) return;
            var caret = presenter.CursorRectangle;
            if (presenter.TranslatePoint(caret.Position, box) is { } point)
                box.BringIntoView(new Rect(point, new Size(Math.Max(1, caret.Width), caret.Height)).Inflate(1));
        }
        // Whole-paragraph bounds can exceed the viewport. Reveal the caret
        // with one DIP of breathing room so pixel rounding cannot clip it.
        // Defer only pending layout; never force a document-wide layout here.
        if (box.IsArrangeValid && box.RichPresenter?.IsMeasureValid == true) Reveal();
        else Dispatcher.UIThread.Post(Reveal, DispatcherPriority.Loaded);
    }
    private void EnsureRealized(string id)
    {
        if (_views.ContainsKey(id) || !_topLevelIndex.TryGetValue(id, out var index)) return;
        _blocks.ScrollIntoView(index);
        if (_blocks.IsAttachedToVisualTree()) _blocks.UpdateLayout();
    }
    public void FocusWriting() => FocusSelection();
    public JsonObject CaptureViewState()
    {
        if (IsComposing) throw new InvalidOperationException("Finish composition before releasing this editor.");
        var state = Model.CaptureTypingAndSelection(); state["scrollX"] = _scroll.Offset.X; state["scrollY"] = _scroll.Offset.Y;
        foreach (var (id, box) in _views)
            if (box.TranslatePoint(default, _blocks) is { } point && point.Y + box.Bounds.Height > _scroll.Offset.Y)
            { state["readingAnchor"] = id; state["readingDelta"] = _scroll.Offset.Y - point.Y; break; }
        return state;
    }
    public void RestoreViewState(JsonObject state)
    {
        if (IsComposing) throw new InvalidOperationException("Finish composition before restoring editor state.");
        Model.RestoreTypingAndSelection(state);
        static double Real(JsonObject value, string key) => value[key] is JsonValue v && v.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : 0;
        _pendingScroll = (new Vector(Real(state, "scrollX"), Real(state, "scrollY")), String(state, "readingAnchor") is { Length: > 0 } id ? id : null, Real(state, "readingDelta"));
        _retainReadingUntilEdit = true; Dispatcher.UIThread.Post(ApplyPendingScroll, DispatcherPriority.Loaded);
    }
    private void ApplyPendingScroll()
    {
        if (_pendingScroll is not { } pending || _scroll.Bounds.Height <= 0) return;
        var y = pending.Offset.Y;
        if (pending.Anchor is not null) EnsureRealized(pending.Anchor);
        if (pending.Anchor is not null && _views.TryGetValue(pending.Anchor, out var box) && box.TranslatePoint(default, _blocks) is { } point) y = point.Y + pending.Delta;
        _scroll.Offset = new Vector(Math.Clamp(pending.Offset.X, 0, Math.Max(0, _scroll.Extent.Width - _scroll.Viewport.Width)), Math.Clamp(y, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
        _pendingScroll = null;
    }
    private void DocumentPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pointerAnchor is not { } anchor || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || IsComposing) return;
        foreach (var (id, box) in _views)
        {
            if (!new Rect(box.Bounds.Size).Contains(e.GetPosition(box)) || box.RichPresenter is not { } presenter) continue;
            if (id == _pointerBlock && !_pointerCrossed) return;
            _pointerCrossed = true; e.Handled = true;
            var hit = presenter.TextLayout.HitTestPoint(e.GetPosition(presenter));
            Model.Select(anchor, new EditorPosition(id, RichEditorModel.Clip(box.Text ?? "", hit.TextPosition))); return;
        }
    }
    private void Execute(Action action)
    {
        if (IsComposing) { _status.Text = "Finish text composition before using this tool."; return; }
        _retainReadingUntilEdit = false;
        try { action(); _status.Text = Model.History.LimitReached ? "Older undo steps were released to keep history bounded." : ""; FocusSelection(); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or ArgumentException) { _status.Text = error.Message; }
    }
    public void ToggleMark(string mark) => Execute(() => Model.ToggleMark(mark));
    public void SetBlockKind(string kind)
    {
        if (kind == "quote" && !QuotesEnabled && !IsComposing)
        { _status.Text = "Enable quotations for this library before inserting a quote."; QuoteUpgradeRequested?.Invoke(); return; }
        Execute(() => Model.SetBlockKind(kind));
    }
    public void Undo() => Execute(Model.Undo);
    public void Redo() => Execute(Model.Redo);
    public void InsertTable(int rows = 2, int columns = 2) => Execute(() => Model.InsertTable(rows, columns));
    public void TableAction(string action) => Execute(() => Model.TableAction(action));
    public void InsertSpan(JsonObject span) => Execute(() => Model.InsertSpan(span));
    public void InsertLink(string href, string? label = null) => Execute(() => Model.InsertLink(href, label));
    public void RemoveLink() => Execute(Model.RemoveLink);
    public void Find(string text, bool previous = false)
    {
        _findText = text; Execute(() => Model.Find(text, previous));
        _status.Text = Model.FindError ?? (Model.FindTruncated ? "Showing the first 100,000 matches." : $"{Model.FindMatches.Count} matches");
    }
    public void SelectAll() { Model.SelectAll(); SynchronizeSelection(); }
    public bool? MarkState(string mark) => Model.MarkState(mark);
    private void KeyDownInDocument(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !IsKeyboardFocusWithin || IsComposing) return;
        _retainReadingUntilEdit = false;
        var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta); var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (e.Key is not Key.Up and not Key.Down) _verticalGoalX = null;
        if (e.Key == Key.F3) { Find(_findText, shift); e.Handled = true; return; }
        if (!command && shift && e.Key == Key.Insert) { _ = PasteAsync(); e.Handled = true; return; }
        if (!command && shift && e.Key == Key.Delete) { _ = CutAsync(); e.Handled = true; return; }
        if (command)
        {
            if (alt)
            {
                var style = e.Key switch { Key.D1 => "h1", Key.D2 => "h2", Key.D3 => "h3", Key.D0 => "paragraph", _ => null };
                if (style is not null) { SetBlockKind(style); e.Handled = true; return; }
                if (e.Key == Key.T) { TableToolsRequested?.Invoke(); e.Handled = true; return; }
            }
            if (shift)
            {
                var style = e.Key switch { Key.T => "h1", Key.H => "h2", Key.J => "h3", Key.B => "paragraph", Key.L or Key.C => "check", Key.Q => "quote", Key.D8 => "bullet", Key.D7 => "ordered", _ => null };
                if (style is not null) { SetBlockKind(style); e.Handled = true; return; }
                if (e.Key == Key.X) { ToggleMark("strikethrough"); e.Handled = true; return; }
                if (e.Key == Key.Y) { ToggleMark("highlight"); e.Handled = true; return; }
                if (e.Key == Key.U) { Execute(() => Model.ToggleChecked()); e.Handled = true; return; }
                if (e.Key == Key.K) { LinkAddressRequested?.Invoke(); e.Handled = true; return; }
                if (e.Key == Key.M) { FormatToolsRequested?.Invoke(); e.Handled = true; return; }
                if (e.Key == Key.Space) { SelectionToolsRequested?.Invoke(); e.Handled = true; return; }
                if (e.Key == Key.R) { RelatedNotesRequested?.Invoke(); e.Handled = true; return; }
                if (e.Key == Key.Enter) { LeaveTable(); e.Handled = true; return; }
                if (e.Key == Key.V) { _ = PasteAsync(true); e.Handled = true; return; }
            }
            if (e.KeySymbol is "*" or "&") { SetBlockKind(e.KeySymbol == "*" ? "bullet" : "ordered"); e.Handled = true; return; }
            switch (e.Key)
            {
                case Key.B: ToggleMark("bold"); break;
                case Key.I: if (shift) AssetRequested?.Invoke(true); else ToggleMark("italic"); break;
                case Key.U: ToggleMark("underline"); break;
                case Key.Z: if (shift) Redo(); else Undo(); break;
                case Key.Y: Redo(); break;
                case Key.A: if (shift) AssetRequested?.Invoke(false); else SelectAll(); break;
                case Key.E: if (shift) SaveMediaRequested?.Invoke(); else ToggleMark("code"); break;
                case Key.C: _ = CopyAsync(); break;
                case Key.Insert: _ = CopyAsync(); break;
                case Key.X: _ = CutAsync(); break;
                case Key.V: _ = PasteAsync(); break;
                case Key.L: LinkRequested?.Invoke(); break;
                case Key.F: FindRequested?.Invoke(); break;
                case Key.Enter: OpenSelectedMedia(); break;
                case Key.OemOpenBrackets: Execute(() => Model.Indent(true)); break;
                case Key.OemCloseBrackets: Execute(() => Model.Indent(false)); break;
                case Key.Left: Model.MoveHorizontal(false, shift, word: true); FocusSelection(); break;
                case Key.Right: Model.MoveHorizontal(true, shift, word: true); FocusSelection(); break;
                case Key.Home: Model.Select(shift ? Model.Global(Model.Selection.Anchor) : 0, 0); FocusSelection(); break;
                case Key.End: Model.Select(shift ? Model.Global(Model.Selection.Anchor) : Model.TextLength, Model.TextLength); FocusSelection(); break;
                default: return;
            }
            e.Handled = true; return;
        }
        switch (e.Key)
        {
            case Key.Enter: Execute(() => Model.Enter(shift)); e.Handled = true; break;
            case Key.Back: Execute(() => Model.Delete()); e.Handled = true; break;
            case Key.Delete: Execute(() => Model.Delete(true)); e.Handled = true; break;
            case Key.Tab:
                if (Model.InTable) { Execute(() => Model.MoveCell(shift)); e.Handled = true; }
                else if (String(Model.CurrentBlock, "type") == "list") { Execute(() => Model.Indent(shift)); e.Handled = true; }
                break;
            case Key.Up: case Key.Down:
                if (MoveAcrossParagraph(e.Key == Key.Down, shift)) e.Handled = true;
                break;
            case Key.Home: case Key.End:
                if (MoveToLineEdge(e.Key == Key.End, shift)) e.Handled = true;
                break;
            case Key.Left: case Key.Right:
                if (Model.HasSelection && Model.Selection.Anchor.BlockId != Model.Selection.Head.BlockId)
                {
                    if (shift)
                    {
                        var text = Model.Text; var caret = Model.Global(Model.Selection.Head); var boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(text);
                        var target = e.Key == Key.Left ? boundaries.LastOrDefault(x => x < caret, 0) : boundaries.FirstOrDefault(x => x > caret, text.Length);
                        Model.Select(Model.Global(Model.Selection.Anchor), target);
                    }
                    else { var range = Model.Range; var at = e.Key == Key.Left ? range.Start : range.End; Model.Select(at, at); }
                    FocusSelection(); e.Handled = true;
                }
                else if (!Model.HasSelection && (e.Key == Key.Left && Model.Selection.Head.Offset == 0 || e.Key == Key.Right && Model.Selection.Head.Offset == EditorDocument.Text(Model.CurrentBlock).Length))
                { var caret = Model.Global(Model.Selection.Head); var target = Math.Clamp(caret + (e.Key == Key.Left ? -1 : 1), 0, Model.TextLength); Model.Select(shift ? Model.Global(Model.Selection.Anchor) : target, target); FocusSelection(); e.Handled = true; }
                break;
        }
    }
    private bool MoveAcrossParagraph(bool down, bool extend)
    {
        var id = Model.Selection.Head.BlockId;
        if (!_views.TryGetValue(id, out var current) || current.RichPresenter is not { } presenter) return false;
        var layout = presenter.TextLayout; var caret = Model.Selection.Head.Offset;
        var line = layout.GetLineIndexFromCharacterIndex(caret, false);
        var origin = presenter.TranslatePoint(default, _blocks) ?? default;
        _verticalGoalX ??= origin.X + layout.TextLines[Math.Clamp(line, 0, layout.TextLines.Count - 1)].GetDistanceFromCharacterHit(new CharacterHit(caret));
        if (down ? line < layout.TextLines.Count - 1 : line > 0)
        {
            var wrappedLine = layout.TextLines[line + (down ? 1 : -1)];
            MoveToLine(current, id, wrappedLine, _verticalGoalX.Value - origin.X, extend); return true;
        }
        var leaves = Model.LeafBlocks; var index = leaves.ToList().FindIndex(b => String(b, "id") == id) + (down ? 1 : -1);
        if (index >= 0 && index < leaves.Count) EnsureRealized(String(leaves[index], "id"));
        var rowY = origin.Y + layout.TextLines.Take(line).Sum(l => l.Height);
        var probeY = down ? rowY + layout.TextLines[line].Height + 4 : rowY - 4;
        if (MoveToRenderedRow(rowY, probeY, down, extend)) return true;
        // A table's next logical leaf can be beside the caret rather than below
        // it. Realize the adjacent top-level block before treating it as an edge.
        if (_topLevelIndex.TryGetValue(id, out var rootIndex))
        {
            var nextRoot = rootIndex + (down ? 1 : -1);
            var adjacent = down ? leaves.FirstOrDefault(b => _topLevelIndex.GetValueOrDefault(String(b, "id"), -1) == nextRoot)
                : leaves.LastOrDefault(b => _topLevelIndex.GetValueOrDefault(String(b, "id"), -1) == nextRoot);
            if (adjacent is not null)
            {
                EnsureRealized(String(adjacent, "id"));
                if (MoveToRenderedRow(rowY, probeY, down, extend)) return true;
            }
        }
        var edge = Model.Position(down ? Model.TextLength : 0);
        Model.Select(extend ? Model.Selection.Anchor : edge, edge); FocusSelection(); return true;
    }
    private bool MoveToRenderedRow(double currentY, double probeY, bool down, bool extend)
    {
        (RichLeafTextBox Box, string Id, TextLine Line, double X)? closest = null; var distance = double.PositiveInfinity;
        foreach (var (id, box) in _views)
        {
            if (!Model.HasBlock(id) || box.RichPresenter is not { } presenter || presenter.TranslatePoint(default, _blocks) is not { } origin) continue;
            var y = origin.Y;
            foreach (var line in presenter.TextLayout.TextLines)
            {
                if (down ? y > currentY + .5 : y < currentY - .5)
                {
                    var dy = Math.Max(0, Math.Max(y - probeY, probeY - y - line.Height));
                    var dx = Math.Max(0, Math.Max(origin.X - _verticalGoalX!.Value, _verticalGoalX.Value - origin.X - line.WidthIncludingTrailingWhitespace));
                    var score = dy * 10000 + dx;
                    if (score < distance) { distance = score; closest = (box, id, line, _verticalGoalX.Value - origin.X); }
                }
                y += line.Height;
            }
        }
        if (closest is not { } target) return false;
        MoveToLine(target.Box, target.Id, target.Line, target.X, extend); return true;
    }
    private void MoveToLine(RichLeafTextBox box, string id, TextLine line, double x, bool extend)
    {
        var hit = line.GetCharacterHitFromDistance(x);
        var position = new EditorPosition(id, RichEditorModel.Clip(box.Text ?? "", hit.FirstCharacterIndex + hit.TrailingLength));
        Model.Select(extend ? Model.Selection.Anchor : position, position); FocusSelection();
    }
    private bool MoveToLineEdge(bool end, bool extend)
    {
        var id = Model.Selection.Head.BlockId;
        if (!_views.TryGetValue(id, out var box) || box.RichPresenter is not { } presenter) return false;
        var layout = presenter.TextLayout; var index = layout.GetLineIndexFromCharacterIndex(Model.Selection.Head.Offset, false);
        // Use visual hit testing, including bidi lines, as the Rust editor does.
        MoveToLine(box, id, layout.TextLines[index], end ? 100000 : -100000, extend); return true;
    }
    private void LeaveTable()
    {
        if (Model.TableContext is not { } context) return;
        Execute(() => Model.LeaveTable(context.TableId));
    }
    private async void OpenSelectedMedia()
    {
        var offset = 0; var at = Model.Selection.Head.Offset;
        foreach (var span in (Model.CurrentBlock["spans"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var end = offset + SpanText(span).Length;
            if (!span.ContainsKey("text") && (at == offset || at == end))
            {
                var image = String(span, "image"); var attachment = String(span, "attachment");
                try { var path = await Task.Run(() => image.Length > 0 ? AssetPath?.Invoke(image) ?? image : AttachmentPath?.Invoke(attachment) ?? attachment); MediaOpened?.Invoke(path); }
                catch (Exception error) { _status.Text = "Couldn’t open this media reference. " + error.Message; }
                return;
            }
            offset = end;
        }
        if (Model.SelectedLink is { } href) LinkActivated?.Invoke(href);
    }
    public async Task<bool> CopyAsync()
    {
        if (!Model.HasSelection || IsComposing || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        try
        {
            var fragment = Model.CopyFragment(); var plain = Model.SelectedText;
            var payload = PrepareCopiedFragment is null ? fragment : await PrepareCopiedFragment(fragment);
            var json = payload.ToJsonString();
            if (Encoding.UTF8.GetByteCount(json) > 48 * 1024 * 1024) throw new InvalidDataException("Rich clipboard content exceeds the 48 MiB limit.");
            var item = new DataTransferItem(); item.SetText(plain); item.Set(RichClipboardData, Encoding.UTF8.GetBytes(json));
            if (ExportHtml is not null) { var html = ExportHtml(fragment); if (Encoding.UTF8.GetByteCount(html) <= 4 * 1024 * 1024) item.Set(HtmlClipboardData, Encoding.UTF8.GetBytes(html)); }
            var data = new DataTransfer(); data.Add(item);
            // Avalonia12 clipboard owns/disposes the offer after SetDataAsync.
            await clipboard.SetDataAsync(data);
            return true;
        }
        catch (Exception error) { _status.Text = "Couldn’t copy this selection. " + error.Message; return false; }
    }
    public async Task CutAsync()
    {
        if (!Model.HasSelection || IsComposing) return;
        var revision = Model.Revision; var selection = Model.Selection; if (!await CopyAsync()) return;
        if (revision == Model.Revision && selection == Model.Selection) Execute(() => Model.InsertText("", autoformat: false));
    }
    public async Task PasteAsync(bool plainOnly = false)
    {
        if (IsComposing || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var revision = Model.Revision; var selection = Model.Selection;
        try
        {
            using var transfer = await clipboard.TryGetDataAsync(); if (transfer is null) return;
            JsonObject? fragment = null; string? plain = null;
            var richFormat = transfer.Contains(RichClipboardData) ? RichClipboardData : transfer.Contains(LegacyClipboardData) ? LegacyClipboardData : null;
            if (!plainOnly && richFormat is not null)
            {
                var rich = ClipboardString(await transfer.TryGetValueAsync(richFormat), 48 * 1024 * 1024);
                if (Encoding.UTF8.GetByteCount(rich) > 48 * 1024 * 1024) throw new InvalidDataException("Clipboard content exceeds the 48 MiB transfer limit.");
                var packet = JsonNode.Parse(rich)?.AsObject() ?? throw new InvalidDataException("Invalid rich clipboard data.");
                if (richFormat == LegacyClipboardData && Number(packet, "version") != 1) throw new InvalidDataException("Unsupported rich clipboard version; the draft is unchanged.");
                fragment = richFormat == RichClipboardData ? packet : packet["document"]?.AsObject() ?? throw new InvalidDataException("Missing clipboard document.");
                var source = richFormat == RichClipboardData ? null : String(packet, "library");
                var media = Leaves(fragment).SelectMany(b => (b["spans"] as JsonArray ?? []).OfType<JsonObject>()).Any(s => !s.ContainsKey("text"));
                if (PreparePastedFragment is not null) fragment = await PreparePastedFragment(fragment, source);
                else if (media && (source is null || source != (LibraryIdentity ?? ""))) throw new InvalidOperationException("Copy media into this library before pasting its rich fragment.");
                fragment = Clone(fragment); fragment.Remove("omarchy_clipboard"); Validate(fragment);
            }
            else if (!plainOnly && ImportHtml is not null && transfer.Contains(HtmlClipboardData))
            { var html = ClipboardString(await transfer.TryGetValueAsync(HtmlClipboardData), 4 * 1024 * 1024); fragment = ImportHtml(html); }
            else plain = await transfer.TryGetTextAsync();
            if (revision != Model.Revision || selection != Model.Selection) { _status.Text = "The draft or selection changed while reading the clipboard. Paste again at the intended position."; return; }
            if (fragment is not null) Execute(() => Model.PasteFragment(fragment)); else if (plain is not null) Execute(() => Model.InsertText(plain, autoformat: false));
        }
        catch (Exception error) { _status.Text = "Couldn’t paste; your draft is retained. " + error.Message; }
    }
    private static string ClipboardString(object? data, int limit)
    {
        if (data is byte[] bytes)
        { if (bytes.Length > limit) throw new InvalidDataException("Clipboard transfer exceeds its size limit."); return new UTF8Encoding(false, true).GetString(bytes); }
        if (data is string text && Encoding.UTF8.GetByteCount(text) <= limit) return text;
        throw new InvalidDataException("Unsupported or oversized rich clipboard transfer; the draft is unchanged.");
    }
    /// <summary>Call when the owning note session is evicted/closed, not when navigation detaches its visual.</summary>
    public void Dispose() => _images.Dispose();
    public void ReleaseResources() => Dispose();
}
