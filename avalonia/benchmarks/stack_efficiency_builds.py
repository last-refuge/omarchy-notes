#!/usr/bin/env python3
"""Current-source paired Release/dev build and agent feedback-loop measurements.

All mutation/compilation is isolated below avalonia/benchmarks/runs. Installed
toolchains retained. The actual Rust checkout, outputs and live profiles are read-only.
"""
from __future__ import annotations
import argparse
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import time
import compare_builds as old

HERE = Path(__file__).resolve().parent
SKIP = old.SKIP | {'docs', 'benchmarks', '.r', '.vs', '.idea'}


def working_snapshot(source: Path, destination: Path) -> dict:
    """Copy exact current product/test inputs, including untracked files, no outputs."""
    shutil.copytree(source, destination, ignore=shutil.ignore_patterns(*SKIP))
    files = old.inventory(destination)
    return {'mode': 'working-tree including uncommitted/untracked product files',
            'scope': 'Avalonia root configuration, src, vendor, fixtures, tests, scripts; docs/benchmarks/build outputs/caches excluded',
            'files': files, 'inventory_sha256': hashlib.sha256(json.dumps(files, sort_keys=True).encode()).hexdigest()}


def measure(command, cwd, env, destination, timeout=1800, allow_failure=False):
    destination.mkdir(parents=True)
    metrics_path = destination / 'time.json'
    start = dt.datetime.now(dt.timezone.utc).isoformat()
    launcher = [sys.executable, str(HERE / 'build_resources.py'), '--output', str(metrics_path), '--timeout', str(timeout), '--', *map(str, command)]
    with (destination / 'stdout.log').open('wb') as out, (destination / 'stderr.log').open('wb') as err:
        result = subprocess.run(launcher, cwd=cwd, env=env, stdout=out, stderr=err)
    metrics = json.loads(metrics_path.read_text()) if metrics_path.exists() else {'exit_code': result.returncode}
    receipt = dict(command=list(map(str, command)), cwd=str(cwd), started_utc=start,
                   process_exit_code=result.returncode, metrics=metrics,
                   stdout=str(destination / 'stdout.log'), stderr=str(destination / 'stderr.log'))
    if result.returncode and not allow_failure:
        (destination / 'failure.json').write_text(json.dumps(receipt, indent=2))
        raise RuntimeError(f'Build phase failed: {destination}; exit={result.returncode}')
    return receipt


def change(path, kind, index):
    before = path.read_text()
    if kind == 'app':
        import re
        changed, count = re.subn(r'Omarchy Notes(?: \[efficiency-\d+\])?', f'Omarchy Notes [efficiency-{index}]', before, count=1)
    else:
        needle = '32 MiB editing limit.' if path.suffix == '.rs' else 'The document exceeds 32 MiB.'
        import re
        changed, count = re.subn(re.escape(needle) + r'(?: \[efficiency-\d+\])?', needle + f' [efficiency-{index}]', before, count=1)
    if count != 1 or changed == before:
        raise ValueError(f'No distinct compiled edit: {path}')
    path.write_text(changed)
    return {'path': str(path), 'before_sha256': hashlib.sha256(before.encode()).hexdigest(),
            'after_sha256': old.digest(path), 'kind': kind, 'index': index,
            'description': 'compiled app diagnostic label' if kind == 'app' else 'compiled core oversize-document diagnostic literal'}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--prepare-only', action='store_true')
    parser.add_argument('--resume', action='store_true')
    parser.add_argument('--jobs', type=int, default=4)
    parser.add_argument('--repeat', type=int, default=3)
    parser.add_argument('--loop-repeat', type=int, default=5)
    parser.add_argument('--dotnet', type=Path, default=Path.home() / '.dotnet/dotnet')
    args = parser.parse_args()
    root = args.output.resolve()
    if not root.is_relative_to((HERE / 'runs').resolve()) or root == (HERE / 'runs').resolve():
        parser.error('output must be owned child below benchmarks/runs')
    report_path = root / 'report.json'
    def save():
        temporary = report_path.with_suffix('.tmp')
        temporary.write_text(json.dumps(report, indent=2) + '\n')
        temporary.replace(report_path)
    if args.resume:
        report = json.loads(report_path.read_text())
    else:
        root.mkdir(parents=True, exist_ok=False)
        before = old.baseline()
        rust_rev, archive = old.git_snapshot(old.FROZEN_RUST, root / 'rust-source')
        (root / 'rust-source.tar').write_bytes(archive)
        del archive
        cs_snapshot = working_snapshot(old.AVALONIA, root / 'csharp-source')
        with tarfile.open(root / 'csharp-source.tar', 'w') as out:
            out.add(root / 'csharp-source', arcname='avalonia')
        (root / 'csharp-source-files.json').write_text(json.dumps(cs_snapshot, indent=2) + '\n')
        report = dict(version=1, status='prepared', created_utc=dt.datetime.now(dt.timezone.utc).isoformat(),
                      rust_revision=rust_rev, csharp_revision=old.text(['git','rev-parse','HEAD'], old.ROOT),
                      csharp_snapshot=cs_snapshot, rust_archive_sha256=old.digest(root/'rust-source.tar'),
                      csharp_archive_sha256=old.digest(root/'csharp-source.tar'),
                      source_directories={'rust':str(root/'rust-source'),'csharp':str(root/'csharp-source')},
                      original_before=before, host=old.hardware(), jobs=args.jobs,
                      toolchains={'rustc':old.text(['rustc','-vV'],root/'rust-source'),
                                  'cargo':old.text(['cargo','--version'],root/'rust-source'),
                                  'dotnet':old.text([str(args.dotnet),'--info'],root/'csharp-source')},
                      definitions={
                          'cache':'First restore per stack uses empty dedicated dependency/user caches. One cache reused for following output-empty Release and Debug builds. Installed SDK/compiler retained; OS page caches uncontrolled; no privileged cache dropping.',
                          'release':'Three independent output-empty Release builds per stack, alternating order. First after dependency-cold restore, following dependency-warm. Default release optimization profiles, four build scheduler jobs, compiler servers disabled.',
                          'incremental':'Five app diagnostic-literal and five core diagnostic-literal edits per profile, retained compiled outputs; each edit unique and verified with hashes. Actual production files in isolated copies only.',
                          'debug':'One dependency-warm output-empty dev/Debug build per stack; Rust dev debug=1 and Cargo incremental defaults; C# Debug defaults. Five repeated noop/app/core samples.',
                          'test_loop':'Focused existing UTF16 summary test per stack, setup/test compilation reported separately; five unique core literal edit + focused test build/run cycles. Tests are comparable behavior, not identical framework workloads.',
                          'resources':'Small exec-isolated launcher avoids archive-controller inherited peak floor. wait4 wall/CPU/max individual RSS; sampled summed process-group RSS/PSS lower-bound peaks. Sampling intervals retained per phase; RSS double counts shared pages. Sampler excluded.',
                          'distribution':'Avalonia packages contain precompiled framework/native libraries; GPUI compiles source. System SQLite versus Rust bundledSQLite. Results describe these full stacks, not language compilers in isolation.',
                          'network_audit':'Locked dependencies. NuGetAudit=false for reproducible isolated restore; no vulnerability-audit pass claimed.',
                          'preservation':'Original Rust files, target, installed app and profile metadata checked before/after. Only isolated copies edited.'}, samples=[])
        save()
    if args.prepare_only:
        print(report_path, flush=True)
        return
    config = root / 'NuGet.cold.Config'
    config.write_text('<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>\n')
    envs = {language:old.build_environment(root / (language+'-cache'),root,args.jobs) for language in ('rust','csharp')}
    for env in envs.values():
        Path(env['DOTNET_CLI_HOME']).mkdir(parents=True,exist_ok=True)
    common_cs = ['--disable-build-servers',f'-m:{args.jobs}','-nr:false','-p:UseSharedCompilation=false','-p:NuGetAudit=false','-p:EnableSourceControlManagerQueries=false','-p:SourceRevisionId='+report['csharp_revision']]
    csproject = 'src/OmarchyNotes.Avalonia/OmarchyNotes.Avalonia.csproj'
    def execute(language, phase, command, source, env, category, iteration=1, extra=None):
        print(f'{language} {phase} {iteration}',flush=True)
        destination = root/'measurements'/f'{len(report["samples"]):03}-{language}-{phase}-{iteration}'
        result = measure(command,source,env,destination)
        result.update(language=language,phase=phase,category=category,iteration=iteration)
        if extra:
            result.update(extra)
        report['samples'].append(result)
        save()
        return result
    def commands(language,configuration,source,env):
        if language=='rust':
            flags=['--release'] if configuration=='release' else []
            return (['cargo','build',*flags,'--locked','--offline','-p','omarchy-notes-preview','--bin','omarchy-notes-rust'],
                    source/'crates/omarchy-notes/src/main.rs',source/'crates/notes-core/src/document.rs',
                    Path(env['CARGO_TARGET_DIR'])/('release' if configuration=='release' else 'debug')/'omarchy-notes-rust')
        return ([str(args.dotnet),'build',csproject,'-c',configuration.title(),'--no-restore',*common_cs],
                source/'src/OmarchyNotes.Avalonia/Program.cs',source/'src/OmarchyNotes.Core/RichDocument.cs',
                source/'src/OmarchyNotes.Avalonia/bin'/configuration.title()/'net10.0')
    try:
        report['status']='running';save()
        sources={}
        for trial in range(args.repeat):
            for language in (['rust','csharp'] if trial%2==0 else ['csharp','rust']):
                source=root/f'release-{trial+1}-{language}'/'source'
                shutil.copytree(root/(language+'-source'),source)
                env=dict(envs[language])
                env['CARGO_TARGET_DIR']=str(source.parent/'cargo-target')
                if language=='rust':
                    restore=['cargo','fetch','--locked','--target','x86_64-unknown-linux-gnu'] if trial==0 else None
                else:
                    restore=[str(args.dotnet),'restore',csproject,'--locked-mode','--configfile',str(config),'--disable-build-servers','-m:1','-nr:false','-p:NuGetAudit=false','-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=']
                    if trial==0:
                        restore.append('--no-http-cache')
                if restore:
                    execute(language,'dependency_restore_cold' if trial==0 else 'dependency_restore_warm',restore,source,env,'setup',trial+1)
                    if language=='csharp':
                        old.validate_nuget_cache(source,Path(env['NUGET_PACKAGES']))
                build,app,core,artifact=commands(language,'release',source,env)
                result=execute(language,'release_clean_build',build,source,env,'release',trial+1)
                result['artifact']=old.size(artifact)
                result['primary_artifact']=old.primary_artifact(artifact)
                result['cache_sizes']={key:old.size(Path(env[key])) for key in ('CARGO_HOME','CARGO_TARGET_DIR','NUGET_PACKAGES') if Path(env[key]).exists()}
                save()
                if trial==0:
                    sources[(language,'release')]=(source,env)
                    for phase in ('release_noop','release_app_edit','release_core_edit'):
                        for i in range(1,args.loop_repeat+1):
                            edit=change(app if 'app' in phase else core,'app' if 'app' in phase else 'core',i) if 'edit' in phase else None
                            execute(language,phase,build,source,env,'release',i,{'edit':edit} if edit else None)
        for language in ('csharp','rust'):
            source=root/f'debug-{language}'/'source'
            shutil.copytree(root/(language+'-source'),source)
            env=dict(envs[language]);env['CARGO_TARGET_DIR']=str(source.parent/'cargo-target')
            if language=='csharp':
                execute(language,'debug_restore',[str(args.dotnet),'restore',csproject,'--locked-mode','--configfile',str(config),'--disable-build-servers','-m:1','-nr:false','-p:NuGetAudit=false','-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders='],source,env,'setup')
            build,app,core,artifact=commands(language,'debug',source,env)
            result=execute(language,'debug_clean_build',build,source,env,'debug')
            result['artifact']=old.size(artifact);result['primary_artifact']=old.primary_artifact(artifact);save()
            sources[(language,'debug')]=(source,env)
            for phase in ('debug_noop','debug_app_edit','debug_core_edit'):
                for i in range(1,args.loop_repeat+1):
                    edit=change(app if 'app' in phase else core,'app' if 'app' in phase else 'core',i) if 'edit' in phase else None
                    execute(language,phase,build,source,env,'debug',i,{'edit':edit} if edit else None)
            if language=='rust':
                test=['cargo','test','--locked','--offline','-p','notes-core','--','document::tests::summaries_preserve_line_and_utf16_limits','--exact']
            else:
                testproject='tests/OmarchyNotes.Core.Tests/OmarchyNotes.Core.Tests.csproj'
                execute(language,'test_restore',[str(args.dotnet),'restore',testproject,'--locked-mode','--configfile',str(config),'--disable-build-servers','-m:1','-nr:false','-p:NuGetAudit=false','-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders='],source,env,'setup')
                test=[str(args.dotnet),'test',testproject,'-c','Debug','--no-restore','--filter','FullyQualifiedName~SummaryUsesQtUtf16AndMultilineRules',*common_cs]
            execute(language,'test_first_compile_and_run',test,source,env,'test')
            for i in range(1,args.loop_repeat+1):
                edit=change(core,'core',i+args.loop_repeat)
                execute(language,'core_edit_test_loop',test,source,env,'test',i,{'edit':edit})
        report['status']='complete'
    except BaseException as exc:
        report['status']='interrupted' if isinstance(exc,KeyboardInterrupt) else 'failed'
        report['failure']=f'{type(exc).__name__}: {exc}'
        raise
    finally:
        report['original_after']=old.baseline()
        report['original_metadata_unchanged']=report['original_before']==report['original_after']
        save()
    print(report_path,flush=True)


if __name__=='__main__':
    main()
