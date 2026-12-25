using System;
using System.IO;
using System.Threading;
using System.Text;
using System.Linq;
partial class Link{
    static bool Online(Link p,Live live,bool remote){
        long t=Interlocked.Read(ref p.Seen);
        if(remote&&(live==null||!live.seen.TryGetValue(p.Device,out t)))return false;
        return DateTime.UtcNow.Ticks-t<TimeSpan.TicksPerSecond*12;
    }
    public object Snapshot(bool remote=false,Row[] rows=null){
        var live=remote?ReadLive():null;
        return new{demo=Demo,machine=Environment.MachineName,code=Me==null?"":Me.Code,version="0.5.1-preview",network=remote?(live==null?"未运行或心跳过期":live.network):Network,
            ips=Addresses(),server=Me!=null&&Me.Server,
            peers=Devices.Select(p=>new{id=p.Device,label=p.Label,connection=p.Me.Server?"listen":"dial",folder=p.Inbox,online=Online(p,live,remote),addr=p.Peer.Host??p.Peer.IP.ToString()}).ToArray(),
            inbox=rows??All("inbox").ToArray(),outbox=All("pending").Concat(All("sent")).ToArray()};
    }
    public static void Main(string[] args){
        Console.OutputEncoding=new UTF8Encoding(false);
        try{
            var a=args.Where(s=>s!="--json").ToArray();
            if(a.Length==0||a[0]=="help"){Console.WriteLine("init listen|dial IP [dynamic] / pair CODE [LABEL] [LOCAL-IP] / devices / send DEVICE-ID FILE [--id UUID] / subscribe --consumer NAME --from DEVICE-ID --start all|now [--pattern GLOB] / wait|claim --consumer NAME [--timeout N] [claim --ttl N] / ack|renew|retry --consumer NAME --lease TOKEN [renew --ttl N | retry --delay N] / receipt DEVICE-ID FILE-ID [seconds] / inbox [--unread] [--offset N] [--limit N] / wait [seconds] / read|unread DEVICE-ID ID / unpair DEVICE-ID / status / doctor / run [seconds]");return;}
            #if TEST
            Testing=true;
#endif
            var l=new Link(Home(),Testing);object result;
            switch(a[0]){
            case "status":case "info":case "doctor":case "devices":result=l.Snapshot(true);break;
            case "init":Check(a[1]=="listen"||a[1]=="dial","listen or dial");
                result=new{code=a.Length>3&&a[3]=="dynamic"?l.InitAuto(a[1]=="listen",a[2]):l.Init(a[1]=="listen",a[2])};break;
            case "pair":
                var card=new Card(Compact(a[1]),Testing);
                if(l.Me==null){
                    var ips=Addresses();
                    Check(a.Length>3||ips.Length==1,"多网卡请指定本机 IP，pair CODE LABEL LOCAL-IP");
                    var ip=a.Length>3?a[3]:ips[0];
                    if(card.Dynamic)l.InitAuto(!card.Server,ip);else l.Init(!card.Server,ip);
                }
                var added=l.Add(a[1],a.Length>2?a[2]:"");
                result=new{device=added.Device,connection=added.Me.Server?"listen":"dial",code=l.Me.Code,restart=l.ReadLive()!=null};break;
            case "unpair":l.Remove(a[1]);result=new{ok=true};break;
            case "run":
                l.Log=s=>Console.Error.WriteLine(DateTime.Now.ToString("HH:mm:ss")+" "+s);
                if(a.Length>1){
                    int seconds=int.Parse(a[1]);Check(seconds>=1&&seconds<=86400,"运行时间应为 1 至 86400 秒");
                    using(var timer=new Timer(_=>{l.Stop=true;foreach(var peer in l.Devices)peer.Stop=true;},null,seconds*1000,Timeout.Infinite))l.Run();
                }else l.Run();
                return;
            case "receipt":
                var dst=l.Find(a[1]);var file=a[2];
                var limit=DateTime.UtcNow.AddSeconds(a.Length>3?int.Parse(a[3]):0);
                do{
                    if(Directory.Exists(dst.Folder("sent",file))){result=new{status="sent",device=dst.Device,id=file};break;}
                    if(!Directory.Exists(dst.Folder("pending",file))&&!Directory.Exists(dst.Folder("sent",file)))throw new FileNotFoundException("未找到投递编号");
                    if(DateTime.UtcNow>=limit){Environment.ExitCode=3;result=new{status="pending",device=dst.Device,id=file};break;}
                    Thread.Sleep(300);
                }while(true);
                break;
            case "subscribe":case "claim":case "ack":case "renew":case "retry":
                result=l.Consume(a);break;
            case "send":
                Check(a.Length==2||a.Length==3||(a.Length==5&&a[3]=="--id"),"send DEVICE FILE [--id UUID]");
                Check(a.Length>2||l.Devices.Length==1,"请指定唯一的收件设备 ID");
                var p=a.Length==2?l.Devices.Single():l.Find(a[1]);
                var queued=p.Queue(a.Length==2?a[1]:a[2],a.Length==5?a[4]:null);
                result=new{device=p.Device,status=Directory.Exists(p.Folder("sent",queued.id))?"sent":"queued",file=queued};break;
            case "inbox":{
                var options=Options(a.Where(x=>x!="--unread").ToArray(),"--offset --limit");
                int offset=Number(options,"--offset",0,0,int.MaxValue);
                int count=Number(options,"--limit",int.MaxValue,1,10000);
                result=l.All("inbox").Where(r=>!a.Contains("--unread")||r.status=="unread").Skip(offset).Take(count).ToArray();break;
            }
            case "read":case "unread":l.Find(a[1]).Mark(a[2],a[0]=="read");result=new{ok=true};break;
            case "wait":
                if(a.Contains("--consumer")){result=l.Consume(a);break;}
                var until=DateTime.UtcNow.AddSeconds(a.Length>1?int.Parse(a[1]):60);
                do{var row=l.All("inbox").LastOrDefault(r=>r.status=="unread");if(row!=null){Console.WriteLine(Json(row));return;}Thread.Sleep(400);}while(DateTime.UtcNow<until);
                Environment.ExitCode=3;result=new{timeout=true};break;
            default:throw new ArgumentException("请查看 help");
            }
            Console.WriteLine(Json(result));
        }catch(Exception e){Console.WriteLine(Json(new{code=e is IndexOutOfRangeException||e is ArgumentException||e is FormatException?"ARGUMENT":e is UnauthorizedAccessException?"ACCESS":e is InvalidDataException?"VALIDATION":e is IOException?"IO":"ERROR",error=e is IndexOutOfRangeException?"参数不完整，请使用 help":e.Message}));Environment.ExitCode=2;}
    }
}
