using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Collections.Generic;

partial class Link {
    // Local consumer records never travel over the network or change GUI read flags.
    class Subscription { public string source,pattern,start; }
    class Ticket { public string token,phase; public long until; public int attempts; }
    static long Seconds(){return DateTimeOffset.UtcNow.ToUnixTimeSeconds();}
    static int Number(Dictionary<string,string> o,string name,int fallback,int min,int max){
        if(!o.ContainsKey(name))return fallback;
        int n;Check(int.TryParse(o[name],out n)&&n>=min&&n<=max,name+" 范围 "+min+".."+max);return n;
    }
    static Dictionary<string,string> Options(string[] a,string allowed){
        var o=new Dictionary<string,string>();
        for(int i=1;i<a.Length;i+=2){
            Check(i+1<a.Length&&allowed.Split(' ').Contains(a[i])&&!o.ContainsKey(a[i]),"参数错误 "+a[i]);
            o.Add(a[i],a[i+1]);
        }
        return o;
    }
    object Consume(string[] a){
        string op=a[0];
        var o=Options(a,"--consumer "+(op=="subscribe"?"--from --pattern --start":
            op=="claim"?"--timeout --ttl":op=="wait"?"--timeout":op=="renew"?"--lease --ttl":op=="retry"?"--lease --delay":"--lease"));
        string name;Check(o.TryGetValue("--consumer",out name)&&Regex.IsMatch(name,@"\A[A-Za-z0-9_-]{1,48}\z"),"指定消费者名，限 1 至 48 个英文、数字、横线或下划线");
        var key="consumer:"+name;
        var ttl=Number(o,"--ttl",300,1,86400);
        var timeout=Number(o,"--timeout",op=="wait"?60:0,0,86400);
        var timer=Stopwatch.StartNew();
        do{
            using(var db=new Ledger(Root)){
                string raw=db.Get(key);
                if(op=="subscribe"){
                    Check(o.ContainsKey("--from")&&o.ContainsKey("--start"),"请指定 --from 设备ID --start now|all");
                    var source=Find(o["--from"]);
                    Check(source.Paired(),"设备已解除配对");
                    var sub=new Subscription{source=source.Device,start=o["--start"],pattern=o.ContainsKey("--pattern")?o["--pattern"]:"*"};
                    Check(sub.start=="now"||sub.start=="all","--start now|all");
                    Check(sub.pattern.Length>0&&sub.pattern.Length<=96&&sub.pattern.IndexOfAny(new[]{'/','\\',':'})<0,"仅允许文件名模式");
                    Check(raw==null||raw==Json(sub),"同名消费者配置不同，换用新的名称");
                    if(raw==null){
                        if(sub.start=="now")foreach(var d in source.Dirs("inbox"))
                            db.Put(key+":"+source.Device+":"+Path.GetFileName(d),Json(new Ticket{phase="skip"}));
                        db.Put(key,Json(sub));
                    }
                    db.Commit();return new{consumer=name,subscription=sub,created=raw==null};
                }
                Check(raw!=null,"请先 subscribe");
                var spec=Parse<Subscription>(raw);
                var p=Find(spec.source);Check(p.Paired(),"来源已解除配对");
                var prefix=key+":"+spec.source+":";
                if(op!="claim"&&op!="wait"){
                    string token;Check(o.TryGetValue("--lease",out token)&&Regex.IsMatch(token,@"\A[a-f0-9]{32}\z"),"需要 --lease");
                    var index="lease:"+name+":"+token;
                    var id=db.Get(index);Check(id!=null,"无效或已失效的领取凭证");
                    var ticket=Parse<Ticket>(db.Get(prefix+id));
                    Check(ticket.token==token,"领取已失效");
                    if(op=="ack"&&ticket.phase=="acked")return new{status="acked",id};
                    Check(ticket.phase=="leased"&&ticket.until>Seconds(),"领取已过期，请重新领取");
                    if(op=="renew")ticket.until=Seconds()+ttl;
                    else if(op=="ack"){ticket.phase="acked";ticket.until=0;}
                    else{
                        ticket.phase="retry";ticket.until=Seconds()+Number(o,"--delay",30,0,86400);
                        ticket.token=null;db.Drop(index);
                    }
                    db.Put(prefix+id,Json(ticket));db.Commit();
                    return new{status=ticket.phase,id,until=ticket.until};
                }
                var glob=new Regex(@"\A"+Regex.Escape(spec.pattern).Replace(@"\*",".*").Replace(@"\?",".")+@"\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
                foreach(var dir in p.Dirs("inbox").Reverse()){
                    var id=Path.GetFileName(dir);
                    var prior=db.Get(prefix+id);
                    var t=prior==null?new Ticket():Parse<Ticket>(prior);
                    if(t.phase=="acked"||t.phase=="skip"||t.until>Seconds())continue;
                    var item=Meta(dir);
                    if(Held(item)||item.saved==null||!glob.IsMatch(item.name))continue;
                    Valid(item);Check(Guid.Parse(item.id).ToString("D")==id,"文件索引不一致");
                    var path=p.Payload(dir,item);
                    EnsureFolder(p.Inbox);
                    if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)continue;
                    if(op=="wait")return new{status="available",device=p.Device,id,item.name};
                    // Reserve first, then hash outside the write transaction so other consumers can progress.
                    if(t.token!=null)db.Drop("lease:"+name+":"+t.token);
                    t.token=Token();t.phase="leased";t.attempts++;t.until=Seconds()+ttl;
                    db.Put("lease:"+name+":"+t.token,id);db.Put(prefix+id,Json(t));db.Commit();
                    Check(new FileInfo(path).Length==item.size&&HashFile(path)==item.sha256,"文件已改变，拒绝交付 "+id);
                    Check(p.Paired()&&t.until>Seconds(),"配对失效或领取超时");
                    return new{status="leased",consumer=name,device=p.Device,id,item.name,path,item.size,item.sha256,
                        lease=t.token,until=t.until,attempt=t.attempts};
                }
                db.Commit();
            }
            if(timer.Elapsed.TotalSeconds>=timeout)break;
            Thread.Sleep(400);
        }while(true);
        Environment.ExitCode=3;return new{timeout=true};
    }
}
