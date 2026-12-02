#!/usr/bin/env python3
"""Disposable-process contract checks; never selects an installed app or user profile."""
from pathlib import Path
import argparse
import json
import os
import re
import subprocess
import tempfile
import uuid

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument('--configuration', default='Release', choices=('Release', 'Debug'))
args = parser.parse_args()
app = root / 'src/OmarchyNotes.Avalonia/bin' / args.configuration / 'net10.0/omarchy-notes-avalonia.dll'
sdk = os.environ.get('DOTNET_SDK_PATH') or str(Path.home() / '.dotnet/dotnet')
results = []
with tempfile.TemporaryDirectory(prefix='nava-cli-') as temporary:
    scratch = Path(temporary)
    env = os.environ.copy()
    for name in ('XDG_CONFIG_HOME', 'XDG_DATA_HOME', 'XDG_RUNTIME_DIR', 'XDG_CACHE_HOME'):
        path = scratch / name
        path.mkdir(mode=0o700)
        env[name] = str(path)
    def run(*arguments, good=True, data=None):
        value = subprocess.run([sdk, str(app), *arguments], env=env, input=data, capture_output=True, text=True)
        results.append({'arguments': list(arguments), 'exit_code': value.returncode, 'stdout': value.stdout, 'stderr': value.stderr})
        assert (value.returncode == 0) == good, results[-1]
        return value
    def receipt(value):
        match = re.fullmatch(r'Saved note ([0-9a-f-]+)\nCapture request ([0-9a-f-]+)\n', value.stdout)
        assert match, results[-1]
        return match.groups()
    library = scratch / 'library'
    request = str(uuid.uuid4())
    first = receipt(run('--data-dir', str(library), '--capture', 'A C# thought\r\nSome details.', '--request-id', request))
    same = receipt(run('--data-dir', str(library), '--capture', 'A C# thought\nSome details.', '--request-id', request))
    assert first == same and first[1] == request
    run('--data-dir', str(library), '--capture', 'Different text', '--request-id', request, good=False)
    assert receipt(run('--data-dir', str(library), '--capture-status', request)) == first
    missing = scratch / 'missing-library'
    run('--data-dir', str(missing), '--capture-status', str(uuid.uuid4()), good=False)
    assert not missing.exists(), 'Receipt lookup created a library'
    run('--data-dir', str(missing), '--note', str(uuid.uuid4()), good=False)
    assert not missing.exists(), 'Missing note lookup created a library'
    backup = scratch / 'backup'
    run('--data-dir', str(library), '--backup', str(backup))
    run('--inspect-backup', str(backup))
    restored = scratch / 'restored'
    run('--data-dir', str(restored), '--restore', str(backup))
    assert receipt(run('--data-dir', str(restored), '--capture-status', request)) == first
    run('--data-dir', str(library), '--restore', str(backup), good=False)
    receipt(run('--data-dir', str(library), '--capture', '-', data='Pipeline text — 日本語\nSecond line'))
    run('--capture', 'ambiguous', '--backup', str(scratch / 'bad'), good=False)
    run('--data-dir', str(library), '--simulate-save-failure', '--capture', 'Failure stays uncommitted', good=False)
    run('--version')
    run('--help')
(root / 'artifacts').mkdir(exist_ok=True)
(root / 'artifacts/cli-checks.json').write_text(json.dumps({'status': 'passed', 'operations': results}, indent=2) + '\n')
print(f'PASS {len(results)} CLI operations; copied profiles, receipts, rollback, stdin and argument barriers')
