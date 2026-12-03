#!/usr/bin/env python3
"""Representative UI implementation edits, preserving runtime's clean Release3."""
import argparse
import json
from pathlib import Path
import compare_builds as old
import stack_efficiency_builds as bench


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run',type=Path)
    parser.add_argument('--repeat',type=int,default=3)
    parser.add_argument('--dotnet',type=Path,default=Path.home()/'.dotnet/dotnet')
    args=parser.parse_args();root=args.run.resolve()
    if not root.is_relative_to((bench.HERE/'runs').resolve()):
        parser.error('expected owned benchmark directory')
    path=root/'report.json';report=json.loads(path.read_text())
    if report['status']!='complete':
        parser.error('baseline must complete')
    def save():
        temp=path.with_suffix('.tmp');temp.write_text(json.dumps(report,indent=2)+'\n');temp.replace(path)
    report['ui_edit_status']='running';save()
    common=['--disable-build-servers','-m:4','-nr:false','-p:UseSharedCompilation=false','-p:NuGetAudit=false','-p:EnableSourceControlManagerQueries=false','-p:SourceRevisionId='+report['csharp_revision']]
    for configuration in ('release','debug'):
        for language in (('rust','csharp') if configuration=='release' else ('csharp','rust')):
            directory=root/(f'release-1-{language}' if configuration=='release' else f'debug-{language}')
            source=directory/'source';env=old.build_environment(root/(language+'-cache'),root,report['jobs']);env['CARGO_TARGET_DIR']=str(directory/'cargo-target')
            ui=source/('crates/notes-ui/src/shell.rs' if language=='rust' else 'src/OmarchyNotes.Avalonia/MainWindow.cs')
            original=ui.read_bytes();before_hash=old.digest(ui)
            command=['cargo','build',*(['--release'] if configuration=='release' else []),'--locked','--offline','-p','omarchy-notes-preview','--bin','omarchy-notes-rust'] if language=='rust' else [str(args.dotnet),'build','src/OmarchyNotes.Avalonia/OmarchyNotes.Avalonia.csproj','-c',configuration.title(),'--no-restore',*common]
            phase=configuration+'_ui_setup';print(language,phase,flush=True)
            receipt=bench.measure(command,source,env,root/'measurements'/f'{len(report["samples"]):03}-{language}-{phase}-1')
            receipt.update(language=language,phase=phase,category='setup',iteration=1)
            report['samples'].append(receipt);save()
            try:
                for index in range(1,args.repeat+1):
                    edit=bench.change(ui,'app',900+index)
                    phase=configuration+'_ui_edit';print(language,phase,index,flush=True)
                    receipt=bench.measure(command,source,env,root/'measurements'/f'{len(report["samples"]):03}-{language}-{phase}-{index}')
                    receipt.update(language=language,phase=phase,category='ui',iteration=index,edit=edit,
                                   edit_scope='GPUI notes-ui shell render accessibility label' if language=='rust' else 'Avalonia MainWindow constructor title label')
                    report['samples'].append(receipt);save()
            finally:
                ui.write_bytes(original)
                report.setdefault('ui_source_restoration',{})[language+'_'+configuration]={'path':str(ui),'before_sha256':before_hash,'after_sha256':old.digest(ui),'unchanged':old.digest(ui)==before_hash}
                save()
    report['ui_edit_status']='complete'
    report['definitions']['app_edit']='Thin CLI/app entry-point diagnostic label edit. This is not the normal Rust GPUI implementation crate; separate UI edit samples cover the actual UI crate.'
    report['definitions']['ui_edit']='Three compiled presentation label edits per stack/profile. Rust notes-ui/src/shell.rs (GPUI render accessibility label); C#MainWindow.cs (window-title constructor). Same app build commands/defaults; edits within actual UI implementation component. Release1 disposable outputs used; unmodified Release3 retained for native runs. Source bytes restored exactly afterward.'
    report['original_after']=old.baseline();report['original_metadata_unchanged']=report['original_before']==report['original_after'];save()


if __name__=='__main__':
    main()
