#!/usr/bin/env python3
"""Publish complete measured samples, uncertainty and command/log receipts."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import statistics
from summarize_builds import distribution


METRICS=('wall_seconds','user_seconds','system_seconds','max_rss_kib',
         'sampled_peak_tree_rss_kib','sampled_peak_tree_pss_kib',
         'sampler_cpu_seconds','sample_count','sampled_peak_process_count')
METRICS+=('user_seconds_with_owned_server','system_seconds_with_owned_server',
          'server_user_seconds','server_system_seconds','server_rss_after_kib')


def summarize(report):
    groups={}
    for row in report['samples']:
        if (row['process_exit_code'] or row['metrics'].get('exit_code')) and not row.get('expected_failure_verified'):
            continue
        group=groups.setdefault(row['phase'],{}).setdefault(row['language'],{})
        for key in METRICS:
            if key in row['metrics']:
                group.setdefault(key,[]).append(row['metrics'][key])
        if 'artifact' in row:
            for key in ('bytes','bytes_without_separate_debug_files','files'):
                group.setdefault('artifact_'+key,[]).append(row['artifact'][key])
    samples={phase:{language:{metric:distribution(values) for metric,values in data.items()}
                              for language,data in languages.items()} for phase,languages in groups.items()}
    ratios={}
    for phase,languages in samples.items():
        if {'rust','csharp'}<=languages.keys():
            r=languages['rust']['wall_seconds']['median'];c=languages['csharp']['wall_seconds']['median']
            ratios[phase]={'rust_over_csharp_wall_median':r/c,'rust_minus_csharp_wall_median_seconds':r-c}
    packaging=report.get('packaging',{})
    packaging_sizes={'status':packaging.get('status'),
                     'rust':{name:row['size'] for name,row in packaging.get('rust',{}).items() if isinstance(row,dict) and 'size' in row},
                     'csharp':{mode:packaging[mode]['size'] for mode in ('framework_dependent','self_contained') if mode in packaging},
                     'shared_dotnet_runtime':packaging.get('installed_shared_dotnet_runtime'),
                     'dotnet_hostfxr':packaging.get('installed_dotnet_hostfxr')}
    return {'status':report['status'],'feedback_status':report.get('feedback_status'),'ui_edit_status':report.get('ui_edit_status'),
            'roslyn_server_status':report.get('roslyn_server_variant',{}).get('status'),'packaging_sizes':packaging_sizes,'source_directories':report['source_directories'],
            'rust_revision':report['rust_revision'],'csharp_head':report['csharp_revision'],
            'csharp_working_inventory_sha256':report['csharp_snapshot']['inventory_sha256'],
            'definitions':report['definitions'],'host':report['host'],'jobs':report['jobs'],
            'original_metadata_unchanged':report.get('original_metadata_unchanged'),
            'successful_samples':sum(not row['process_exit_code'] for row in report['samples']),
            'verified_compiler_failure_samples':sum(bool(row.get('expected_failure_verified')) for row in report['samples']),
            'samples':samples,'ratios':ratios}


def markdown(summary):
    lines=['# Current-source stack build measurements','',
           f"Status: **{summary['status']}**. {summary['successful_samples']} successful command samples; four scheduler jobs.",
           '', 'Wall values are medians; ranges and n shown. Raw JSON retains exact CPU time, sampled tree RSS/PSS, individual-process peak RSS, commands and logs.', '',
           '| Phase | Rust seconds (range; n) | C# seconds (range; n) | Rust/C# median |',
           '|---|---:|---:|---:|']
    for phase,groups in summary['samples'].items():
        cells=[]
        for language in ('rust','csharp'):
            value=groups.get(language,{}).get('wall_seconds')
            cells.append('—' if not value else f"{value['median']:.4f} ({value['minimum']:.4f}–{value['maximum']:.4f}; {value['n']})")
        ratio=summary['ratios'].get(phase,{}).get('rust_over_csharp_wall_median')
        lines.append(f"| {phase} | {cells[0]} | {cells[1]} | {'—' if ratio is None else f'{ratio:.2f}×'} |")
    lines+=['','Release clean builds use independent empty output directories, shared dependency caches after the first cold restore. Debug has one initial dependency-warm clean sample, followed by repeated edited/no-op loops. All code mutations occur in disposable copies. Installed SDK/compiler downloads, OS page cache clearing and security audits are excluded. NuGet contains precompiled framework packages; GPUI dependencies build from source. Default optimization/debug/incremental settings differ and are retained.', '',
            'Memory: exact wait4 maximum individual process RSS is distinct from sampled aggregate descendant RSS/PSS. RSS double counts shared pages. Peaks are sampled lower bounds; short-lived peaks may be missed. Collector CPU overhead and sampling intervals are reported per phase. Cold Rust dependency restore used the original host-wide50ms collector; first Rust compilation used descendant RSS50ms/PSS500ms; subsequent commands use descendant RSS250ms/PSS1000ms to reduce observer overhead. The machine has spare cores beyond the four-job build bound, but no zero-impact observer claim is made.', '',
            f"Original Rust source/output/live-profile metadata unchanged: **{summary.get('original_metadata_unchanged')}**.", '']
    return '\n'.join(lines)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('report',type=Path)
    parser.add_argument('--output',type=Path)
    args=parser.parse_args()
    summary=summarize(json.loads(args.report.read_text()))
    output=args.output or args.report.with_name('summary.json')
    output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(json.dumps(summary,indent=2)+'\n')
    output.with_suffix('.md').write_text(markdown(summary))
    print(markdown(summary))


if __name__=='__main__':
    main()
