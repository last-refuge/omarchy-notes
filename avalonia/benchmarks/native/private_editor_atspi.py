#!/usr/bin/env python3
"""Controller-invoked real AT-SPI editor probe; never starts apps/services/input/audio."""
import argparse, hashlib, json, os, re, socket, struct, sys
from pathlib import Path
from urllib.parse import unquote
from private_services import app_identity, require, session

REPO=Path(__file__).resolve().parents[3]
p=argparse.ArgumentParser()
p.add_argument('--session-file',type=Path,required=True)
p.add_argument('--allowed-pid',type=int,required=True)
p.add_argument('--output',type=Path,required=True)
p.add_argument('--exercise',action='store_true',help='Roundtrip actual caret/selection methods; requires exact expected text')
p.add_argument('--edit-roundtrip',action='store_true',help='Append/delete a marker through real EditableText; implies exercise')
p.add_argument('--expected-text-file',type=Path)
p.add_argument('--require-table',action='store_true')
p.add_argument('--require-merged-cell',action='store_true')
p.add_argument('--require-caret-visible',action='store_true',help='Read-only: require the real caret rectangle inside the nearest outer ScrollPane viewport')
p.add_argument('--expect-caret-end',action='store_true',help='Read-only: require Text.CaretOffset == Text.CharacterCount, including the supported end offset')
a=p.parse_args();require(__debug__,'Ownership assertions required')
require(not ((a.require_caret_visible or a.expect_caret_end) and (a.exercise or a.edit_roundtrip)),'Caret evidence flags are read-only; omit --exercise and --edit-roundtrip')
info,root,env=session(a.session_file)
allowed=(root,(REPO/'avalonia/artifacts').resolve())
start=app_identity(a.allowed_pid,env,allowed)
command=Path(f'/proc/{a.allowed_pid}/cmdline').read_bytes().decode().split('\0')
require(any('omarchy-notes-avalonia' in part for part in command),'Only the explicitly owned Avalonia comparison process is allowed')
out=a.output.resolve();require(out.is_relative_to((REPO/'avalonia').resolve()),'Evidence output must remain under avalonia/')
def failure(kind,value,trace):
    report=globals().get('report',{'app_pid':a.allowed_pid})
    report.update(status='failed',error=kind.__name__+': '+str(value))
    out.parent.mkdir(parents=True,exist_ok=True);out.write_text(json.dumps(report,indent=2,ensure_ascii=False)+'\n');out.chmod(0o600)
    sys.__excepthook__(kind,value,trace)
sys.excepthook=failure
os.environ.clear();os.environ.update(env)
import gi
gi.require_version('Gio','2.0')
from gi.repository import Gio,GLib
bus=Gio.bus_get_sync(Gio.BusType.SESSION,None)
def call(connection,destination,path,iface,method,signature=None,values=()):
    return connection.call_sync(destination,path,iface,method,GLib.Variant(signature,values) if signature else None,None,Gio.DBusCallFlags.NO_AUTO_START,3000,None).unpack()
require(call(bus,'org.freedesktop.DBus','/org/freedesktop/DBus','org.freedesktop.DBus','NameHasOwner','(s)',('org.a11y.Bus',))[0],'Controller must already own/start the private accessibility bus')
address=call(bus,'org.a11y.Bus','/org/a11y/bus','org.a11y.Bus','GetAddress')[0]
match=re.fullmatch(r'unix:path=([^,;]+)(?:,guid=[0-9a-f]+)?',address);require(match is not None,'Single private accessibility bus required')
path=Path(unquote(match[1])).resolve(strict=True);require(path.is_relative_to(root),'Host accessibility bus refused')
with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as sock:
    sock.connect(str(path));peer_pid,peer_uid,_=struct.unpack('3i',sock.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
require(peer_uid==os.getuid(),'Accessibility bus UID mismatch')
a11y=Gio.DBusConnection.new_for_address_sync(address,Gio.DBusConnectionFlags.AUTHENTICATION_CLIENT|Gio.DBusConnectionFlags.MESSAGE_BUS_CONNECTION,None,None)
require(call(a11y,'org.freedesktop.DBus','/org/freedesktop/DBus','org.freedesktop.DBus','NameHasOwner','(s)',('org.a11y.atspi.Registry',))[0],'Controller must already own/start the private AT-SPI registry')
os.environ['AT_SPI_BUS_ADDRESS']=address
gi.require_version('Atspi','2.0')
from gi.repository import Atspi

def guard():require(app_identity(a.allowed_pid,env,allowed)==start,'Application identity changed')
def selection_range(text,index):
    value=Atspi.Text.get_selection(text,index)
    require(value is not None,'Native Text.GetSelection returned no range')
    return [value.start_offset,value.end_offset]

def children(node):
    result=[]
    for i in range(min(node.get_child_count(),512)):
        try:result.append(node.get_child_at_index(i))
        except Exception:pass
    return result

guard();desktop=Atspi.get_desktop(0)
apps=[node for node in children(desktop) if node.get_process_id()==a.allowed_pid]
require(len(apps)==1,'Expected exactly one accessibility application for the owned PID')
queue=[apps[0]];nodes=[]
while queue and len(nodes)<3000:
    node=queue.pop(0)
    try:
        if node.get_process_id()!=a.allowed_pid:continue
        nodes.append(node);queue.extend(children(node))
    except Exception:continue

docs=[node for node in nodes if node.get_name()=='Rich note document']
require(len(docs)==1,'Controller must expose exactly one owned rich editor; close Settings or extra windows before probing')
doc=docs[0];text=doc.get_text_iface();require(text is not None,'Owned rich document does not expose Text');before=Atspi.Text.get_text(text,0,-1)
report={'status':'observed','app_pid':a.allowed_pid,'app_starttime':start,'accessibility_bus_peer_pid':peer_pid,'text_sha256':hashlib.sha256(before.encode()).hexdigest(),'text_scalar_count':len(before),'wire_character_count':Atspi.Text.get_character_count(text),'caret':Atspi.Text.get_caret_offset(text),'selection_count':Atspi.Text.get_n_selections(text),'selections':[list(selection_range(text,i)) for i in range(Atspi.Text.get_n_selections(text))],'tables':[],'actions':[],'scope':'Actual private AT-SPI methods; no GUI key/pointer injection, services or audio. Human screen-reader acceptance is separate.'}
require(Atspi.Text.get_character_count(text)==len(before),'Native document CharacterCount uses incorrect Unicode units')
if a.require_caret_visible or a.expect_caret_end:
    guard()
    caret = Atspi.Text.get_caret_offset(text)
    count = Atspi.Text.get_character_count(text)
    # The handler supports the insertion point at CharacterCount. Do not clamp
    # to the preceding character: that could falsely certify an offscreen caret.
    raw_caret = Atspi.Text.get_character_extents(text, caret, Atspi.CoordType.SCREEN)
    report['caret_visibility'] = {
        'caret_offset': caret, 'character_count': count, 'at_document_end': caret == count,
        'caret_rect': {key: getattr(raw_caret, key) for key in ('x','y','width','height')},
        'coordinate_type': 'AT-SPI SCREEN', 'read_only': True,
        'require_visible': a.require_caret_visible, 'expect_end': a.expect_caret_end,
        'viewport_selection': 'First owned ScrollPane in BFS below Rich note document; nearest outer scroll viewer, not largest rectangle',
        'rounding_allowance': {'wire_units': 1, 'reason': 'Independent floor/ceil rounding of integer SCREEN rectangle edges; no larger tolerance'},
    }
    viewport = None
    pending = [(node, 1) for node in children(doc)]
    examined = 0
    while pending and examined < 3000:
        node, depth = pending.pop(0)
        examined += 1
        try:
            if node.get_process_id() != a.allowed_pid: continue
            if node.get_role() == Atspi.Role.SCROLL_PANE:
                viewport = (node, depth)
                break
            pending.extend((child, depth + 1) for child in children(node))
        except Exception: continue
    require(viewport is not None, 'Owned rich document has no outer ScrollPane viewport')
    component = viewport[0].get_component_iface()
    require(component is not None, 'Outer ScrollPane exposes no Component interface')
    raw_viewport = Atspi.Component.get_extents(component, Atspi.CoordType.SCREEN)
    bounds = {key: getattr(raw_viewport, key) for key in ('x','y','width','height')}
    report['caret_visibility'].update(viewport_rect=bounds, viewport_bfs_depth=viewport[1], viewport_nodes_examined=examined)
    caret_bounds = report['caret_visibility']['caret_rect']
    valid = caret_bounds['width'] >= 0 and caret_bounds['height'] > 0 and bounds['width'] > 0 and bounds['height'] > 0
    horizontal = valid and caret_bounds['x'] >= bounds['x'] - 1 and caret_bounds['x'] + caret_bounds['width'] <= bounds['x'] + bounds['width'] + 1
    vertical = valid and caret_bounds['y'] >= bounds['y'] - 1 and caret_bounds['y'] + caret_bounds['height'] <= bounds['y'] + bounds['height'] + 1
    report['caret_visibility'].update(valid_rectangles=valid, horizontally_contained=horizontal, vertically_contained=vertical, contained=horizontal and vertical)
    require(not a.expect_caret_end or caret == count, 'Actual native caret is not at the document end')
    require(not a.require_caret_visible or (horizontal and vertical), 'Actual native caret rectangle is outside the outer ScrollPane viewport')
for node in nodes:
    try:
        table=node.get_table_iface()
    except NotImplementedError:continue
    except Exception:continue
    if table is None:continue
    entry={'name':node.get_name(),'rows':Atspi.Table.get_n_rows(table),'columns':Atspi.Table.get_n_columns(table),'cells':[]}
    require(entry['rows']>0 and entry['columns']>0,'Native table dimensions must be positive')
    for r in range(min(Atspi.Table.get_n_rows(table),8)):
        for c in range(min(Atspi.Table.get_n_columns(table),8)):
            guard();cell=Atspi.Table.get_accessible_at(table,r,c);require(cell is not None,'Native table returned no cell at an advertised coordinate')
            entry['cells'].append({'row':r,'column':c,'name':cell.get_name(),'role':cell.get_role_name(),'row_span':Atspi.Table.get_row_extent_at(table,r,c),'column_span':Atspi.Table.get_column_extent_at(table,r,c)})
    report['tables'].append(entry)
require(not (a.require_table or a.require_merged_cell) or report['tables'],'Expected table interface was not exposed')
require(all(c['row_span']>0 and c['column_span']>0 for t in report['tables'] for c in t['cells']),'Native cell spans must be positive')
require(not a.require_merged_cell or any(c['row_span']>1 or c['column_span']>1 for t in report['tables'] for c in t['cells']),'Expected actual merged-cell span was not exposed')
if a.exercise or a.edit_roundtrip:
    require(len(before)>=4,'Use an explicit nonempty synthetic fixture for action checks')
    require(a.expected_text_file is not None,'Actions require an exact expected synthetic text file')
    expected=a.expected_text_file.resolve(strict=True);require(any(expected.is_relative_to(base) for base in allowed),'Expected fixture is not private')
    require(expected.read_text()==before,'The owned note differs from the intended fixture; no actions performed')
    old_caret=Atspi.Text.get_caret_offset(text);old_selection=list(selection_range(text,0)) if Atspi.Text.get_n_selections(text) else None
    try:
        guard();target=min(2,len(before));require(Atspi.Text.set_caret_offset(text,target),'Native SetCaretOffset returned false');require(Atspi.Text.get_caret_offset(text)==target,'Native caret did not move')
        report['actions'].append({'method':'Text.SetCaretOffset','offset':target,'observed':Atspi.Text.get_caret_offset(text)})
        guard();end=min(len(before),target+2);require(Atspi.Text.set_selection(text,0,target,end),'Native SetSelection returned false');require(list(selection_range(text,0))==[target,end],'Native selection mismatch')
        report['actions'].append({'method':'Text.SetSelection','range':[target,end],'observed':list(selection_range(text,0))})
        if a.edit_roundtrip:
            editable=doc.get_editable_text_iface();require(editable is not None,'Owned rich document does not expose EditableText');marker=' Accessibility ✓😀';position=len(before)
            guard();require(Atspi.EditableText.insert_text(editable,position,marker,len(marker.encode())),'Native UTF8 InsertText returned false')
            require(Atspi.Text.get_text(text,0,-1)==before+marker,'Native edit did not enter the actual document')
            report['actions'].append({'method':'EditableText.InsertText','position':position,'utf8_bytes':len(marker.encode())})
            guard();require(Atspi.EditableText.delete_text(editable,position,position+len(marker)),'Native DeleteText returned false');require(Atspi.Text.get_text(text,0,-1)==before,'Native delete did not restore original text')
            report['actions'].append({'method':'EditableText.DeleteText','restored_text_sha256':hashlib.sha256(Atspi.Text.get_text(text,0,-1).encode()).hexdigest()})
    finally:
        guard()
        if Atspi.Text.get_text(text,0,-1)==before:
            if old_selection:
                anchor=old_selection[1] if old_caret==old_selection[0] else old_selection[0]
                Atspi.Text.set_selection(text,0,anchor,old_caret)
            else:Atspi.Text.set_caret_offset(text,old_caret)
guard();report['status']='passed_native_queries_and_requested_actions';out.parent.mkdir(parents=True,exist_ok=True);out.write_text(json.dumps(report,indent=2,ensure_ascii=False)+'\n');out.chmod(0o600)
print(json.dumps(report,indent=2,ensure_ascii=False))
