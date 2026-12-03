#!/usr/bin/env python3
"""Read-only source/history census; writes only this evidence directory."""
from pathlib import Path
import datetime, difflib, hashlib, json, re, subprocess, tomllib
ROOT = Path(__file__).resolve().parents[4]
OUT = Path(__file__).resolve().parent
RUST_REF = '248c22716dd0cf6fdf0940e8fc0b68b254821aa9'
CS_FIRST = '9e8d9bd1d21028fc24b99b3a091ef54b74166de9'
CS_BENCH = '88547ba31282ea5ff257dd3771c5ddf814b42c71'
def git(*args):
    return subprocess.check_output(['git', '-C', str(ROOT), *args])
def tracked(ref, prefix, suffix):
    return {p: git('show', ref + ':' + p) for p in git('ls-tree','-r','--name-only',ref,'--',prefix).decode().splitlines() if p.endswith(suffix)}
def live(prefix, suffix):
    return {str(p.relative_to(ROOT)):p.read_bytes() for p in sorted((ROOT/prefix).rglob('*'+suffix)) if not {'bin','obj','__pycache__','.git'}.intersection(p.relative_to(ROOT).parts)}
def census(files):
    items=[]
    for path,data in sorted(files.items()):
        lines=data.decode('utf8').splitlines()
        items.append({'path':path,'bytes':len(data),'physical_lines':len(lines),'nonblank_lines':sum(bool(x.strip()) for x in lines),'sha256':hashlib.sha256(data).hexdigest()})
    return {'files':len(items),'bytes':sum(x['bytes'] for x in items),'physical_lines':sum(x['physical_lines'] for x in items),'nonblank_lines':sum(x['nonblank_lines'] for x in items),'manifest':items}
def changes(before,after):
    rows=[]
    for path in sorted(set(before)|set(after)):
        old,new=before.get(path,b''),after.get(path,b'')
        if old==new:continue
        add=delete=0
        for op,i,j,k,l in difflib.SequenceMatcher(a=old.decode().splitlines(),b=new.decode().splitlines(),autojunk=False).get_opcodes():
            if op in ('replace','insert'):add+=l-k
            if op in ('replace','delete'):delete+=j-i
        rows.append({'path':path,'added_lines':add,'deleted_lines':delete,'new_file':path not in before})
    return {'changed_files':len(rows),'new_files':sum(x['new_file'] for x in rows),'added_lines':sum(x['added_lines'] for x in rows),'deleted_lines':sum(x['deleted_lines'] for x in rows),'files':rows}
def history(prefix):
    rows=[]
    for line in git('log','--reverse','--format=%H%x09%aI%x09%s','--',prefix).decode().splitlines():
        sha,date,subject=line.split('\t',2)
        rows.append({'commit':sha,'author_date':date,'subject':subject})
    return rows
def rust_test_heuristic(files):
    dedicated={p:d for p,d in files.items() if '/tests/' in p or '/examples/' in p or Path(p).stem.endswith(('_tests','_check'))}
    inline=[]
    for path,data in files.items():
        if path in dedicated: continue
        lines=data.decode().splitlines()
        for i,line in enumerate(lines):
            if line=='#[cfg(test)]' and i+1<len(lines) and re.fullmatch(r'mod \w+ \{',lines[i+1]):
                end=next((j for j in range(i+2,len(lines)) if lines[j]=='}'),None)
                if end is not None:inline.append({'path':path,'start_line':i+1,'end_line':end+1,'physical_lines':end-i+1})
    count=census(dedicated)
    return {'dedicated_files':count,'recognized_inline_test_modules':inline,'recognized_inline_physical_lines':sum(x['physical_lines'] for x in inline),'remaining_physical_lines_after_recognized_tests_and_checks':sum(len(d.decode().splitlines()) for d in files.values())-count['physical_lines']-sum(x['physical_lines'] for x in inline),'policy':'Heuristic only: dedicated paths /tests/, /examples/, *_tests.rs, *_check.rs plus column-zero #[cfg(test)] mod NAME { through next column-zero closing brace. Remaining includes unrecognized tests/checks and must not be called exact production SLOC.'}
rust=tracked(RUST_REF,'crates','.rs')
cs=live('avalonia/src','.cs')
cs_tests=live('avalonia/tests','.cs')
cs_vendor=live('avalonia/vendor','.cs')
cs_first=tracked(CS_FIRST,'avalonia/src','.cs')
cs_bench=tracked(CS_BENCH,'avalonia/src','.cs')
rhist=history('crates'); chist=history('avalonia')
first_rust=tracked(rhist[0]['commit'],'crates','.rs')
rlock=tomllib.loads(git('show',RUST_REF+':Cargo.lock').decode())
nuget={}
for p in (ROOT/'avalonia/src').rglob('packages.lock.json'):
    lock=json.loads(p.read_text())
    for tfm,deps in lock.get('dependencies',{}).items():
        for name,data in deps.items():
            if data.get('type') != 'Project':nuget.setdefault(name,set()).add(data.get('resolved',''))
result={
 'schema_version':1,'captured_utc':datetime.datetime.now(datetime.timezone.utc).isoformat(),
 'git_head':git('rev-parse','HEAD').decode().strip(),'rust_ref':RUST_REF,
 'source_condition':'C# dirty completed-parity worktree; census hashes source files. Rust frozen Git tree. No builds or source edits.',
 'counting_policy':{'physical_lines':'UTF-8 splitlines, includes comments and blanks; nonblank is whitespace filter, not parser-based SLOC.', 'rust':'All .rs under crates; source contains inline tests and *_check native harnesses. Vendor separate.', 'csharp':'All .cs under avalonia/src; tests and vendored dependency/generator separate; bin/obj excluded.', 'comparability':'Counts describe implementation/maintenance surface, not effort, quality, token use or productivity.'},
 'sources':{
   'rust_all_first_party':census(rust),
   'rust_src_including_inline_tests_and_check_helpers':census({p:d for p,d in rust.items() if '/src/' in p}),
   'rust_examples':census({p:d for p,d in rust.items() if '/examples/' in p}),
   'rust_external_test_files':census({p:d for p,d in rust.items() if '/tests/' in p}),
   'rust_vendor':census(tracked(RUST_REF,'vendor','.rs')),
   'csharp_application':census(cs), 'csharp_test_and_fault_host':census(cs_tests),
   'csharp_vendor':census(cs_vendor),
   'first_rust_checkpoint':census(first_rust),'first_csharp_checkpoint':census(cs_first)
 },
 'change_since_historical_csharp_build_benchmark':changes(cs_bench,cs),
 'change_since_first_csharp_checkpoint':changes(cs_first,cs),
 'rust_test_footprint_heuristic':rust_test_heuristic(rust),
 'history':{'rust_path_commits':rhist,'csharp_path_commits':chist,'first_checkpoint_caveat':'First tracked Rust and C# commits both import substantial pre-existing work; commit timestamps are checkpoint dates, not observed working-time start/end.'},
 'dependency_inventory':{'rust_workspace_members':9,'rust_cargo_lock_package_entries':len(rlock['package']),'csharp_first_party_production_projects':3,'csharp_local_bridge_and_generator_projects':2,'csharp_src_lock_unique_nuget_names':len(nuget),'csharp_src_lock_packages':{k:sorted(v) for k,v in sorted(nuget.items())},'caveat':'Cargo lock includes workspace/dev/optional/target packages; C# source lock union includes package closure for its three production projects. Counts are not equal-scope code compiled nor measures of vulnerability.'},
 'agent_effort_telemetry':{'controlled_matched_change_trials':0,'verified_language_specific_agent_active_seconds':None,'verified_language_specific_tokens':None,'verified_language_specific_tool_calls':None,'verified_human_intervention_seconds':None,'reason':'No paired task-level agent accounting was recorded for these implementations. Commit time spans or line counts cannot recover it.'},
 'test_evidence':{'csharp_release_passed':161,'csharp_release_failed':0,'csharp_release_skipped':0,'source':'../feature-parity-completion/final-build.json','rust_historical_workspace_passed':171,'rust_historical_ignored_helpers':3,'rust_source':'../../../../llm-docs/rust-v1-release-evidence.md','caveat':'These are independently scoped regression counts, not equivalent coverage or current side-by-side test duration.'}
}
path=OUT/'agent-effort.json';path.write_text(json.dumps(result,indent=2)+'\n')
small={k:{kk:vv for kk,vv in v.items() if kk!='manifest'} for k,v in result['sources'].items()}
print(json.dumps({'sources':small,'changes':{k:{kk:vv for kk,vv in result[k].items() if kk!='files'} for k in ['change_since_historical_csharp_build_benchmark','change_since_first_csharp_checkpoint']},'dependencies':{k:v for k,v in result['dependency_inventory'].items() if k!='csharp_src_lock_packages'},'output':str(path)},indent=2))
