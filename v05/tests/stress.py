"""Windows loopback stress test. Optional --lab-gib changes only a temporary build."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone

SRC = Path(__file__).resolve().parents[1]
M = 1024**2


def check(ok, detail):
    if not ok:
        raise RuntimeError(detail)


def build(root, lab):
    files = 'Lan Store Transport Devices Cli Consume Ledger'.split()
    identity = (SRC / 'Identity.cs').read_bytes()
    if lab:
        old = b'const int Max=512*1024*1024;'
        check(identity.count(old) == 1, 'unexpected limit')
        identity = identity.replace(old, b'const int Max=1024*1024*1024;')
    (root / 'Identity.cs').write_bytes(identity)
    csc = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    sp.run([csc, '/nologo', '/platform:x64', '/optimize+', '/define:TEST', '/main:Link',
            '/out:probe.exe', '/r:System.Security.dll', '/r:System.Web.Extensions.dll',
            '/r:System.Web.dll', 'Identity.cs', *[SRC / (f+'.cs') for f in files]],
           cwd=root, check=True)


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest().upper()


def run(root, lab, evidence=None):
    check(shutil.disk_usage(root).free > 6 * 1024 * M, 'need 6 GiB free')
    build(root, lab)
    exe, peer, box, codes = {}, {}, {}, {}

    def cli(side, *args, rc=0):
        result = sp.run([exe[side], *args], capture_output=True, timeout=120)
        check(result.returncode == rc, (side, args, result.stdout.decode('utf8'), result.stderr))
        return json.loads(result.stdout)

    for side, role, ip in [(0, 'dial', 81), (1, 'listen', 82)]:
        d = root / str(side)
        d.mkdir()
        exe[side] = shutil.copy(root / 'probe.exe', d / 'link-cli.exe')
        codes[side] = cli(side, 'init', role, '127.0.0.'+str(ip+10*lab))['code']
    for s in (0, 1):
        peer[s] = cli(s, 'pair', codes[1-s], 'peer')['device']
        box[s] = root / str(s) / 'Profile' / peer[s]

    large = root / 'large.txt'
    with large.open('wb') as f:
        for _ in range(128):
            f.write(os.urandom(8*M))
    jobs = []
    if lab:
        jobs.append((0, large))
    else:
        err = cli(0, 'send', peer[0], large, rc=2)
        check(err['code'] == 'VALIDATION' and '512' in err['error'], err)
        check(not list((box[0]/'pending').iterdir()), 'rejected file left a queue entry')
        print('PASS 1 GiB rejected before queueing', err, flush=True)
        large.unlink()
        for s, count in [(0, 60), (1, 12)]:
            for i in range(count):
                d = root / f'input-{s}-{i}'
                d.mkdir()
                path = d / ('repeat.csv' if i % 3 == 0 else f'item{i}.txt')
                size = [64, 65536, 2*M-1, 2*M, 2*M+1, 5*M+123][i % 6]
                path.write_bytes(os.urandom(size))
                jobs.append((s, path))
    expected = [{}, {}]

    def send(job):
        s, path = job
        sha = digest(path)
        item = cli(s, 'send', peer[s], path)['file']
        check(item['sha256'] == sha, item)
        return s, item['id'], (sha, path.stat().st_size, path.name)

    start = time.monotonic()
    with ThreadPoolExecutor(max_workers=8) as pool:
        for s, uid, details in pool.map(send, jobs):
            expected[s][uid] = details
    check(sum(map(len, expected)) == len(jobs), 'duplicate ID')
    print('queued', list(map(len, expected)), 'bytes', sum(p.stat().st_size for _, p in jobs),
          'seconds', round(time.monotonic()-start, 2), flush=True)
    processes = []
    start = time.monotonic()
    try:
        for s in (1, 0):
            processes.append(sp.Popen([exe[s], 'run', '300']))
        last = 0
        while True:
            counts = [len(list((box[s]/'sent').iterdir())) for s in (0, 1)]
            elapsed = time.monotonic()-start
            if elapsed-last >= 15:
                print('progress', counts, round(elapsed, 2), flush=True)
                last = elapsed
            check(all(p.poll() is None for p in processes) and elapsed < 270, counts)
            if counts == list(map(len, expected)):
                break
            time.sleep(.2)
        print('all receipts after', round(elapsed, 2), 'seconds', flush=True)
        for s in (0, 1):
            sent = cli(s, 'status')['outbox']
            check(len(sent) == len(expected[s]) and
                  {r['id'] for r in sent if r['status']=='sent'} == set(expected[s]), 'receipt mismatch')
            rows = cli(1-s, 'inbox')
            check(len(rows) == len(expected[s]) and
                  {r['id'] for r in rows} == set(expected[s]), 'inbox mismatch')
            check(len({r['path'].lower() for r in rows}) == len(rows), 'path collision')
            for r in rows:
                file = Path(r['path'])
                sha, size, name = expected[s][r['id']]
                actual, length = digest(file), file.stat().st_size
                if evidence:
                    print(json.dumps(dict(direction='AB' if s == 0 else 'BA', id=r['id'],
                                          name=name, saved=file.name, size=size, received=length,
                                          source_sha256=sha, received_sha256=actual, receipt='sent')),
                          file=evidence, flush=True)
                check((actual, length, r['name']) == (sha, size, name), r['id'])
            for bucket in ('pending', 'partial'):
                check(not list((box[s]/bucket).iterdir()), (s, bucket))
        print('PASS IDs, actual sizes, SHA256, distinct paths, empty queues', flush=True)
    finally:
        for proc in processes:
            if proc.poll() is None:
                proc.terminate()
            proc.wait(timeout=10)


def record(folder, lab):
    """Preserve the child's output and real exit status even on a failed test."""
    folder.mkdir(parents=True, exist_ok=False)
    args = [sys.executable, '-X', 'utf8', '-u', __file__, '--files', folder/'files.jsonl']
    if lab:
        args.append('--lab-gib')
    def now():
        return datetime.now(timezone.utc).isoformat()
    info = dict(started=now(), mode='lab-gib' if lab else 'stock', script_sha256=digest(Path(__file__)))
    with (folder/'output.txt').open('xb') as out:
        p = sp.run(args, stdout=out, stderr=sp.STDOUT)
    info.update(finished=now(), exit_code=p.returncode, output_sha256=digest(folder/'output.txt'),
                files_sha256=digest(folder/'files.jsonl') if (folder/'files.jsonl').exists() else None)
    (folder/'run.json').write_text(json.dumps(info, indent=2)+'\n', encoding='utf8')
    print((folder/'output.txt').read_text(encoding='utf8', errors='replace'))
    raise SystemExit(p.returncode)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--lab-gib', action='store_true', help='temporary 1 GiB cap experiment')
    group = parser.add_mutually_exclusive_group()
    group.add_argument('--record', type=Path, help='new directory for output, checksums and exit code')
    group.add_argument('--files', type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    lab = args.lab_gib
    if args.record:
        record(args.record, lab)
    print('1 GiB experimental build' if lab else 'stock limit, bidirectional batch', flush=True)
    with tempfile.TemporaryDirectory(prefix='LinkStress-') as tmp:
        if args.files:
            with args.files.open('x', encoding='utf8') as evidence:
                run(Path(tmp), lab, evidence)
        else:
            run(Path(tmp), lab)
