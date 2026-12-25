// Isolated regression for Link 0.5. Loads the unmodified CLI assembly in two
// worker processes. No production profile, external LAN or production PID.
using System;
using System.Reflection;
using System.Threading;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
class CrashCheck {
    static string self=Assembly.GetExecutingAssembly().Location;
    static string binary=Path.Combine(Path.GetDirectoryName(self),"link-cli.exe");
    static Type core=Assembly.LoadFrom(binary).GetType("Link",true);
    static string root;
    static object Get(object obj,string name){return obj.GetType().GetField(name).GetValue(obj);}
    static object Call(object obj,string method,params object[] args){return obj.GetType().GetMethod(method).Invoke(obj,args);}
    static object peer(object node){return ((Array)core.GetProperty("Devices").GetValue(node,null)).GetValue(0);}
    static object Node(string name){
        var dir=Path.Combine(root,name);
        core.GetField("Base").SetValue(null,dir);
        return Activator.CreateInstance(core,new object[]{Path.Combine(dir,"state"),true});
    }
    static string Sha(string f){
        using(var s=File.OpenRead(f))using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(s)).Replace("-","");
    }
    static void Worker(string side,string target){
        object node=Node(side),p=peer(node);
        string prefix=Path.Combine(root,side);
        if(side=="dial"){
            var log=Path.Combine(root,"observed.txt");
            core.GetField("Log").SetValue(p,new Action<string>(msg=>File.AppendAllText(log,msg+"\n")));
            core.GetField("Progress").SetValue(p,new Action<string,int>((kind,count)=>{
                if(count.ToString()!=target)return;
                File.WriteAllText(prefix+".hit",kind+" "+count);
                Thread.Sleep(Timeout.Infinite);
            }));
        }
        var thread=new Thread(()=>Call(node,"Run")){IsBackground=true};thread.Start();
        Wait(()=>((string)Get(node,"Network")).StartsWith(side=="listen"?"正在接收":"在线 ")||File.Exists(prefix+".hit"),"worker startup");
        File.WriteAllText(prefix+".up","ready");
        while(!File.Exists(prefix+".exit"))Thread.Sleep(30);
        core.GetField("Stop").SetValue(node,true);
        thread.Join(5000);
    }
    static Process Start(string side,int target){
        var p=Process.Start(new ProcessStartInfo(self,"worker \""+root+"\" "+side+" "+target){
            UseShellExecute=false,CreateNoWindow=true
        });
        Console.WriteLine("START "+side+" pid="+p.Id);
        return p;
    }
    static void End(Process p){
        if(p==null||p.HasExited)return;
        Console.WriteLine("HARD STOP own test worker pid="+p.Id);
        p.Kill();p.WaitForExit();
    }
    static void Assert(bool ok,string what){if(!ok)throw new Exception(what);}
    static void Wait(Func<bool> done,string description){
        var t=Stopwatch.StartNew();
        while(!done()){if(t.ElapsedMilliseconds>25000)throw new TimeoutException(description);Thread.Sleep(30);}
    }
    const int Size=16*1024*1024+117;
    static void Scenario(bool push,bool afterLast,bool both){
        root=Path.Combine(Path.GetTempPath(),"LinkCrash-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        Process server=null,client=null;
        try{
            var s=Node("listen");var c=Node("dial");
            var sc=Call(s,"Init",true,"127.0.0.1");var cc=Call(c,"Init",false,"127.0.0.1");
            // Each node gets its own installation and user-state tree.
            core.GetField("Base").SetValue(null,Path.Combine(root,"listen"));
            var sp=Call(s,"Add",cc,"dial",true);
            core.GetField("Base").SetValue(null,Path.Combine(root,"dial"));
            var cp=Call(c,"Add",sc,"listen",true);
            var sender=push?cp:sp;var receiver=push?sp:cp;
            var src=Path.Combine(root,"single.csv");
            byte[] bytes=new byte[Size];new Random(3156).NextBytes(bytes);
            File.WriteAllBytes(src,bytes);string hash=Sha(src);
            var item=Call(sender,"Queue",src,null);var id=(string)Get(item,"id");
            File.Delete(src);
            var sb=(string)Get(sender,"Box");var rb=(string)Get(receiver,"Box");
            string pending=Path.Combine(sb,"pending",id),sent=Path.Combine(sb,"sent",id);
            string part=Path.Combine(rb,"partial",id,"held.bin"),final=Path.Combine(rb,"inbox",id);
            string inbox=(string)Get(receiver,"Inbox");
            var hit=Path.Combine(root,"dial.hit");
            int at=afterLast?Size:4*1024*1024;
            Console.WriteLine("CASE "+(both?"both":push?"sender":"receiver")+" at="+at+" id="+id+" original deleted after queue");
            server=Start("listen",0);
            Wait(()=>File.Exists(Path.Combine(root,"listen.up")),"listener");
            client=Start("dial",at);
            Wait(()=>File.Exists(hit),"progress checkpoint");
            End(client);if(both)End(server);
            Assert(Directory.Exists(pending)&&!Directory.Exists(sent),"must remain pending");
            Assert(Directory.Exists(final)==afterLast,"unexpected inbox commit");
            if(!afterLast)Assert(new FileInfo(part).Length==at,"partial length");
            else Call(receiver,"Mark",id,true);
            var log=Path.Combine(root,"observed.txt");
            var first=File.ReadAllLines(log).Length;
            Thread.Sleep(3200);
            Assert(client.HasExited&&Directory.Exists(pending)&&!Directory.Exists(sent),"no background process should remain in terminated worker");
            if(!afterLast)Assert(!Directory.Exists(final)&&new FileInfo(part).Length==at,"no delivery while down");
            Console.WriteLine("DOWN pending=true sent=false committed="+afterLast);
            if(both){
                File.Delete(Path.Combine(root,"listen.up"));
                server=Start("listen",0);
                Wait(()=>File.Exists(Path.Combine(root,"listen.up")),"restarted listener");
            }
            File.Delete(hit);
            client=Start("dial",-1);
            Wait(()=>Directory.Exists(sent)&&Directory.Exists(final),"same ID after restart");
            string start=File.ReadAllLines(log).Skip(first).First(x=>x.StartsWith(push?"push start":"pull start"));
            Assert(start.Contains("start="+at+" "),"bad offset "+start);
            string[] files=Directory.GetFiles(inbox);
            Assert(files.Length==1&&Sha(files[0])==hash,"archive checksum");
            Assert(!Directory.Exists(pending)&&!File.Exists(part),"unsettled queue");
            Assert(File.Exists(Path.Combine(final,"read"))==afterLast,"read flag changed");
            Console.WriteLine("PASS "+start+" pending=0 sent=1 inbox=1 hash=true read="+afterLast+" no second send");
        }finally{
            File.WriteAllText(Path.Combine(root,"dial.exit"),"");
            File.WriteAllText(Path.Combine(root,"listen.exit"),"");
            foreach(var p in new[]{client,server})if(p!=null&&!p.WaitForExit(5500))End(p);
            for(int n=0;n<30;n++)try{Directory.Delete(root,true);break;}catch(IOException){if(n==29)throw;Thread.Sleep(200);}
        }
    }
    static int Main(string[] args){
        try{
            if(args.Length==4&&args[0]=="worker"){root=args[1];Worker(args[2],args[3]);return 0;}
            if(args.Length!=0)return 2;
            Console.WriteLine("CLI SHA256 "+Sha(binary));
            Scenario(true,false,false);
            Scenario(true,true,false);
            Scenario(false,true,false);
            Scenario(false,false,false);
            Scenario(true,false,true);
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
