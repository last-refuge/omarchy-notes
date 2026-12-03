#!/usr/bin/env python3
"""Additional isolated agent-loop diagnostics; no GUI, no original-source edits."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import compare_builds as old
import stack_efficiency_builds as bench


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run',type=Path)
    parser.add_argument('--dotnet',type=Path,default=Path.home()/'.dotnet/dotnet')
    parser.add_argument('--skip-check',action='store_true')
    args=parser.parse_args();root=args.run.resolve()
    if not root.is_relative_to((bench.HERE/'runs').resolve()):
        parser.error('expected existing owned benchmark run')
    path=root/'report.json';report=json.loads(path.read_text())
    if report['status']!='complete':
        parser.error('main run must complete first')
    def save():
        temp=path.with_suffix('.tmp');temp.write_text(json.dumps(report,indent=2)+'\n');temp.replace(path)
    report['feedback_status']='running';save()
    common=['--disable-build-servers','-m:4','-nr:false','-p:UseSharedCompilation=false','-p:NuGetAudit=false','-p:EnableSourceControlManagerQueries=false','-p:SourceRevisionId='+report['csharp_revision']]
    def record(language,phase,command,source,env,index=1,allow_failure=False):
        print(language,phase,index,flush=True)
        directory=root/'measurements'/f'{len(report["samples"]):03}-{language}-{phase}-{index}'
        receipt=bench.measure(command,source,env,directory,allow_failure=allow_failure)
        receipt.update(language=language,phase=phase,category='feedback',iteration=index)
        report['samples'].append(receipt);save();return receipt
    for language in ('csharp','rust'):
        source=root/f'debug-{language}'/'source'
        env=old.build_environment(root/(language+'-cache'),root,report['jobs']);env['CARGO_TARGET_DIR']=str(source.parent/'cargo-target')
        app=source/('crates/omarchy-notes/src/main.rs' if language=='rust' else 'src/OmarchyNotes.Avalonia/Program.cs')
        build=['cargo','build','--locked','--offline','-p','omarchy-notes-preview','--bin','omarchy-notes-rust'] if language=='rust' else [str(args.dotnet),'build','src/OmarchyNotes.Avalonia/OmarchyNotes.Avalonia.csproj','-c','Debug','--no-restore',*common]
        artifact=Path(env['CARGO_TARGET_DIR'])/'debug/omarchy-notes-rust' if language=='rust' else source/'src/OmarchyNotes.Avalonia/bin/Debug/net10.0'
        record(language,'feedback_setup_build',build,source,env)
        original=app.read_bytes();original_hash=old.digest(app)
        primary=old.primary_artifact(artifact)
        try:
            for index in range(1,6):
                suffix=f'\nfn efficiency_compile_error_probe_{index}() {{ missing_benchmark_symbol(); }}\n' if language=='rust' else f'\nfile static class EfficiencyCompileErrorProbe{index} {{ static void Probe() => MissingBenchmarkSymbol(); }}\n'
                app.write_bytes(original+suffix.encode())
                receipt=record(language,'compiler_error_feedback',build,source,env,index,True)
                log=Path(receipt['stdout']).read_text()+Path(receipt['stderr']).read_text()
                expected='cannot find function' if language=='rust' else 'CS0103'
                symbol='missing_benchmark_symbol' if language=='rust' else 'MissingBenchmarkSymbol'
                verified=receipt['process_exit_code']!=0 and expected in log and symbol in log and primary==old.primary_artifact(artifact)
                receipt.update(expected_failure_verified=verified,primary_artifact_unchanged=primary==old.primary_artifact(artifact),expected_diagnostic=expected,
                               timing_endpoint='process exit following compiler diagnostic; first diagnostic emission was not timestamped')
                save()
                if not verified:
                    report['feedback_status']='failed';save()
                    raise RuntimeError(f'Unexpected compilation diagnostic/output: {language}')
        finally:
            app.write_bytes(original)
            report.setdefault('feedback_source_restoration',{})[language]={'sha256':old.digest(app),'original_sha256':original_hash,'unchanged':old.digest(app)==original_hash}
            save()
        if language=='rust' and not args.skip_check:
            check=['cargo','check','--locked','--offline','-p','omarchy-notes-preview','--bin','omarchy-notes-rust']
            record(language,'cargo_check_initial_setup',check,source,env)
            ui=source/'crates/notes-ui/src/shell.rs';original_ui=ui.read_bytes()
            try:
                for index in range(1,6):
                    bench.change(app,'app',500+index)
                    record(language,'cargo_check_app_edit',check,source,env,index)
                for index in range(1,4):
                    bench.change(ui,'app',500+index)
                    record(language,'cargo_check_ui_edit',check,source,env,index)
            finally:
                app.write_bytes(original)
                ui.write_bytes(original_ui)
                report['feedback_source_restoration'][language]['after_cargo_check_unchanged']=old.digest(app)==original_hash
                report['feedback_source_restoration'][language]['ui_after_cargo_check_unchanged']=ui.read_bytes()==original_ui
                save()
    report['original_after']=old.baseline();report['original_metadata_unchanged']=report['original_before']==report['original_after']
    report['definitions']['compiler_error_feedback']='Five unique undefined-function app edits: expected real compiler diagnostics, nonzero exits, no changed app binary; sources restored byte-for-byte. Timer ends at process exit after diagnostic (not first emission).'
    report['definitions']['cargo_check']='Rust customary dev check fast-path: first metadata graph setup separately, then five thin-app literal edits and three actual notes-ui shell edits with warm check cache. It does not code-generate/link executable; C#Debug build does, so endpoints differ.'
    report['feedback_status']='complete'
    save()


if __name__=='__main__':
    main()
