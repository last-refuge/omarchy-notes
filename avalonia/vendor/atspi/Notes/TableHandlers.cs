using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation.Peers;
using Avalonia.FreeDesktop.AtSpi.DBusXml;
namespace Avalonia.FreeDesktop.AtSpi.Handlers;
internal sealed class AtSpiTableHandler(AtSpiNode node, IAtSpiTableProvider table) : IOrgA11yAtspiTable
{
    public uint Version => 1;
    public int NRows => table.RowCount;
    public int NColumns => table.ColumnCount;
    public AtSpiObjectReference Caption => node.Server.GetNullReference();
    public AtSpiObjectReference Summary => node.Server.GetNullReference();
    public int NSelectedRows => 0;
    public int NSelectedColumns => 0;
    private AutomationPeer? Cell(int r,int c) => r>=0 && c>=0 && r<NRows && c<NColumns ? table.CellAt(r,c) : null;
    private AtSpiObjectReference Reference(AutomationPeer? peer) { node.EnsureChildren(); return node.Server.GetReference(node.Server.TryGetAttachedNode(peer)); }
    private IAtSpiTableCellProvider? Metadata(int index) => node.EnsureChildren().ElementAtOrDefault(index)?.Peer.GetProvider<IAtSpiTableCellProvider>();
    public ValueTask<AtSpiObjectReference> GetAccessibleAtAsync(int row,int column) => ValueTask.FromResult(Reference(Cell(row,column)));
    public ValueTask<int> GetIndexAtAsync(int row,int column) { var p=Cell(row,column); return ValueTask.FromResult(p is null ? -1 : node.EnsureChildren().ToList().FindIndex(n=>ReferenceEquals(n.Peer,p))); }
    public ValueTask<int> GetRowAtIndexAsync(int index) => ValueTask.FromResult(Metadata(index)?.Row ?? -1);
    public ValueTask<int> GetColumnAtIndexAsync(int index) => ValueTask.FromResult(Metadata(index)?.Column ?? -1);
    public ValueTask<string> GetRowDescriptionAsync(int row) => ValueTask.FromResult(row>=0&&row<NRows ? $"Row {row+1}" : string.Empty);
    public ValueTask<string> GetColumnDescriptionAsync(int column) => ValueTask.FromResult(column>=0&&column<NColumns ? $"Column {column+1}" : string.Empty);
    public ValueTask<int> GetRowExtentAtAsync(int row,int column) => ValueTask.FromResult(Cell(row,column)?.GetProvider<IAtSpiTableCellProvider>()?.RowSpan ?? 0);
    public ValueTask<int> GetColumnExtentAtAsync(int row,int column) => ValueTask.FromResult(Cell(row,column)?.GetProvider<IAtSpiTableCellProvider>()?.ColumnSpan ?? 0);
    public ValueTask<AtSpiObjectReference> GetRowHeaderAsync(int row) => ValueTask.FromResult(Reference(Enumerable.Range(0,NColumns).Select(c=>Cell(row,c)).FirstOrDefault(p=>p?.GetProvider<IAtSpiTableCellProvider>()?.IsRowHeader==true)));
    public ValueTask<AtSpiObjectReference> GetColumnHeaderAsync(int column) => ValueTask.FromResult(Reference(Enumerable.Range(0,NRows).Select(r=>Cell(r,column)).FirstOrDefault(p=>p?.GetProvider<IAtSpiTableCellProvider>()?.IsColumnHeader==true)));
    public ValueTask<List<int>> GetSelectedRowsAsync() => ValueTask.FromResult(new List<int>());
    public ValueTask<List<int>> GetSelectedColumnsAsync() => ValueTask.FromResult(new List<int>());
    public ValueTask<bool> IsRowSelectedAsync(int row) => ValueTask.FromResult(false);
    public ValueTask<bool> IsColumnSelectedAsync(int column) => ValueTask.FromResult(false);
    public ValueTask<bool> IsSelectedAsync(int row,int column) => ValueTask.FromResult(false);
    public ValueTask<bool> AddRowSelectionAsync(int row) => ValueTask.FromResult(false);
    public ValueTask<bool> AddColumnSelectionAsync(int column) => ValueTask.FromResult(false);
    public ValueTask<bool> RemoveRowSelectionAsync(int row) => ValueTask.FromResult(false);
    public ValueTask<bool> RemoveColumnSelectionAsync(int column) => ValueTask.FromResult(false);
    public ValueTask<(bool Success,int Row,int Column,int RowSpan,int ColumnSpan,bool Selected)> GetRowColumnExtentsAtIndexAsync(int index)
    { var c=Metadata(index);return ValueTask.FromResult(c is null ? (false,-1,-1,0,0,false) : (true,c.Row,c.Column,c.RowSpan,c.ColumnSpan,false)); }
}
internal sealed class AtSpiTableCellHandler(AtSpiNode node,IAtSpiTableCellProvider cell) : IOrgA11yAtspiTableCell
{
    public uint Version => 1;
    public int RowSpan => cell.RowSpan;
    public int ColumnSpan => cell.ColumnSpan;
    public AtSpiCellPosition Position => new(cell.Row,cell.Column);
    public AtSpiObjectReference Table => node.Server.GetReference(node.Server.TryGetAttachedNode(cell.Table));
    public ValueTask<(bool Success,int Row,int Column,int RowSpan,int ColumnSpan)> GetRowColumnSpanAsync() => ValueTask.FromResult((true,cell.Row,cell.Column,cell.RowSpan,cell.ColumnSpan));
    private List<AtSpiObjectReference> Headers(bool row)
    {
        if(cell.Table.GetProvider<IAtSpiTableProvider>() is not {} table)return [];
        var peers=Enumerable.Range(0,row?table.ColumnCount:table.RowCount).Select(i=>table.CellAt(row?cell.Row:i,row?i:cell.Column)).Where(p=>p is not null && (row?p.GetProvider<IAtSpiTableCellProvider>()?.IsRowHeader:p.GetProvider<IAtSpiTableCellProvider>()?.IsColumnHeader)==true).Distinct();
        return peers.Select(p=>node.Server.GetReference(node.Server.TryGetAttachedNode(p))).ToList();
    }
    public ValueTask<List<AtSpiObjectReference>> GetRowHeaderCellsAsync() => ValueTask.FromResult(Headers(true));
    public ValueTask<List<AtSpiObjectReference>> GetColumnHeaderCellsAsync() => ValueTask.FromResult(Headers(false));
}
