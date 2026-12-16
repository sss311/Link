using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Text.RegularExpressions;
using System.Threading;
partial class Link {
    public volatile bool Stop;
    public Action<string> Log=delegate{};
    bool Paired(){return File.Exists(Claim)&&File.ReadAllLines(Claim)[0]==Peer.Code;}
    public class Frame{
        public string protocol,ack,worker,denied;
        public Packet packet;
        public bool? standby;
    }
    static byte[] ReadFull(Stream s,int n){
        byte[] b=new byte[n];int pos=0;
        while(pos<n){int r=s.Read(b,pos,n-pos);if(r<=0)throw new EndOfStreamException();pos+=r;}
        return b;
    }
    static Frame ReadFrame(Stream s){
        int n=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(ReadFull(s,4),0));Check(n>0&&n<=FrameLimit,"帧大小异常");
        var f=Decode<Frame>(Utf.GetString(ReadFull(s,n)));
        Check(f!=null&&f.protocol=="LD1","协议不匹配");return f;
    }
    static void WriteFrame(Stream s,Frame frame){
        var b=Utf.GetBytes(Encode(frame));Check(b.Length<=FrameLimit,"消息过大");
        var n=BitConverter.GetBytes(IPAddress.HostToNetworkOrder(b.Length));
        s.Write(n,0,n.Length);s.Write(b,0,b.Length);s.Flush();
    }
    static string ListenLock{get{return @"Local\LinkDevListen-"+Hash(Utf.GetBytes(Home()));}}
    static string WorkerState(Ledger db){
        if(db.Get("active")!=null)return Active(db).state;
        Mutex m;if(Mutex.TryOpenExisting(ListenLock,out m)){m.Dispose();return "LISTENING";}
        return "NOT_LISTENING";
    }
    static bool? Standby(Ledger db){
        var id=db.Get("active");
        if(id==null||!JobFor(db,id).prearm)return null;
        return Armed(id);
    }
    static void CacheSignal(Ledger db,string key,string value){
        if(db.Get(key)==value)return;
        if(value==null)db.Drop(key);else db.Put(key,value);
    }
    Frame Exchange(Frame incoming,bool send){
        Check(Paired()&&!Stop,"配对已解除");
        using(var db=Begin()){
            var prefix="out:"+Device+":";
            if(incoming!=null){
                var worker=new[]{"CLAIMED","RUNNING","LISTENING","NOT_LISTENING","INTERRUPTED"}.Contains(incoming.worker)?incoming.worker:null;
                CacheSignal(db,"peer:"+Device,worker);
                bool active=worker=="CLAIMED"||worker=="RUNNING"||worker=="INTERRUPTED";
                CacheSignal(db,"standby:"+Device,active&&incoming.standby.HasValue?(incoming.standby.Value?"1":"0"):null);
                if(incoming.ack!=null){
                    Id(incoming.ack);
                    var k=prefix+incoming.ack;var raw=db.Get(k);
                    if(raw!=null&&db.First(prefix)==k){
                        var sent=Decode<Packet>(raw);var j=sent.kind=="state"?null:JobFor(db,sent.id);
                        if(j!=null&&incoming.denied==incoming.ack){
                            j.state="REJECTED";Save(db,j);
                        }else if(sent.kind=="result"&&j.state=="DELIVERING"){
                            j.state=sent.state;Save(db,j);
                        }
                        db.Drop(k);
                    }
                }
                var p=incoming.packet;
                if(p!=null){
                    Id(p.key);Id(p.id);
                    string seen="seen:"+Device+":"+p.key;
                    if(db.Get(seen)==null){
                        db.Query("SAVEPOINT packet");
                        try{Receive(db,Device,p);db.Query("RELEASE packet");db.Put(seen,"ok");}
                        catch(Exception e){
                            if(!(e is InvalidDataException||e is FormatException||e is ArgumentException))throw;
                            db.Query("ROLLBACK TO packet");db.Query("RELEASE packet");db.Put(seen,"denied");Log(e.Message);
                        }
                    }
                    db.Put("ack:"+Device,p.key);
                }
            }
            Frame f=null;
            if(send){
                f=new Frame{protocol="LD1",ack=db.Get("ack:"+Device),worker=Trusted(db,Device)?WorkerState(db):null};
                if(f.worker!=null)f.standby=Standby(db);
                if(f.ack!=null&&db.Get("seen:"+Device+":"+f.ack)=="denied")f.denied=f.ack;
                string k=db.First(prefix);if(k!=null)f.packet=Decode<Packet>(db.Get(k));
            }
            db.Commit();return f;
        }
    }
    void Serve(SslStream tls){
        lock(this){
            WriteFrame(tls,Exchange(ReadFrame(tls),true));
            try{tls.ReadTimeout=1200;tls.ReadByte();}catch(IOException){}
        }
    }
    void Cycle(){
        RefreshLan(true);
        try{
            using(var c=new TcpClient(new IPEndPoint(Me.IP,0))){
                c.NoDelay=true;var ar=c.BeginConnect(Peer.IP,Port,null,null);
                using(var w=ar.AsyncWaitHandle){Check(w.WaitOne(4500),"连接超时");c.EndConnect(ar);}
                using(var tls=Authenticate(c)){
                    WriteFrame(tls,Exchange(null,true));
                    Exchange(ReadFrame(tls),false);
                }
            }
            FailedAddress=false;
        }catch{FailedAddress=true;throw;}
    }
}

