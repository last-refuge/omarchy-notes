#!/usr/bin/env python3
"""Build the offline, self-contained stack review from measured JSON receipts."""
from __future__ import annotations
import argparse
import csv
import html
import json
from pathlib import Path
import statistics

ROOT=Path(__file__).resolve().parents[3]

def read(path):return json.loads(Path(path).read_text())
def esc(value):return html.escape(str(value))
def med(values):return statistics.median(values)
def fmt(value):
    if value is None:return "—"
    if abs(value)>=100:return f"{value:,.1f}"
    if abs(value)>=1:return f"{value:,.3f}"
    return f"{value:.5f}"

def gpu_mib(value):
    if value is None:return None
    parts=str(value).split()
    if not parts:return None
    scale={'B':1,'KiB':1024,'MiB':2**20,'GiB':2**30}.get(parts[1],None) if len(parts)>1 else 1
    return float(parts[0])*scale/2**20 if scale is not None else None

def table(head,rows):
    return '<div class="table-wrap"><table><thead><tr>'+''.join('<th>'+esc(x)+'</th>' for x in head)+'</tr></thead><tbody>'+''.join('<tr>'+''.join('<td>'+str(x)+'</td>' for x in row)+'</tr>' for row in rows)+'</tbody></table></div>'

def fold_build(report):
    groups={}
    for sample in report['samples']:
        key=(sample['phase'],sample['language']);groups.setdefault(key,[]).append(sample)
    result={}
    for (phase,stack),samples in groups.items():
        metrics={}
        for key in ('wall_seconds','user_seconds','system_seconds','max_rss_kib','sampled_peak_tree_rss_kib','sampled_peak_tree_pss_kib','sampler_cpu_seconds','server_user_seconds','server_system_seconds','server_rss_after_kib','user_seconds_with_owned_server','system_seconds_with_owned_server'):
            values=[x['metrics'][key] for x in samples if x.get('metrics',{}).get(key) is not None]
            if values:metrics[key]={'n':len(values),'median':med(values),'min':min(values),'max':max(values),'values':values}
        totals=[x['metrics']['user_seconds']+x['metrics']['system_seconds'] for x in samples if all(k in x.get('metrics',{}) for k in ('user_seconds','system_seconds'))]
        if totals:metrics['cpu_total_seconds']={'n':len(totals),'median':med(totals),'min':min(totals),'max':max(totals),'values':totals}
        result.setdefault(phase,{})[stack]=metrics
    return result

def pair(row,key='wall_seconds'):
    if not all(s in row and key in row[s] for s in ('rust','csharp')):return None
    return [row[s][key]['median'] for s in ('rust','csharp')]

def bars(title,labels,values,unit):
    maximum=max(values)*1.16 or 1
    items=[]
    for label,value,color in zip(labels,values,('#c97445','#4f72ce')):
        items.append(f'<div class="bar-row"><span>{esc(label)}</span><div class="track"><div style="width:{value/maximum*100:.2f}%;background:{color}"></div></div><b>{fmt(value)} {esc(unit)}</b></div>')
    return '<figure><figcaption>'+esc(title)+'</figcaption>'+''.join(items)+'</figure>'

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--build',type=Path,required=True);p.add_argument('--runtime',type=Path,required=True);p.add_argument('--native',type=Path,nargs='*',default=[]);p.add_argument('--cli',type=Path);p.add_argument('--output',type=Path,required=True);p.add_argument('--commentary',type=Path,required=True);a=p.parse_args()
    build=read(a.build);runtime=read(a.runtime);native=[read(x) for x in a.native];notes=read(a.commentary)
    grouped=fold_build(build)
    cli=read(a.cli) if a.cli else None
    data={'build':grouped,'runtime':runtime,'native':native,'cli':cli,'analysis':notes,'units':{'build':'seconds','runtime':'milliseconds','native':'milliseconds;see scope'}}
    a.output.parent.mkdir(parents=True,exist_ok=True)
    evidence=ROOT/'avalonia/docs/evidence/stack-efficiency';evidence.mkdir(parents=True,exist_ok=True)
    (evidence/'review-data.json').write_text(json.dumps(data,indent=2)+'\n')
    csvrows=[]
    brows=[]
    for phase,row in grouped.items():
        values=pair(row)
        ratio=values[0]/values[1] if values and values[1] else None
        cells=[esc(phase.replace('_',' '))]
        for stack in ('rust','csharp'):
            stat=row.get(stack,{}).get('wall_seconds')
            cells.append(f'<b>{fmt(stat["median"])}</b><small>n={stat["n"]}; {fmt(stat["min"])}–{fmt(stat["max"])} s</small>' if stat else '—')
            if stat:csvrows.append(['build',phase,stack,'seconds',stat['n'],stat['median'],stat['min'],stat['max'],json.dumps(stat['values'])])
        cells.append(fmt(ratio));brows.append(cells)
        for stack,metrics in row.items():
            for name,stat in metrics.items():
                if name=='wall_seconds':continue
                csvrows.append(['build resource',phase+' '+name,stack,'seconds' if name.endswith('seconds') else 'KiB',stat['n'],stat['median'],stat['min'],stat['max'],json.dumps(stat['values'])])
    cpurows=[]
    for phase,row in grouped.items():
        if 'clean' not in phase:continue
        for stack in ('rust','csharp'):
            metrics=row.get(stack,{})
            if not metrics:continue
            cpu=metrics.get('cpu_total_seconds',{}).get('median')
            pss=metrics.get('sampled_peak_tree_pss_kib',{}).get('median')
            rss=metrics.get('sampled_peak_tree_rss_kib',{}).get('median')
            individual=metrics.get('max_rss_kib',{}).get('median')
            cpurows.append([esc(phase.replace('_',' ')),esc(stack),fmt(cpu),fmt(individual/1024 if individual is not None else None),fmt(pss/1024 if pss is not None else None),fmt(rss/1024 if rss is not None else None)])
    rrows=[]
    for name,row in runtime['measurements'].items():
        r,c=row['rust'],row['csharp'];caveat=row.get('caveat','')
        rrows.append([esc(name.replace('_',' '))+(f'<small>{esc(caveat)}</small>' if caveat else ''),fmt(r['median_ms']),fmt(c['median_ms']),fmt(r['median_ms']/c['median_ms'])])
        for stack,x in [('rust',r),('csharp',c)]:csvrows.append(['production APIs',name,stack,'ms',x['trials'],x['median_ms'],x['trial_median_min_ms'],x['trial_median_max_ms'],json.dumps(x['trial_medians_ms'])])
    nrows=[];nmem=[];gpurows=[]
    for ni,n in enumerate(native):
        label=notes.get('native_labels',[])[ni] if ni<len(notes.get('native_labels',[])) else f'Scenario{ni+1}'
        for stack,record in n['stacks'].items():
            launch=record.get('launch_summary_ms');switch=record.get('switch_summary_ms');close=record.get('server_key_close_summary_ms')
            nrows.append([esc(label),esc(stack),(fmt(launch['median'])+'<small>n='+str(launch['n'])+'; '+fmt(launch['min'])+'–'+fmt(launch['max'])+' ms</small>') if launch else '—',fmt(switch['median']) if switch else '—',fmt(switch['p95']) if switch else '—',fmt(close['median']) if close else '—'])
            for kind,x in [('launch',launch),('CLI switch raster',switch),('observed Ctrl+Q to exit',close)]:
                if x:csvrows.append(['native',label+' '+kind,stack,'ms',x['n'],x['median'],x['min'],x['max'],json.dumps(x['values'])])
            for idle in record.get('idle',[]):
                m=idle['after'];nmem.append([esc(label),esc(stack),fmt(m['VmRSS']/1024),fmt(m['Pss_kib']/1024),fmt((m['Private_Clean_kib']+m['Private_Dirty_kib'])/1024),str(m['Threads']),str(m['fd_count']),fmt(idle['cpu_one_core_percent'])])
                for name,value,unit in [('RSS',m['VmRSS']/1024,'MiB'),('PSS',m['Pss_kib']/1024,'MiB'),('private',(m['Private_Clean_kib']+m['Private_Dirty_kib'])/1024,'MiB'),('threads',m['Threads'],'count'),('file descriptors',m['fd_count'],'count'),('idle CPU',idle['cpu_one_core_percent'],'percent of one core')]:
                    csvrows.append(['native resource',label+' '+name,stack,unit,1,value,value,value,json.dumps([value])])
                clients=m.get('gpu_clients_raw',[])
                if clients:
                    largest=max(clients,key=lambda x:gpu_mib(x.get('drm-resident-gtt')) or 0)
                    gpurows.append([esc(label),esc(stack),str(len(clients)),fmt(gpu_mib(largest.get('drm-total-gtt'))),fmt(gpu_mib(largest.get('drm-resident-gtt'))),fmt(gpu_mib(largest.get('drm-shared-gtt')))])
    clirows=[]
    if cli:
        for operation,row in cli['summary'].items():
            clirows.append([esc(operation),fmt(row['rust']['median_ms']),fmt(row['csharp']['median_ms']),fmt(row['rust']['median_ms']/row['csharp']['median_ms'])])
            for stack,x in row.items():csvrows.append(['standalone CLI',operation,stack,'ms',x['n'],x['median_ms'],x['min_ms'],x['max_ms'],json.dumps(x['values_ms'])])
    deploy=[]
    packaging=build.get('packaging',{})
    for name,key in [('Rust Release executable','original'),('Rust debug-stripped copy','strip_debug'),('Rust fully stripped copy','strip_all')]:
        if key in packaging.get('rust',{}):
            x=packaging['rust'][key]['size'];deploy.append([name,str(x['files']),fmt(x['bytes']/2**20),fmt(x['bytes_without_separate_debug_files']/2**20)])
    for name,key in [('C# linux-x64 framework-dependent','framework_dependent'),('C# linux-x64 self-contained','self_contained')]:
        if key in packaging:
            x=packaging[key]['size'];deploy.append([name,str(x['files']),fmt(x['bytes']/2**20),fmt(x['bytes_without_separate_debug_files']/2**20)])
    with (evidence/'measurements.csv').open('w',newline='') as f:
        w=csv.writer(f);w.writerow(['scope','operation','stack','unit','sample_or_process_count','median','minimum','maximum','raw_values']);w.writerows(csvrows)
    from page import render_page
    a.output.write_text(render_page(data,build))
    print(a.output)

if __name__=='__main__':main()
