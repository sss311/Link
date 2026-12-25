import json, shutil, uuid, tempfile, subprocess as sp, os, hashlib, winreg, zipfile
from pathlib import Path
here=Path(__file__).resolve().parent
app=here.parent
normal=app/'Link-Setup-0.6.2-preview.exe'
dev=app/'Link-Dev-Setup-0.6.2-preview.exe'
def run(*a,rc=0,fail=False):
    e=os.environ.copy()
    if fail:e['LINK_TEST_FAIL']='1'
    p=sp.run(a,capture_output=True,timeout=35,env=e)
    assert p.returncode==rc,(a,p.returncode,p.stdout.decode(),p.stderr.decode())
    return json.loads(p.stdout)
def files(d):
    return {str(f.relative_to(d)):hashlib.sha256(f.read_bytes()).hexdigest() for f in d.rglob('*') if f.is_file()}
def profile(d):
    return Path(os.environ['LOCALAPPDATA'])/'LinkDesk-v03'/hashlib.sha256((str(d)+'\\').upper().encode()).hexdigest().upper()[:16]
def detect(d):
    rows=run(normal,'/Detect','/Json','/Dir',d)['instances']
    return next(r for r in rows if r['path']==str(d))
def exercise(root):
    for edition,installer in [('Link',normal),('Link-Dev',dev)]:
        target=root/(edition+' 061')
        run(app/(edition+'-Setup-0.6.1-preview.exe'),'/S','/Dir',target,'/Portable')
        marker=target/'keep.txt'
        marker.write_text('keep')
        run(installer,'/S','/Upgrade','/Dir',target,'/Portable')
        assert marker.read_text()=='keep'
        row=detect(target)
        assert row['version']=='0.5.1' and row['devVersion']==('0.5.2' if installer==dev else None),row
        for name in ['Link.exe','link-cli.exe']:
            assert (target/name).read_bytes()==(app/'v05'/name).read_bytes()
        if installer==dev:
            for name in ['link-dev.exe','link-dev-host.exe']:
                assert (target/name).read_bytes()==(app/'Dev05'/name).read_bytes()
        print('PASS',edition,'0.6.1 to 0.6.2 with current binaries')
    prior=root/'Link prior'
    run(app/'Link-Dev-Setup-0.6-preview.exe','/S','/Dir',prior,'/Portable')
    assert detect(prior)['devVersion']=='0.5'
    run(dev,'/S','/Upgrade','/Dir',prior,'/Portable')
    assert detect(prior)['devVersion']=='0.5.2'
    print('PASS Dev 0.5 to 0.5.2 via Setup 0.6 to 0.6.2')
    old=root/'Link 旧便携'
    with zipfile.ZipFile(app/'Link-0.3-Dev-0.1-Portable.zip') as z:z.extractall(old)
    clean=root/'Link 新版'
    run(normal,'/S','/Dir',clean,'/Portable')
    assert not list(clean.glob('link-dev*'))
    (root/'Link 假程序').mkdir()
    (root/'Link 假程序'/'link-cli.exe').write_bytes(b'not a program')
    rows=run(dev,'/Detect','/Scan',root)['instances']
    assert any(r['path']==str(old) and r['version']=='0.3' and r['devVersion']=='0.1' for r in rows)
    assert any(not r['confirmed'] and '假程序' in r['path'] for r in rows)
    assert '多个' in run(dev,'/S','/Upgrade','/Scan',root,rc=2)['error']
    run(normal,'/S','/Upgrade','/Dir',root/'Link 假程序',rc=2)
    print('PASS detection, multiple targets and unknown binary blocked')
    cli=old/'link-cli.exe';ext=old/'link-dev.exe'
    def setup(exe,*a,rc=0,fail=False):
        return run(exe,'/Dir',old,'/S','/Portable','/Upgrade',*a,rc=rc,fail=fail)
    ip=run(cli,'devices')['ips'][0]
    code=run(cli,'init','listen',ip)['code']
    import base64
    raw='LK4C.192.168.143.111.'+base64.urlsafe_b64encode(os.urandom(32)).decode().rstrip('=')
    peer=run(cli,'pair',raw+'.'+hashlib.sha256(raw.encode()).hexdigest().upper()[:8],'Demo')['device']
    assert run(ext,'trust',peer)['trust']
    key=profile(old)/'identity.dpapi'
    secret=key.read_bytes()
    history=old/'收件箱'/'local.txt';history.write_bytes(b'keep')
    baseline=files(old)
    undo=setup(here/'obj/Link-fault.exe','/Switch',rc=2,fail=True)
    assert 'rollback-test' in undo['error'],undo
    assert files(old)==baseline and run(ext,'devices')['devices'][0]['trust']
    print('PASS injected rollback retains originals and grants')
    setup(dev)
    assert run(ext,'devices')['devices'][0]['trust'] and run(cli,'devices')['code']==code
    print('PASS original key, code, pairing and task grant on Dev upgrade')
    setup(normal,rc=2)
    run(ext,'autostart','enable')
    try:
        setup(normal,'/Switch')
        assert not ext.exists() and not (old/'link-dev-host.exe').exists()
        assert not (old/'skills/link-worker/SKILL.md').exists()
        setup(dev,'/Switch')
        assert not run(ext,'autostart','status')['enabled']
        assert not run(ext,'devices')['devices'][0]['trust']
    finally:
        if ext.exists():run(ext,'autostart','disable')
    assert key.read_bytes()==secret and run(cli,'devices')['peers'][0]['id']==peer and history.read_bytes()==b'keep'
    print('PASS downgrade clears task and grants, re-upgrade preserves ordinary data')
    # Synthetic pending data belongs only to this isolated test.
    pd=profile(old)/peer/'pending'/str(uuid.uuid4());pd.mkdir()
    assert detect(old)['pending']==1
    assert '文件' in setup(dev,rc=2)['error']
    pd.rmdir()
    live=sp.Popen([ext,'worker','listen'],stdout=sp.PIPE,stderr=sp.PIPE)
    try:
        import time
        time.sleep(.7)
        assert detect(old)['running']
        assert '退出' in setup(dev,rc=2)['error']
    finally:live.kill();live.wait()
    print('PASS pending files and active listener block update')
    run(ext,'submit',peer,'--text','offline test only')
    assert detect(old)['jobs']==1
    assert '任务' in setup(normal,'/Switch',rc=2)['error']
    print('PASS outstanding job blocks switch')
    run(cli,'unpair',peer)
    empty=root/'测试 注册'
    sub=r'Software\Microsoft\Windows\CurrentVersion\Uninstall\LinkDesk-'+profile(empty).name
    try:
        run(dev,'/S','/Dir',empty)
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER,sub) as k:assert winreg.QueryValueEx(k,'InstallLocation')[0]==str(empty)
        assert any(r['path']==str(empty) for r in run(normal,'/Detect')['instances'])
        run(empty/'Link-Maintenance.exe','/Detect','/Json','/Dir',empty)
        assert (empty/'Link.exe').is_file()
        p=sp.run([empty/'Link-Maintenance.exe','/Uninstall','/S','/Dir',empty],capture_output=True,timeout=30)
        for _ in range(80):
            if not (empty/'link-cli.exe').exists():break
            time.sleep(.1)
        time.sleep(.5)
        if (empty/'link-cli.exe').exists():raise RuntimeError(p.stdout.decode())

        assert not list(empty.rglob('*.*')) or not any(x.is_file() for x in empty.rglob('*'))
        print('PASS HKCU discovery and uninstall')
    finally:
        if (empty/'link-cli.exe').exists():run(normal,'/S','/Uninstall','/Dir',empty)
with tempfile.TemporaryDirectory(dir=here/'obj',prefix='test-') as tmp:
    exercise(Path(tmp))
