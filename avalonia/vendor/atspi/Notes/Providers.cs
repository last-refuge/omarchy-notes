using System;
using Avalonia.Automation.Peers;

namespace Avalonia.FreeDesktop.AtSpi;

/// <summary>Immutable committed-text view. Positions are .NET UTF-16; wire offsets are Unicode scalars.</summary>
public sealed record AtSpiTextSnapshot(string Text, int Anchor, int Focus, long Revision, bool IsReadOnly, bool IsComposing);
public sealed class AtSpiTextChangedEventArgs(AtSpiTextSnapshot before, AtSpiTextSnapshot after, bool initial = false) : EventArgs
{
    public AtSpiTextSnapshot Before { get; } = before;
    public AtSpiTextSnapshot After { get; } = after;
    public bool IsInitial { get; } = initial;
}
/// <summary>Optional app peer contract; actions must reject stale revisions and active composition.</summary>
public interface IAtSpiTextProvider
{
    bool IsReadOnly { get; }
    bool IsMultiline => false;
    Func<bool>? TextEventsRequested { get; set; }
    AtSpiTextSnapshot CaptureText();
    bool SetTextSelection(long revision, int anchor, int focus);
    bool ReplaceText(long revision, int start, int end, string text);
    Rect? TextBounds(long revision, int start, int end);
    (int Start, int End)? TextLine(long revision, int index) => null;
    int? OffsetAtPoint(long revision, Point rootPoint);
    bool ScrollTextIntoView(long revision, int start, int end);
    event EventHandler<AtSpiTextChangedEventArgs>? TextChanged;
}
public interface IAtSpiTableProvider
{
    int RowCount { get; }
    int ColumnCount { get; }
    AutomationPeer? CellAt(int row, int column);
}
public interface IAtSpiTableCellProvider
{
    int Row { get; }
    int Column { get; }
    int RowSpan { get; }
    int ColumnSpan { get; }
    bool IsRowHeader { get; }
    bool IsColumnHeader { get; }
    AutomationPeer Table { get; }
}
