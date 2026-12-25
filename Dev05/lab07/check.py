"""Loopback test with a deterministic model and a separate lock holder."""
import json
import shutil
import subprocess as sp
import sys
import tempfile
import time
import uuid
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from pilot import acquire, call, drain


def until(test):
    end = time.monotonic() + 30
    while not test():
        if time.monotonic() > end:
            raise TimeoutError('condition timed out')
        time.sleep(.15)


def check(root, children):
    def start(*args, **kw):
        p = sp.Popen(args, **kw)
        children.append(p)
        return p

    a, b = [root / side / 'link-dev.exe' for side in 'AB']
    for exe in (a, b):
        exe.parent.mkdir()
        shutil.copy(Path(__file__).resolve().parents[1]/'obj/lab07.exe', exe)
    ac = call(a, 'fixture', 'dial', '127.0.0.71')['code']
    bc = call(b, 'fixture', 'listen', '127.0.0.72')['code']
    dst = call(a, 'fixture', 'pair', bc, 'B')['id']
    src = call(b, 'fixture', 'pair', ac, 'A')['id']
    call(b, 'trust', src)
    start(b, 'run', '180')
    start(a, 'run', '180')

    def send(alias):
        return call(a, 'submit', dst, '--worker', 'codex', '--session', alias,
                    '--text', 'remember SAMPLE77')['id']

    def state(uid):
        return call(a, 'status', uid)['state']

    denied = send('denied')
    until(lambda: state(denied) == 'REJECTED')
    call(b, 'codex', 'allow', src)
    listener = start(b, 'worker', 'listen', '--prearm', stdout=sp.PIPE)
    blocked = send('three')
    first = send('one')
    second = call(a, 'reply', first, '--text', 'recall')['id']
    other = send('two')
    until(lambda: call(b, 'codex', 'status')['queued'] == 4)
    assert listener.poll() is None
    assert sp.run([b, 'codex', 'claim', second], capture_output=True).returncode
    holder = start(sys.executable, '-B', __file__, b.parent, stdin=sp.PIPE, stdout=sp.PIPE)
    assert holder.stdout.readline().strip() == b'locked'
    resources = {src + ':three': 'desktop'}
    threads = {}

    def model(folder, job):
        if job['text'] == 'recall':
            assert job['thread'] == threads[job['session']]
        else:
            assert not job.get('thread')
            threads[job['session']] = str(uuid.uuid4())
        time.sleep(2)
        return threads[job['session']], 'SAMPLE77'

    with ThreadPoolExecutor(1) as pool:
        future = pool.submit(drain, b, model, 2, resources, 30)
        until(lambda: len(call(b, 'codex', 'status')['busy']) == 2)
        legacy = call(a, 'submit', dst, '--text', 'ordinary')['id']
        listener.communicate(timeout=20)
        assert listener.returncode == 0
        start(b, 'worker', 'listen', '--prearm', stdout=sp.PIPE)
        until(lambda: call(b, 'worker', 'status')['standby'])
        wb = call(b, 'worker', 'current')
        assert wb['id'] == legacy
        Path(wb['summary']).write_text('ordinary')
        call(b, 'worker', 'finish', legacy, '--once')
        assert call(a, 'wait', legacy, '25')['message'] == 'ordinary'
        rows = future.result()
    assert {r['session'] for r in rows} == {'one', 'two'}
    assert max(r['start'] for r in rows) < min(r['finish'] for r in rows)
    assert state(blocked) == 'QUEUED'
    holder.communicate(b'\n', timeout=5)
    rows = drain(b, model, 2, resources, 30)
    assert sum(r['resumed'] for r in rows) == 1
    for uid in (first, other, second, blocked):
        assert call(a, 'wait', uid, '25')['message'] == 'SAMPLE77'
    batch = [send('cap' + str(i)) for i in range(4)]
    until(lambda: call(b, 'codex', 'status')['queued'] == 4)
    with ThreadPoolExecutor(4) as race:
        attempts = list(race.map(lambda uid: sp.run(
            [b, 'codex', 'claim', uid], capture_output=True, timeout=15), batch))
    assert sum(p.returncode == 0 for p in attempts) == 3
    status = call(b, 'codex', 'status')
    assert len(status['busy']) == 3 and status['queued'] == 1
    for job in status['busy']:
        call(b, 'codex', 'fail', job['id'])
    remaining = status['ready'][0]['id']
    call(a, 'cancel', remaining)
    until(lambda: state(remaining) == 'CANCELLED')
    until(lambda: all(state(uid) == 'FAILED' for uid in batch if uid != remaining))
    print('PASS: grant, FIFO, parallel, prearm, external lock, resume, receipts, cap, cancel')


if __name__ == '__main__':
    if len(sys.argv) == 2:
        with acquire(Path(sys.argv[1]), 'desktop'):
            print('locked', flush=True)
            input()
    else:
        children = []
        with tempfile.TemporaryDirectory() as d:
            try:
                check(Path(d), children)
            finally:
                for p in children:
                    if p.poll() is None:
                        p.terminate()
                    p.wait(timeout=10)
