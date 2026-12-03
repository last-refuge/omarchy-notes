using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Automation.Provider;
using Avalonia.Controls.Utils;
using Avalonia.FreeDesktop.AtSpi.DBusXml;
using static Avalonia.FreeDesktop.AtSpi.AtSpiConstants;

namespace Avalonia.FreeDesktop.AtSpi.Handlers;

/// <summary>Text offsets on the wire are Unicode scalars; app providers use UTF-16 snapshots.</summary>
internal sealed class AtSpiTextHandler(AtSpiNode node) : IOrgA11yAtspiText
{
    private IAtSpiTextProvider? Provider => node.Peer.GetProvider<IAtSpiTextProvider>();
    private AtSpiTextSnapshot Capture() => Provider?.CaptureText() ?? new(node.Peer.GetProvider<IValueProvider>()?.Value ?? string.Empty, 0, 0, 0, true, false);
    public uint Version => TextVersion;
    public int CharacterCount => AtSpiTextOffsets.Count(Capture().Text);
    public int CaretOffset { get { var s = Capture(); return Math.Max(0, AtSpiTextOffsets.ToScalar(s.Text, s.Focus)); } }
    public ValueTask<string> GetTextAsync(int startOffset, int endOffset) => ValueTask.FromResult(AtSpiTextOffsets.Slice(Capture().Text, startOffset, endOffset));
    public ValueTask<int> GetCharacterAtOffsetAsync(int offset)
    {
        var text = Capture().Text; int at = AtSpiTextOffsets.ToUtf16(text, offset);
        return ValueTask.FromResult(at < 0 || at == text.Length ? -1 : Rune.GetRuneAt(text, at).Value);
    }
    public ValueTask<bool> SetCaretOffsetAsync(int offset) => ValueTask.FromResult(SetSelection(offset, offset));
    private bool SetSelection(int anchor, int focus)
    {
        var p = Provider; if (p is null) return false; var s = p.CaptureText();
        int a = AtSpiTextOffsets.ToUtf16(s.Text, anchor), b = AtSpiTextOffsets.ToUtf16(s.Text, focus);
        return a >= 0 && b >= 0 && !s.IsComposing && p.SetTextSelection(s.Revision, a, b);
    }
    public ValueTask<int> GetNSelectionsAsync() { var s = Capture(); return ValueTask.FromResult(s.Anchor == s.Focus ? 0 : 1); }
    public ValueTask<(int StartOffset, int EndOffset)> GetSelectionAsync(int selectionNum)
    {
        var s = Capture(); int a = AtSpiTextOffsets.ToScalar(s.Text, Math.Min(s.Anchor, s.Focus)), b = AtSpiTextOffsets.ToScalar(s.Text, Math.Max(s.Anchor, s.Focus));
        return ValueTask.FromResult(selectionNum == 0 && a >= 0 && b >= 0 && a != b ? (a, b) : (-1, -1));
    }
    public ValueTask<bool> AddSelectionAsync(int startOffset, int endOffset) => ValueTask.FromResult(SetSelection(startOffset, endOffset));
    public ValueTask<bool> RemoveSelectionAsync(int selectionNum) => ValueTask.FromResult(selectionNum == 0 && SetSelection(CaretOffset, CaretOffset));
    public ValueTask<bool> SetSelectionAsync(int selectionNum, int startOffset, int endOffset) => ValueTask.FromResult(selectionNum == 0 && SetSelection(startOffset, endOffset));

    private (string Text, int StartOffset, int EndOffset) Segment(int scalarOffset, uint granularity)
    {
        var snapshot = Capture(); var text = snapshot.Text; int at = AtSpiTextOffsets.ToUtf16(text, scalarOffset);
        if (at < 0) return (string.Empty, -1, -1);
        if (text.Length == 0) return (string.Empty, 0, 0);
        int start, end;
        if (granularity == 3 && Provider?.TextLine(snapshot.Revision, at) is { } line &&
            line.Start >= 0 && line.End >= line.Start && line.End <= text.Length &&
            AtSpiTextOffsets.ToScalar(text, line.Start) >= 0 && AtSpiTextOffsets.ToScalar(text, line.End) >= 0)
            return (text[line.Start..line.End], AtSpiTextOffsets.ToScalar(text, line.Start), AtSpiTextOffsets.ToScalar(text, line.End));
        if (at == text.Length && granularity is 0 or 1) return (string.Empty, scalarOffset, scalarOffset);
        if (granularity == 0) { start = at; end = at + Rune.GetRuneAt(text, at).Utf16SequenceLength; }
        else if (granularity == 1)
        {
            start = Math.Clamp(StringUtils.PreviousWord(text, at + 1), 0, at);
            end = Math.Clamp(StringUtils.NextWord(text, start), at + 1, text.Length);
            while (AtSpiTextOffsets.ToScalar(text, start) < 0) start--;
            while (AtSpiTextOffsets.ToScalar(text, end) < 0) end++;
        }
        else
        {
            // Hard line/paragraph boundaries; visual geometry is supplied separately by the editor.
            start = at == 0 ? -1 : text.LastIndexOf('\n', at - 1); start = start < 0 ? 0 : start + 1;
            end = text.IndexOf('\n', at); end = end < 0 ? text.Length : end + 1;
        }
        return (text[start..end], AtSpiTextOffsets.ToScalar(text, start), AtSpiTextOffsets.ToScalar(text, end));
    }
    public ValueTask<(string Text, int StartOffset, int EndOffset)> GetStringAtOffsetAsync(int offset, uint granularity) => ValueTask.FromResult(Segment(offset, granularity));
    public ValueTask<(string Text, int StartOffset, int EndOffset)> GetTextAtOffsetAsync(int offset, uint type) => ValueTask.FromResult(Segment(offset, type == 0 ? 0u : type <= 2 ? 1u : 3u));
    public ValueTask<(string Text, int StartOffset, int EndOffset)> GetTextBeforeOffsetAsync(int offset, uint type)
    {
        var current = Segment(offset, type == 0 ? 0u : type <= 2 ? 1u : 3u);
        return ValueTask.FromResult(current.StartOffset <= 0 ? (string.Empty, 0, 0) : Segment(current.StartOffset - 1, type == 0 ? 0u : type <= 2 ? 1u : 3u));
    }
    public ValueTask<(string Text, int StartOffset, int EndOffset)> GetTextAfterOffsetAsync(int offset, uint type)
    {
        var current = Segment(offset, type == 0 ? 0u : type <= 2 ? 1u : 3u);
        return ValueTask.FromResult(Segment(current.EndOffset, type == 0 ? 0u : type <= 2 ? 1u : 3u));
    }
    private Rect? Bounds(int start, int end)
    {
        var p = Provider; if (p is null) return null; var s = p.CaptureText();
        int a = AtSpiTextOffsets.ToUtf16(s.Text, start), b = AtSpiTextOffsets.ToUtf16(s.Text, end);
        if (a < 0 || b < a) return null;
        var bounds = p.TextBounds(s.Revision, a, b); if (bounds is null) return null;
        var root = node.Server.TryGetAttachedNode(node.Peer.GetVisualRoot()) as RootAtSpiNode;
        return root?.ToScreen(bounds.Value) ?? bounds;
    }
    private (int X, int Y, int Width, int Height) Extents(Rect? bounds, uint coords)
    {
        if (bounds is null) return (0, 0, 0, 0);
        var r = AtSpiCoordinateHelper.TranslateRect(node, bounds.Value, coords);
        return ((int)Math.Floor(r.X), (int)Math.Floor(r.Y), (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height));
    }
    public ValueTask<(int X, int Y, int Width, int Height)> GetCharacterExtentsAsync(int offset, uint coordType) => ValueTask.FromResult(Extents(Bounds(offset, Math.Min(CharacterCount, offset + 1)), coordType));
    public ValueTask<(int X, int Y, int Width, int Height)> GetRangeExtentsAsync(int startOffset, int endOffset, uint coordType) => ValueTask.FromResult(Extents(Bounds(startOffset, endOffset), coordType));
    public ValueTask<int> GetOffsetAtPointAsync(int x, int y, uint coordType)
    {
        var p = Provider; if (p is null) return ValueTask.FromResult(-1); var s = p.CaptureText();
        var origin = coordType == 1 ? AtSpiCoordinateHelper.GetWindowRect(node) : coordType == 2 ? AtSpiCoordinateHelper.GetParentScreenRect(node) : default;
        var root = node.Server.TryGetAttachedNode(node.Peer.GetVisualRoot()) as RootAtSpiNode;
        var point = root?.PointToClient(new PixelPoint((int)origin.X + x, (int)origin.Y + y)) ?? new Point(origin.X + x, origin.Y + y);
        var offset = p.OffsetAtPoint(s.Revision, point);
        return ValueTask.FromResult(offset.HasValue ? AtSpiTextOffsets.ToScalar(s.Text, offset.Value) : -1);
    }
    public ValueTask<bool> ScrollSubstringToAsync(int startOffset, int endOffset, uint type)
    {
        var p = Provider; if (p is null) return ValueTask.FromResult(false); var s = p.CaptureText();
        int a = AtSpiTextOffsets.ToUtf16(s.Text, startOffset), b = AtSpiTextOffsets.ToUtf16(s.Text, endOffset);
        return ValueTask.FromResult(a >= 0 && b >= a && p.ScrollTextIntoView(s.Revision, a, b));
    }
    public ValueTask<bool> ScrollSubstringToPointAsync(int startOffset, int endOffset, uint coordType, int x, int y) => ValueTask.FromResult(false);
    public ValueTask<List<AtSpiTextRange>> GetBoundedRangesAsync(int x, int y, int width, int height, uint coordType, uint xClipType, uint yClipType) => ValueTask.FromResult(new List<AtSpiTextRange>());
    public ValueTask<string> GetAttributeValueAsync(int offset, string attributeName) => ValueTask.FromResult(string.Empty);
    public ValueTask<(AtSpiAttributeSet Attributes, int StartOffset, int EndOffset)> GetAttributesAsync(int offset) => ValueTask.FromResult((new AtSpiAttributeSet(), 0, CharacterCount));
    public ValueTask<AtSpiAttributeSet> GetDefaultAttributesAsync() => ValueTask.FromResult(new AtSpiAttributeSet());
    public ValueTask<(AtSpiAttributeSet Attributes, int StartOffset, int EndOffset)> GetAttributeRunAsync(int offset, bool includeDefaults) => GetAttributesAsync(offset);
    public ValueTask<AtSpiAttributeSet> GetDefaultAttributeSetAsync() => GetDefaultAttributesAsync();
}
