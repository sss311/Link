using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
partial class Link{
    static string[] args;
    static bool Has(string flag){return args.Contains(flag);}
    static string Arg(int index){Check(index<args.Length&&!args[index].StartsWith("--"),"缺少参数，请运行 help");return args[index];}
    static string Opt(string name,string fallback=null){int i=Array.IndexOf(args,name);return i<0?fallback:Arg(i+1);}
    static void Output(object x){Console.WriteLine(Encode(x));}
    Link Resolve(string label){
        var list=Devices.Where(x=>x.Device==label||x.Label==label).ToList();
        Check(list.Count==1&&list[0].Paired(),"未找到唯一配对设备");return list[0];
    }
    static string Activity(bool online,string worker){
        if(!online)return "OFFLINE";
        switch(worker){
            case "LISTENING":return "READY";
            case "CLAIMED":case "RUNNING":return "BUSY";
            case "INTERRUPTED":case "NOT_LISTENING":return worker;
            default:return "UNKNOWN";
        }
    }
    object DevicesReport(Ledger db){
        var live=ReadLive();
        var queued=Jobs(db).Where(j=>j.role=="client"&&j.state=="QUEUED").ToLookup(j=>j.device);
        return new{version="0.5.2-preview",port=Port,background=live!=null,network=live==null?"OFFLINE":live.network,
            worker=WorkerState(db),queue=db.Keys("out:").Count(),devices=Devices.Select(p=>{
                long seen=0;bool online=live!=null&&live.seen.TryGetValue(p.Device,out seen)&&DateTime.UtcNow.Ticks-seen<TimeSpan.TicksPerSecond*12;
                var worker=online?db.Get("peer:"+p.Device):null;
                var standby=worker==null?null:db.Get("standby:"+p.Device);
                return new{id=p.Device,label=p.Label,online,trust=Trusted(db,p.Device),remoteWorker=worker,
                    activity=Activity(online,worker),remoteStandby=standby==null?(bool?)null:standby=="1",
                    myQueued=queued[p.Device].Count(),lastSeenUtc=seen>0?new DateTime(seen,DateTimeKind.Utc).ToString("o"):null};
            }).ToArray()};
    }
    static string ReadyName(string id){return ListenLock+"-standby-"+id;}
    static bool Armed(string id){
        EventWaitHandle h;
        if(!EventWaitHandle.TryOpenExisting(ReadyName(id),out h))return false;
        using(h)return h.WaitOne(0);
    }
    // A listener can predate the pairing. Validate the current card and its
    // explicit grant inside the claim transaction, without using startup Peers.
    bool CanClaim(Ledger db,string device){
        try{
            if(!Trusted(db,device))return false;
            var path=Path.Combine(Home(),device+".pair");
            var card=new Card(File.ReadLines(path,Utf).FirstOrDefault()??"",test);
            return card.Dynamic==Me.Dynamic && card.Pin!=Me.Pin &&
                Hash(Utf.GetBytes(card.Pin)).Substring(0,16)==device && Trusted(db,device);
        }catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
        catch(InvalidDataException){return false;}
        catch(FormatException){return false;}
    }
    static bool IsLegacy(Job j){
#if LAB07
        return j.session==null;
#else
        return true;
#endif
    }
    void Listen(){
        bool early=Has("--prearm");
        using(var gate=new Mutex(false,ListenLock)){
            bool owns;
            try{owns=gate.WaitOne(0);}catch(AbandonedMutexException){owns=true;}
            Check(owns,"已有监听进程，不要重复挂起");
            EventWaitHandle standby=null;
            try{
                while(true){
                    using(var db=Begin()){
                        var active=db.Get("active");
                        if(active!=null){
                            Check(early&&JobFor(db,active).prearm,"已有领取记录，请先核对 worker status");
                            // The handle dies with this process. A DB flag alone could survive a crash.
                            if(standby==null)standby=new EventWaitHandle(true,EventResetMode.ManualReset,ReadyName(active));
                        }else{
                            var j=Jobs(db).FirstOrDefault(x=>x.role=="worker"&&x.state=="QUEUED"&&IsLegacy(x)&&CanClaim(db,x.device));
                            if(j!=null){
                                j.prearm=early;
                                db.Put("active",j.id);Change(db,j,"CLAIMED");db.Commit();
                                Output(new{status="TASK_READY",j.id,next=early?"先在原生后台运行 worker listen --prearm，再前台运行 worker current":"worker current"});return;
                            }
                        }
                        db.Commit();
                    }
                    Thread.Sleep(500);
                }
            }finally{if(standby!=null)standby.Dispose();gate.ReleaseMutex();}
        }
    }
    static string StopName{get{return @"Local\LinkDevStop-"+Hash(Utf.GetBytes(Home()));}}
    static void Background(Link l,string op){
        if(op=="stop"){
            EventWaitHandle e;
            if(EventWaitHandle.TryOpenExisting(StopName+"-host",out e)){
                using(e)e.Set();
                for(int i=0;i<120&&HostActive();i++)Thread.Sleep(100);
                Check(!HostActive(),"后台正在停止");
            }else if(EventWaitHandle.TryOpenExisting(StopName,out e)){using(e)e.Set();}
            for(int i=0;i<100&&l.ReadLive()!=null;i++)Thread.Sleep(100);
            Check(l.ReadLive()==null,"后台正在结束，请稍后再次检查");Output(new{running=false});return;
        }
        if(l.ReadLive()==null)StartManaged(l);
        Check(l.ReadLive()!=null,"启动失败，请前台运行 run 查看原因");Output(new{running=true});
    }
    object Command(Ledger db,string op){
#if LAB07
        if(op=="codex")return CodexCommand(db);
#endif
        switch(op){
        case "devices":case "doctor":return DevicesReport(db);
        case "trust":case "revoke":{
            string device=Resolve(Arg(1)).Device;
            if(op=="trust")db.Put("trust:"+device,Grant(device));
            else{
                db.Drop("trust:"+device);
#if LAB07
                db.Drop("codex-grant:"+device);
#endif
                foreach(var j in Jobs(db).Where(x=>x.role=="worker"&&x.device==device&&!Done(x.state))){
                    foreach(var k in db.Keys("out:"+device+":").ToArray())if(Decode<Packet>(db.Get(k)).id==j.id)db.Drop(k);
                    if(db.Get("active")==j.id)db.Drop("active");
                    Change(db,j,"REVOKED");
                }
            }
            return new{device,trust=Trusted(db,device)};
        }
        case "submit":case "reply":{
            var previous=op=="reply"?JobFor(db,Arg(1)):null;
            Check(previous==null||previous.role=="client","只能跟进自己发起的任务");
            var dst=Resolve(previous==null?Arg(1):previous.device);
#if LAB07
            if(Has("--worker")||Has("--session")||(previous!=null&&!IsLegacy(previous)))
                return RouteSubmission(db,dst.Device,previous);
#endif
            var attachments=new List<string>();
            for(int i=2;i<args.Length;i+=2){
                Check(new[]{"--id","--file","--text","--attach","--expect"}.Contains(args[i]),"无效选项 "+args[i]);
                string v=Arg(i+1);if(args[i]=="--attach")attachments.Add(v);
            }
            Check(Has("--file")!=Has("--text"),"请选择 --text 或 --file 之一");
            return Submit(db,dst.Device,new Packet{kind="submit",id=Opt("--id",Token()),text=Has("--file")?ReadText(Opt("--file")):Opt("--text"),
                parent=previous==null?null:previous.id,expected=Opt("--expect"),files=Pack(attachments)});
        }
        case "history":{
            var id=Arg(1);JobFor(db,id);
            return db.Query("SELECT v FROM kv WHERE k GLOB ? ORDER BY rowid","event:"+id+":*").Select(x=>Decode<object>(x)).ToArray();
        }
        case "list":return Jobs(db).Reverse().Take(100).ToArray();
        case "status":
            if(args.Length==1)return DevicesReport(db);
            return JobFor(db,Arg(1));
        case "cancel":{
            var j=JobFor(db,Arg(1));Check(j.role=="client","只能请求取消本机提交的任务");
            if(!Done(j.state)&&!j.cancel){j.cancel=true;Save(db,j);Out(db,j.device,new Packet{id=j.id,kind="cancel"});}
            return j;
        }
        case "collect":{
            var j=JobFor(db,Arg(1));Check(j.role=="client"&&db.Get("result:"+j.id)!=null,"尚无可领取结果");
            return new{j.id,j.state,j.message,j.files,folder=Materialize(db,j,true)};
        }
        case "worker":{
            string action=Arg(1);
            if(action=="status"){
                var id=db.Get("active");var early=id!=null&&JobFor(db,id).prearm;
                var worker=WorkerState(db);
                return new{worker,activity=Activity(true,worker),queued=Jobs(db).Count(j=>j.role=="worker"&&j.state=="QUEUED"&&IsLegacy(j)),active=id,prearm=early,standby=early&&Armed(id)};
            }
            if(action=="current"||action=="resume"||action=="interrupt"){
                var j=Active(db);Resolve(j.device);
                if(action!="current")Check(Arg(2)==j.id,"请核对当前任务编号");
                if(action=="interrupt"){Change(db,j,"INTERRUPTED");return j;}
                return Current(db,action=="resume");
            }
            Check(action=="finish"||action=="fail","未知 worker 操作");
            var job=JobFor(db,Arg(2));Resolve(job.device);
            return Finish(db,job.id,action=="fail",Opt("--reason","执行未完成"));
        }
        default:throw new ArgumentException("未知命令，请运行 help");
        }
    }
    static int Main(string[] argv){
        #if HOST
            if(argv.Length!=1||argv[0]!="run")return 2;
#else
            Console.OutputEncoding=Utf;
#endif
        try{
            args=argv;string op=args.Length==0?"help":args[0];
#if LAB07
            Check(!new[]{"autostart","start","stop","detach"}.Contains(op),"Disabled in lab");
#endif
            if(op=="help"||op=="--help"||op=="capabilities"){
                Output(new{version="0.5.2-preview",commands=new[]{"autostart enable | disable | status","logs [--tail N]","start | stop | run [seconds] | history ID","devices | doctor | list | status [id]","trust|revoke DEVICE",
                "submit DEVICE | reply ID  --text TEXT | --file PATH [--id 32hex] [--attach PATH]... [--expect NAME]",
                "wait ID [seconds] | collect ID | cancel ID","worker listen [--prearm] | worker current | worker status","worker interrupt|resume ID",
                "worker finish ID [--once] | worker fail ID --reason TEXT [--once]"},guide="Dev/AGENTS.md",maxBytes=Limit,port=Port});return 0;
            }
#if TEST
            Testing=true;
            if(op=="fixture"){
                var node=new Link(Home(),true);
                if(Arg(1)=="pair"){Output(new{id=node.Add(Arg(2),Arg(3)).Device});return 0;}
                Output(new{code=node.Init(Arg(1)=="listen",args.Length>2?Arg(2):"127.0.0.1")});return 0;
            }
#endif
#if HOST
            if(!File.Exists(Path.Combine(Home(),"self.txt")))return 0;
            if(op=="run")return Supervise();
#else
            if(op=="detach"){
                Check(!HostActive()&&!File.Exists(Flag),"请先 stop 和 autostart disable");
                Mutex listener;
                if(Mutex.TryOpenExisting(ListenLock,out listener)){listener.Dispose();throw new InvalidOperationException("请先停止执行监听");}
                if(File.Exists(Path.Combine(Home(),"identity.dpapi"))){
                    var node=new Link(Home(),Testing);
                    Check(node.ReadLive()==null,"请先停止通信");
                    using(var db=Begin()){
                        Check(db.Get("active")==null&&!Jobs(db).Any(j=>!Done(j.state))&&!db.Keys("out:").Any(),"存在未结清任务或待发消息");
                        foreach(var k in db.Keys("trust:").ToArray())db.Drop(k);
                        db.Commit();
                    }
                }
                Output(new{detached=true});return 0;
            }
            if(op=="autostart"){Auto(Arg(1));return 0;}
            if(op=="logs"){Tail();return 0;}
#endif
            Check(File.Exists(Path.Combine(Home(),"identity.dpapi")),"请将扩展放入已配对的 Link 0.4 目录");
            var l=new Link(Home(),Testing);Check(l.Me!=null,"请先在 Link 中配对");
            if(op=="start"||op=="stop"){Background(l,op);return 0;}
            if(op=="run"){
                int seconds=args.Length>1?int.Parse(Arg(1)):0;Check(seconds>=0&&seconds<=86400,"秒数应在 0 至 86400 之间");
                l.Log=m=>Note("NETWORK_ERROR");foreach(var p in l.Devices)p.Log=l.Log;
                using(var stop=new EventWaitHandle(false,EventResetMode.AutoReset,StopName))
                using(var timer=new Timer(o=>{try{if(stop.WaitOne(0))l.Stop=true;}catch(ObjectDisposedException){}},null,100,250))
                using(var end=new Timer(o=>l.Stop=true,null,seconds>0?seconds*1000:-1,-1)){
                    Note("START");
                    new Thread(l.Observe){IsBackground=true}.Start();
                    try{l.Run();Note("STOP");}finally{timer.Change(-1,-1);}
                }
                return 0;
            }
            if(op=="wait"){
                int seconds=args.Length>2?int.Parse(Arg(2)):60;var t=Stopwatch.StartNew();
                while(true){
                    Job j;using(var db=Begin()){j=JobFor(db,Arg(1));db.Commit();}
                    if(Done(j.state)||j.state=="INTERRUPTED"){Output(j);return j.state=="COMPLETED"?0:1;}
                    if(t.Elapsed.TotalSeconds>=seconds){Output(j);return 3;}Thread.Sleep(500);
                }
            }
            if(op=="worker"&&Arg(1)=="listen"){l.Listen();return 0;}
            object result;using(var db=Begin()){result=l.Command(db,op);db.Commit();}
            if(op=="worker"&&(args[1]=="finish"||args[1]=="fail")&&!Has("--once")&&!((Job)result).prearm)l.Listen();
            else Output(result);
            return 0;
        }catch(Exception ex){
#if HOST
            Note("HOST_ERROR_"+ex.GetType().Name);return 2;
#else
            Output(new{error=ex.GetBaseException().Message,code=ex.GetType().Name});return 2;
#endif
        }
    }
}
