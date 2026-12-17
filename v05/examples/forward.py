"""Run locally at B. Register the 'reports' subscription before first use."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import uuid

cli = Path(__file__).resolve().parents[1] / 'link-cli.exe'

def link(*args):
    p = subprocess.run([cli, *args], capture_output=True, encoding='utf-8')
    if p.returncode == 3:
        raise TimeoutError(p.stdout)
    if p.returncode:
        raise RuntimeError(p.stdout or p.stderr)
    return json.loads(p.stdout)

def main(destination, workdir):
    job = link('claim', '--consumer', 'reports', '--timeout', '20', '--ttl', '300')
    data = Path(job['path']).read_bytes()
    if hashlib.sha256(data).hexdigest().upper() != job['sha256']:
        raise ValueError('changed input')
    # Only accept a short list of integers. No commands, paths or routes from the sender.
    values = json.loads(data)
    if not isinstance(values, list) or not 1 <= len(values) <= 10000 or any(type(x) is not int or abs(x)>10**9 for x in values):
        raise ValueError('expected an array of integers')
    key = str(uuid.uuid5(uuid.NAMESPACE_URL, 'link:reports:v1:'+job['device']+':'+job['id']))
    folder = Path(workdir) / key
    folder.mkdir(parents=True, exist_ok=True)
    output = folder / 'total.json'
    output.write_bytes(json.dumps({'total':sum(values), 'key':key},sort_keys=True).encode())
    link('send', destination, output, '--id', key)
    link('receipt', destination, key, '30')
    link('ack', '--consumer', 'reports', '--lease', job['lease'])
    print(key)

if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
