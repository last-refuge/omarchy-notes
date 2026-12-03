using System.Reflection;
using System.Text;
using global::Avalonia;
using global::Avalonia.Automation.Peers;
using global::Avalonia.Controls;
using global::Avalonia.Controls.Presenters;
using global::Avalonia.FreeDesktop.AtSpi;
using global::Avalonia.Headless;
using global::Avalonia.Headless.XUnit;
using global::Avalonia.Input;
using global::Avalonia.Media;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;
using OmarchyNotes.Avalonia.Editor;
using Xunit;
using Doc=OmarchyNotes.Avalonia.Editor.EditorDocument;
namespace OmarchyNotes.Editor.Tests;

public sealed class EditorAutomationTests
{
    private static (Window Window,RichNoteEditor Editor,AutomationPeer Peer,IAtSpiTextProvider Provider) Open(string text)
    {
        var editor=new RichNoteEditor { Document=Doc.Create(text),WritingFontFamily=FontFamily.Default };
        var window=new Window { Width=800,Height=650,Content=editor };window.Show();editor.FocusWriting();window.UpdateLayout();Dispatcher.UIThread.RunJobs();
        var peer=Peer(editor);return(window,editor,peer,Assert.IsAssignableFrom<IAtSpiTextProvider>(peer.GetProvider<IAtSpiTextProvider>()));
    }
    private static AutomationPeer Peer(Control control) => (AutomationPeer)typeof(Control).GetMethod("GetOrCreateAutomationPeer",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!.Invoke(control,null)!;
    private static object Handler(AutomationPeer peer,string name,params object[] extra)
    {
        var assembly=typeof(IAtSpiTextProvider).Assembly;
        var server=Activator.CreateInstance(assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiServer")!,true)!;
        var node=assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiNode")!.GetMethod("Create",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[peer,server]);
        return Activator.CreateInstance(assembly.GetType("Avalonia.FreeDesktop.AtSpi.Handlers."+name)!,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new object?[] { node }.Concat(extra).ToArray(),null)!;
    }
    private static T Read<T>(object target,string property)=>(T)target.GetType().GetProperty(property)!.GetValue(target)!;
    private static ValueTask<T> Call<T>(object target,string method,params object[] arguments)=>(ValueTask<T>)target.GetType().GetMethod(method)!.Invoke(target,arguments)!;
    private static (List<(string Kind,int Offset,int Length,string Text)> Changes,List<int> Carets,int Selections) Events(AtSpiTextChangedEventArgs change)
    {
        var changes=new List<(string,int,int,string)>();var carets=new List<int>();int selections=0;
        typeof(IAtSpiTextProvider).Assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiTextEvents")!
            .GetMethod("Dispatch",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,
            [change,(Action<string,int,int,string>)((kind,offset,length,text)=>changes.Add((kind,offset,length,text))),
                (Action<int>)(offset=>carets.Add(offset)),(Action)(()=>selections++)]);
        return(changes,carets,selections);
    }
    [Fact]
    public void WireEventsDistinguishCaretNavigationSelectionAndScalarTextReplacement()
    {
        var before=new AtSpiTextSnapshot("a😀b",1,1,0,false,false);
        var moved=before with { Anchor=3,Focus=3 };
        var events=Events(new(before,moved));Assert.Empty(events.Changes);Assert.Equal([2],events.Carets);Assert.Equal(0,events.Selections);
        var selected=moved with { Anchor=1 };
        Assert.Equal(1,Events(new(moved,selected)).Selections);Assert.Equal(1,Events(new(selected,moved)).Selections);
        var edited=moved with { Text="a🌍b",Revision=1 };
        events=Events(new(moved,edited));Assert.Equal(new[]{("delete",1,1,"😀"),("insert",1,1,"🌍")},events.Changes);Assert.Equal([2],events.Carets);Assert.Equal(0,events.Selections);
    }
    [AvaloniaFact]
    public void FocusedLeafRetainsFirstKeyDeltaAndReportsNavigationWithoutFalseSelection()
    {
        var(window,editor,document,_)=Open("first paragraph\nsecond");try
        {
            var box=window.GetVisualDescendants().OfType<TextBox>().First(b=>b.Text=="first paragraph");
            var peer=Peer(box);Assert.True(peer.HasKeyboardFocus());Assert.False(document.HasKeyboardFocus());
            var provider=peer.GetProvider<IAtSpiTextProvider>()!;var changes=new List<AtSpiTextChangedEventArgs>();
            provider.TextEventsRequested=()=>true;provider.TextChanged+=(_,e)=>changes.Add(e);
            // No CaptureText query primes the provider before the first actual input.
            window.KeyTextInput("Z");Dispatcher.UIThread.RunJobs();
            var inserted=Assert.Single(changes,c=>c.Before.Text!=c.After.Text);
            Assert.Equal("first paragraph",inserted.Before.Text);Assert.Equal("Zfirst paragraph",inserted.After.Text);
            Assert.Equal(("insert",0,1,"Z"),Assert.Single(Events(inserted).Changes));
            changes.Clear();window.KeyPressQwerty(PhysicalKey.ArrowRight,RawInputModifiers.None);window.KeyReleaseQwerty(PhysicalKey.ArrowRight,RawInputModifiers.None);Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(changes);Assert.All(changes,c=>Assert.Equal(0,Events(c).Selections));
            Assert.Contains(changes,c=>Events(c).Carets.Count==1);
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [AvaloniaFact]
    public async Task WrappedLeafLineQueriesUseLocalLayoutIncludingItsEndBeforeTheNextBlock()
    {
        var text=string.Join(" ",Enumerable.Repeat("A😀 wrapped words",24));
        var(window,editor,_,_)=Open(text+"\nsecond block");try
        {
            window.Width=360;window.UpdateLayout();Dispatcher.UIThread.RunJobs();
            var box=window.GetVisualDescendants().OfType<TextBox>().First(b=>b.Text==text);var peer=Peer(box);
            var provider=peer.GetProvider<IAtSpiTextProvider>()!;Assert.True(provider.IsMultiline);
            var handler=Handler(peer,"AtSpiTextHandler");var first=await Call<(string,int,int)>(handler,"GetStringAtOffsetAsync",0,3u);
            Assert.NotEmpty(first.Item1);Assert.True(first.Item3<AtSpiTextOffsets.Count(text));
            Assert.Equal(first.Item1,await Call<string>(handler,"GetTextAsync",first.Item2,first.Item3));
            var last=await Call<(string,int,int)>(handler,"GetStringAtOffsetAsync",AtSpiTextOffsets.Count(text),3u);
            Assert.NotEmpty(last.Item1);Assert.Equal(AtSpiTextOffsets.Count(text),last.Item3);Assert.True(last.Item2<last.Item3);
            var assembly=typeof(IAtSpiTextProvider).Assembly;var server=Activator.CreateInstance(assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiServer")!,true)!;
            var node=assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiNode")!.GetMethod("Create",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[peer,server])!;
            var states=(List<uint>)node.GetType().GetMethod("ComputeStates")!.Invoke(node,null)!;
            Assert.NotEqual(0u,states[0]&(1u<<17));Assert.Equal(0u,states[0]&(1u<<26));
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [AvaloniaFact]
    public async Task DocumentLinesIncludeSeparatorsSoReadingAdvancesAcrossEmptyAndNonemptyBlocks()
    {
        var(window,editor,peer,_)=Open("\nA😀B\nlast");try
        {
            var handler=Handler(peer,"AtSpiTextHandler");int offset=0;var lines=new List<string>();
            while(offset<AtSpiTextOffsets.Count(editor.Model.Text))
            {
                var line=await Call<(string,int,int)>(handler,"GetStringAtOffsetAsync",offset,3u);
                Assert.Equal(offset,line.Item2);Assert.True(line.Item3>offset);lines.Add(line.Item1);offset=line.Item3;
            }
            Assert.Equal(new[]{"\n","A😀B\n","last"},lines);
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [Fact]
    public void ScalarConversionsRoundTripSupplementaryCombiningAndZwjWithoutSurrogateSplits()
    {
        const string text="é😀👩‍👩‍👧‍👦 العربية 日本語";int count=text.EnumerateRunes().Count();Assert.Equal(count,AtSpiTextOffsets.Count(text));
        for(int i=0;i<=count;i++)Assert.Equal(i,AtSpiTextOffsets.ToScalar(text,AtSpiTextOffsets.ToUtf16(text,i)));
        Assert.Equal(-1,AtSpiTextOffsets.ToScalar("😀",1));Assert.Equal("😀",AtSpiTextOffsets.Slice("a😀b",1,2));Assert.Equal(-1,AtSpiTextOffsets.ToUtf16(text,count+1));
    }
    [AvaloniaFact]
    public async Task RealBridgeTextHandlerReportsDocumentCaretSelectionAndUnicodeScalarOffsets()
    {
        const string text="é😀 family 👩‍👩‍👧‍👦\nsecond";var(window,editor,peer,provider)=Open(text);
        try
        {
            var handler=Handler(peer,"AtSpiTextHandler");Assert.Equal(AutomationControlType.Document,peer.GetAutomationControlType());
            Assert.Equal(text.EnumerateRunes().Count(),Read<int>(handler,"CharacterCount"));Assert.Equal(text,await Call<string>(handler,"GetTextAsync",0,-1));
            Assert.Equal(0x1f600,await Call<int>(handler,"GetCharacterAtOffsetAsync",2));Assert.Equal("😀",await Call<string>(handler,"GetTextAsync",2,3));
            Assert.True(await Call<bool>(handler,"SetSelectionAsync",0,3,AtSpiTextOffsets.Count(text)));
            var selected=await Call<(int,int)>(handler,"GetSelectionAsync",0);Assert.Equal((3,AtSpiTextOffsets.Count(text)),selected);
            Assert.Equal(1,await Call<int>(handler,"GetNSelectionsAsync"));Assert.Equal(text.Length,editor.Model.Global(editor.Model.Selection.Head));
            Assert.True(await Call<bool>(handler,"SetCaretOffsetAsync",2));Assert.Equal(2,Read<int>(handler,"CaretOffset"));Assert.Equal(2,editor.Model.Selection.Head.Offset);Assert.Equal(0,await Call<int>(handler,"GetNSelectionsAsync"));
            Assert.False(await Call<bool>(handler,"SetCaretOffsetAsync",AtSpiTextOffsets.Count(text)+1));Assert.Equal(text,provider.CaptureText().Text);
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [AvaloniaFact]
    public async Task AccessibilityEditsUseTheStructuredModelAndRejectStaleRevisionOrPreedit()
    {
        var(window,editor,peer,provider)=Open("alpha 😀 beta");try
        {
            editor.Model.Select(0,5);editor.ToggleMark("bold");editor.Model.Select(0,0);var snapshot=provider.CaptureText();
            var changes=new List<AtSpiTextChangedEventArgs>();provider.TextChanged+=(_,e)=>changes.Add(e);
            var handler=Handler(peer,"AtSpiEditableTextHandler");Assert.True(await Call<bool>(handler,"InsertTextAsync",6,"🌍",4));Dispatcher.UIThread.RunJobs();
            Assert.Equal("alpha 🌍😀 beta",editor.Model.Text);Assert.False(await Call<bool>(handler,"InsertTextAsync",0,"😀",1));Assert.True(Doc.HasMark(editor.Document["blocks"]![0]!["spans"]![0]!.AsObject(),"bold"));Assert.NotEmpty(changes);Assert.Equal("alpha 😀 beta",changes[0].Before.Text);
            Assert.False(provider.ReplaceText(snapshot.Revision,0,1,"stale"));editor.Undo();Assert.Equal("alpha 😀 beta",editor.Model.Text);
            var presenter=Assert.Single(window.GetVisualDescendants().OfType<TextPresenter>());presenter.PreeditText="ni";Assert.True(editor.IsComposing);
            Assert.False(await Call<bool>(handler,"InsertTextAsync",0,"wrong",5));Assert.False(await Call<bool>(Handler(peer,"AtSpiTextHandler"),"SetCaretOffsetAsync",1));Assert.Equal("alpha 😀 beta",editor.Model.Text);
            presenter.PreeditText=null;Dispatcher.UIThread.RunJobs();
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [AvaloniaFact]
    public async Task NativeLeafProviderUsesActualSelectionAndRealTextLayoutGeometry()
    {
        var(window,editor,peer,_)=Open("A😀B\nsecond");try
        {
            editor.Model.Select(1,3);editor.FocusWriting();window.UpdateLayout();Dispatcher.UIThread.RunJobs();
            var box=window.GetVisualDescendants().OfType<TextBox>().Single(b=>b.Text=="A😀B");var leaf=Peer(box);var handler=Handler(leaf,"AtSpiTextHandler");
            Assert.Equal((1,2),await Call<(int,int)>(handler,"GetSelectionAsync",0));var provider=Assert.IsAssignableFrom<IAtSpiTextProvider>(leaf.GetProvider<IAtSpiTextProvider>());
            var snapshot=provider.CaptureText();var bounds=provider.TextBounds(snapshot.Revision,1,3);Assert.NotNull(bounds);Assert.True(bounds.Value.Width>0);Assert.True(bounds.Value.Height>0);
            Assert.True(await Call<bool>(handler,"SetCaretOffsetAsync",2));Assert.Equal(3,editor.Model.Selection.Head.Offset);Assert.False(editor.Model.CanUndo);
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [AvaloniaFact]
    public void DisabledRichTextReportsReadOnlyWithoutAnEditableStateAndRefusesMutations()
    {
        var(window,editor,_,_)=Open("preserved");try
        {
            var box=Assert.Single(window.GetVisualDescendants().OfType<TextBox>());var peer=Peer(box);editor.IsEnabled=false;
            var assembly=typeof(IAtSpiTextProvider).Assembly;var server=Activator.CreateInstance(assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiServer")!,true)!;
            var node=assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiNode")!.GetMethod("Create",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[peer,server])!;
            var states=(List<uint>)node.GetType().GetMethod("ComputeStates")!.Invoke(node,null)!;var stateType=assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiState")!;
            bool Has(string name){int bit=Convert.ToInt32(Enum.Parse(stateType,name));return (states[bit/32]&(1u<<(bit%32)))!=0;}
            Assert.True(Has("ReadOnly"));Assert.False(Has("Editable"));var provider=peer.GetProvider<IAtSpiTextProvider>()!;Assert.True(provider.IsReadOnly);Assert.False(provider.ReplaceText(provider.CaptureText().Revision,0,1,"wrong"));Assert.Equal("preserved",editor.Model.Text);
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [AvaloniaFact]
    public void RebindingAnUnchangedDocumentInvalidatesThePreviouslyCapturedLeafToken()
    {
        var(window,editor,_,_)=Open("first\nsecond");try
        {
            var box=window.GetVisualDescendants().OfType<TextBox>().First(b=>b.Text=="first");var peer=Peer(box);var provider=peer.GetProvider<IAtSpiTextProvider>()!;
            var before=provider.CaptureText();long revision=editor.Model.Revision;
            box.GetType().GetMethod("AutomationRebound",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(box,null);
            Assert.Equal(revision,editor.Model.Revision);Assert.NotEqual(before.Revision,provider.CaptureText().Revision);Assert.False(provider.ReplaceText(before.Revision,0,1,"wrong"));Assert.Equal("first\nsecond",editor.Model.Text);
        }
        finally{window.Close();editor.ReleaseResources();}
    }
    [AvaloniaFact]
    public async Task TablesExposeMergedCellCoordinatesSpansAndHeaderSemantics()
    {
        var model=new RichEditorModel(Doc.Create("before"));model.InsertTable(2,2);model.TableAction("header-row");model.TableAction("merge-right");
        var editor=new RichNoteEditor { Document=model.Document,WritingFontFamily=FontFamily.Default };var window=new Window { Width=800,Height=650,Content=editor };window.Show();window.UpdateLayout();
        try
        {
            var peers=window.GetVisualDescendants().OfType<Control>().Select(Peer).ToArray();
            var tablePeer=Assert.Single(peers,p=>p.GetProvider<IAtSpiTableProvider>() is not null);var table=tablePeer.GetProvider<IAtSpiTableProvider>()!;
            Assert.Equal(2,table.RowCount);Assert.Equal(2,table.ColumnCount);Assert.Null(table.CellAt(-1,0));
            var tableBounds=tablePeer.GetBoundingRectangle();Assert.True(tableBounds.Width>0);Assert.True(tableBounds.Height>0);
            var header=table.CellAt(0,0)!.GetProvider<IAtSpiTableCellProvider>()!;Assert.True(header.IsColumnHeader);Assert.Same(tablePeer,header.Table);Assert.Equal(1,header.RowSpan);Assert.Equal(2,header.ColumnSpan);Assert.Same(table.CellAt(0,0),table.CellAt(0,1));
            var headerBounds=table.CellAt(0,0)!.GetBoundingRectangle();Assert.True(headerBounds.Width>0);Assert.True(headerBounds.Height>0);Assert.True(tableBounds.Contains(headerBounds));
            var nodeType=typeof(IAtSpiTableProvider).Assembly.GetType("Avalonia.FreeDesktop.AtSpi.AtSpiNode")!;
            Assert.Equal("TableColumnHeader",nodeType.GetMethod("ToAtSpiRole")!.Invoke(null,[AutomationControlType.DataItem,table.CellAt(0,0)])!.ToString());
            var handler=Handler(tablePeer,"AtSpiTableHandler",table);Assert.Equal(2,Read<int>(handler,"NRows"));Assert.Equal(2,Read<int>(handler,"NColumns"));
            Assert.Equal(2,await Call<int>(handler,"GetColumnExtentAtAsync",0,1));Assert.Equal(1,await Call<int>(handler,"GetRowExtentAtAsync",0,0));Assert.False(await Call<bool>(handler,"AddRowSelectionAsync",0));
            var cellHandler=Handler(table.CellAt(0,0)!,"AtSpiTableCellHandler",header);Assert.Equal(2,Read<int>(cellHandler,"ColumnSpan"));
            var body=table.CellAt(1,1)!.GetProvider<IAtSpiTableCellProvider>()!;Assert.Equal(1,body.Row);Assert.Equal(1,body.Column);Assert.False(body.IsColumnHeader);
            var bodyBounds=table.CellAt(1,1)!.GetBoundingRectangle();Assert.True(bodyBounds.Width>0);Assert.True(bodyBounds.Height>0);Assert.True(tableBounds.Contains(bodyBounds));
        }
        finally{window.Close();editor.ReleaseResources();}
    }
}
