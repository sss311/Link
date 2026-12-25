"""Run after v05/build.ps1 -CoreOnly and Dev05/build.ps1 -Test, Windows only."""
import hashlib
import json
import os
import shutil
import sqlite3
import subprocess as sp
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

BASE = Path(__file__).resolve().parent
MIB = 1024 * 1024


def check(ok, detail):
    if not ok:
        raise AssertionError(detail)


def wait_for(fn, label):
    end = time.monotonic() + 40
    while time.monotonic() < end:
        if fn():
            return
        time.sleep(.1)
    raise TimeoutError(label)


def stop(p):
    if p.poll() is None:
        p.terminate()
    p.wait(timeout=10)


def test(root, children):
    def start(side, *args, file=False):
        binary = 'link-cli.exe' if file else 'link-dev.exe'
        p = sp.Popen([root / side / binary, *args], stdout=sp.PIPE, stderr=sp.PIPE)
        children.append(p)
        return p

    def read(p):
        out, err = p.communicate(timeout=55)
        check(p.returncode == 0, (p.args[1], p.returncode, out, err))
        return json.loads(out)

    def dev(*args):
        return read(start(*args))

    def cli(*args):
        return read(start(*args, file=True))

    def report(name, **details):
        print(json.dumps(dict(stage=name, seconds=round(time.monotonic()-begin, 3),
                              **details)), flush=True)

    def finish(uid):
        job = dev('B', 'worker', 'current')
        check(job['id'] == uid, 'wrong task')
        Path(job['summary']).write_text('ok-'+uid)
        dev('B', 'worker', 'finish', uid, '--once')
        result = dev('A', 'wait', uid, '40')
        check(result['message'] == 'ok-'+uid, 'result mismatch')

    def verify_file(uid, sha):
        check(cli('A', 'receipt', ab, uid, '40')['status'] == 'sent', 'missing receipt')
        rows = [r for r in cli('B', 'inbox') if r['id'] == uid]
        check(len(rows) == 1 and rows[0]['sha256'] == sha, 'missing or duplicate delivery')
        with open(rows[0]['path'], 'rb') as f:
            check(hashlib.file_digest(f, 'sha256').hexdigest().upper() == sha, 'hash mismatch')

    codes = {}
    for side, role, ip in [('A', 'dial', '127.0.0.71'), ('B', 'listen', '127.0.0.72')]:
        d = root / side
        d.mkdir()
        shutil.copy(BASE/'obj/check-dev.exe', d/'link-dev.exe')
        shutil.copy(BASE.parent/'v05/check-cli.exe', d/'link-cli.exe')
        codes[side] = cli(side, 'init', role, ip)['code']
    ab = cli('A', 'pair', codes['B'], 'B')['device']
    ba = cli('B', 'pair', codes['A'], 'A')['device']
    # No Dev index exists yet. Race first launch against status queries.
    probes = [start('A', 'devices') for _ in range(8)]
    for probe in probes:
        check(read(probe)['devices'][0]['id'] == ab, 'first launch lost peer')
    check(dev('B', 'trust', ba)['trust'], 'test grant failed')
    start('B', 'run', '240')
    start('A', 'run', '240')
    start('B', 'run', '240', file=True)
    wait_for(lambda: dev('A', 'devices')['devices'][0]['online'], 'Dev offline')
    payload = root/'batch.txt'
    payload.write_bytes(os.urandom(64*MIB+123))
    big = cli('A', 'send', ab, payload)['file']
    part = root/'B'/'Profile'/ba/'partial'/big['id']/'held.bin'
    begin = time.monotonic()
    dial = start('A', 'run', '240', file=True)
    wait_for(lambda: part.exists() and part.stat().st_size >= 4*MIB, 'no partial')
    stop(dial)
    time.sleep(.5)
    offset = part.stat().st_size
    check(0 < offset < big['size'], 'interruption missed')
    report('file_interrupted', bytes=offset)

    begin = time.monotonic()
    uid = dev('A', 'submit', 'B', '--text', 'test one')['id']
    check(dev('B', 'worker', 'listen')['id'] == uid, 'claim failed')
    finish(uid)
    check(part.stat().st_size == offset and not cli('B', 'inbox'), 'partial visible or changed')
    report('dev_completed_while_file_offline')

    active = dev('A', 'submit', 'B', '--text', 'hold slot')['id']
    check(dev('B', 'worker', 'listen')['id'] == active, 'claim failed')
    check(dev('B', 'worker', 'current')['id'] == active, 'not running')
    queued = dev('A', 'submit', 'B', '--text', 'wait behind slot')['id']
    wait_for(lambda: dev('B', 'worker', 'status')['queued'] == 1, 'second job not queued')
    begin = time.monotonic()
    start('A', 'run', '240', file=True)
    verify_file(big['id'], big['sha256'])
    status = dev('B', 'worker', 'status')
    check(status['worker'] == 'RUNNING' and status['active'] == active and
          status['queued'] == 1 and not part.exists(), 'lost queue state')
    report('file_recovered_while_dev_busy', bytes=big['size'], queued=1)

    # Hold only the test worker database. Verify a blocked Dev reader is a real
    # positive control while the independent file channel processes a new item.
    dbfile = root/'B'/'Profile'/'Dev'/'tasks.sqlite3'
    check(dbfile.is_file(), 'missing Dev DB')
    payload.write_bytes(b'new delivery')
    db = sqlite3.connect(dbfile, timeout=10)
    try:
        db.execute('BEGIN IMMEDIATE')
        begin = time.monotonic()
        blocked = start('B', 'worker', 'status')
        small = cli('A', 'send', ab, payload)['file']
        verify_file(small['id'], small['sha256'])
        check(blocked.poll() is None, 'Dev control was not blocked')
        report('file_completed_during_dev_write_lock')
    finally:
        db.rollback()
        db.close()
    check(read(blocked)['active'] == active, 'Dev read did not recover')
    begin = time.monotonic()
    finish(active)
    check(dev('B', 'worker', 'listen')['id'] == queued, 'queue order changed')
    finish(queued)
    status = dev('B', 'worker', 'status')
    check(not status['active'] and not status['queued'], 'unfinished jobs')
    wait_for(lambda: all(dev(s, 'devices')['queue'] == 0 for s in 'AB'), 'outgoing queue')
    report('PASS_dev_queue_drained', tasks=3, files=2)


if __name__ == '__main__':
    print(datetime.now(timezone.utc).isoformat(), flush=True)
    with tempfile.TemporaryDirectory(prefix='LinkChannels-') as tmp:
        children = []
        try:
            test(Path(tmp), children)
        finally:
            for child in children:
                stop(child)
