using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

partial class Link {
    string NicPath {get{return Path.Combine(Root,"lan.txt");}}
    static NetworkInterface Adapter(string ip){
        var hits=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up &&
            n.GetIPProperties().UnicastAddresses.Any(a=>Private(a.Address)&&a.Address.ToString()==ip)).ToArray();
        Check(hits.Length==1,"请明确选择唯一的局域网地址");return hits[0];
    }
    NetworkInterface CurrentNic(){
        string id=File.ReadAllText(NicPath,Utf);
        var n=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x=>x.Id==id && x.OperationalStatus==OperationalStatus.Up);
        Check(n!=null,"已选网卡未连接，等待恢复");return n;
    }
    public string InterfaceAlias(){return CurrentNic().Name;}
    public string InitAuto(bool server,string addr){
        if(Me!=null){Check(Me.Dynamic && Me.Server==server,"已配置为其他模式");return Me.Code;}
        string s=(server?"LK3S.":"LK3C.")+Environment.MachineName+"."+addr.Replace('.','-')+"."+Short(Finger(Cert));
        var c=new Card(s+"."+Hash(Utf.GetBytes(s)).Substring(0,8),test);
        var id=test?"TEST":Adapter(addr).Id;
        File.WriteAllText(NicPath,id,Utf);
        WriteOnce(Path.Combine(Root,"self.txt"),Utf.GetBytes(c.Code));
        Me=c;Me.IP=IPAddress.Parse(addr);return Me.Code;
    }
    internal IPAddress MockLocal=null,MockRemote=null,MockMask=null;
    public bool FailedAddress;
    IPAddress mask;
    internal static bool SameNet(IPAddress a,IPAddress b,IPAddress m){
        if(a==null||b==null||m==null||!Private(a)||!Private(b)||a.Equals(b))return false;
        var x=a.GetAddressBytes();var y=b.GetAddressBytes();var z=m.GetAddressBytes();
        if(z.Length!=4||z[0]!=255)return false;
        for(int i=0;i<4;i++)if((x[i]&z[i])!=(y[i]&z[i]))return false;
        return true;
    }
    public bool SourceOk(IPAddress ip){
        if(!Me.Dynamic)return Peer.IP.Equals(ip);
        if(test&&IPAddress.IsLoopback(Me.IP))return IPAddress.IsLoopback(ip);
        return SameNet(Me.IP,ip,mask);
    }
    public void RefreshLan(bool resolve){
        if(!Me.Dynamic)return;
        if(test){Me.IP=MockLocal;mask=MockMask;}
        else{
            var list=CurrentNic().GetIPProperties().UnicastAddresses.Where(a=>Private(a.Address)).ToArray();
            Check(list.Length==1,"所选网卡需有一个私网 IPv4 地址");
            Me.IP=list[0].Address;mask=list[0].IPv4Mask;
        }
        if(resolve&&!Me.Server){
            if(!FailedAddress&&SourceOk(Peer.IP))return;
            IPAddress[] targets;
            try{targets=test?new[]{MockRemote}:Dns.GetHostAddresses(Peer.Host);}
            catch(SocketException){targets=new IPAddress[0];}
            var hits=targets.Where(SourceOk).Distinct().ToArray();
            if(hits.Length==1)Peer.IP=hits[0];
            else Check(SourceOk(Peer.IP),"电脑名未解析到同网段地址，请检查局域网名称解析");
        }
    }
}
