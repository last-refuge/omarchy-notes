#!/usr/bin/env python3
"""RID-specific deployment footprints; separate from cold/incremental timings."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import compare_builds as old
import stack_efficiency_builds as bench


def locked_versions(source):
    result={}
    for path in source.rglob('packages.lock.json'):
        for target,packages in json.loads(path.read_text())['dependencies'].items():
            if target=='net10.0':
                for name,package in packages.items():
                    if 'resolved' in package:
                        result[name.casefold()]=package['resolved']
    return result


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run',type=Path)
    parser.add_argument('--dotnet',type=Path,default=Path.home()/'.dotnet/dotnet')
    args=parser.parse_args();root=args.run.resolve()
    if not root.is_relative_to((bench.HERE/'runs').resolve()):
        parser.error('expected owned benchmark directory')
    path=root/'report.json';report=json.loads(path.read_text())
    if report['status']!='complete':
        parser.error('main build study must complete')
    def save():
        temporary=path.with_suffix('.tmp');temporary.write_text(json.dumps(report,indent=2)+'\n');temporary.replace(path)
    directory=root/'packaging';directory.mkdir()
    source=directory/'csharp-source';shutil.copytree(root/'csharp-source',source)
    original_versions=locked_versions(source)
    rust=root/'release-3-rust/cargo-target/release/omarchy-notes-rust'
    if not rust.exists():
        raise RuntimeError('Unmodified Release3 executable required')
    original_rust_hash=old.digest(rust)
    packaging={'status':'running','definitions':{
        'scope':'Actual Linux-x64 RID publish directories and stripped Rust executable copies, uncompressed bytes. Not equivalent complete Linux installers or transitive system-library closure.',
        'dotnet':'FDD requires separately installed shared .NET runtime. Self-contained includes managed/native .NET runtime, untrimmed, no AOT, no app ReadyToRun, no single-file compression. Both retain dependency native libraries/fonts/assets. Exclude only separatePDB/debug files for sansdebug number.',
        'restore':'RID-specific assets regenerated only in disposable packaging source; original base net10.0 package resolved versions verified unchanged. Runtime packs may be newly restored. Restore/publish measured once as setup/tool workflow, not cold build metrics.',
        'rust':'Original Release3 executable unchanged; separate copies strip-debug and strip-all, CLI --help smoke checked. Embedded fonts/assets retained; ldd records external ELF libraries, does not enumerate all runtime dlopen libraries/system services.'},'commands':[],'rust':{}}
    report['packaging']=packaging;save()
    try:
        for mode,flags in [('original',None),('strip_debug',['--strip-debug']),('strip_all',['--strip-all'])]:
            target=rust if flags is None else directory/f'omarchy-notes-rust-{mode}'
            if flags:
                shutil.copy2(rust,target)
                command=['strip',*flags,str(target)];subprocess.run(command,check=True)
                packaging['commands'].append({'command':command,'exit_code':0})
            smoke=subprocess.run([str(target),'--help'],capture_output=True,text=True)
            if smoke.returncode or 'Omarchy Notes' not in smoke.stdout:
                raise RuntimeError(f'Stripped Rust CLI failed: {mode}')
            packaging['rust'][mode]={'path':str(target),'sha256':old.digest(target),'size':old.size(target),'help_exit_code':smoke.returncode}
        ldd=subprocess.run(['ldd',str(rust)],capture_output=True,text=True)
        packaging['rust']['ldd']={'command':['ldd',str(rust)],'exit_code':ldd.returncode,'stdout':ldd.stdout,'stderr':ldd.stderr}
        env=old.build_environment(root/'csharp-cache',root,report['jobs'])
        project='src/OmarchyNotes.Avalonia/OmarchyNotes.Avalonia.csproj'
        config=root/'NuGet.cold.Config'
        def execute(phase,command):
            print('packaging',phase,flush=True)
            receipt=bench.measure(command,source,env,directory/phase)
            packaging['commands'].append({'phase':phase,**receipt});save();return receipt
        for mode,self_contained in [('framework_dependent','false'),('self_contained','true')]:
            props=['-p:SelfContained='+self_contained,'-p:PublishTrimmed=false','-p:PublishAot=false','-p:PublishReadyToRun=false','-p:PublishSingleFile=false']
            restore=[str(args.dotnet),'restore',project,'-r','linux-x64','--force-evaluate','--configfile',str(config),'--disable-build-servers','-m:1','-nr:false','-p:NuGetAudit=false','-p:RestoreLockedMode=false','-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=',*props]
            execute(mode+'_restore',restore)
            now=locked_versions(source)
            changed={name:{'before':version,'after':now.get(name)} for name,version in original_versions.items() if now.get(name)!=version}
            if changed:
                raise RuntimeError(f'RID packaging changed base dependency versions: {changed}')
            destination=directory/mode
            publish=[str(args.dotnet),'publish',project,'-c','Release','-r','linux-x64','--self-contained',self_contained,'--no-restore','-o',str(destination),'--disable-build-servers',f'-m:{report["jobs"]}','-nr:false','-p:UseSharedCompilation=false','-p:NuGetAudit=false','-p:EnableSourceControlManagerQueries=false','-p:SourceRevisionId='+report['csharp_revision'],*props]
            execute(mode+'_publish',publish)
            smoke_env=dict(env)
            smoke_root=str(args.dotnet.parent) if mode=='framework_dependent' else '/nonexistent-notes-benchmark-runtime'
            smoke_env.update(DOTNET_ROOT=smoke_root,DOTNET_ROOT_X64=smoke_root,DOTNET_MULTILEVEL_LOOKUP='0')
            smoke=subprocess.run([str(destination/'omarchy-notes-avalonia'),'--version'],env=smoke_env,capture_output=True,text=True)
            if smoke.returncode or 'omarchy-notes-avalonia' not in smoke.stdout:
                raise RuntimeError(f'Published app version smoke failed: {mode}: {smoke.stderr}')
            files={p.relative_to(destination).as_posix():{'bytes':p.stat().st_size,'sha256':old.digest(p)} for p in destination.rglob('*') if p.is_file()}
            native_dependencies=[]
            for native in [destination/'omarchy-notes-avalonia',*destination.rglob('*.so')]:
                deps=subprocess.run(['ldd',str(native)],capture_output=True,text=True)
                native_dependencies.append({'file':str(native.relative_to(destination)),'command':['ldd',str(native)],'exit_code':deps.returncode,'stdout':deps.stdout,'stderr':deps.stderr})
            packaging[mode]={'path':str(destination),'size':old.size(destination),'version_smoke':smoke.stdout.strip(),'version_smoke_environment':{key:smoke_env[key] for key in ('DOTNET_ROOT','DOTNET_ROOT_X64','DOTNET_MULTILEVEL_LOOKUP')},'file_manifest':files,'base_locked_versions_unchanged':True,'ldd_native_dependencies':native_dependencies}
            save()
        runtime=args.dotnet.parent/'shared/Microsoft.NETCore.App'
        packaging['installed_shared_dotnet_runtime']={p.name:{'path':str(p),'size':old.size(p)} for p in runtime.iterdir() if p.is_dir()}
        hostfxr=args.dotnet.parent/'host/fxr'
        packaging['installed_dotnet_hostfxr']={p.name:{'path':str(p),'size':old.size(p)} for p in hostfxr.iterdir() if p.is_dir()}
        packaging['dotnet_launcher_size']=old.size(args.dotnet)
        packaging['status']='complete'
    except BaseException as exc:
        packaging.update(status='failed',failure=f'{type(exc).__name__}: {exc}');raise
    finally:
        packaging['original_release3_rust_hash_unchanged']=old.digest(rust)==original_rust_hash
        report['original_after']=old.baseline();report['original_metadata_unchanged']=report['original_before']==report['original_after'];save()


if __name__=='__main__':
    main()
