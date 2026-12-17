"""Run after build.ps1 -CoreOnly. No agent, no desktop and no external peers."""
import json, time, tempfile, shutil, subprocess as sp, sys, uuid
from pathlib import Path
base=Path(__file__).resolve().parent
children=[]
def start(x,*args):
    p=sp.Popen([root/x/'link-cli.exe',*args],stdout=sp.PIPE,stderr=sp.PIPE,encoding='utf8')
    children.append(p)
    return p
def read(p,code=0):
    out,err=p.communicate(timeout=40)
    assert p.returncode==code,(p.args,out,err)
    return json.loads(out)
def cli(*a,code=0):return read(start(*a),code)
def test():
    codes={}; ids={}
    for n,ip in zip('ABC',[11,12,13]):
        (root/n).mkdir()
        shutil.copy(base/'check-cli.exe',root/n/'link-cli.exe')
        codes[n]=cli(n,'init','dial','127.0.0.'+str(ip))['code']
    for x,y in ['AB','BA','BC','CB']:
        ids[x+y]=cli(x,'pair',codes[y],y)['device']
    assert len(cli('A','devices')['peers'])==1 and len(cli('C','devices')['peers'])==1
    for n in 'ABC':start(n,'run','220')
    def send(pair,path):
        ticket=cli(pair[0],'send',ids[pair],path)['file']['id']
        cli(pair[0],'receipt',ids[pair],ticket,'24')
        return ticket
    def sub(name,origin='all'):
        return cli('B','subscribe','--consumer',name,'--from',ids['BA'],'--pattern','*.json','--start',origin)
    def consumer(op,name,*args,code=0):return cli('B',op,'--consumer',name,*args,code=code)
    def claim(name,*args,code=0):return consumer('claim',name,*args,code=code)
    assert sub('reports','now')['created']
    data=root/'values.json'
    data.write_text('[12,23,45]')
    ticket=send('AB',data)
    cli('B','read',ids['BA'],ticket)
    sub('future','now')
    claim('future',code=3)
    assert not sub('reports','now')['created']
    assert consumer('wait','reports','--timeout','0')['id']==ticket
    assert not cli('C','inbox')
    print('PASS A receipt, GUI read, explicit history policy, no automatic forwarding')
    sub('stats')
    procs=[start('B','claim','--consumer','stats','--ttl','5') for _ in range(2)]
    for p in procs:p.wait(15)
    assert sorted(p.returncode for p in procs)==[0,3]
    t=read(next(p for p in procs if p.returncode==0))['lease']
    consumer('renew','stats','--lease',t,'--ttl','60')
    consumer('retry','stats','--lease',t,'--delay','0')
    consumer('ack','stats','--lease',t,code=2)
    t=claim('stats')['lease']
    for _ in range(2):consumer('ack','stats','--lease',t)
    claim('stats',code=3)
    print('PASS single winner, renewal, retry and repeated ack')
    first=claim('reports','--ttl','1')
    # Simulate a crash after queuing the result without saving its receipt at B.
    key=str(uuid.uuid5(uuid.NAMESPACE_URL,'link:reports:v1:'+first['device']+':'+ticket))
    out=root/'total.json'
    out.write_bytes(json.dumps({'total':80,'key':key},sort_keys=True).encode())
    c=children[[p.args[1:2] for p in children].index(['run'])+2]
    assert Path(c.args[0]).parent.name=='C'
    c.kill();c.wait()
    sent=cli('B','send',ids['BC'],out,'--id',key)
    assert sent['status']=='queued'
    out.write_bytes(b'changed')
    cli('B','send',ids['BC'],out,'--id',key,code=2)
    time.sleep(1.3)
    consumer('ack','reports','--lease',first['lease'],code=2)
    start('C','run','120')
    folder=root/'B'/'examples';folder.mkdir()
    shutil.copy(base/'examples'/'forward.py',folder)
    got=sp.check_output([sys.executable,folder/'forward.py',ids['BC'],root/'results'],encoding='utf8',timeout=55)
    assert got.strip()==key
    claim('reports',code=3)
    rows=cli('C','inbox')
    assert len(rows)==1 and json.loads(Path(rows[0]['path']).read_bytes())=={'total':80,'key':key}
    assert not cli('B','inbox','--unread')
    print('PASS expired claim, offline C, restart with deterministic delivery ID, one correct result at C')
    send('CB',data);send('BA',data)
    claim('reports',code=3)
    assert len(cli('A','inbox'))==1
    print('PASS both pairs reverse direction and source filter')
    damaged=send('AB',data)
    row=next(r for r in cli('B','inbox') if r['id']==damaged)
    Path(row['path']).write_text('bad')
    claim('reports',code=2)
    print('PASS changed archive rejected')
with tempfile.TemporaryDirectory(prefix='LinkPair-') as tmp:
    root=Path(tmp)
    try:test()
    finally:
        for p in children:
            if p.poll() is None:p.kill();p.wait()
