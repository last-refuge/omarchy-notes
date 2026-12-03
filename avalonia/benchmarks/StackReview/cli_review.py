#!/usr/bin/env python3
"""Matched one-shot durable capture/receipt command timings; synthetic profiles only."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import resource
import shutil
import sqlite3
import statistics
import subprocess
import tempfile
import time
import uuid

ROOT=Path(__file__).resolve().parents[3]

def run_owned(args,private):
    out=args.output.resolve()
    if not out.is_relative_to(ROOT/'avalonia/artifacts') or out.exists():raise RuntimeError('Use a new directory under avalonia/artifacts')
    config=json.loads(args.config.read_text())
    for spec in config.values():
        for key in ['executable','library']:
            if not Path(spec[key]).resolve().is_relative_to(ROOT/'avalonia'):raise RuntimeError('Only isolated copies allowed')
    out.mkdir(parents=True)
    env=os.environ.copy();env['DOTNET_ROOT']='/home/jason/.dotnet'
    for name in ['DISPLAY','WAYLAND_DISPLAY','WAYLAND_SOCKET','DBUS_SESSION_BUS_ADDRESS','AT_SPI_BUS_ADDRESS']:env.pop(name,None)
    for key,name in [('XDG_RUNTIME_DIR','runtime'),('XDG_CONFIG_HOME','config'),('XDG_DATA_HOME','data'),('XDG_STATE_HOME','state'),('XDG_CACHE_HOME','cache')]:
        directory=private/name;directory.mkdir(mode=0o700);env[key]=str(directory)
    result={'status':'incomplete','method':'Fresh process to exit, production durable capture and receipt lookup CLI; closed2-note database copied outside timing for each invocation. No GUI. SDK installed, warm/uncontrolled OS caches. CPU=user+system childtime. Memory intentionally not inferred from forked lightweight CLI commands.','source':config,'samples':[]}
    text=('Benchmark capture: research planning é 日本語 العربية.\n'+('One-shot capture comparison. '*40)).rstrip()
    for trial in range(args.repeat):
        for stack in (['rust','csharp'] if trial%2==0 else ['csharp','rust']):
            spec=config[stack];exe=Path(spec['executable']);library=out/f'{stack}-{trial}'
            shutil.copytree(spec['library'],library)
            request=str(uuid.UUID(int=0x50000000000040008000000000000000+trial))
            for operation,extra in [('capture',['--capture',text,'--request-id',request]),('receipt',['--capture-status',request])]:
                command=[str(exe),'--data-dir',str(library)]+extra
                before=resource.getrusage(resource.RUSAGE_CHILDREN);started=time.perf_counter_ns()
                process=subprocess.run(command,env=env,capture_output=True,text=True,timeout=30)
                elapsed=(time.perf_counter_ns()-started)/1e6;after=resource.getrusage(resource.RUSAGE_CHILDREN)
                if process.returncode!=0:raise RuntimeError(stack+' '+operation+': '+process.stderr)
                (out/f'{stack}-{trial}-{operation}.log').write_text(process.stdout+process.stderr)
                if request not in process.stdout+process.stderr:raise RuntimeError('Wrong receipt identity')
                result['samples'].append({'stack':stack,'operation':operation,'trial':trial,'wall_ms':elapsed,'cpu_ms':((after.ru_utime-before.ru_utime)+(after.ru_stime-before.ru_stime))*1000,'exit_code':process.returncode})
            with sqlite3.connect('file:'+str(library/'library.sqlite3')+'?mode=ro',uri=True) as db:
                notes=db.execute('SELECT plain_text FROM notes').fetchall()
                if len(notes)!=3 or sum(row[0]==text for row in notes)!=1:raise RuntimeError('Capture did not commit exactly once with exact text')
    result['summary']={}
    for operation in ['capture','receipt']:
        result['summary'][operation]={}
        for stack in ['rust','csharp']:
            values=[x['wall_ms'] for x in result['samples'] if x['stack']==stack and x['operation']==operation]
            result['summary'][operation][stack]={'n':len(values),'median_ms':statistics.median(values),'min_ms':min(values),'max_ms':max(values),'values_ms':values}
    result.update(status='passed',capture_utf8_bytes=len(text.encode()),exact_committed_text_sha256=hashlib.sha256(text.encode()).hexdigest())
    (out/'result.json').write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result['summary'],indent=2))

def run(args):
    # Unix-domain socket paths must remain below108bytes. Even a closed owner
    # lookup validates its runtime path before taking the library lock.
    with tempfile.TemporaryDirectory(prefix='ncli-') as scratch:
        run_owned(args,Path(scratch))

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--run',action='store_true');p.add_argument('--config',type=Path);p.add_argument('--output',type=Path);p.add_argument('--repeat',type=int,default=10);a=p.parse_args()
    if not a.run:print('Plan only. Supply --run --config SYNTHETIC_SMALL_LIBRARY_CONFIG --output NEW_DIRECTORY.')
    else:run(a)
