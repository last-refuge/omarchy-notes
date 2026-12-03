using global::Avalonia;
using global::Avalonia.Automation.Peers;
using global::Avalonia.Automation;
using global::Avalonia.Controls;
using global::Avalonia.FreeDesktop.AtSpi;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Avalonia.Editor;

public sealed partial class RichNoteEditor
{
    protected override AutomationPeer OnCreateAutomationPeer() => new EditorDocumentPeer(this);
    internal bool AutomationSelection(long revision, int anchor, int focus)
    {
        if (revision != Model.Revision || IsComposing || !IsEffectivelyEnabled || TopLevel.GetTopLevel(this) is null || AtSpiTextOffsets.ToScalar(Model.Text, anchor) < 0 || AtSpiTextOffsets.ToScalar(Model.Text, focus) < 0) return false;
        Model.Select(anchor, focus); FocusSelection(); return true;
    }
    internal bool AutomationReplace(long revision, int start, int end, string text)
    {
        if (end < start || !AutomationSelection(revision, start, end)) return false;
        Execute(() => Model.InsertText(text, autoformat: false)); return true;
    }
    internal Rect? AutomationBounds(long revision, int start, int end)
    {
        if (revision != Model.Revision || start < 0 || end < start || end > Model.Text.Length) return null;
        Rect? bounds = null; var root = TopLevel.GetTopLevel(this) as Visual; if (root is null) return null;
        foreach (var (id, box) in _views)
        {
            if (!Model.HasBlock(id) || box.RichPresenter is not { } presenter) continue;
            int global = Model.Global(new(id, 0)), length = (box.Text ?? "").Length;
            int a = Math.Max(start, global), b = Math.Min(end, global + length);
            if (a > b || a > global + length || b < global) continue;
            foreach (var rect in presenter.TextLayout.HitTestTextRange(a - global, b - a))
            {
                var origin = presenter.TranslatePoint(rect.Position, root);
                if (origin is null) continue;
                var next = new Rect(origin.Value, rect.Size); bounds = bounds?.Union(next) ?? next;
            }
            if (a == b)
            {
                var rect = presenter.TextLayout.HitTestTextPosition(a - global); var origin = presenter.TranslatePoint(rect.Position, root);
                if (origin.HasValue) { var next = new Rect(origin.Value, new Size(Math.Max(1, rect.Width), rect.Height)); bounds = bounds?.Union(next) ?? next; }
            }
        }
        return bounds;
    }
    internal (int Start, int End)? AutomationLine(long revision, int index)
    {
        if (revision != Model.Revision || index < 0 || index > Model.Text.Length) return null;
        var position = Model.Position(index);
        if (!_views.TryGetValue(position.BlockId, out var box) || box.RichPresenter is not { } presenter) return null;
        var layout = presenter.TextLayout; var line = layout.TextLines[layout.GetLineIndexFromCharacterIndex(position.Offset, false)];
        var start = Model.Global(new(position.BlockId, 0)) + line.FirstTextSourceIndex;
        int end = start + line.Length;
        // The document text joins leaves with a newline. Include that delimiter
        // in the final visual line so clients advancing by its end make progress.
        var text = Model.Text;
        if (end < text.Length && text[end] == '\n') end++;
        return (start, end);
    }
    internal int? AutomationPoint(long revision, Point rootPoint)
    {
        if (revision != Model.Revision || TopLevel.GetTopLevel(this) is not Visual root) return null;
        foreach (var (id, box) in _views)
        {
            if (!Model.HasBlock(id) || box.RichPresenter is not { } presenter) continue;
            var point = root.TranslatePoint(rootPoint, presenter); if (point is null || !new Rect(presenter.Bounds.Size).Contains(point.Value)) continue;
            var hit = presenter.TextLayout.HitTestPoint(point.Value);
            return Model.Global(new(id, hit.TextPosition));
        }
        return null;
    }
    internal bool AutomationReveal(long revision, int start, int end)
    {
        if (revision != Model.Revision || IsComposing || start < 0 || end < start || end > Model.Text.Length) return false;
        var position = Model.Position(start);
        if (!_topLevelIndex.TryGetValue(position.BlockId, out int index)) return false;
        _blocks.ScrollIntoView(index); UpdateLayout();
        return true;
    }
}

internal sealed partial class RichLeafTextBox
{
    internal long AutomationBindingGeneration { get; private set; }
    internal bool AutomationPeerCreated { get; private set; }
    internal void AutomationRebound() => AutomationBindingGeneration++;
    protected override AutomationPeer OnCreateAutomationPeer() { AutomationPeerCreated = true; return new EditorLeafPeer(this); }
}

internal abstract class EditorTextPeer(Control owner) : ControlAutomationPeer(owner), IAtSpiTextProvider
{
    private AtSpiTextSnapshot? previous;
    private bool pending;
    public event EventHandler<AtSpiTextChangedEventArgs>? TextChanged;
    public Func<bool>? TextEventsRequested { get; set; }
    public abstract bool IsReadOnly { get; }
    public bool IsMultiline => true;
    protected void Remember(AtSpiTextSnapshot snapshot) => previous ??= snapshot;
    protected void ScheduleTextChange()
    {
        if (TextChanged is null || TextEventsRequested?.Invoke() == false) { previous = null; return; }
        if (pending) return; pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            pending = false; var old = previous; var next = CaptureText(); previous = next;
            if (old != next) TextChanged?.Invoke(this, new(old ?? next, next, old is null));
        }, DispatcherPriority.Background);
    }
    protected override object? GetProviderCore(Type providerType) => providerType == typeof(IAtSpiTextProvider) ? this : base.GetProviderCore(providerType);
    public abstract AtSpiTextSnapshot CaptureText();
    public abstract bool SetTextSelection(long revision, int anchor, int focus);
    public abstract bool ReplaceText(long revision, int start, int end, string text);
    public abstract Rect? TextBounds(long revision, int start, int end);
    public abstract int? OffsetAtPoint(long revision, Point rootPoint);
    public abstract (int Start, int End)? TextLine(long revision, int index);
    public abstract bool ScrollTextIntoView(long revision, int start, int end);
}
internal sealed class EditorDocumentPeer : EditorTextPeer
{
    private readonly RichNoteEditor editor;
    public EditorDocumentPeer(RichNoteEditor owner) : base(owner)
    {
        editor = owner;
        owner.Model.Changed += (_, _) => ScheduleTextChange(); owner.Model.SelectionChanged += (_, _) => ScheduleTextChange();
    }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
    protected override string GetClassNameCore() => nameof(RichNoteEditor);
    protected override void SetFocusCore() => editor.FocusWriting();
    public override bool IsReadOnly => !editor.IsEffectivelyEnabled || TopLevel.GetTopLevel(editor) is null;
    public override AtSpiTextSnapshot CaptureText()
    {
        var snapshot = new AtSpiTextSnapshot(editor.Model.Text, editor.Model.Global(editor.Model.Selection.Anchor), editor.Model.Global(editor.Model.Selection.Head), editor.Model.Revision, IsReadOnly, editor.IsComposing);
        Remember(snapshot); return snapshot;
    }
    public override bool SetTextSelection(long revision,int anchor,int focus) => editor.AutomationSelection(revision,anchor,focus);
    public override bool ReplaceText(long revision,int start,int end,string text) => editor.AutomationReplace(revision,start,end,text);
    public override Rect? TextBounds(long revision,int start,int end) => editor.AutomationBounds(revision,start,end);
    public override int? OffsetAtPoint(long revision,Point point) => editor.AutomationPoint(revision,point);
    public override (int Start, int End)? TextLine(long revision,int index) => editor.AutomationLine(revision,index);
    public override bool ScrollTextIntoView(long revision,int start,int end) => editor.AutomationReveal(revision,start,end);
}
internal sealed class EditorLeafPeer : TextBoxAutomationPeer, IAtSpiTextProvider
{
    private readonly RichLeafTextBox box;
    private long token, observedRevision = -2, observedBinding = -2;
    private string observedId = "";
    private string BlockId => AutomationProperties.GetAutomationId(box)?.Replace("note-block-", "", StringComparison.Ordinal) ?? "";
    private AtSpiTextSnapshot? previous;
    private bool pending;
    private RichNoteEditor? Editor => box.GetVisualAncestors().OfType<RichNoteEditor>().FirstOrDefault();
    public EditorLeafPeer(RichLeafTextBox owner) : base(owner)
    {
        box = owner;
        // TextBox owns immutable text strings, so keeping this baseline does not copy
        // the document. The first key after a client attaches must retain its delta.
        previous = CaptureText();
        owner.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty || e.Property == TextBox.CaretIndexProperty || e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty)
            {
                if (TextChanged is null || TextEventsRequested?.Invoke() == false) { previous = CaptureText(); return; }
                if (pending) return; pending = true;
                Dispatcher.UIThread.Post(() => { pending = false; var old = previous; var next = CaptureText(); previous = next; if (old != next) TextChanged?.Invoke(this,new(old ?? next,next,old is null)); }, DispatcherPriority.Background);
            }
        };
    }
    protected override object? GetProviderCore(Type type) => type == typeof(IAtSpiTextProvider) ? this : base.GetProviderCore(type);
    protected override int GetHeadingLevelCore() => Editor is { } editor && editor.Model.HasBlock(BlockId) && String(editor.Model.Block(BlockId),"type") == "heading" ? Number(editor.Model.Block(BlockId),"level",1) : 0;
    public event EventHandler<AtSpiTextChangedEventArgs>? TextChanged;
    public Func<bool>? TextEventsRequested { get; set; }
    public new bool IsReadOnly => box.IsReadOnly || !box.IsEffectivelyEnabled || Editor is null;
    public bool IsMultiline => true;
    private long Token()
    {
        var revision = Editor?.Model.Revision ?? -1; var id = BlockId;
        if (revision != observedRevision || box.AutomationBindingGeneration != observedBinding || id != observedId)
        { observedRevision = revision; observedBinding = box.AutomationBindingGeneration; observedId = id; token++; }
        return token;
    }
    public AtSpiTextSnapshot CaptureText()
    {
        var editor = Editor; var text = box.Text ?? ""; int focus = Math.Clamp(box.CaretIndex,0,text.Length);
        int anchor = Math.Clamp(focus == box.SelectionStart ? box.SelectionEnd : box.SelectionStart,0,text.Length);
        var snapshot = new AtSpiTextSnapshot(text,anchor,focus,Token(),IsReadOnly,editor?.IsComposing ?? box.IsComposing);
        previous ??= snapshot; return snapshot;
    }
    private int? Start(long revision) { var editor=Editor;var id=BlockId;return editor is not null && Token()==revision && editor.Model.HasBlock(id) ? editor.Model.Global(new(id,0)) : null; }
    public bool SetTextSelection(long revision,int anchor,int focus) => Start(revision) is { } at && anchor>=0 && focus>=0 && anchor<=(box.Text?.Length??0) && focus<=(box.Text?.Length??0) && Editor!.AutomationSelection(Editor.Model.Revision,at+anchor,at+focus);
    public bool ReplaceText(long revision,int start,int end,string text) => Start(revision) is { } at && start>=0 && end>=start && end<=(box.Text?.Length??0) && Editor!.AutomationReplace(Editor.Model.Revision,at+start,at+end,text);
    public Rect? TextBounds(long revision,int start,int end) => Start(revision) is { } at ? Editor!.AutomationBounds(Editor.Model.Revision,at+start,at+end) : null;
    public int? OffsetAtPoint(long revision,Point point) => Start(revision) is { } at && Editor!.AutomationPoint(Editor.Model.Revision,point) is { } hit && hit>=at && hit<=at+(box.Text?.Length??0) ? hit-at : null;
    public (int Start,int End)? TextLine(long revision,int index)
    {
        if (Start(revision) is null || index < 0 || index > (box.Text?.Length ?? 0) || box.RichPresenter is not { } presenter) return null;
        var layout = presenter.TextLayout;
        var line = layout.TextLines[layout.GetLineIndexFromCharacterIndex(index, false)];
        return (line.FirstTextSourceIndex, Math.Min((box.Text ?? "").Length, line.FirstTextSourceIndex + line.Length));
    }
    public bool ScrollTextIntoView(long revision,int start,int end) => Start(revision) is { } at && Editor!.AutomationReveal(Editor.Model.Revision,at+start,at+end);

}

internal sealed class EditorAutomationTable(int rows,int columns) : Grid
{
    internal int Rows { get; }=rows;
    internal int Columns { get; }=columns;
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    private sealed class Peer(EditorAutomationTable table) : ControlAutomationPeer(table), IAtSpiTableProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Table;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        protected override object? GetProviderCore(Type type) => type==typeof(IAtSpiTableProvider)?this:base.GetProviderCore(type);
        public int RowCount=>table.Rows;
        public int ColumnCount=>table.Columns;
        public AutomationPeer? CellAt(int row,int col) => table.Children.OfType<EditorAutomationCell>().FirstOrDefault(c=>row>=GetRow(c)&&row<GetRow(c)+GetRowSpan(c)&&col>=GetColumn(c)&&col<GetColumn(c)+GetColumnSpan(c)) is { } cell ? GetOrCreate(cell):null;
    }
}
internal sealed class EditorAutomationCell(EditorAutomationTable table,int row,int column,int rowSpan,int columnSpan,bool rowHeader,bool columnHeader) : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this,table,row,column,rowSpan,columnSpan,rowHeader,columnHeader);
    private sealed class Peer(EditorAutomationCell cell,EditorAutomationTable table,int row,int column,int rowSpan,int columnSpan,bool rowHeader,bool columnHeader) : ControlAutomationPeer(cell),IAtSpiTableCellProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.DataItem;
        protected override bool IsControlElementCore()=>true;
        protected override bool IsContentElementCore()=>true;
        protected override object? GetProviderCore(Type type)=>type==typeof(IAtSpiTableCellProvider)?this:base.GetProviderCore(type);
        protected override bool IsKeyboardFocusableCore()=>true;
        protected override bool HasKeyboardFocusCore()=>cell.IsKeyboardFocusWithin;
        protected override void SetFocusCore()=>cell.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
        public int Row=>row;public int Column=>column;public int RowSpan=>rowSpan;public int ColumnSpan=>columnSpan;
        public bool IsRowHeader=>rowHeader;public bool IsColumnHeader=>columnHeader;
        public AutomationPeer Table=>GetOrCreate(table);
    }
}
