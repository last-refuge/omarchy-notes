#!/usr/bin/env python3
"""Convert measured phase seconds into an explicitly assumed development day.

Input: {"rust":{"clean":...,"app":...,"core":...,"noop":...},
        "csharp":{"clean":...,"app":...,"core":...,"noop":...}}
Timings must have identical phase scopes. Counts describe separate invocations,
not overlapping build phases. Positive saved seconds favors C#.
"""
import argparse,json,math
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('timings',help='JSON phase medians in seconds (not tool or agent time)')
p.add_argument('--clean-builds',type=float,default=1)
p.add_argument('--app-edits',type=float,default=40)
p.add_argument('--core-edits',type=float,default=10)
p.add_argument('--noops',type=float,default=10)
p.add_argument('--workdays',type=float,default=20)
p.add_argument('--critical-path-fraction',type=float,default=1,help='Fraction of build wait that actually blocks agent work, 0..1; default1 is synchronous upper bound')
a=p.parse_args()
if not 0<=a.critical_path_fraction<=1:p.error('critical-path-fraction must be0..1')
n={'clean':a.clean_builds,'app':a.app_edits,'core':a.core_edits,'noop':a.noops}
if any(v<0 for v in n.values()) or a.workdays<0:p.error('counts must be nonnegative')
t=json.load(open(a.timings));d={}
for phase in n:
    for stack in ('rust','csharp'):
        if not isinstance(t[stack][phase],(int,float)) or not math.isfinite(t[stack][phase]) or t[stack][phase]<0:p.error('phase seconds must be finite and nonnegative')
    d[phase]=t['rust'][phase]-t['csharp'][phase]
s={phase:n[phase]*d[phase] for phase in n}
raw=sum(s.values());critical=raw*a.critical_path_fraction
# Number of clean builds needed to offset these assumed non-clean invocations.
nonclean=sum(s[k] for k in s if k!='clean')
required=max(0,-nonclean/d['clean']) if d['clean']>0 else None
out={'schema_version':1,'counts_per_day':n,'phase_medians_seconds':t,'rust_minus_csharp_seconds_per_invocation':d,'rust_minus_csharp_seconds_per_day_by_phase':s,'synchronous_saved_seconds_per_day':raw,'assumed_critical_path_fraction':a.critical_path_fraction,'critical_path_saved_seconds_per_day':critical,'workdays':a.workdays,'critical_path_saved_minutes_over_workdays':critical*a.workdays/60,'clean_builds_per_day_for_csharp_to_break_even_at_other_fixed_counts':required,'formula':'sum(count[phase] * (rust_seconds[phase] - csharp_seconds[phase])) * critical_path_fraction','interpretation':'Positive favors C#; negative favors Rust. This is measured build-wait arithmetic under supplied frequency/overlap assumptions, not observed LLM active time, tokens, defects, review cost or total project productivity.'}
print(json.dumps(out,indent=2))
