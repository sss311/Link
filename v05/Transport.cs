using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web;
using System.Text.RegularExpressions;

partial class Link {
    const string Api="/api/link/v3/";
    static byte[] ReadExact(Stream s,int n){
        var b=new byte[n];int k=0;while(k<n){int len=s.Read(b,k,n-k);if(len==0)throw new EndOfStreamException();k+=len;}return b;
    }
    static byte[] ReadHttp(Stream s,bool response,out string request){
        var b=new byte[12288];int n=0;
        while(true){
            int v=s.ReadByte();Check(v>=0&&n<b.Length,"HTTP header");b[n++]=(byte)v;
            if(n>=4&&b[n-4]==13&&b[n-3]==10&&b[n-2]==13&&v==10)break;
        }
        var lines=Encoding.ASCII.GetString(b,0,n).Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries);
        request=lines[0];
        if(response)Check(request.StartsWith("HTTP/1.1 200 ")||request.StartsWith("HTTP/1.0 200 "),"对端返回 "+request);
        else Check(request.EndsWith(" HTTP/1.1"),"HTTP version");
        int size=-1;
        foreach(string h in lines.Skip(1)){
            var p=h.Split(new[]{':'},2);Check(p.Length==2,"header");
            var key=p[0].Trim().ToLowerInvariant();
            Check(key!="transfer-encoding","仅支持 Content-Length");
            if(key=="content-length")Check(size<0&&int.TryParse(p[1].Trim(),out size)&&size>=0&&size<=Block,"长度无效");
        }
        if(size<0){Check(!response&&request.StartsWith("GET "),"缺少长度");size=0;}
        return ReadExact(s,size);
    }
    static void WriteHttp(Stream s,string line,byte[] data,bool binary){
        var h=Encoding.ASCII.GetBytes(line+"\r\nConnection: close\r\nContent-Type: "+(binary?"application/octet-stream":"application/json")+"\r\nContent-Length: "+data.Length+"\r\n\r\n");
        if(data.Length<16384){var packet=h.Concat(data).ToArray();s.Write(packet,0,packet.Length);}else{s.Write(h,0,h.Length);s.Write(data,0,data.Length);}s.Flush();
    }
    byte[] Call(string path,object obj,bool publishing=false){
        using(var c=new TcpClient(new IPEndPoint(Me.IP,0))){
            c.NoDelay=true;var ar=c.BeginConnect(Peer.IP,Port,null,null);
            using(var w=ar.AsyncWaitHandle){Check(w.WaitOne(4500),"连接超时");c.EndConnect(ar);}
            using(var tls=Authenticate(c)){
                var data=obj==null?new byte[0]:obj as byte[]??Utf.GetBytes(Json(obj));
                WriteHttp(tls,(obj==null?"GET ":"POST ")+Api+path+" HTTP/1.1\r\nHost: "+Peer.IP+":"+Port,data,obj is byte[]);
                // The last upload reply includes two full-file reads and durable publication.
                if(publishing)tls.ReadTimeout=120000;
                string line;return ReadHttp(tls,true,out line);
            }
        }
    }
    public class Offer {public Item file=null;public string session=null;}
    public class Receipt {public string session=null,sha256=null;public int offset=-1;}
    Item incoming,outgoing;
    string session,downloadId,sendPath;
    DateTime due;
    int received;
    static byte[] Slice(string file,Item i,int offset){
        Check(offset>=0&&offset<i.size&&offset%Block==0,"读取位置无效");
        using(var f=File.OpenRead(file)){
            Check(f.Length==i.size,"发送缓存长度异常");
            f.Position=offset;return ReadExact(f,Math.Min(Block,i.size-offset));
        }
    }
    object Confirm(){
        bool done=received==incoming.size;
        if(done)Check(Directory.Exists(Folder("inbox",incoming.id)),"收件尚未完成，无法签收");
        var receipt=new Receipt{session=session,offset=received,sha256=done?incoming.sha256:null};
        if(done)incoming=null;
        return receipt;
    }
    object Handle(string line,byte[] data){
        var parts=line.Split(' ');Check(parts.Length==3&&parts[1].StartsWith(Api),"未知请求");
        var path=parts[1].Substring(Api.Length).Split('?');
        var q=HttpUtility.ParseQueryString(path.Length==2?path[1]:"");
        switch(parts[0]+" "+path[0]){
        case "POST prepare-upload":
            Check(data.Length<=8192,"元数据过长");
            var i=Parse<Item>(Utf.GetString(data));
            received=Resume(i);incoming=i;session=Token();due=DateTime.UtcNow.AddMinutes(2);
            return Confirm();
        case "POST upload":
            Check(incoming!=null&&q["session"]==session&&q["id"]==incoming.id&&DateTime.UtcNow<due,"上传未授权");
            Check(q["offset"]==received.ToString(),"分块顺序不符");
            received=Append(incoming,received,data);due=DateTime.UtcNow.AddMinutes(2);
            return Confirm();
        case "GET prepare-download":
            sendPath=Dirs("pending").LastOrDefault();downloadId=Token();
            outgoing=sendPath==null?null:Meta(sendPath);
            return new Offer{file=outgoing,session=downloadId};
        case "GET download":
            Check(outgoing!=null&&q["session"]==downloadId&&q["id"]==outgoing.id,"取件编号无效");
            return Slice(Payload(sendPath,outgoing),outgoing,int.Parse(q["offset"]));
        case "POST link-ack":
            Check(outgoing!=null&&q["session"]==downloadId&&q["id"]==outgoing.id&&q["sha256"]==outgoing.sha256,"签收信息不符");
            Delivered(sendPath,outgoing);outgoing=null;return new{ok=true};
        default:throw new IOException("未支持的请求");
        }
    }
    public Action<string,int> Progress=delegate{};
    public void Push(string dir){
        var i=Meta(dir);
        var r=Parse<Receipt>(Utf.GetString(Call("prepare-upload",i,true)));
        Check(r.offset>=0&&r.offset<=i.size,"对端返回错误位置");
        Log("push start="+r.offset+" total="+i.size);
        while(r.offset<i.size){
            Check(!Stop&&Paired(),"已停止");
            string path="upload?session="+Uri.EscapeDataString(r.session)+"&id="+i.id+"&offset="+r.offset;
            var bytes=Slice(Payload(dir,i),i,r.offset);
            int expected=r.offset+bytes.Length;
            r=Parse<Receipt>(Utf.GetString(Call(path,bytes,expected==i.size)));
            Check(r.offset==expected,"对端未确认分块");
            Progress("push",r.offset);
        }
        Check(r.sha256==i.sha256,"未收到摘要回执");
        Delivered(dir,i);
    }
    public void Pull(){
        var offer=Parse<Offer>(Utf.GetString(Call("prepare-download",null)));
        var i=offer.file;if(i==null)return;
        int n=Resume(i);
        Log("pull start="+n+" total="+i.size);
        var query="?session="+Uri.EscapeDataString(offer.session)+"&id="+i.id;
        while(n<i.size){
            Check(!Stop&&Paired(),"已停止");
            n=Append(i,n,Call("download"+query+"&offset="+n,null));
            Progress("pull",n);
        }
        Check(n==i.size&&Directory.Exists(Folder("inbox",i.id)),"收件尚未完成，无法签收");
        Call("link-ack"+query+"&sha256="+i.sha256,new{});
    }
    void Serve(System.Net.Security.SslStream tls){
        lock(this){
                try{
                    string line;var data=ReadHttp(tls,false,out line);
                    if(data.Length>8192)Log("block bytes="+data.Length);Check(Paired(),"配对已撤销");var result=Handle(line,data);
                    WriteHttp(tls,"HTTP/1.1 200 OK",result as byte[]??Utf.GetBytes(Json(result)),result is byte[]);
                    // Give the reader time to consume TLS records before closing the socket.
                    // Link clients close immediately after reading Content-Length bytes.
                    try{tls.ReadTimeout=2000;tls.ReadByte();}catch(IOException){}
                }catch{try{WriteHttp(tls,"HTTP/1.1 400 Bad Request",new byte[0],false);}catch{}throw;}
            }
        }

    bool Paired(){return File.Exists(Claim)&&File.ReadAllLines(Claim)[0]==Peer.Code;}
    public volatile bool Stop=false;
    public Action<string> Log=delegate{};
    public void Cycle(){
        RefreshLan(true);
        Exception issue=null;
        try{Pull();}catch(Exception e){issue=e;}
        foreach(var d in Dirs("pending").Reverse().Take(3)){
            if(Stop||!Paired())break;
            try{Push(d);}catch(Exception e){issue=e;break;}
        }
        if(issue!=null){FailedAddress=true;throw issue;}
        FailedAddress=false;
    }
}
