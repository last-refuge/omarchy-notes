#!/usr/bin/env python3
"""Warm Roslyn-server variant with a unique owned pipe/PID and temporary profile."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import uuid
import compare_builds as old
import stack_efficiency_builds as bench


def server_usage(pid):
    values=(Path('/proc')/str(pid)/'stat').read_text().rsplit(')',1)[1].split()
    ticks=os.sysconf('SC_CLK_TCK')
    return {'user_seconds':int(values[11])/ticks,'system_seconds':int(values[12])/ticks,
            'rss_kib':int(values[21])*os.sysconf('SC_PAGE_SIZE')//1024,'start_ticks':int(values[19])}


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run',type=Path)
    parser.add_argument('--dotnet',type=Path,default=Path.home()/'.dotnet/dotnet')
    args=parser.parse_args();root=args.run.resolve()
    if not root.is_relative_to((bench.HERE/'runs').resolve()):
        parser.error('expected owned benchmark directory')
    path=root/'report.json';report=json.loads(path.read_text())
    if report['status']!='complete':
        parser.error('baseline must complete')
    def save():
        temporary=path.with_suffix('.tmp');temporary.write_text(json.dumps(report,indent=2)+'\n');temporary.replace(path)
    source=root/'debug-csharp/source';app=source/'src/OmarchyNotes.Avalonia/Program.cs';core=source/'src/OmarchyNotes.Core/RichDocument.cs';ui=source/'src/OmarchyNotes.Avalonia/MainWindow.cs'
    originals={p:p.read_bytes() for p in (app,core,ui)}
    temporary=Path(tempfile.mkdtemp(prefix='notes-roslyn-'))
    pipe='notes-eff-'+uuid.uuid4().hex[:12]
    env=old.build_environment(root/'csharp-cache',root,report['jobs'])
    home=root/'server-dotnet-home';home.mkdir(exist_ok=True)
    env.update(TMPDIR=str(temporary),TMP=str(temporary),TEMP=str(temporary),DOTNET_CLI_HOME=str(home),DOTNET_CLI_USE_MSBUILD_SERVER='0')
    compiler=args.dotnet.parent/'sdk/10.0.404/Roslyn/bincore/VBCSCompiler.dll'
    server_command=[str(args.dotnet),'exec',str(compiler),'-pipename:'+pipe]
    server_log=(root/'roslyn-server.log').open('wb')
    server=subprocess.Popen(server_command,env=env,stdout=server_log,stderr=subprocess.STDOUT,start_new_session=True)
    info={'status':'running','pid':server.pid,'pipe':pipe,'temporary_profile':str(temporary),'dotnet_home':str(home),'command':server_command,
          'primary_source':'https://github.com/dotnet/roslyn/blob/main/src/Compilers/Core/MSBuildTask/ManagedCompiler.cs',
          'local_sdk_target':'/home/jason/.dotnet/sdk/10.0.404/Roslyn/Microsoft.CSharp.Core.targets:160'}
    report['roslyn_server_variant']=info;save()
    build=[str(args.dotnet),'build','src/OmarchyNotes.Avalonia/OmarchyNotes.Avalonia.csproj','-c','Debug','--no-restore',f'-m:{report["jobs"]}','-nr:false','-p:UseSharedCompilation=true','-p:SharedCompilationId='+pipe,'-p:NuGetAudit=false','-p:EnableSourceControlManagerQueries=false','-p:SourceRevisionId='+report['csharp_revision'],'-v:normal']
    try:
        time.sleep(.15)
        if server.poll() is not None:
            raise RuntimeError('Owned compiler server did not stay running')
        proc=Path('/proc')/str(server.pid)
        commandline=(proc/'cmdline').read_bytes().replace(b'\0',b' ').decode()
        vars=dict(row.split(b'=',1) for row in (proc/'environ').read_bytes().split(b'\0') if b'=' in row)
        if pipe not in commandline or vars.get(b'TMPDIR')!=str(temporary).encode() or vars.get(b'DOTNET_CLI_HOME')!=str(home).encode():
            raise RuntimeError('Compiler PID/profile ownership could not be proven')
        identity=server_usage(server.pid)['start_ticks'];info['ownership_verified']=True;save()
        for phase in ('roslyn_server_warmup','roslyn_server_noop','roslyn_server_app_edit','roslyn_server_core_edit','roslyn_server_ui_edit'):
            for i in range(1,2 if phase.endswith('warmup') else 4 if phase.endswith('ui_edit') else 6):
                if server.poll() is not None or server_usage(server.pid)['start_ticks']!=identity:
                    raise RuntimeError('Owned compiler server identity changed')
                edit=None
                if phase.endswith('warmup') or phase.endswith('app_edit'):
                    edit=bench.change(app,'app',700 if phase.endswith('warmup') else 700+i)
                elif phase.endswith('core_edit'):
                    edit=bench.change(core,'core',700+i)
                elif phase.endswith('ui_edit'):
                    edit=bench.change(ui,'app',700+i)
                before=server_usage(server.pid)
                print('csharp',phase,i,flush=True)
                result=bench.measure(build,source,env,root/'measurements'/f'{len(report["samples"]):03}-csharp-{phase}-{i}')
                after=server_usage(server.pid)
                result.update(language='csharp',phase=phase,category='roslyn-server',iteration=i,edit=edit,owned_server_before=before,owned_server_after=after)
                result['metrics'].update(server_user_seconds=after['user_seconds']-before['user_seconds'],server_system_seconds=after['system_seconds']-before['system_seconds'],server_rss_after_kib=after['rss_kib'])
                result['metrics']['user_seconds_with_owned_server']=result['metrics']['user_seconds']+result['metrics']['server_user_seconds']
                result['metrics']['system_seconds_with_owned_server']=result['metrics']['system_seconds']+result['metrics']['server_system_seconds']
                log=Path(result['stdout']).read_text()+Path(result['stderr']).read_text()
                server_lines=[line.strip() for line in log.splitlines() if 'CompilerServer:' in line]
                result['compiler_server_diagnostic_lines']=server_lines
                if edit and not any('server processed compilation' in line for line in server_lines):
                    raise RuntimeError('Cannot prove shared compiler processed edited compilation')
                report['samples'].append(result);save()
        info['status']='complete'
    except BaseException as exc:
        info.update(status='failed',failure=f'{type(exc).__name__}: {exc}')
        raise
    finally:
        for p,data in originals.items():
            p.write_bytes(data)
        info['source_restoration_verified']=all(p.read_bytes()==data for p,data in originals.items())
        if server.poll() is None:
            server.terminate()
            try:
                server.wait(timeout=3)
            except subprocess.TimeoutExpired:
                server.kill();server.wait()
        info.update(stopped_owned_pid=server.pid,exit_code=server.returncode,owned_process_gone=not (Path('/proc')/str(server.pid)).exists())
        server_log.close();shutil.rmtree(temporary)
        info['temporary_profile_removed']=not temporary.exists()
        report['definitions']['roslyn_server']='Practical warm C#Debug server variant: unique explicit SharedCompilationId/pipe, separately prestarted exact owned PID, private TMPDIR+DOTNET_CLI_HOME; MSBuild node reuse/server off. Diagnostic lines prove server processed each edit. All cleanup exactPID; no global shutdown. Child wait4 CPU/RSS excludes persistent server; separate /proc server CPU deltas and before/after RSS retained, not comparable aggregate peak memory. Noop does not invoke compiler.'
        report['original_after']=old.baseline();report['original_metadata_unchanged']=report['original_before']==report['original_after'];save()


if __name__=='__main__':
    main()
