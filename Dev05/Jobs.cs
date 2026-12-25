using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.Threading;
partial class Link {
    const int Limit=8*1024*1024, FrameLimit=13*1024*1024;
    static JavaScriptSerializer Codec(){return new JavaScriptSerializer{MaxJsonLength=FrameLimit,RecursionLimit=9};}
    static string Encode(object obj){return Codec().Serialize(obj);}
    static T Decode<T>(string text){return Codec().Deserialize<T>(text);}
    static long Now{get{return DateTimeOffset.UtcNow.ToUnixTimeSeconds();}}
    static string DevHome{get{return Path.Combine(Home(),"Dev");}}
    static Ledger Begin(){return new Ledger(DevHome);}
    public class Job {
#if LAB07
        public string session;
#endif
        public string id,device,role,state,parent,expected,hash,message;
        public long created,updated;
        public bool cancel,prearm;
        public string[] files;
    }
    public class Attachment {public string name,sha256,data;}
    public class Packet {
#if LAB07
        public string session;
#endif
        public string key,kind,id,text,state,parent,expected;
        public Attachment[] files;
    }
    static void Id(string id){Check(id!=null&&Regex.IsMatch(id,@"\A[0-9a-f]{32}\z"),"无效编号");}
    static bool Done(string state){return new[]{"COMPLETED","FAILED","CANCELLED","REJECTED","REVOKED"}.Contains(state);}
    static Job JobFor(Ledger db,string id){
        Id(id);string s=db.Get("job:"+id);Check(s!=null,"任务不存在");return Decode<Job>(s);
    }
    static IEnumerable<Job> Jobs(Ledger db){return db.Query("SELECT v FROM kv WHERE k GLOB 'job:*' ORDER BY rowid").Select(x=>Decode<Job>(x));}
    static void Save(Ledger db,Job j){
        j.updated=Now;db.Put("job:"+j.id,Encode(j));
        db.Put("event:"+j.id+":"+Token(),Encode(new{j.state,j.updated,j.cancel}));
    }
    static void SafeFile(string name){
        Check(name!=null&&Regex.IsMatch(name,@"(?i)\A[\p{L}\p{N}_-][\p{L}\p{N}_. ()-]{0,74}\.(xlsx|docx|csv|txt|pdf|json|md|png|jpg|jpeg)\z"),"仅允许普通文档及图片");
        Valid(new Item{name=name,id=Guid.NewGuid().ToString(),size=1});
    }
    static void LocalPath(string path){
        var full=Path.GetFullPath(path);
        Check(!full.StartsWith(@"\\")&&new DriveInfo(Path.GetPathRoot(full)).DriveType==DriveType.Fixed,"仅支持本地磁盘");
        for(var p=full;p!=null;p=Path.GetDirectoryName(p)){
            if(File.Exists(p)||Directory.Exists(p))Check((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"不允许文件链接");
        }
    }
    static string ReadText(string file){
        LocalPath(file);Check(new FileInfo(file).Length<=65536,"文本过长");return File.ReadAllText(file,Utf).Trim();
    }
    static Attachment[] Pack(IEnumerable<string> paths){
        var list=new List<Attachment>();int total=0;
        foreach(var path in paths){
            LocalPath(path);var f=new FileInfo(path);SafeFile(f.Name);
            Check(f.Length>0&&f.Length<=Limit-total&&list.Count<12,"附件限制 12 个，合计 8 MiB，不能为空");
            var bytes=File.ReadAllBytes(path);total+=bytes.Length;
            list.Add(new Attachment{name=f.Name,data=Convert.ToBase64String(bytes),sha256=Hash(bytes)});
        }
        return list.ToArray();
    }
    static void VerifyContent(Packet p){
        Check(!String.IsNullOrWhiteSpace(p.text)&&Utf.GetByteCount(p.text)<=65536&&!p.text.Contains("\0"),"缺少正文或正文超限");
        Check(p.files!=null&&p.files.Length<=12,"附件数量异常");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int total=0;
        foreach(var a in p.files){
            Check(a!=null&&a.data!=null,"缺少附件");SafeFile(a.name);var b=Convert.FromBase64String(a.data);total+=b.Length;
            Check(b.Length>0&&total<=Limit&&names.Add(a.name)&&Hash(b)==a.sha256,"附件重复、过大或校验失败");
        }
        if(p.expected!=null)SafeFile(p.expected);
        if(p.parent!=null)Id(p.parent);
    }
    static void Out(Ledger db,string device,Packet p){
        p.key=Token();var data=Encode(p);Check(Utf.GetByteCount(data)<FrameLimit-1024,"任务包超限");
        db.Put("out:"+device+":"+p.key,data);
    }
    static Job Submit(Ledger db,string device,Packet p){
        VerifyContent(p);Id(p.id);
        string digest=Hash(Utf.GetBytes(device+Encode(p)));
        if(db.Get("job:"+p.id)!=null){
            var old=JobFor(db,p.id);Check(old.role=="client"&&old.hash==digest,"任务编号已用于不同内容");return old;
        }
        var j=new Job{id=p.id,device=device,role="client",state="PENDING",created=Now,hash=digest,parent=p.parent,expected=p.expected,files=p.files.Select(x=>x.name).ToArray()};
#if LAB07
        j.session=p.session;
#endif
        Save(db,j);Out(db,device,p);return j;
    }
    static string Grant(string device){
        var path=Path.Combine(Home(),device+".pair");
        Check(File.Exists(path),"配对已撤销");
        return HashFile(path)+"-"+File.GetLastWriteTimeUtc(path).Ticks;
    }
    static bool Trusted(Ledger db,string device){
        var trust=db.Get("trust:"+device);
        return trust!=null&&File.Exists(Path.Combine(Home(),device+".pair"))&&trust==Grant(device);
    }
    static void Change(Ledger db,Job j,string state){
        j.state=state;Save(db,j);Out(db,j.device,new Packet{kind="state",id=j.id,state=state});
    }
    static void Receive(Ledger db,string device,Packet p){
        Id(p.key);Id(p.id);
#if LAB07
        if(p.kind=="codex07"){
            AcceptCodex(db,device,p);
            return;
        }
#endif
        if(p.kind=="submit"){
            if(!Trusted(db,device)){
                Out(db,device,new Packet{kind="state",id=p.id,state="REJECTED"});return;
            }
            VerifyContent(p);
            if(db.Get("job:"+p.id)!=null){Check(JobFor(db,p.id).device==device,"编号冲突");return;}
            var job=new Job{id=p.id,device=device,role="worker",created=Now,parent=p.parent,expected=p.expected,files=p.files.Select(a=>a.name).ToArray()};
            db.Put("input:"+job.id,Encode(p));Change(db,job,"QUEUED");return;
        }
        var j=JobFor(db,p.id);Check(j.device==device,"设备不匹配");
        if(Done(j.state))return;
        if(p.kind=="cancel"&&j.role=="worker"){
            if(j.state=="QUEUED")Change(db,j,"CANCELLED");
            else if(j.state!="DELIVERING"){j.cancel=true;Save(db,j);}
            return;
        }
        Check(j.role=="client","任务方向不符");
        if(p.kind=="state"){
            Check(new[]{"QUEUED","CLAIMED","RUNNING","REJECTED","CANCELLED","INTERRUPTED","REVOKED"}.Contains(p.state),"状态无效");
            j.state=p.state;
        }else{
            Check(p.kind=="result"&&(p.state=="COMPLETED"||p.state=="FAILED"),"结果无效");
            VerifyContent(p);j.files=p.files.Select(a=>a.name).ToArray();
            Check(p.state=="FAILED"||j.expected==null||j.files.Contains(j.expected,StringComparer.OrdinalIgnoreCase),"缺少指定成果");
            db.Put("result:"+j.id,Encode(p));j.message=p.text;j.state=p.state;
        }
        Save(db,j);
    }
    static string Work(string id){Id(id);return Path.Combine(DevHome,"tasks",id);}
    static void Restore(string path,byte[] data,bool strict){
        LocalPath(path);
        if(!File.Exists(path))WriteOnce(path,data);
        else if(strict)Check(HashFile(path)==Hash(data),"已有文件与原件不符，未覆盖 "+path);
    }
    static string Materialize(Ledger db,Job j,bool result){
        var p=Decode<Packet>(db.Get((result?"result:":"input:")+j.id));
        var dir=Work(j.id);LocalPath(dir);EnsureFolder(dir);
        string folder=Path.Combine(dir,result?"received":"input");EnsureFolder(folder);
        foreach(var a in p.files)Restore(Path.Combine(folder,a.name),Convert.FromBase64String(a.data),true);
        Restore(Path.Combine(dir,result?"result.md":"TASK.md"),Utf.GetBytes(p.text),true);
        if(!result){EnsureFolder(Path.Combine(dir,"output"));Restore(Path.Combine(dir,"result.md"),new byte[0],false);}
        return folder;
    }
    static Job Active(Ledger db){
        string id=db.Get("active");Check(id!=null,"没有领取的任务");return JobFor(db,id);
    }
    static object Current(Ledger db,bool resume){
        var j=Active(db);Check(Trusted(db,j.device),"已撤销");
        Check(j.state!="INTERRUPTED"||resume,"操作曾中断，核对现场后再使用 worker resume 编号");
        Check(!j.prearm||Armed(j.id),"请先在会话原生后台启动 worker listen --prearm，挂起后再读取任务。");
        var input=Materialize(db,j,false);
        if(j.state!="RUNNING")Change(db,j,"RUNNING");
        return new{j.id,j.device,j.parent,j.expected,j.cancel,j.prearm,task=Decode<Packet>(db.Get("input:"+j.id)).text,input,
            output=Path.Combine(Work(j.id),"output"),summary=Path.Combine(Work(j.id),"result.md"),
            next="worker finish "+j.id};
    }
    static Job Finish(Ledger db,string id,bool fail,string reason){
        var j=JobFor(db,id);
        Check(j.role=="worker","非执行任务");
        if(j.state=="DELIVERING"||Done(j.state))return j;
        Check(db.Get("active")==id&&Trusted(db,j.device),"任务已变更或权限失效");
        Check(fail||(!j.cancel&&j.state=="RUNNING"),"未开始、已中断或收到取消请求");
        if(j.cancel&&fail){Change(db,j,"CANCELLED");db.Drop("active");return j;}
        var folder=Path.Combine(Work(id),"output");LocalPath(folder);
        var p=new Packet{kind="result",id=id,state=fail?"FAILED":"COMPLETED",text=fail?reason:ReadText(Path.Combine(Work(id),"result.md")),
            files=fail?new Attachment[0]:Pack(Directory.GetFiles(folder))};
        VerifyContent(p);
        Check(fail||j.expected==null||p.files.Any(a=>String.Equals(j.expected,a.name,StringComparison.OrdinalIgnoreCase)),"缺少指定成果 "+j.expected);
        Out(db,j.device,p);j.state="DELIVERING";Save(db,j);db.Drop("active");return j;
    }
}
