#!/usr/bin/env python3
"""Publish build-wait scenarios only after the complete paired build study.

Consumes measured wall-clock samples, not LLM active time. UI implementation
edits and CLI executable shim edits remain distinct. Does not run a build.
"""
from pathlib import Path
import argparse,hashlib,json,statistics

p=argparse.ArgumentParser(description=__doc__)
p.add_argument('report',type=Path)
p.add_argument('--roslyn-configuration',choices=['debug','release'],required=True)
a=p.parse_args();report=json.loads(a.report.read_text())
for label,value in [('status',report.get('status')),('ui_edit_status',report.get('ui_edit_status')),('feedback_status',report.get('feedback_status')),('roslyn_server_variant.status',report.get('roslyn_server_variant',{}).get('status'))]:
    if value!='complete':p.error(f'Refusing final scenarios: {label}={value!r}; complete required')
OUT=Path(__file__).resolve().parent
SCENARIOS={
 'mixed_day_with_clean':{'clean':1,'app':40,'core':10,'noop':10},
 'mixed_day_without_clean':{'clean':0,'app':40,'core':10,'noop':10},
 'leaf_only_day_without_clean':{'clean':0,'app':40,'core':0,'noop':10},
}
def phase(language,name,minimum):
    samples=[s for s in report['samples'] if s['language']==language and s['phase']==name]
    if len(samples)<minimum:p.error(f'{language}/{name}: need{minimum} samples, got{len(samples)}')
    if any(s['metrics'].get('exit_code')!=0 or s['metrics'].get('timed_out') for s in samples):p.error(f'{language}/{name}: failed measurement')
    values=[s['metrics']['wall_seconds'] for s in samples]
    return {'phase':name,'n':len(values),'values':values,'median_seconds':statistics.median(values)}
def model(timings,counts,fraction=1):
    delta={k:timings['rust'][k]-timings['csharp'][k] for k in counts}
    parts={k:counts[k]*delta[k] for k in counts}
    nonclean=sum(v for k,v in parts.items() if k!='clean')
    savings=sum(parts.values())
    return {'counts_per_day':counts,'rust_build_wait_seconds_per_day':sum(counts[k]*timings['rust'][k] for k in counts),'csharp_build_wait_seconds_per_day':sum(counts[k]*timings['csharp'][k] for k in counts),'rust_minus_csharp_seconds_per_invocation':delta,'rust_minus_csharp_seconds_per_day_by_phase':parts,'synchronous_saved_seconds_per_day':savings,'critical_path_saved_seconds_per_day_at_half_overlap':savings*.5,'synchronous_saved_minutes_over_20_workdays':savings*20/60,'clean_builds_per_day_to_break_even_at_other_fixed_counts':max(0,-nonclean/delta['clean']) if delta['clean']>0 else None}
profiles={}
for configuration in ('release','debug'):
    for component in ('cli','ui'):
        name=f'{configuration}-{component}'
        names={'clean':configuration+'_clean_build','app':configuration+('_app_edit' if component=='cli' else '_ui_edit'),'core':configuration+'_core_edit','noop':configuration+'_noop'}
        measurements={stack:{key:phase(stack,value,3 if key=='app' and component=='ui' else 3 if key=='clean' and configuration=='release' else 1 if key=='clean' else 5) for key,value in names.items()} for stack in ('rust','csharp')}
        profiles[name]={'configuration':configuration,'component':component,'compiler_server':'disabled','measurements':measurements}
for component in ('cli','ui'):
    config=a.roslyn_configuration;name=f'{config}-{component}-roslyn-server'
    names={'clean':config+'_clean_build','app':'roslyn_server_'+('app_edit' if component=='cli' else 'ui_edit'),'core':'roslyn_server_core_edit','noop':'roslyn_server_noop'}
    measurements={'rust':profiles[f'{config}-{component}']['measurements']['rust'],'csharp':{key:phase('csharp',value,3 if key=='app' and component=='ui' else 1 if key=='clean' else 5) for key,value in names.items()}}
    profiles[name]={'configuration':config,'component':component,'compiler_server':'C# warm persistent Roslyn compiler; Rust normal baseline','clean_caveat':'Clean phase reuses baseline disabled-server clean sample; no claim of measured persistent-server clean timing. Prefer zero-clean examples for server variant. Server warmup/setup is excluded and recorded separately in source report.','measurements':measurements}
for name,profile in profiles.items():
    timings={stack:{key:value['median_seconds'] for key,value in values.items()} for stack,values in profile['measurements'].items()}
    profile['timings_seconds']=timings
    profile['scenarios']={key:model(timings,counts) for key,counts in SCENARIOS.items()}
    (OUT/f'cycle-timings-{name}.json').write_text(json.dumps(timings,indent=2)+'\n')
test_measurements={s:phase(s,'core_edit_test_loop',5) for s in ('rust','csharp')}
test_delta=test_measurements['rust']['median_seconds']-test_measurements['csharp']['median_seconds']
test_model={'measurements':test_measurements,'scope':'Focused core edit followed by that core test only; full GUI executable is not rebuilt. C# compiler servers disabled. Do not add this edit count to full core rebuild counts unless both commands are actually executed.','counts_and_synchronous_csharp_saved_seconds':{str(n):n*test_delta for n in (10,40,100)}}
result={'schema_version':1,'source_report':str(a.report.resolve()),'source_report_sha256':hashlib.sha256(a.report.read_bytes()).hexdigest(),'status':'complete','scope':'Build-wait arithmetic under assumed daily invocation frequencies. Not observed LLM active time, tokens, total project time, or runtime performance. Positive savings favors C#.','formula':'sum(count[phase]*(rust_median_seconds[phase]-csharp_median_seconds[phase]))','component_scope':{'cli':'Compiled executable diagnostic-string edit: Rust thin main/CLI shim; C# application assembly. This is not the Rust UI implementation edit.','ui':'Compiled UI implementation edit in notes-ui versus C# GUI app, measured separately in same frozen sources.'},'profiles':profiles,'focused_core_test_only':test_model}
rust_clean=[s for s in report['samples'] if s['language']=='rust' and s['phase']=='release_clean_build']
lighter=[s for s in rust_clean if s['metrics'].get('nominal_sample_interval_ms',0)>=250]
if lighter and len(lighter)<len(rust_clean):
    result['release_clean_sampler_sensitivity']={'main_model_uses_all_successful_samples':True,'all_rust_clean_median_seconds':statistics.median(s['metrics']['wall_seconds'] for s in rust_clean),'lighter_sampler_rust_clean_n':len(lighter),'lighter_sampler_rust_clean_median_seconds':statistics.median(s['metrics']['wall_seconds'] for s in lighter),'all_csharp_clean_median_seconds':profiles['release-ui']['timings_seconds']['csharp']['clean'],'scope':'First Rust clean sample used higher-overhead 50ms process-group sampling; subsequent samples use lighter sampling. This is an explicit sensitivity, not an interchangeable identical-method third trial or causal overhead correction.'}
(OUT/'development-cycle-models.json').write_text(json.dumps(result,indent=2)+'\n')
lines=['# Development build-wait scenarios','','These are assumed command frequencies applied to the completed measured median seconds. Positive seconds saved favors C#; negative favors Rust. They are not measured LLM active time, tokens, or overall project productivity. The UI profiles use real UI implementation edits; the CLI profiles use the separate executable shim edit.','', '| Profile | 1 clean + 40 edits + 10 core + 10 no-ops: C# seconds saved/day | 0 clean + 40 edits + 10 core + 10 no-ops | 0 clean + 40 edits + 0 core + 10 no-ops |','| --- | ---: | ---: | ---: |']
for name,data in profiles.items():
    lines.append('| '+name+' | '+' | '.join(f'{data["scenarios"][s]["synchronous_saved_seconds_per_day"]:+.2f}' for s in SCENARIOS)+' |')
lines+=['','Compiler waiting is fully synchronous in these examples. If only half the waiting blocks useful agent work, halve the saved seconds; task implementation, diagnosis, review and human intervention remain unmeasured. Twenty-workday projections and measured phase values are in [development-cycle-models.json](development-cycle-models.json).','','The Debug warm-Roslyn profiles exclude one-time server setup; their clean phase, where used, is the measured baseline clean build with servers disabled. Zero-clean variants describe steady state more directly. Cargo check-only feedback is a separate endpoint from a runnable build and is not substituted into these executable-build profiles.','','Focused core edit-and-test invocations rebuild only the tested core, not the GUI executable. Their C# baseline has servers disabled. They must not be double-counted as full core executable rebuilds unless the workflow actually executes both commands.','',f'| Focused edit-and-test | Rust median seconds | C# median seconds | C# seconds saved over 100 invocations |','| --- | ---: | ---: | ---: |',f'| Core test only | {test_measurements["rust"]["median_seconds"]:.4f} | {test_measurements["csharp"]["median_seconds"]:.4f} | {100*test_delta:+.2f} |','', 'The first Rust Release clean sample used heavier observation than the subsequent two. The raw study retains all three; the JSON includes the later-two sensitivity rather than concealing the method change. These small samples and illustrative frequencies are a local decision aid, not a causal language-productivity experiment.','']
(OUT/'development-cycle-models.md').write_text('\n'.join(lines))
metric_path=OUT/'agent-effort.json'
metrics=json.loads(metric_path.read_text());metrics['development_build_wait_models']={'evidence':'development-cycle-models.json','source_report_sha256':result['source_report_sha256'],'profile_names':list(profiles),'scope':result['scope']};metric_path.write_text(json.dumps(metrics,indent=2)+'\n')
print(json.dumps({name:{key:round(value['synchronous_saved_seconds_per_day'],3) for key,value in data['scenarios'].items()} for name,data in profiles.items()},indent=2))
