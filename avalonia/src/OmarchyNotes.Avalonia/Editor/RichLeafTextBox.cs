using System.Text.Json.Nodes;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Documents;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.Controls.Primitives;
using global::Avalonia.Controls.Templates;
using global::Avalonia.Data;
using global::Avalonia.Media;
using global::Avalonia.Media.TextFormatting;
using global::Avalonia.Utilities;
using static OmarchyNotes.Avalonia.Editor.EditorDocument;

namespace OmarchyNotes.Avalonia.Editor;

internal static class EditorPalette
{
    public static bool DarkInk(IBrush? foreground) => foreground is ISolidColorBrush ink && (ink.Color.R * 299 + ink.Color.G * 587 + ink.Color.B * 114) < 128000;
    public static IBrush Link(IBrush? foreground) => new SolidColorBrush(Color.Parse(DarkInk(foreground) ? "#1E588A" : "#6FA9E8"));
    public static IBrush Highlight(IBrush? foreground) => new SolidColorBrush(Color.Parse(DarkInk(foreground) ? "#F4E5B1" : "#665922"));
    public static IBrush Header(IBrush? foreground)
    {
        var color = foreground is ISolidColorBrush ink ? ink.Color : Color.Parse("#E7E4D9");
        return new SolidColorBrush(Color.FromArgb(24, color.R, color.G, color.B));
    }
}

/// <summary>Native TextBox editing/IME/automation, with rich runs in its actual text presenter.</summary>
internal sealed partial class RichLeafTextBox : TextBox
{
    public required Func<JsonObject> BlockProvider { get; init; }
    public RichRunPresenter? RichPresenter { get; private set; }
    public bool IsComposing => !string.IsNullOrEmpty(RichPresenter?.PreeditText);
    public event EventHandler? CompositionChanged;
    public RichLeafTextBox()
    {
        AcceptsReturn = true; AcceptsTab = false; IsUndoEnabled = false;
        TextWrapping = TextWrapping.Wrap; BorderThickness = new Thickness(0); Padding = new Thickness(2, 3);
        Background = Brushes.Transparent; ClearSelectionOnLostFocus = false;
        HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch;
        VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Top;
        Template = new FuncControlTemplate<RichLeafTextBox>((owner, scope) =>
        {
            var presenter = new RichRunPresenter { Name = "PART_TextPresenter", BlockProvider = () => owner.BlockProvider(), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top };
            scope.Register("PART_TextPresenter", presenter);
            void Bind<T>(AvaloniaProperty<T> target, string source, BindingMode mode = BindingMode.OneWay) => presenter.Bind(target, new Binding(source) { Source = owner, Mode = mode });
            Bind(TextPresenter.TextProperty, nameof(Text));
            // TextBox moves its presenter before it updates SelectionEnd for a
            // Shift-arrow. Feeding that intermediate caret back into TextBox
            // invokes OnCaretIndexChanged and collapses the anchor prematurely.
            // As in the stock template, TextBox owns these properties.
            Bind(TextPresenter.CaretIndexProperty, nameof(CaretIndex));
            Bind(TextPresenter.SelectionStartProperty, nameof(SelectionStart));
            Bind(TextPresenter.SelectionEndProperty, nameof(SelectionEnd));
            Bind(TextPresenter.TextWrappingProperty, nameof(TextWrapping));
            Bind(TextPresenter.TextAlignmentProperty, nameof(TextAlignment));
            Bind(TextPresenter.SelectionBrushProperty, nameof(SelectionBrush));
            Bind(TextPresenter.SelectionForegroundBrushProperty, nameof(SelectionForegroundBrush));
            Bind(TextPresenter.CaretBrushProperty, nameof(CaretBrush));
            Bind(TextPresenter.CaretBlinkIntervalProperty, nameof(CaretBlinkInterval));
            Bind(TextElement.FontFamilyProperty, nameof(FontFamily));
            Bind(TextElement.FontSizeProperty, nameof(FontSize));
            Bind(TextElement.FontStyleProperty, nameof(FontStyle));
            Bind(TextElement.FontWeightProperty, nameof(FontWeight));
            Bind(TextElement.ForegroundProperty, nameof(Foreground));
            return new Border { Padding = owner.Padding, Background = Brushes.Transparent, Child = presenter };
        });
    }
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (RichPresenter is not null) RichPresenter.PropertyChanged -= PresenterChanged;
        base.OnApplyTemplate(e);
        RichPresenter = e.NameScope.Find<RichRunPresenter>("PART_TextPresenter");
        if (RichPresenter is not null) RichPresenter.PropertyChanged += PresenterChanged;
    }
    private void PresenterChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextPresenter.PreeditTextProperty) CompositionChanged?.Invoke(this, EventArgs.Empty);
    }
    public void RefreshRuns() => RichPresenter?.RefreshRuns();
}

internal sealed class RichRunPresenter : TextPresenter
{
    public required Func<JsonObject> BlockProvider { get; init; }
    private Size _layoutConstraint = new(double.PositiveInfinity, double.PositiveInfinity);
    private JsonNode? _layoutSpans;
    private readonly TextRunCache _shapingCache = new();
    private ShapingKey? _shapingKey;
    private readonly record struct ShapingKey(string Text, JsonNode? Spans, Typeface Typeface, double Size, IBrush? Foreground,
        IBrush? SelectionForeground, int SelectionStart, int SelectionEnd, string Preedit, int PreeditCaret, FlowDirection Direction, double Spacing, object? Features);
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _shapingCache.Invalidate(); _shapingKey = null;
        base.OnDetachedFromVisualTree(e);
    }
    public void RefreshRuns()
    {
        if (!ReferenceEquals(_layoutSpans, BlockProvider()["spans"])) InvalidateTextLayout();
    }
    protected override Size MeasureOverride(Size availableSize) { _layoutConstraint = availableSize; return base.MeasureOverride(availableSize); }
    protected override Size ArrangeOverride(Size finalSize) { _layoutConstraint = finalSize; return base.ArrangeOverride(finalSize); }
    protected override TextLayout CreateTextLayout()
    {
        var raw = Text ?? ""; var preedit = PreeditText ?? ""; var caret = Math.Clamp(CaretIndex, 0, raw.Length);
        var text = raw.Insert(caret, preedit);
        var spans = BlockProvider()["spans"] as JsonArray ?? [];
        var key = new ShapingKey(raw, spans, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground,
            ShowSelectionHighlight ? SelectionForegroundBrush : null, SelectionStart == SelectionEnd ? -1 : SelectionStart, SelectionStart == SelectionEnd ? -1 : SelectionEnd, preedit, preedit.Length == 0 ? -1 : caret, FlowDirection, LetterSpacing, FontFeatures);
        if (_shapingKey != key) { _shapingCache.Invalidate(); _shapingKey = key; }
        _layoutSpans = spans;
        var runs = new List<(int Start, int End, JsonObject Style)>(); var offset = 0;
        foreach (var span in spans.OfType<JsonObject>()) { var end = offset + SpanText(span).Length; runs.Add((offset, end, span)); offset = end; }
        var cuts = new SortedSet<int> { 0, text.Length };
        if (preedit.Length > 0) { cuts.Add(caret); cuts.Add(caret + preedit.Length); }
        foreach (var run in runs) { cuts.Add(run.Start <= caret ? run.Start : run.Start + preedit.Length); cuts.Add(run.End <= caret ? run.End : run.End + preedit.Length); }
        var a = Math.Min(SelectionStart, SelectionEnd); var b = Math.Max(SelectionStart, SelectionEnd);
        if (preedit.Length == 0 && a != b) { cuts.Add(Math.Clamp(a, 0, text.Length)); cuts.Add(Math.Clamp(b, 0, text.Length)); }
        var points = cuts.Where(x => x >= 0 && x <= text.Length).ToArray();
        var overrides = new List<ValueSpan<TextRunProperties>>();
        for (var i = 0; i + 1 < points.Length; i++)
        {
            var start = points[i]; var length = points[i + 1] - start; if (length == 0) continue;
            var composing = preedit.Length > 0 && start >= caret && start < caret + preedit.Length;
            var source = composing ? caret : start > caret ? start - preedit.Length : start;
            var span = runs.FirstOrDefault(r => source >= r.Start && source < r.End).Style ?? new JsonObject();
            var decorations = new TextDecorationCollection();
            if (HasMark(span, "underline") || String(span, "href").Length > 0 || composing) decorations.AddRange(TextDecorations.Underline);
            if (HasMark(span, "strikethrough")) decorations.AddRange(TextDecorations.Strikethrough);
            var foreground = String(span, "href").Length > 0 ? EditorPalette.Link(Foreground) : Foreground;
            if (ShowSelectionHighlight && start >= a && start < b && SelectionForegroundBrush is not null && preedit.Length == 0) foreground = SelectionForegroundBrush;
            var family = HasMark(span, "code") ? new FontFamily("monospace") : FontFamily;
            var typeface = new Typeface(family, HasMark(span, "italic") ? FontStyle.Italic : FontStyle,
                HasMark(span, "bold") ? FontWeight.Bold : FontWeight, FontStretch);
            var properties = new GenericTextRunProperties(typeface, FontSize, fontFeatures: FontFeatures,
                textDecorations: decorations, foregroundBrush: foreground,
                backgroundBrush: HasMark(span, "highlight") ? EditorPalette.Highlight(Foreground) : null);
            overrides.Add(new(start, length, properties));
        }
        var width = _layoutConstraint.Width > 0 ? _layoutConstraint.Width : double.PositiveInfinity;
        return new TextLayout(text, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
            FontSize, Foreground, TextAlignment, TextWrapping, fontFeatures: FontFeatures,
            maxWidth: width, maxHeight: double.PositiveInfinity, textStyleOverrides: overrides,
            flowDirection: FlowDirection, lineHeight: LineHeight, letterSpacing: LetterSpacing, textRunCache: _shapingCache);
    }
}
