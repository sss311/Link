using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Collections.Generic;

partial class Link {
    static byte[] Finger(X509Certificate2 c){using(var h=SHA256.Create())return h.ComputeHash(c.RawData);}
    #if TEST
    public const int Port=53625;
#elif INTEROP
    public const int Port=53619;
#else
    public const int Port=53471;
#endif
    public const int Max=512*1024*1024;
    public const int Block=2*1024*1024;
    public static string HashFile(string path){
        using(var h=new SHA256Cng())using(var f=File.OpenRead(path))return BitConverter.ToString(h.ComputeHash(f)).Replace("-","");
    }
    public static readonly UTF8Encoding Utf=new UTF8Encoding(false,true);
    public static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    public static string Hash(byte[] b){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(b)).Replace("-","");}
    static string Short(byte[] b){return Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');}
    public static bool Private(IPAddress ip){
        var b=ip.GetAddressBytes();
        return b.Length==4 && (b[0]==10 || (b[0]==172 && b[1]>=16 && b[1]<=31) || (b[0]==192 && b[1]==168));
    }
    public static string[] Addresses(){
        return NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up)
          .OrderByDescending(n=>n.GetIPProperties().GatewayAddresses.Any(g=>Private(g.Address)))
          .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(x=>x.Address).Where(Private)
          .Select(a=>a.ToString()).Distinct().ToArray();
    }
    public class Card{
        public string Code,Pin,Host; public bool Dynamic; public IPAddress IP; public bool Server;
        public Card(string code,bool test){
            var p=code.Trim().Split('.');
            if(p.Length==5 && (p[0]=="LK3S"||p[0]=="LK3C")){
                Dynamic=true;Server=p[0]=="LK3S";Host=p[1];IP=IPAddress.Parse(p[2].Replace('-','.'));Check(Private(IP),"需要局域网地址");Pin=p[3];Code=code.Trim();
                Check(Regex.IsMatch(Host,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,62}\z")&&!Regex.IsMatch(Host,@"\A[0-9]+\z")&&
                      Regex.IsMatch(Pin,@"\A[A-Za-z0-9_-]{43}\z")&&p[4]==Hash(Utf.GetBytes(String.Join(".",p.Take(4)))).Substring(0,8),
                      "电脑名或配对码不正确，请选用标准英文电脑名或固定地址模式");return;
            }
            Check(p.Length==7 && (p[0]=="LK4S"||p[0]=="LK4C"),"配对码格式不正确");
            string addr=String.Join(".",p.Skip(1).Take(4));
            IP=IPAddress.Parse(addr);
            Check(IP.ToString()==addr && (Private(IP)||(test && IPAddress.IsLoopback(IP))),"需要局域网 IPv4 地址");
            Pin=p[5]; Server=p[0]=="LK4S"; Code=code.Trim();
            Check(Regex.IsMatch(Pin,@"\A[A-Za-z0-9_-]{43}\z") && p[6]==Hash(Utf.GetBytes(String.Join(".",p.Take(6)))).Substring(0,8),"配对码校验失败，请完整复制");
        }
    }
    public Card Me,Peer;
    public string Root,Box;
    public X509Certificate2 Cert;
    bool test;
    public static void NewDir(string path){
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        foreach(var sid in new[]{WindowsIdentity.GetCurrent().User,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
            acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        Directory.CreateDirectory(path,acl);
    }
    public static void WriteOnce(string path,byte[] data){
        string tmp=Path.Combine(Path.GetDirectoryName(path),"."+Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                fs.Write(data,0,data.Length);fs.Flush(true);
            }
            File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public Link(string dir,bool testing=false){
        test=testing;Root=Path.GetFullPath(dir);
        if(!Directory.Exists(Root))NewDir(Root);
        Check((File.GetAttributes(Root)&FileAttributes.ReparsePoint)==0,"状态目录不能为链接");
        string key=Path.Combine(Root,"identity.dpapi");
        if(!File.Exists(key)){
            Check(Directory.GetFileSystemEntries(Root).Length==0,"原身份缺失，请检查目录，不自动重建");
            using(var rsa=new RSACng(2048)){
                var req=new CertificateRequest("CN=LinkDesk-"+Guid.NewGuid().ToString("N"),rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
                var usages=new OidCollection();usages.Add(new Oid("1.3.6.1.5.5.7.3.1"));usages.Add(new Oid("1.3.6.1.5.5.7.3.2"));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages,false));
                using(var crt=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddYears(1))){
                    var raw=crt.Export(X509ContentType.Pfx,"");
                    try{WriteOnce(key,ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser));}
                    finally{Array.Clear(raw,0,raw.Length);}
                }
            }
        }
        var buf=ProtectedData.Unprotect(File.ReadAllBytes(key),null,DataProtectionScope.CurrentUser);
        try{Cert=new X509Certificate2(buf,"",X509KeyStorageFlags.UserKeySet);}
        finally{Array.Clear(buf,0,buf.Length);}
        Check(Cert.HasPrivateKey && Cert.NotAfter>DateTime.Now && Cert.NotBefore<=DateTime.Now,"本机身份失效，请检查时间或重新配对");
        string me=Path.Combine(Root,"self.txt"),peer=Path.Combine(Root,"peer.txt");
        if(File.Exists(me)){
            Me=new Card(File.ReadAllText(me),test);
            Check(Me.Pin==Short(Finger(Cert)),"本机身份不一致");
        }
        LoadPeers();
    }
    public string Init(bool server,string addr){
        if(Me!=null){Check(!Me.Dynamic && Me.Server==server && Me.IP.ToString()==addr,"本机已配置，请使用原角色和地址");return Me.Code;}
        Check(test||Addresses().Contains(addr),"未找到所选本机地址");
        string s=(server?"LK4S.":"LK4C.")+addr+"."+Short(Finger(Cert));
        var card=new Card(s+"."+Hash(Utf.GetBytes(s)).Substring(0,8),test);
        WriteOnce(Path.Combine(Root,"self.txt"),Utf.GetBytes(card.Code));
        Me=card;return Me.Code;
    }
    public bool Verify(object sender,X509Certificate crt,X509Chain chain,SslPolicyErrors errors){
        if(crt==null||Peer==null)return false;
        using(var x=new X509Certificate2(crt)){
            return x.NotAfter>DateTime.Now && x.NotBefore<=DateTime.Now && Short(Finger(x))==Peer.Pin;
        }
    }
    public SslStream Authenticate(TcpClient c){
        Check(SourceOk(((IPEndPoint)c.Client.RemoteEndPoint).Address),"来源地址不符");
        c.SendTimeout=15000;c.ReceiveTimeout=15000;
        var tls=new SslStream(c.GetStream(),false,Verify,
            (sender,host,local,remote,issuers)=>Cert);
        try{
            if(Me.Server)tls.AuthenticateAsServer(Cert,true,SslProtocols.Tls12,false);
            else tls.AuthenticateAsClient("linkdesk",new X509CertificateCollection{Cert},SslProtocols.Tls12,false);
            Check(tls.IsMutuallyAuthenticated && tls.IsEncrypted && Verify(null,tls.RemoteCertificate,null,0),"双向身份校验失败");
            return tls;
        }catch{tls.Dispose();throw;}
    }
}



