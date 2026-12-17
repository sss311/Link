"""Build v05 -CoreOnly and Dev05 -Test before running. Isolated profiles on loopback."""
import json, time, tempfile, shutil, subprocess as sp
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
base=Path(__file__).resolve().parent
children=[]
def start(x,*args,file=False):
    p=sp.Popen([root/x/('link-cli.exe' if file else 'link-dev.exe'),*args],stdout=sp.PIPE,stderr=sp.PIPE,encoding='utf8')
    children.append(p)
    return p
def read(p,code=0):
    out,err=p.communicate(timeout=40)
    assert p.returncode==code,(p.args,out,err)
    return json.loads(out)
def run(*a,code=0,**kw):return read(start(*a,**kw),code)
def cli(*a,**kw):return run(*a,file=True,**kw)
def until(fn):
    end=time.monotonic()+35
    while time.monotonic()<end:
        if fn():return
        time.sleep(.3)
    raise TimeoutError(fn)
def late_pair():
    codes={}
    for i,n in enumerate("XYZ",11):
        (root/n).mkdir()
        shutil.copy(base/'obj/check-dev.exe',root/n/'link-dev.exe')
        shutil.copy(base/'../v05/check-cli.exe',root/n/'link-cli.exe')
        codes[n]=cli(n,'init','dial' if n=='Y' else 'listen','127.0.0.'+str(i))['code']
    cli('Y','pair',codes['Z'],'Z')
    run('Y','trust','Z')
    listener=start('Y','worker','listen','--prearm')
    until(lambda:run('Y','worker','status')['worker']=='LISTENING')
    for n,m in ['XY','YX']:cli(n,'pair',codes[m],m)
    run('X','devices')
    for n in 'XY':start(n,'run','120')
    until(lambda:run('X','devices')['devices'][0]['online'])
    def rejected():
        jid=run('X','submit','Y','--text','blocked')['id']
        assert run('X','wait',jid,'20',code=1)['state']=='REJECTED'
        assert listener.poll() is None
    rejected()
    for turn in range(2):
        run('Y','trust','X')
        jid=run('X','submit','Y','--text','ok')['id']
        assert read(listener)['id']==jid
        listener=start('Y','worker','listen','--prearm')
        until(lambda:run('Y','worker','status')['standby'])
        job=run('Y','worker','current')
        Path(job['summary']).write_text('ok')
        run('Y','worker','finish',jid)
        assert run('X','wait',jid,'20')['message']=='ok'
        run('Y','revoke','X')
        rejected()
    print('PASS listener predates pairing, no implicit trust, revoke and regrant with standby')

def matrix():
    masters='AB'
    workers='CDE'
    nodes=masters+workers
    codes={};ids={};servers={}
    for i,n in enumerate(nodes,1):
        (root/n).mkdir()
        shutil.copy(base/'obj/check-dev.exe',root/n/'link-dev.exe')
        shutil.copy(base/'../v05/check-cli.exe',root/n/'link-cli.exe')
        codes[n]=cli(n,'init','listen' if n in masters else 'dial','127.0.0.'+str(i))['code']
    for w in workers:
        for m in masters:
            for x,y in [(w,m),(m,w)]:
                ids[x,y]=cli(x,'pair',codes[y],y)['device']
            assert run(w,'trust',m)['trust']
    for n in nodes:
        for file in [True,False]:servers[n,file]=start(n,'run','240',file=file)
    for n in nodes:
        until(lambda:sum(p['online'] for p in run(n,'devices')['devices'])==(3 if n in masters else 2))
    print('PASS 2 x 3 mutual connection')
    for (x,y),device in ids.items():
        path=root/(x+y+'.txt');path.write_text(x+y)
        cli(x,'send',device,path)
    for n in nodes:
        until(lambda:len(cli(n,'inbox'))==(3 if n in masters else 2))
        for p in cli(n,'devices')['peers']:
            assert (Path(p['folder'])/(p['label']+n+'.txt')).read_text()==p['label']+n
    print('PASS 12 directed file deliveries in correct peer folders')
    def submit(pair):
        m,w=pair
        return run(m,'submit',w,'--text',m+w)['id']
    pairs=[(m,w) for m in masters for w in workers]
    with ThreadPoolExecutor(6) as pool:tasks=dict(zip(pool.map(submit,pairs),pairs))
    for w in workers:until(lambda:len(run(w,'list'))==2)
    for m in masters:
        until(lambda:all(d['myQueued']==1 for d in run(m,'devices')['devices']))
    print('PASS each sender sees only its own queued work')
    def serve(w):
        listener=start(w,'worker','listen','--prearm')
        for i in range(2):
            jid=read(listener)['id']
            listener=start(w,'worker','listen','--prearm')
            until(lambda:run(w,'worker','status')['standby'])
            job=run(w,'worker','current')
            m,target=tasks[jid]
            assert job['task']==m+w and target==w and job['device']==ids[w,m]
            if not i:assert sorted(j['state'] for j in run(w,'list'))==['QUEUED','RUNNING']
            assert listener.poll() is None
            Path(job['summary']).write_text('reply-'+m+w)
            run(w,'worker','finish',jid)
        listener.kill();listener.wait()
    with ThreadPoolExecutor(3) as pool:list(pool.map(serve,workers))
    for jid,(m,w) in tasks.items():
        assert run(m,'wait',jid,'35')['message']=='reply-'+m+w
    for m in masters:assert {j['id'] for j in run(m,'list')}=={k for k,v in tasks.items() if v[0]==m}
    print('PASS 6 concurrent submissions; one active per worker, prearm and isolated replies')
    run('C','revoke','A')
    bad=submit(('A','C'))
    assert run('A','wait',bad,'20',code=1)['state']=='REJECTED'
    for file in (True,False):
        p=servers['A',file];p.kill();p.wait()
    good=submit(('B','C'))
    assert run('C','worker','listen')['id']==good
    job=run('C','worker','current')
    Path(job['summary']).write_text('ok')
    run('C','worker','finish',good,'--once')
    assert run('B','wait',good,'30')['message']=='ok'
    print('PASS per-peer revocation and operation during A outage')
with tempfile.TemporaryDirectory(prefix='LinkMatrix-') as tmp:
    root=Path(tmp)
    try:late_pair();matrix()
    finally:
        for p in children:
            if p.poll() is None:p.kill();p.wait()
