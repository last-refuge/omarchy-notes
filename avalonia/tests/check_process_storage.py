#!/usr/bin/env python3
"""Owned child-process durability/IPC faults. All writes remain under avalonia/."""
from pathlib import Path
import argparse
import hashlib
import json
import os
import select
import signal
import socket
import sqlite3
import struct
import subprocess
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
p = argparse.ArgumentParser()
p.add_argument('--configuration', choices=['Debug', 'Release'], default='Debug')
args = p.parse_args()
sdk = Path(os.environ.get('DOTNET_SDK_PATH', Path.home() / '.dotnet/dotnet'))
app = ROOT / 'src/OmarchyNotes.Avalonia/bin' / args.configuration / 'net10.0/omarchy-notes-avalonia.dll'
host = ROOT / 'tests/OmarchyNotes.FaultHost/bin' / args.configuration / 'net10.0/OmarchyNotes.FaultHost.dll'
scratch = ROOT / '.cache/process-faults' / uuid.uuid4().hex
scratch.mkdir(parents=True)
runtime = ROOT / '.r' / uuid.uuid4().hex[:6]
runtime.mkdir(parents=True, mode=0o700)
env = os.environ.copy()
for name in ['XDG_DATA_HOME', 'XDG_CONFIG_HOME', 'XDG_CACHE_HOME', 'XDG_STATE_HOME', 'TMPDIR']:
    directory = scratch / name
    directory.mkdir(mode=0o700)
    env[name] = str(directory)
env['XDG_RUNTIME_DIR'] = str(runtime)
children = []
results = []
buffers = {}

def record(name, **details):
    results.append({'check': name, 'status': 'passed', **details})
    print('PASS', name, flush=True)

def command(binary, *arguments, good=True):
    value = subprocess.run([str(sdk), str(binary), *map(str, arguments)], env=env, capture_output=True, text=True, timeout=15)
    assert (value.returncode == 0) == good, {'command': arguments, 'exit': value.returncode, 'stdout': value.stdout, 'stderr': value.stderr}
    return value

def spawn(*arguments):
    child = subprocess.Popen([str(sdk), str(host), *map(str, arguments)], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, bufsize=1)
    children.append(child)
    return child

def row(child):
    pending = buffers.get(child.pid, b'')
    deadline = time.monotonic() + 10
    while b'\n' not in pending:
        remaining = deadline - time.monotonic()
        assert remaining > 0 and select.select([child.stdout], [], [], max(0, remaining))[0], {'pid': child.pid, 'exit': child.poll(), 'error': 'Child readiness timeout'}
        block = os.read(child.stdout.fileno(), 65536)
        assert block, {'pid': child.pid, 'exit': child.poll(), 'stderr': child.stderr.read() if child.poll() is not None else ''}
        pending += block
    line, pending = pending.split(b'\n', 1)
    buffers[child.pid] = pending
    return json.loads(line)

def kill_owned(child):
    assert child in children
    if child.poll() is None:
        child.kill()
    child.wait(timeout=6)

def logical(library):
    with sqlite3.connect(f'file:{library / "library.sqlite3"}?mode=ro', uri=True) as db:
        return '\n'.join(db.iterdump())

def query(library, sql, parameters=()):
    with sqlite3.connect(f'file:{library / "library.sqlite3"}?mode=ro', uri=True) as db:
        return db.execute(sql, parameters).fetchall()

status = 'failed'
try:
    library = scratch / 'library'
    seed_request = str(uuid.uuid4())
    seed = json.loads(command(host, 'seed', library, scratch / 'synthetic.bin', seed_request).stdout)
    writer = spawn('ack-writer', library, seed['note'])
    acknowledgements = [row(writer) for _ in range(5)]
    assert row(writer)['ready'] == 'acknowledged'
    kill_owned(writer)
    saved = query(library, 'SELECT revision,body FROM notes WHERE id=?', (seed['note'],))[0]
    assert saved[0] == acknowledgements[-1]['revision']
    assert json.loads(saved[1])['blocks'][0]['spans'][0]['text'] == 'Acknowledged marker 4'
    command(host, 'probe', library)
    record('SIGKILL after acknowledged commits survives WAL recovery and stale-owner reclaim', acknowledgements=acknowledgements)

    before = logical(library)
    atomic = spawn('atomic', library, scratch / 'unused', 'atomic:before-commit')
    assert row(atomic)['ready'] == 'atomic:before-commit'
    kill_owned(atomic)
    assert logical(library) == before
    command(host, 'probe', library)
    record('SIGKILL inside uncommitted transaction leaves no partial note or derived state')

    complete_backup = None
    for phase in ['backup:snapshot', 'backup:blob', 'publish:before', 'publish:after']:
        destination = scratch / ('backup-' + phase.replace(':', '-'))
        child = spawn('backup', library, destination, phase)
        assert row(child)['ready'] == phase
        kill_owned(child)
        assert logical(library) == before
        if phase == 'publish:after':
            command(app, '--inspect-backup', destination)
            complete_backup = destination
        else:
            assert not destination.exists(), 'Interrupted staged backup was published'
        record('backup interruption at ' + phase, published=destination.exists(), staged_siblings=[d.name for d in scratch.glob('.' + destination.name + '*')])
    for phase in ['restore:database', 'restore:blob', 'publish:before', 'publish:after']:
        destination = scratch / ('restored-' + phase.replace(':', '-'))
        child = spawn('restore', complete_backup, destination, phase)
        assert row(child)['ready'] == phase
        kill_owned(child)
        if phase == 'publish:after':
            command(host, 'probe', destination)
            assert logical(destination) == before
        else:
            assert not destination.exists(), 'Interrupted staged restore was published'
        command(app, '--inspect-backup', complete_backup)
        record('restore interruption at ' + phase, published=destination.exists())

    if os.geteuid() != 0:
        blocked = scratch / 'read-only-parent'
        blocked.mkdir(mode=0o500)
        try:
            command(host, 'backup', library, blocked / 'refused-backup', 'never', good=False)
            command(host, 'restore', complete_backup, blocked / 'refused-restore', 'never', good=False)
            assert not list(blocked.iterdir()) and logical(library) == before
        finally:
            blocked.chmod(0o700)
        record('actual filesystem permission denial refuses backup/restore without publication')

    owner = spawn('owner', library, 'delayed')
    assert row(owner)['ready'] == 'locked'
    capture_id = str(uuid.uuid4())
    captures = [subprocess.Popen([str(sdk), str(app), '--data-dir', str(library), '--capture', 'Simultaneous owner request', '--request-id', capture_id], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True) for _ in range(3)]
    children.extend(captures)
    time.sleep(0.15)
    owner.stdin.write('start\n'); owner.stdin.flush()
    ready = row(owner)
    assert ready['ready'] == 'owner'
    outputs = []
    for child in captures:
        output, error = child.communicate(timeout=10)
        assert child.returncode == 0, {'stdout': output, 'stderr': error}
        outputs.append(output)
    assert len(set(outputs)) == 1
    assert query(library, 'SELECT count(*) FROM rust_capture_requests_v1 WHERE request_id=?', (capture_id,))[0][0] == 1
    record('simultaneous clients wait definitive owner startup and share one durable capture', clients=len(captures))

    lost_id = str(uuid.uuid4())
    envelope = {'version': 1, 'id': str(uuid.uuid4()), 'request': {'command': 'capture', 'requestId': lost_id, 'text': 'Lost reply durable request'}}
    payload = json.dumps(envelope).encode()
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as sock:
        sock.connect(ready['endpoint']); sock.sendall(struct.pack('<i', len(payload)) + payload)
    deadline = time.monotonic() + 5
    while not query(library, 'SELECT count(*) FROM rust_capture_requests_v1 WHERE request_id=?', (lost_id,))[0][0]:
        assert time.monotonic() < deadline
        time.sleep(0.01)
    original = command(app, '--data-dir', library, '--capture-status', lost_id).stdout
    retried = command(app, '--data-dir', library, '--capture', 'Lost reply durable request', '--request-id', lost_id).stdout
    assert original == retried
    assert query(library, 'SELECT count(*) FROM rust_capture_requests_v1 WHERE request_id=?', (lost_id,))[0][0] == 1
    record('disconnected reply followed by readonly status and retry never duplicates capture')
    owner.stdin.write('close\n'); owner.stdin.flush(); owner.wait(timeout=6)
    assert owner.returncode == 0 and not Path(ready['endpoint']).exists()
    record('owned endpoint normal close removes only its bound socket')
    # An unrelated same-user socket with no current library lock must receive no payload.
    endpoint = Path(ready['endpoint'])
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as imposter:
        imposter.bind(str(endpoint)); endpoint.chmod(0o600); imposter.listen(1); imposter.settimeout(5)
        child = subprocess.Popen([str(sdk), str(app), '--data-dir', str(library), '--capture', 'Must not reach unowned peer', '--request-id', str(uuid.uuid4())], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        children.append(child)
        peer, _ = imposter.accept()
        with peer:
            peer.settimeout(5); assert peer.recv(4) == b''
        output, error = child.communicate(timeout=6)
        assert child.returncode != 0 and 'No request was sent' in error
    endpoint.unlink()
    record('unverified endpoint receives zero request bytes and no success acknowledgement')

    replacement = spawn('owner', library)
    replacement_ready = row(replacement)
    endpoint = Path(replacement_ready['endpoint']); endpoint.unlink(); endpoint.write_text('owned synthetic replacement must survive cleanup')
    replacement.stdin.write('close\n'); replacement.stdin.flush(); replacement.wait(timeout=6)
    assert replacement.returncode == 0 and endpoint.read_text() == 'owned synthetic replacement must survive cleanup'
    record('owner cleanup preserves a replaced non-socket endpoint inode')
    status = 'passed'
finally:
    for child in children:
        kill_owned(child)
    files = sorted([*ROOT.glob('src/**/*.cs'), *ROOT.glob('src/**/*.csproj'), ROOT / 'Directory.Build.props'])
    source_fingerprint = hashlib.sha256(''.join(f'{f.relative_to(ROOT)}\0{hashlib.sha256(f.read_bytes()).hexdigest()}\n' for f in files if '/obj/' not in str(f) and '/bin/' not in str(f)).encode()).hexdigest()
    report = {'source_condition': 'Concurrent Avalonia parity worktree; not a clean Git checkpoint. No Rust files built or modified.', 'source_sha256': source_fingerprint, 'core_sha256': hashlib.sha256((app.parent / 'OmarchyNotes.Core.dll').read_bytes()).hexdigest(), 'status': status, 'scratch': str(scratch), 'runtime': str(runtime), 'app_sha256': hashlib.sha256(app.read_bytes()).hexdigest(), 'host_sha256': hashlib.sha256(host.read_bytes()).hexdigest(), 'results': results, 'owned_children_closed': all(c.poll() is not None for c in children), 'unverified': ['Actual full-filesystem exhaustion; deterministic SQLite SQLITE_FULL is checked separately.', 'Native GUI window-open acknowledgements and desktop input are parent-owned checks.'], 'scope': 'C# synthetic scratch profiles only; no Rust build, production profile, clipboard, audio or desktop input.'}
    output = ROOT / 'docs/evidence/process-storage-faults.json'
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=2) + '\n')
    if runtime.exists():
        import shutil
        shutil.rmtree(runtime)
print(f'PASS {len(results)} owned process/storage fault checks')
