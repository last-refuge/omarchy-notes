#!/usr/bin/env python3
"""Retain compact portable evidence, full raw receipts and reproduction sources."""
import argparse
import hashlib
import json
from pathlib import Path
import statistics
import tarfile
import tomllib
import compare_builds as old
import stack_efficiency_builds as bench
import summarize_stack_efficiency as summary


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run',type=Path)
    parser.add_argument('--output',type=Path,default=old.AVALONIA/'docs/evidence/stack-efficiency')
    args=parser.parse_args();root=args.run.resolve();out=args.output.resolve()
    if not root.is_relative_to((bench.HERE/'runs').resolve()) or not out.is_relative_to(old.AVALONIA.resolve()):
        parser.error('expected owned run and Avalonia evidence directory')
    path=root/'report.json';report=json.loads(path.read_text())
    for key,status in [('baseline',report['status']),('UI',report.get('ui_edit_status')),
                       ('feedback',report.get('feedback_status')),('Roslyn',report.get('roslyn_server_variant',{}).get('status')),
                       ('packaging',report.get('packaging',{}).get('status'))]:
        if status!='complete':
            raise RuntimeError(f'Cannot finalize incomplete {key} phase: {status}')
    report['definitions']['resources']='Small exec-isolated collector avoids old archive-controller inherited-memory floor. wait4 exact commandwall/CPU/max-individualRSS. Sampled process-group treeRSS/PSS lowerbounds; RSSdoublecountssharedpages. Policies/counters/observerCPU perreceipt: Rustcoldrestorehostwide50ms; firstRustcompileRSS50ms/PSS500ms; latercommands owneddescendantRSS250ms/PSS1000ms. No zeroobserverimpact claim. SubsecondPSS canmissallocations.'
    lock=tomllib.loads((root/'rust-source/Cargo.lock').read_text())
    report['renderers']={'csharp_declared':old.renderer_versions(root/'csharp-source'),
                         'rust_locked':[{k:p[k] for k in ('name','version','source') if k in p} for p in lock['package'] if p['name'] in {'gpui','gpui_wgpu','wgpu','wgpu-hal','cosmic-text'}]}
    report['native_pkg_config_versions']=old.native_versions()
    first=[s for s in report['samples'] if s['phase']=='release_clean_build' and s['language']=='rust']
    cs=[s['metrics']['wall_seconds'] for s in report['samples'] if s['phase']=='release_clean_build' and s['language']=='csharp']
    report['observer_policy_sensitivity']={'all_rust_release_clean_wall_seconds':[s['metrics']['wall_seconds'] for s in first],
                                          'later_lower_frequency_rust_clean_wall_seconds':[s['metrics']['wall_seconds'] for s in first[1:]],
                                          'later_two_rust_median_seconds':statistics.median(s['metrics']['wall_seconds'] for s in first[1:]),
                                          'csharp_clean_median_seconds':statistics.median(cs),
                                          'interpretation':'Descriptive sensitivity to excluding first denser-sampled Rust compilation; order/thermal/cache effects remain confounded. Do not causally attribute timing difference to observer.'}
    test_proof=[]
    for row in report['samples']:
        if row['phase'] not in ('test_first_compile_and_run','core_edit_test_loop'):
            continue
        log=Path(row['stdout']).read_text()+Path(row['stderr']).read_text()
        import re
        correct=bool(re.search(r'1 passed; 0 failed',log)) if row['language']=='rust' else bool(re.search(r'Passed:\s+1,.*Total:\s+1',log))
        test_proof.append({'language':row['language'],'phase':row['phase'],'iteration':row['iteration'],'exactly_one_focused_test_passed':correct})
    if not all(row['exactly_one_focused_test_passed'] for row in test_proof):
        raise RuntimeError('Focused test output did not prove one actual pass')
    report['focused_test_output_verification']=test_proof
    report['original_after']=old.baseline();report['original_metadata_unchanged']=report['original_before']==report['original_after']
    if not report['original_metadata_unchanged']:
        raise RuntimeError('Original tracked source/output/profile metadata changed; inspect before publication')
    harness=sorted({*bench.HERE.glob('*stack_efficiency*.py'),bench.HERE/'build_resources.py',bench.HERE/'compare_builds.py',bench.HERE/'summarize_builds.py'})
    report['final_reproduction_harness']={'note':'Captured final reproduction scripts; retained first Rust restore/compile collectors had denser sampling as recorded per receipt, not falsely identified as identical source. Final scripts default to lower-overhead250/1000ms.',
                                         'files':{str(p.relative_to(old.ROOT)):old.digest(p) for p in harness}}
    path.write_text(json.dumps(report,indent=2)+'\n')
    out.mkdir(parents=True,exist_ok=True)
    (out/'builds-report.json').write_text(json.dumps(report,indent=2)+'\n')
    result=summary.summarize(report)
    (out/'builds-summary.json').write_text(json.dumps(result,indent=2)+'\n')
    (out/'builds-summary.md').write_text(summary.markdown(result))
    logs=set()
    for receipt in [*report['samples'],*report['packaging']['commands']]:
        for key in ('stdout','stderr'):
            if key in receipt:
                value=Path(receipt[key]);logs.add(value)
                metrics=value.parent/'time.json'
                if metrics.exists():logs.add(metrics)
    logs.update(p for p in root.glob('*.log') if p.is_file())
    with tarfile.open(out/'builds-raw-logs.tar.gz','w:gz') as archive:
        for value in sorted(logs):archive.add(value,arcname=str(value.relative_to(root)))
    with tarfile.open(out/'builds-reproduction-harness.tar.gz','w:gz') as archive:
        for value in harness:archive.add(value,arcname=str(value.relative_to(old.ROOT)))
    receipts={p.name:{'bytes':p.stat().st_size,'sha256':old.digest(p)} for p in out.glob('builds-*') if p.is_file()}
    (out/'builds-evidence-manifest.json').write_text(json.dumps(receipts,indent=2)+'\n')
    print(summary.markdown(result))


if __name__=='__main__':
    main()
