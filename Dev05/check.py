"""Run after build.ps1 -Test. Temporary Windows loopback identities only."""
import hashlib, json, shutil, subprocess as sp, tempfile, time
from pathlib import Path
from openpyxl import Workbook,load_workbook
from collections import Counter

def make(path):
    w=Workbook();s=w.active;s.append(['分类','商品','金额'])
    for i in range(1000):
        s.append([['食品','文具','日化','饮料','厨具'][i%5],f'SKU{i%900:04d}',i*13%503+1])
    w.save(path)

def expected(path):
    t=Counter();n=Counter()
    w=load_workbook(path,read_only=True)
    for cat,key,amount in w.active.iter_rows(min_row=2,values_only=True):
        t[cat]+=amount;n[key]+=1
    w.close()
    return dict(t),{k:v for k,v in n.items() if v>1}

def check_report(src,dst):
    t,n=expected(src);w=load_workbook(dst,read_only=True,data_only=True)
    for label,want in [('汇总',t),('重复',n)]:
        rows=list(w[label].iter_rows(min_row=2,values_only=True))
        assert len(rows)==len(want) and dict(rows)==want,(label,len(rows),len(want))
    w.close()

prompt='请对附件的1000行商品记录按分类汇总金额，统计全表各商品出现次数，输出 report.xlsx。汇总 表仅两列 分类、金额，重复 表仅两列 商品、次数，只列出现超过一次的商品。均首行为标题，不加合计行，写入实际数值。将简短结论写入本任务 result.md。'

def run():
    children=[]
    def start(exe,*a):
        p=sp.Popen([exe,*a],stdout=sp.PIPE,stderr=sp.PIPE,encoding='utf8')
        children.append(p);return p
    def read(p,code=0,limit=42):
        out,err=p.communicate(timeout=limit)
        assert p.returncode==code,(p.args,p.returncode,out,err)
        return json.loads(out)
    def call(exe,*a,code=0):return read(start(exe,*a),code)
    def verify(ok,desc):
        assert ok,desc
        print('PASS',desc,flush=True)
    def until(fn):
        for _ in range(60):
            if fn():return True
            time.sleep(.3)
        raise RuntimeError('timeout')
    with tempfile.TemporaryDirectory(prefix='LD01-') as tmp:
        root=Path(tmp)
        a,b=[root/x/'link-dev.exe' for x in ['A','B']]
        try:
            for exe in [a,b]:
                exe.parent.mkdir();shutil.copy(Path(__file__).parent/'obj/check-dev.exe',exe)
                shutil.copy(Path(__file__).parent/'obj/check-host.exe',exe.parent/'link-dev-host.exe')
            ca=call(a,'fixture','listen')['code'];cb=call(b,'fixture','dial')['code']
            call(a,'fixture','pair',cb,'B');call(b,'fixture','pair',ca,'A')
            verify(call(a,'start')['running'] and not call(a,'stop')['running'],'background start and stop')
            server=start(a,'run','220');dial=start(b,'run','220')
            until(lambda:call(a,'devices')['devices'][0]['online'])
            verify(True,'mutual TLS and CLI heartbeat')
            def peer():return call(a,'devices')['devices'][0]
            verify(peer()['activity']=='UNKNOWN' and peer()['remoteStandby'] is None,'untrusted cannot see worker')
            denied=call(a,'submit','B','--text','denied')['id']
            verify(call(a,'wait',denied,'12',code=1)['state']=='REJECTED','untrusted job rejected')
            call(b,'trust','A')
            src=root/'sample.xlsx';make(src)
            listener=start(b,'worker','listen')
            until(lambda:call(b,'worker','status')['worker']=='LISTENING')
            until(lambda:peer()['activity']=='READY')
            verify(peer()['lastSeenUtc'] is not None,'ready and recent contact')
            call(b,'worker','listen',code=2)
            task=call(a,'submit','B','--text',prompt,'--attach',src,'--expect','report.xlsx')
            jid=task['id']
            verify(call(a,'submit','B','--text',prompt,'--attach',src,'--expect','report.xlsx','--id',jid)['id']==jid,'same submit id reused')
            call(a,'submit','B','--id',jid,'--text','changed',code=2)
            verify(read(listener)['id']==jid,'single claim and listener exit')
            info=call(b,'worker','current')
            verify(Path(info['input'],'sample.xlsx').read_bytes()==src.read_bytes(),'1000 row input verified')
            call(b,'worker','interrupt',jid)
            verify(call(a,'wait',jid,'20',code=1)['state']=='INTERRUPTED','client notified of interruption')
            until(lambda:peer()['activity']=='INTERRUPTED')
            verify(True,'interruption visible on devices')
            call(b,'worker','current',code=2)
            call(b,'worker','listen',code=2)
            call(b,'worker','resume',jid)
            verify(True,'interrupted task requires explicit confirmation')
            Path(info['summary']).write_text('汇总完成',encoding='utf8')
            call(b,'worker','finish',jid,'--once',code=2)
            verify(call(b,'worker','current')['id']==jid,'missing output blocks finish')
            totals,dups=expected(src)
            w=Workbook();ws=w.active;ws.title='汇总';ws.append(['分类','金额'])
            for k,v in totals.items():ws.append([k,v])
            ws=w.create_sheet('重复');ws.append(['商品','次数'])
            for k,v in dups.items():ws.append([k,v])
            w.save(Path(info['output'],'report.xlsx'))
            dial.kill();dial.wait()
            again=start(b,'worker','finish',jid)
            until(lambda:call(b,'worker','status')['worker']=='LISTENING')
            verify(call(b,'status',jid)['state']=='DELIVERING','offline result persisted; listener rearmed')
            dial=start(b,'run','180')
            until(lambda:call(a,'status',jid)['state']!='INTERRUPTED')
            verify(call(a,'wait',jid,'35')['state']=='COMPLETED','result confirmed after restart')
            folder=Path(call(a,'collect',jid)['folder'])
            check_report(src,folder/'report.xlsx')
            verify(call(a,'collect',jid)['folder']==str(folder),'all totals and 100 duplicates; repeat collect')
            follow=call(a,'reply',jid,'--text','follow-up')['id']
            verify(read(again)['id']==follow,'second job wakes original finish')
            call(b,'worker','fail',follow,'--reason','test failure','--once')
            verify(call(a,'wait',follow,'20',code=1)['state']=='FAILED','failure feedback')
            x=call(a,'submit','B','--text','cancel')['id'];call(a,'cancel',x)
            verify(call(a,'wait',x,'20',code=1)['state']=='CANCELLED','queued cancellation')
            one=call(a,'submit','B','--text','first')['id']
            early=start(b,'worker','listen','--prearm')
            verify(read(early)['id']==one,'first prearm claim')
            blocked=call(b,'worker','current',code=2)
            verify('--prearm' in blocked['error'] and 'task' not in blocked,'task hidden before rearm')
            standby=start(b,'worker','listen','--prearm')
            until(lambda:call(b,'worker','status')['standby'])
            standby.kill();standby.wait()
            verify(not call(b,'worker','status')['standby'],'dead listener cannot satisfy gate')
            call(b,'worker','current',code=2)
            standby=start(b,'worker','listen','--prearm')
            until(lambda:call(b,'worker','status')['standby'])
            job=call(b,'worker','current')
            verify(job['id']==one and job['task']=='first','first task available after rearm')
            two=call(a,'submit','B','--text','second')['id']
            until(lambda:any(j['id']==two and j['state']=='QUEUED' for j in call(b,'list')))
            time.sleep(1.2)
            verify(standby.poll() is None and call(b,'worker','status')['active']==one,'second job stays queued without triggering standby')
            call(b,'worker','listen','--prearm',code=2)
            until(lambda:peer()['myQueued']==1 and peer()['remoteStandby'] is True)
            verify(peer()['activity']=='BUSY' and call(b,'worker','status')['queued']==1,'busy with queue and live standby')
            standby.kill();standby.wait()
            until(lambda:peer()['remoteStandby'] is False)
            verify(peer()['remoteWorker']=='RUNNING','standby loss visible without releasing active job')
            standby=start(b,'worker','listen','--prearm')
            until(lambda:peer()['remoteStandby'] is True)
            Path(job['summary']).write_text('ok' ,encoding='utf8')
            verify(call(b,'worker','finish',one)['state']=='DELIVERING','finish returns immediately in prearm mode')
            verify(read(standby)['id']==two,'existing standby claims next only after finish')
            call(b,'worker','current',code=2)
            last=start(b,'worker','listen','--prearm')
            until(lambda:call(b,'worker','status')['standby'])
            verify(call(b,'worker','current')['task']=='second','second cycle rearmed')
            call(b,'worker','fail',two,'--reason','test')
            verify(last.poll() is None and call(b,'worker','status')['worker']=='LISTENING','failure leaves listener waiting')
            last.kill();last.wait()
            until(lambda:peer()['activity']=='NOT_LISTENING')
            verify(peer()['remoteStandby'] is None,'listener exit visible remotely')
            call(b,'revoke','A')
            x=call(a,'submit','B','--text','revoked')['id']
            verify(call(a,'wait',x,'20',code=1)['state']=='REJECTED','revocation')
            until(lambda:peer()['activity']=='UNKNOWN')
            dial.kill();dial.wait()
            until(lambda:peer()['activity']=='OFFLINE')
            verify(peer()['remoteWorker'] is None,'offline suppresses cached state')
        finally:
            for p in children:
                if p.poll() is None:p.kill();p.wait()
if __name__=='__main__':run()
