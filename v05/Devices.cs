using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
partial class Link {
    public static string Base=AppDomain.CurrentDomain.BaseDirectory;
    public static bool Demo=false,Testing=false;
    public static string Home(){
        if(Testing)return Path.Combine(Base,"Profile");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkDesk-v03",
            Hash(Utf.GetBytes(Base.ToUpperInvariant())).Substring(0,16)+(Demo?"-demo":""));
    }
    public static string ArchiveRoot{get{return Path.Combine(Base,Demo?"体验收件箱":"收件箱");}}
    public static void EnsureFolder(string d){
        Directory.CreateDirectory(d);
        for(var p=new DirectoryInfo(d);p!=null;p=p.Parent)
            Check((p.Attributes&FileAttributes.ReparsePoint)==0,"归档路径不能含链接");
    }
    public string Device,Label,Inbox,Claim;
    public volatile string Network="未启动";
    public long Seen;
    public List<Link> Peers=new List<Link>();
    public Link[] Devices{get{lock(Peers)return Peers.ToArray();}}
    public Link Find(string id){var p=Devices.SingleOrDefault(x=>x.Device==id);Check(p!=null,"未找到已配对设备");return p;}
    void LoadPeers(){
        foreach(var f in Directory.GetFiles(Root,"*.pair")){
            var p=File.ReadAllLines(f,Utf);
            Add(p[0],p[1],false);
        }
    }
    public static string Compact(string s){
        return Regex.Replace(s.Trim(),@"\s+","");
    }
    public Link Add(string code,string label,bool save=true){
        Check(Me!=null,"请先生成本机配对码");
        var c=new Card(Compact(code),test);
        Check(c.Dynamic==Me.Dynamic&&c.Pin!=Me.Pin&&(test||(Me.Dynamic?!String.Equals(c.Host,Me.Host,StringComparison.OrdinalIgnoreCase):!c.IP.Equals(Me.IP))),"两端需相同地址模式且身份不同");
        if(String.IsNullOrWhiteSpace(label))label=c.Host??c.IP.ToString().Replace('.','-');
        label=label.Trim();
        Check(Regex.IsMatch(label,@"\A[\p{L}\p{N}_\- ]{1,22}\z"),"备注限 22 个字，可用中文、字母、数字、空格和短横线");
        lock(Peers){
            Check(!Peers.Any(x=>x.Peer.Pin==c.Pin),"设备已配对");

            var p=(Link)MemberwiseClone();
            p.Me=new Card(Me.Code,test);p.Me.IP=Me.IP;
            // Connection direction belongs to this edge only. Keep existing mixed-role pairs unchanged.
            if(c.Server==Me.Server)p.Me.Server=String.CompareOrdinal(Me.Pin,c.Pin)<0;
            p.Peer=c;p.Device=Hash(Utf.GetBytes(c.Pin)).Substring(0,16);
            p.Box=Path.Combine(Root,p.Device);
            p.Claim=p.Box+".pair";
            foreach(var b in new[]{"inbox","pending","sent","partial"})Directory.CreateDirectory(Path.Combine(p.Box,b));
            var labelFile=Path.Combine(p.Box,"label.txt");
            // Keep archive paths stable when a paired device changes its display label.
            var folderLabel=File.Exists(labelFile)?File.ReadAllText(labelFile,Utf):label;
            Check(Regex.IsMatch(folderLabel,@"\A[\p{L}\p{N}_\- ]{1,22}\z"),"设备目录索引错误");
            Check(!Peers.Any(x=>String.Equals(x.Label,label,StringComparison.OrdinalIgnoreCase)),"设备备注重复，请换一个容易区分的名字");
            if(!File.Exists(labelFile)){
                // A concurrent first launch can publish the same immutable index.
                try{WriteOnce(labelFile,Utf.GetBytes(label));}
                catch(IOException){
                    if(!File.Exists(labelFile)||File.ReadAllText(labelFile,Utf)!=label)throw;
                }
            }
            p.Label=label;p.Inbox=Path.Combine(ArchiveRoot,folderLabel+"-"+p.Device.Substring(0,8));
            EnsureFolder(p.Inbox);
            if(save)WriteOnce(p.Claim,Utf.GetBytes(c.Code+"\n"+p.Label));
            Peers.Add(p);return p;
        }
    }
    public void Remove(string id){
        lock(Peers){var p=Find(id);p.Stop=true;File.Delete(p.Claim);Peers.Remove(p);}
    }
    void Answer(TcpClient client){
        using(client){
            client.ReceiveTimeout=15000;client.SendTimeout=15000;client.NoDelay=true;
            var ip=((IPEndPoint)client.Client.RemoteEndPoint).Address;
            var pool=Devices.Where(p=>p.Me.Server&&(Me.Dynamic?SourceOk(ip):p.SourceOk(ip))&&p.Paired()).ToArray();
            if(pool.Length==0)return;
            using(var tls=new SslStream(client.GetStream(),false,(s,crt,chain,errors)=>pool.Any(p=>p.Verify(s,crt,chain,errors)))){
                tls.AuthenticateAsServer(Cert,true,SslProtocols.Tls12,false);
                Check(tls.IsEncrypted&&tls.IsMutuallyAuthenticated,"认证失败");
                var match=pool.Single(p=>p.Verify(null,tls.RemoteCertificate,null,0));
                if(!match.Paired()||match.Stop)return;
                match.Serve(tls);
                Interlocked.Exchange(ref match.Seen,DateTime.UtcNow.Ticks);
            }
        }
    }
    public class Live {
        public string network;
        public Dictionary<string,long> seen;
    }
    string LiveFile{get{return Path.Combine(Root,"live.json");}}
    public Live ReadLive(){
        try{
            Mutex m;
            if(!Mutex.TryOpenExisting(@"Local\LinkDesk-"+Hash(Cert.RawData),out m))return null;
            using(m){
                if(DateTime.UtcNow-File.GetLastWriteTimeUtc(LiveFile)>TimeSpan.FromSeconds(8))return null;
                using(var file=new FileStream(LiveFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using(var reader=new StreamReader(file))return Parse<Live>(reader.ReadToEnd());
            }
        }catch(IOException){return null;}
    }
    void Heartbeat(object ignored){
        var tmp=LiveFile+"."+Token();
        try{
            var live=new Live{network=Network,seen=Devices.ToDictionary(p=>p.Device,p=>Interlocked.Read(ref p.Seen))};
            File.WriteAllText(tmp,Json(live),Utf);
            if(File.Exists(LiveFile))File.Replace(tmp,LiveFile,null);
            else File.Move(tmp,LiveFile);
        }catch(Exception e){Log(e.Message);}
        finally{try{File.Delete(tmp);}catch(IOException){}}
    }
    // Each dialer owns its address cache, retry loop and transport state.
    void Dial(Link p){
        while(!Stop&&!p.Stop){
            try{
                if(!p.Paired())return;
                p.Cycle();
                Interlocked.Exchange(ref p.Seen,DateTime.UtcNow.Ticks);
            }catch(Exception e){Log(p.Label+" · "+e.GetBaseException().Message);}
            for(int i=0;i<18&&!Stop&&!p.Stop;i++)Thread.Sleep(100);
        }
    }
    public void Run(){
        var dialing=new Dictionary<Link,Thread>();
        Check(Me!=null,"请初始化");
        TcpListener listener=null;
        var limit=new SemaphoreSlim(10);
        DateTime next=DateTime.MinValue;
        using(var mutex=new Mutex(false,@"Local\LinkDesk-"+Hash(Cert.RawData))){
            bool own=false;
            try{
                try{own=mutex.WaitOne(0);}catch(AbandonedMutexException){own=true;}
                Check(own,"此身份已在其他窗口运行");
                using(var beat=new Timer(Heartbeat,null,0,2000))while(!Stop){
                    try{
                        var pool=Devices;
                        {
                            foreach(var old in dialing.Keys.Where(x=>!dialing[x].IsAlive).ToArray())dialing.Remove(old);
                            foreach(var peer in pool){
                                if(peer.Me.Server||peer.Stop||dialing.ContainsKey(peer)||!File.Exists(peer.Claim))continue;
                                Link target=peer;
                                var t=new Thread(()=>Dial(target)){IsBackground=true};
                                t.Start();dialing.Add(target,t);
                            }
                        }
                        if(!pool.Any(p=>p.Me.Server&&File.Exists(p.Claim))){
                            if(listener!=null){listener.Stop();listener=null;}
                            long cutoff=DateTime.UtcNow.AddSeconds(-12).Ticks;
                            Network=pool.Length==0?"等待配对":"在线 "+pool.Count(p=>Interlocked.Read(ref p.Seen)>cutoff)+" / "+pool.Length;
                            Thread.Sleep(300);continue;
                        }
                        if(listener==null||DateTime.UtcNow>=next){
                            RefreshLan(false);
                            if(listener==null||!((IPEndPoint)listener.LocalEndpoint).Address.Equals(Me.IP)){
                                if(listener!=null)listener.Stop();
                                listener=new TcpListener(Me.IP,Port);listener.Server.ExclusiveAddressUse=true;listener.Start(16);
                            }
                            next=DateTime.UtcNow.AddSeconds(4);
                            Network="正在接收 · "+Me.IP;
                        }
                        if(!listener.Pending()){Thread.Sleep(60);continue;}
                        TcpClient client=listener.AcceptTcpClient();
                        if(!limit.Wait(0)){client.Dispose();continue;}
                        ThreadPool.QueueUserWorkItem(delegate{
                            try{Answer(client);}catch(Exception ex){Log(ex.Message);}finally{limit.Release();}
                        });
                    }catch(Exception e){
                        if(listener!=null){listener.Stop();listener=null;}
                        Network="重试 · "+e.GetBaseException().Message;Log(Network);Thread.Sleep(1200);
                    }
                }
            }finally{if(listener!=null)listener.Stop();if(own){foreach(var t in dialing.Values)t.Join();mutex.ReleaseMutex();}}
        }
    }
    public IEnumerable<Row> All(string kind){
        return Devices.SelectMany(p=>p.Rows(kind)).OrderByDescending(r=>r.created);
    }
}
