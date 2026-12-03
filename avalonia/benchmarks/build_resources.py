#!/usr/bin/env python3
"""Small exec-isolated Linux build resource collector (not the archive controller).

The command's exact wall/CPU time comes from wait4, not a polling interval.
Tree RSS/PSS peaks are sampled lower bounds; RSS includes shared pages per process.
"""
from __future__ import annotations
import argparse
import json
import os
from pathlib import Path
import signal
import subprocess
import threading
import time


def tree_memory(group: int, include_pss: bool = True) -> tuple[int, int, int]:
    rss = pss = count = 0
    pending = [group]
    visited = set()
    while pending:
        pid = pending.pop()
        if pid in visited:
            continue
        visited.add(pid)
        path = Path('/proc') / str(pid)
        try:
            # Cargo can spawn rustc from worker threads, so the main thread's
            # children file alone is insufficient. Walk only the owned subtree.
            for children in (path / 'task').glob('*/children'):
                try:
                    pending.extend(map(int,children.read_text().split()))
                except (FileNotFoundError,ProcessLookupError):
                    pass
            fields = (path / 'stat').read_text().rsplit(')', 1)[1].split()
            if int(fields[2]) != group:
                continue
            count += 1
            rss += int(fields[21]) * os.sysconf('SC_PAGE_SIZE') // 1024
            if include_pss:
                for line in (path / 'smaps_rollup').read_text().splitlines():
                    if line.startswith('Pss:'):
                        pss += int(line.split()[1])
                        break
        except (FileNotFoundError, ProcessLookupError, PermissionError):
            continue
    return rss, pss, count


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--timeout', type=float, default=1800)
    parser.add_argument('--sample-ms', type=int, default=250)
    parser.add_argument('command', nargs=argparse.REMAINDER)
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ['--'] else args.command
    if not command:
        parser.error('missing command')
    started = time.monotonic()
    child = subprocess.Popen(command, start_new_session=True)
    completed = threading.Event()
    outcome = {}
    def reap():
        _, status, usage = os.wait4(child.pid, 0)
        outcome.update(end=time.monotonic(), status=os.waitstatus_to_exitcode(status), usage=usage)
        child.returncode = outcome['status']
        completed.set()
    thread = threading.Thread(target=reap, daemon=True)
    thread.start()
    peaks = dict(tree_rss_kib=0, tree_pss_kib=0, process_count=0)
    samples = 0
    pss_samples = 0
    next_pss = 0.0
    sample_cpu = 0.0
    timed_out = False
    try:
        while not completed.is_set():
            tick = time.process_time()
            include_pss = time.monotonic() >= next_pss
            rss, pss, count = tree_memory(child.pid,include_pss)
            if include_pss:
                pss_samples += 1
                next_pss = time.monotonic() + 1
            peaks['tree_rss_kib'] = max(peaks['tree_rss_kib'], rss)
            peaks['tree_pss_kib'] = max(peaks['tree_pss_kib'], pss)
            peaks['process_count'] = max(peaks['process_count'], count)
            samples += 1
            sample_cpu += time.process_time() - tick
            if time.monotonic() - started > args.timeout:
                timed_out = True
                os.killpg(child.pid, signal.SIGTERM)
                if not completed.wait(3):
                    os.killpg(child.pid, signal.SIGKILL)
                break
            completed.wait(args.sample_ms / 1000)
        completed.wait()
    except BaseException:
        try:
            os.killpg(child.pid, signal.SIGTERM)
            if not completed.wait(3):
                os.killpg(child.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        raise
    usage = outcome['usage']
    result = dict(wall_seconds=outcome['end'] - started, user_seconds=usage.ru_utime,
                  system_seconds=usage.ru_stime, max_rss_kib=usage.ru_maxrss,
                  exit_code=outcome['status'], timed_out=timed_out,
                  sampled_peak_tree_rss_kib=peaks['tree_rss_kib'],
                  sampled_peak_tree_pss_kib=peaks['tree_pss_kib'],
                  sampled_peak_process_count=peaks['process_count'],
                  sample_count=samples, pss_sample_count=pss_samples,
                  nominal_sample_interval_ms=args.sample_ms, nominal_pss_interval_ms=1000,
                  sampler_cpu_seconds=sample_cpu,
                  method='Exec-isolated small Python launcher; wait4 exact command wall/user/system/max-individual-RSS; owned descendant thread-children walk, process-group RSS/PSS sampled lower bounds. RSS double counts shared pages. Sampler excluded.')
    args.output.write_text(json.dumps(result, indent=2) + '\n')
    raise SystemExit(124 if timed_out else outcome['status'])


if __name__ == '__main__':
    main()
