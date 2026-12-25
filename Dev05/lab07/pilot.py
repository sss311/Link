"""Windows lab only. Run against an isolated lab07 receiver."""
import argparse
import hashlib
import json
import msvcrt
import re
import subprocess as sp
import time
import uuid
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path


def call(exe, *args):
    p = sp.run([exe, *args], capture_output=True, timeout=45)
    if p.returncode:
        raise RuntimeError((args[:2], p.returncode, p.stderr[:200]))
    return json.loads(p.stdout)


def acquire(root, resource):
    folder = root / 'locks'
    folder.mkdir(exist_ok=True)
    key = hashlib.sha256(resource.encode()).hexdigest()
    f = (folder / key).open('a+b')
    f.seek(0)
    try:
        msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
    except OSError:
        f.close()
        return None
    return f  # close releases the byte lock


def execute(cli, directory, job):
    args = [cli, '-a', 'never', 'exec', '-s', 'read-only',
            '--skip-git-repo-check', '--json']
    old = job.get('thread')
    if old:
        args += ['resume', str(uuid.UUID(old))]
    if job['text'] == 'recall':
        if not old:
            raise ValueError('No previous turn')
        prompt = 'Reply only with the token I asked you to remember in this thread.'
    else:
        token = re.fullmatch('remember ([A-Z0-9]{6,24})', job['text'])[1]
        prompt = f'Remember the token {token} in this thread. Reply only with that token.'
    p = sp.run(args + ['-'], cwd=directory, capture_output=True, timeout=150,
               input=('Text memory test. Never use tools. ' + prompt).encode())
    events = [json.loads(line) for line in p.stdout.splitlines() if line.strip()]
    if p.returncode or not any(e['type'] == 'turn.completed' for e in events):
        raise RuntimeError(('CLI failed', p.returncode, [e['type'] for e in events][-4:]))
    thread, = [str(uuid.UUID(e['thread_id'])) for e in events if e['type'] == 'thread.started']
    result, = [e['item']['text'].strip() for e in events if e['type'] == 'item.completed'
               and e['item']['type'] == 'agent_message']
    if (old and old != thread) or not re.fullmatch('[A-Z0-9]{6,24}', result):
        raise ValueError('Unexpected thread or answer')
    return thread, result


def drain(exe, runner, count, resources=None, timeout=300):
    root = exe.parent
    end = time.monotonic() + timeout
    def work(job, lock, key):
        with lock:
            start = time.monotonic()
            try:
                folder = root / ('cwd-' + hashlib.sha256(key.encode()).hexdigest()[:16])
                folder.mkdir(exist_ok=True)
                thread, result = runner(folder, job)
                finish = time.monotonic()
            except Exception:
                call(exe, 'codex', 'interrupt', job['id'])
                raise
            state = call(exe, 'codex', 'complete', job['id'], thread, result)['state']
            row = dict(session=job['session'], resumed=bool(job.get('thread')),
                       ref=hashlib.sha256(thread.encode()).hexdigest()[:12],
                       start=start, finish=finish, state=state)
            print(json.dumps(row), flush=True)
            return row

    pending, rows = [], []
    with ThreadPoolExecutor(max_workers=3) as pool:
        while len(rows) < count:
            for future in pending.copy():
                if future.done():
                    rows.append(future.result())
                    pending.remove(future)
            if len(rows) == count:
                break
            if time.monotonic() > end:
                raise TimeoutError('Incomplete run')
            for head in call(exe, 'codex', 'status')['ready']:
                if len(pending) == 3 or len(pending) + len(rows) >= count:
                    break
                key = head['device'] + ':' + head['session']
                lock = acquire(root, (resources or {}).get(key, key))
                if lock is None:
                    continue
                try:
                    job = call(exe, 'codex', 'claim', head['id'])
                except RuntimeError:
                    lock.close()  # another scheduler may have won the race
                    continue
                pending.append(pool.submit(work, job, lock, key))
            time.sleep(.2)
    return rows


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('receiver', type=Path)
    parser.add_argument('codex', type=Path)
    parser.add_argument('--count', type=int, default=4)
    options = parser.parse_args()
    drain(options.receiver.resolve(), lambda d, j: execute(options.codex.resolve(), d, j),
          options.count)
