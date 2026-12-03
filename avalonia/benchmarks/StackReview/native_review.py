#!/usr/bin/env python3
"""External native benchmark. Only a controller-owned private desktop is accepted.

Application invocation/IPC is through each production CLI. GUI interaction is
through the private Cua Driver. Xlib is read-only, used as a raster fence, never
an input/activation route. A fence proves an X drawable, not physical display
presentation. No host app, profile, clipboard, input, or setting is touched.
"""
from __future__ import annotations
import argparse
import ctypes as C
import hashlib
import json
import os
from pathlib import Path
import re
import signal
import socket
import statistics
import struct
import subprocess
import sys
import threading
import time
import uuid

import numpy as np
from x11_events import PassiveX11Events
DIAGNOSTICS=[]
DIAGNOSTIC=False

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "avalonia/benchmarks/native"))
from private_services import session, require


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def summary(values):
    values = list(values)
    ordered = sorted(values)
    def quantile(p):
        return ordered[min(len(ordered)-1, max(0, int(np.ceil(p*len(ordered)))-1))]
    return {"n": len(values), "values": values, "median": statistics.median(values),
            "mean": statistics.mean(values), "min": min(values), "max": max(values),
            "p95": quantile(.95), "p99": quantile(.99),
            "sample_sd": statistics.stdev(values) if len(values)>1 else None}


class Image(C.Structure):
    _fields_ = [("width", C.c_int), ("height", C.c_int), ("xoffset", C.c_int),
                ("format", C.c_int), ("data", C.c_void_p), ("byte_order", C.c_int),
                ("bitmap_unit", C.c_int), ("bitmap_bit_order", C.c_int),
                ("bitmap_pad", C.c_int), ("depth", C.c_int),
                ("bytes_per_line", C.c_int), ("bits_per_pixel", C.c_int)]


class XObserver:
    """Read-only owned X11 drawable observer; no XTest/XSendEvent/activation."""
    def __init__(self, display):
        self.x = C.CDLL("libX11.so.6")
        sigs = {"XOpenDisplay": ([C.c_char_p], C.c_void_p),
                "XDefaultRootWindow": ([C.c_void_p], C.c_ulong),
                "XInternAtom": ([C.c_void_p,C.c_char_p,C.c_int], C.c_ulong),
                "XGetWindowProperty": ([C.c_void_p,C.c_ulong,C.c_ulong,C.c_long,C.c_long,C.c_int,C.c_ulong,C.POINTER(C.c_ulong),C.POINTER(C.c_int),C.POINTER(C.c_ulong),C.POINTER(C.c_ulong),C.POINTER(C.c_void_p)], C.c_int),
                "XGetGeometry": ([C.c_void_p,C.c_ulong,C.POINTER(C.c_ulong),C.POINTER(C.c_int),C.POINTER(C.c_int),C.POINTER(C.c_uint),C.POINTER(C.c_uint),C.POINTER(C.c_uint),C.POINTER(C.c_uint)], C.c_int),
                "XGetImage": ([C.c_void_p,C.c_ulong,C.c_int,C.c_int,C.c_uint,C.c_uint,C.c_ulong,C.c_int],C.POINTER(Image)),
                "XDestroyImage": ([C.POINTER(Image)],C.c_int),
                "XFree": ([C.c_void_p],C.c_int),
                "XCloseDisplay": ([C.c_void_p],C.c_int)}
        for name,(args,result) in sigs.items():
            function=getattr(self.x,name);function.argtypes=args;function.restype=result
        self.display=self.x.XOpenDisplay(display.encode())
        require(bool(self.display), "Private X display unavailable")
        self.root=self.x.XDefaultRootWindow(self.display)
        self.errors=[]
        self.handler=C.CFUNCTYPE(C.c_int,C.c_void_p,C.c_void_p)(lambda *_: 0)
        self.x.XSetErrorHandler.argtypes=[C.c_void_p]
        self.x.XSetErrorHandler(C.cast(self.handler,C.c_void_p))

    def property(self,window,name):
        atom=self.x.XInternAtom(self.display,name.encode(),1)
        if not atom:return []
        actual=C.c_ulong();fmt=C.c_int();count=C.c_ulong();remaining=C.c_ulong();pointer=C.c_void_p()
        result=self.x.XGetWindowProperty(self.display,window,atom,0,65536,0,0,C.byref(actual),C.byref(fmt),C.byref(count),C.byref(remaining),C.byref(pointer))
        if result or not pointer.value:return []
        try:
            if fmt.value==32:return list(C.cast(pointer,C.POINTER(C.c_ulong))[:count.value])
            return []
        finally:self.x.XFree(pointer)

    def window(self,pid):
        return next((w for w in self.property(self.root,"_NET_CLIENT_LIST") if self.property(w,"_NET_WM_PID")==[pid]),None)

    def geometry(self,window):
        root=C.c_ulong();x=C.c_int();y=C.c_int();w=C.c_uint();h=C.c_uint();border=C.c_uint();depth=C.c_uint()
        ok=self.x.XGetGeometry(self.display,window,C.byref(root),C.byref(x),C.byref(y),C.byref(w),C.byref(h),C.byref(border),C.byref(depth))
        require(ok and w.value>0 and h.value>0,"Owned drawable has no geometry")
        return [w.value,h.value]

    def capture(self,window,roi=None):
        w,h=self.geometry(window)
        x,y,rw,rh=roi or [int(w*.51),int(h*.17),int(w*.47),min(180,int(h*.2))]
        image=self.x.XGetImage(self.display,window,x,y,rw,rh,C.c_ulong(-1),2)
        if not image:return None
        try:
            v=image.contents
            require(v.bits_per_pixel==32,"Expected32-bit private X drawable")
            data=C.string_at(v.data,v.bytes_per_line*v.height)
            return np.frombuffer(data,dtype=np.uint8).reshape(v.height,v.bytes_per_line)[:,:v.width*4].copy()
        finally:self.x.XDestroyImage(image)

    def close(self):
        if self.display:self.x.XCloseDisplay(self.display);self.display=None


def process_sample(pid):
    fields={}
    for line in Path(f"/proc/{pid}/status").read_text().splitlines():
        key,_,value=line.partition(":")
        if key in {"VmRSS","VmHWM","VmSize","Threads","voluntary_ctxt_switches","nonvoluntary_ctxt_switches"}:
            fields[key]=int(value.strip().split()[0])
    for line in Path(f"/proc/{pid}/smaps_rollup").read_text().splitlines():
        key,_,value=line.partition(":")
        if key in {"Pss","Private_Clean","Private_Dirty","Swap"}:fields[key+"_kib"]=int(value.strip().split()[0])
    stat=Path(f"/proc/{pid}/stat").read_text().rsplit(")",1)[1].split()
    fields.update(cpu_seconds=(int(stat[11])+int(stat[12]))/os.sysconf("SC_CLK_TCK"),starttime=int(stat[19]),fd_count=len(list(Path(f"/proc/{pid}/fd").iterdir())))
    fields["io"]={key:int(value) for key,value in (line.split(":",1) for line in Path(f"/proc/{pid}/io").read_text().splitlines())}
    clients={}
    for fd in Path(f"/proc/{pid}/fdinfo").iterdir():
        try:values={key.strip():value.strip() for key,value in (line.split(":",1) for line in fd.read_text().splitlines() if line.startswith("drm-") and ":" in line)}
        except (FileNotFoundError,PermissionError):continue
        if values:clients.setdefault((values.get("drm-driver"),values.get("drm-client-id")),values)
    fields["gpu_clients_raw"]=list(clients.values())
    return fields


def difference(a,b):
    require(a is not None and b is not None and a.shape==b.shape,"Raster reference geometry changed")
    # Ignore X11's unused alpha byte. A pixel counts as changed if any RGB
    # channel differs by more than12. This tolerates single caret pixels while
    # reference separation is validated independently for every target pair.
    pixels=np.abs(a.reshape(-1,4)[:,:3].astype(np.int16)-b.reshape(-1,4)[:,:3].astype(np.int16))
    return float(np.mean(np.max(pixels,axis=1)>12))


def fence(observer,child,reference=None,timeout=20):
    began=time.monotonic();end=began+timeout;last=None;stable=0;samples=[];first=None;diagnosed=False
    while time.monotonic()<end:
        require(child.poll() is None,"Owned app exited before raster fence")
        before=time.monotonic_ns();window=observer.window(child.pid)
        if window:
            try:pixels=observer.capture(window)
            except RuntimeError:
                # Mapping and compositor tiling can race a read. No frame is
                # accepted until the actual requested geometry/content exists.
                pixels=None
            if pixels is not None:
                if reference is None:
                    # Blank/single-color surfaces cannot satisfy readiness.
                    valid=np.unique(pixels.reshape(-1,4)[::8,:3],axis=0).shape[0]>20
                    same=last is not None and pixels.shape==last.shape and difference(pixels,last)<.0002
                else:valid=pixels.shape==reference.shape and difference(pixels,reference)<.0005;same=valid
                if DIAGNOSTIC and not diagnosed and reference is not None and not valid and time.monotonic()-began>.25 and pixels.shape==reference.shape:
                    DIAGNOSTICS.append((child.pid,pixels.copy(),reference.copy()));diagnosed=True
                if valid and first is None:first=time.monotonic_ns()
                stable=stable+1 if valid and same else 0
                last=pixels
                after=time.monotonic_ns();samples.append((after-before)/1e6)
                if stable>=2:return {"window":window,"pixels":pixels,"observed_ns":after,"first_matching_ns":first,"read_cost_ms":summary(samples),"geometry":observer.geometry(window)}
        time.sleep(.005)
    raise TimeoutError("Owned native drawable never reached verified stable content")


def changed_reference(observer,child,window,initial,timeout=20):
    """Unmeasured B calibration must visibly depart from the known A note."""
    end=time.monotonic()+timeout;last=None;stable=0
    while time.monotonic()<end:
        require(child.poll() is None,"Owned app exited during reference calibration")
        pixels=observer.capture(window)
        valid=(pixels is not None and pixels.shape==initial.shape and difference(pixels,initial)>.002
               and np.unique(pixels.reshape(-1,4)[::8,:3],axis=0).shape[0]>20)
        if valid:
            same=last is not None and difference(pixels,last)<.0002
            stable=stable+1 if same else 1
            if stable>=4:return pixels
        else:stable=0
        last=pixels;time.sleep(.02)
    raise TimeoutError("Calibrated B never became visibly distinct and stable")


def cua(info,tool,args,output):
    driver=Path(info["driver_socket"]).resolve(strict=True)
    require(driver.is_relative_to(Path(info["root"]).resolve()),"Host driver socket refused")
    with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as peer:
        peer.connect(str(driver))
        pid,uid,_=struct.unpack("3i",peer.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
    require(pid==info["driver_pid"] and uid==os.getuid(),"Private Cua Driver identity changed")
    args={"session":"stack-efficiency",**args}
    start=time.monotonic_ns()
    done=subprocess.run(["cua-driver","call",tool,json.dumps(args),"--socket",info["driver_socket"]],env=info["environment"],capture_output=True,text=True,timeout=100)
    output.write_text(done.stdout)
    require(done.returncode==0,"Cua Driver refused/faulted; inspect "+str(output))
    result=json.loads(done.stdout)
    require(not result.get("isError"),"Cua Driver failed: "+str(output))
    return result,start,time.monotonic_ns()


def cli(environment,exe,library,note,owner):
    require(owner.poll() is None,"The known instance owner exited; refusing an IPC timing")
    env=dict(environment);env.pop("WAYLAND_SOCKET",None)
    done=subprocess.run([str(exe),"--data-dir",str(library),"--note",note,"--reference"],env=env,capture_output=True,text=True,timeout=30)
    require(done.returncode==0,"Application CLI rejected IPC: "+done.stderr)
    require(owner.poll() is None,"Instance owner exited during IPC; outcome unmeasured")
    return done


def launch(info,root,environment,stack,exe,library,note,log):
    env=dict(environment)
    env.pop("WAYLAND_SOCKET",None);env.pop("WAYLAND_DISPLAY",None)
    if stack=="rust":
        with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as stream:
            stream.connect(info["private_socket"])
            pid,uid,_=struct.unpack("3i",stream.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
            require(pid==info["nested_pid"] and uid==os.getuid(),"Private compositor identity changed")
            env["WAYLAND_SOCKET"]=str(stream.fileno())
            child=subprocess.Popen([str(exe),"--data-dir",str(library),"--note",note,"--reference"],env=env,pass_fds=(stream.fileno(),),stdout=log,stderr=log,start_new_session=True)
    else:child=subprocess.Popen([str(exe),"--data-dir",str(library),"--note",note,"--reference"],env=env,stdout=log,stderr=log,start_new_session=True)
    return child,env


def close_owned(info,child,window,output,label,observer):
    # Fresh exact-window observation, followed by the common Ctrl+Q shortcut.
    # No invented element handles, guessed coordinates or input bypass.
    result,_,_=cua(info,"get_window_state",{"pid":child.pid,"window_id":window,"query":"close","include_screenshot":False},output/(label+"-before-close.json"))
    def strings(value):
        if isinstance(value,dict):
            for item in value.values():yield from strings(item)
        elif isinstance(value,list):
            for item in value:yield from strings(item)
        elif isinstance(value,str):yield value
    observed={};stop=threading.Event()
    events=PassiveX11Events(info["environment"]["DISPLAY"],window,child.pid)
    def watch():
        try:
            while not stop.is_set():
                events.drain()
                now=time.monotonic_ns()
                if observer.window(child.pid)!=window:observed.setdefault("window_removed_ns",now)
                if child.poll() is not None:
                    events.drain()
                    observed["process_exit_ns"]=time.monotonic_ns();return
                time.sleep(.005)
        except BaseException as error:observed["observer_error"]=str(error)
    watcher=threading.Thread(target=watch,daemon=True)
    started=time.monotonic_ns();watcher.start()
    try:
        value,_,returned=cua(info,"run_steps",{"steps":[{"tool":"press_key","args":{"key":"q","modifiers":["ctrl"],"target":{"kind":"window","pid":child.pid,"window_id":window}}}]},output/(label+"-close.json"))
        child.wait(timeout=15)
        watcher.join(timeout=1)
    finally:stop.set();watcher.join(timeout=1);events.close()
    ended=time.monotonic_ns()
    require(child.returncode==0,"App did not close successfully")
    event_receipt=events.receipt()
    keys=[x for x in event_receipt["events"] if x.get("is_ctrl_q") and x["observed_ns"]>=event_receipt["armed_ns"]]
    key_to_exit=(observed["process_exit_ns"]-keys[0]["observed_ns"])/1e6 if keys and "process_exit_ns" in observed else None
    return {"automation_command_to_exit_upper_bound_ms":(ended-started)/1e6,
            "driver_return_ms":(returned-started)/1e6,"exit_code":child.returncode,
            "passive_command_to_observed_exit_ms":(observed["process_exit_ns"]-started)/1e6 if "process_exit_ns" in observed else None,
            "window_removal_to_observed_exit_ms":max(0,(observed["process_exit_ns"]-observed["window_removed_ns"])/1e6) if {"process_exit_ns","window_removed_ns"}<=observed.keys() else None,
            "passive_observer":observed,"observer_poll_ms":5,
            "x11_event_observer":event_receipt,
            "observed_server_ctrl_q_to_process_exit_ms":key_to_exit,
            "scope":"Includes Cua dispatch, exact-window Ctrl+Q delivery and process cleanup; not raw close-handler latency"}


def run(args):
    info,root,environment=session(args.session_file)
    output=args.output.resolve()
    require(output.is_relative_to(ROOT/"avalonia"),"Output must stay inside avalonia")
    output.mkdir(parents=True,exist_ok=False)
    config=json.loads(args.config.read_text())
    environment["DOTNET_ROOT"]="/home/jason/.dotnet"
    observer=XObserver(environment["DISPLAY"])
    report={"status":"incomplete","method":"Native X11/XWayland production app. Monotonic external CLI launch / IPC to read-only XGetImage verified editor raster;5ms polling plus measured read cost. Two stable matching samples. Not physical display presentation.",
            "cache_policy":"Fresh process, warm OS page/font/GPU caches. No reboot/drop_caches. First observed run retained separately.",
            "calibration":"Trial-1 is unmeasured colorful-shell calibration followed by known-note CLI selection and screenshot. Excluded from launch and close summary. All measured launches require a known requested-note raster.",
            "harness":{"native_review_sha256":sha(__file__),"event_observer_sha256":sha(Path(__file__).with_name("x11_events.py"))},
            "source":config,"session":{"nested_pid":info["nested_pid"],"bus_pid":info["bus_pid"],"private_display":environment["DISPLAY"]},"stacks":{}}
    save=lambda:(output/"result.json").write_text(json.dumps(report,indent=2)+"\n")
    child=None
    try:
        reference_sets={}
        for trial in range(-1,args.repeat):
            for stack in (s for s in (("rust","csharp") if trial%2==0 else ("csharp","rust")) if s in args.stacks):
                spec=config[stack];exe=Path(spec["executable"]).resolve();library=Path(spec["library"]).resolve()
                require(library.is_relative_to(root) or library.is_relative_to(ROOT/"avalonia/artifacts"),"Only synthetic private libraries")
                require(exe.is_relative_to(ROOT/"avalonia") or exe.is_relative_to(root),"Only isolated app copies")
                components={str(exe):sha(exe)}
                if stack=="csharp":
                    for name in ("omarchy-notes-avalonia.dll","OmarchyNotes.Core.dll","OmarchyNotes.Exchange.dll","Avalonia.FreeDesktop.AtSpi.dll"):
                        path=exe.parent/name;components[str(path)]=sha(path)
                record=report["stacks"].setdefault(stack,{"binary_sha256":sha(exe),"component_sha256":components,"launches":[],"switches":[],"idle":[],"close":[],"references":{}})
                require(record["component_sha256"]==components,"Measured native binary components changed")
                references=reference_sets.setdefault(stack,{})
                with (output/f"{stack}-{trial}.log").open("w") as log:
                    started=time.monotonic_ns();child,child_env=launch(info,root,environment,stack,exe,library,spec["note_a"],log)
                    ready=fence(observer,child,references.get("a"))
                    record["launches"].append({"trial":trial,"first_match_ms":(ready["first_matching_ns"]-started)/1e6,"stable_raster_ms":(ready["observed_ns"]-started)/1e6,"read_cost_ms":ready["read_cost_ms"],"geometry":ready["geometry"],"memory":process_sample(child.pid)})
                    window=ready["window"]
                    if trial<0:
                        cua(info,"get_window_state",{"pid":child.pid,"window_id":window,"max_elements":45,"screenshot_out_file":str(output/(stack+"-calibration.png"))},output/(stack+"-calibration.json"))
                        # Calibrate settled per-stack targets, then use those same
                        # independently separated reference pixels for all switches.
                        initial_a=observer.capture(window)
                        cli(child_env,exe,library,spec["note_b"],child)
                        references["b"]=changed_reference(observer,child,window,initial_a)
                        cli(child_env,exe,library,spec["note_a"],child)
                        references["a"]=changed_reference(observer,child,window,references["b"])
                        cua(info,"get_window_state",{"pid":child.pid,"window_id":window,"max_elements":45,"screenshot_out_file":str(output/(stack+"-calibration-settled.png"))},output/(stack+"-calibration-settled.json"))
                        separation=difference(references["a"],references["b"])
                        record["calibration_separation"]=separation
                        require(separation>.002,"Note references insufficiently distinct; refusing false refresh timings")
                        record["references"]={"a_sha256":hashlib.sha256(references["a"].tobytes()).hexdigest(),"b_sha256":hashlib.sha256(references["b"].tobytes()).hexdigest(),"changed_pixel_fraction":separation,"acceptance_fraction":.0005,"roi":"51%viewport x,17%viewport y,47%viewport width,up to180px high;alpha ignored"}
                    if trial==0:
                        cua(info,"get_window_state",{"pid":child.pid,"window_id":window,"max_elements":45,"screenshot_out_file":str(output/(stack+"-native.png"))},output/(stack+"-native.json"))
                        for i in range(args.switches):
                            key="b" if i%2==0 else "a"
                            started=time.monotonic_ns();cli(child_env,exe,library,spec["note_"+key],child);reply=time.monotonic_ns()
                            frame=fence(observer,child,references[key]);ended=frame["observed_ns"]
                            record["switches"].append({"index":i,"target":key,"cli_ack_ms":(reply-started)/1e6,"cli_to_verified_raster_ms":(ended-started)/1e6,"read_cost_ms":frame["read_cost_ms"]})
                        start=process_sample(child.pid);clock=time.monotonic()
                        time.sleep(args.idle_seconds)
                        end=process_sample(child.pid);wall=time.monotonic()-clock
                        record["idle"].append({"seconds":wall,"before":start,"after":end,"cpu_one_core_percent":100*(end["cpu_seconds"]-start["cpu_seconds"])/wall,"includes":"App caret and native timers;private compositor/driver excluded from app PID metrics"})
                    closed=close_owned(info,child,window,output,f"{stack}-{trial}",observer);closed["calibration"]=trial<0
                    record["close"].append(closed);child=None;save()
                record["launch_summary_ms"]=summary(x["stable_raster_ms"] for x in record["launches"] if x["trial"]>=0) if trial>=0 else None
                record["switch_summary_ms"]=summary(x["cli_to_verified_raster_ms"] for x in record["switches"]) if record["switches"] else None
                record["first_uncached_target_switch_ms"]=record["switches"][0]["cli_to_verified_raster_ms"] if record["switches"] else None
                record["cached_switch_summary_ms"]=summary(x["cli_to_verified_raster_ms"] for x in record["switches"][1:]) if len(record["switches"])>1 else None
                record["close_summary_ms"]=summary(x["automation_command_to_exit_upper_bound_ms"] for x in record["close"] if not x.get("calibration")) if trial>=0 else None;save()
                key_values=[x["observed_server_ctrl_q_to_process_exit_ms"] for x in record["close"] if not x.get("calibration") and x.get("observed_server_ctrl_q_to_process_exit_ms") is not None]
                record["server_key_close_summary_ms"]=summary(key_values) if key_values else None;save()
        report["status"]="passed";save()
    except BaseException as error:
        report.update(status="failed",error=type(error).__name__+": "+str(error));save();raise
    finally:
        if child is not None and child.poll() is None:
            os.killpg(child.pid,signal.SIGTERM)
            try:child.wait(timeout=5)
            except subprocess.TimeoutExpired:os.killpg(child.pid,signal.SIGKILL);child.wait(timeout=5)
        observer.close()
        if DIAGNOSTIC:
            for index,(pid,actual,reference) in enumerate(DIAGNOSTICS):
                np.savez(output/f"slow-fence-{index}-{pid}.npz",actual=actual,reference=reference)


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("--run",action="store_true");p.add_argument("--session-file",type=Path);p.add_argument("--config",type=Path);p.add_argument("--output",type=Path);p.add_argument("--repeat",type=int,default=7);p.add_argument("--switches",type=int,default=100);p.add_argument("--idle-seconds",type=int,default=20);p.add_argument("--stacks",nargs="+",choices=["rust","csharp"],default=["rust","csharp"]);p.add_argument("--diagnostic",action="store_true");a=p.parse_args();DIAGNOSTIC=a.diagnostic
    if not a.run:print("Plan only. Use --run --session-file OWNED --config SYNTHETIC --output NEW. No host desktop or app profile.")
    else:run(a)
