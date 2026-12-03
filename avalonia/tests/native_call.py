#!/usr/bin/env python3
"""Cua Driver client pinned to the owned parity desktop; no host input route."""
import argparse,json,os,socket,struct,subprocess
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('tool');p.add_argument('arguments',nargs='?',default='{}');p.add_argument('--session-file',type=Path,default=Path(__file__).resolve().parents[1]/'artifacts/native-parity/session-1/session.json');p.add_argument('--name',default='call');p.add_argument('--wayland',action='store_true');a=p.parse_args()
info=json.loads(a.session_file.read_text());
if a.wayland:info['driver_pid']=info['wayland_driver_pid'];info['driver_socket']=info['wayland_driver_socket']
env=info['environment'];root=Path(info['root']);assert root.is_dir() and Path(info['private_socket']).is_relative_to(root)
with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as s:
    s.connect(info['private_socket']);pid,uid,_=struct.unpack('3i',s.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
assert pid==info['nested_pid'] and uid==os.getuid()
assert Path('/proc/'+str(info['driver_pid'])).exists()
driver_socket=Path(info['driver_socket']);assert driver_socket.resolve().is_relative_to(root.resolve())
with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as s:
    s.connect(str(driver_socket));driver_pid,driver_uid,_=struct.unpack('3i',s.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
assert driver_pid==info['driver_pid'] and driver_uid==os.getuid()
args=json.loads(a.arguments);args.setdefault('session','avalonia-parity')
if a.tool=='get_window_state':args.setdefault('screenshot_out_file',str(a.session_file.parent/(a.name+'.png')))
r=subprocess.run(['cua-driver','call',a.tool,json.dumps(args),'--socket',info['driver_socket']],env=env,capture_output=True,text=True,timeout=100)
out=a.session_file.parent/(a.name+'.json');out.write_text(r.stdout);out.chmod(0o600)

def compact(value):
    if isinstance(value,dict):return {k:compact(v) for k,v in value.items() if k!='screenshot_png_b64'}
    if isinstance(value,list):return [compact(v) for v in value]
    return value
try:print(json.dumps(compact(json.loads(r.stdout)),ensure_ascii=False,indent=2)[:14000])
except ValueError:print(r.stdout[:14000])
print(r.stderr[:1000]);raise SystemExit(r.returncode)
