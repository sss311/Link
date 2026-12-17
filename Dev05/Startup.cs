using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Security.Principal;
using System.Runtime.InteropServices;
partial class Link {
    static string Sid {get{return WindowsIdentity.GetCurrent().User.Value;}}
    static string TaskName {get{return "LinkDev-"+Hash(Utf.GetBytes(Sid+"|"+Home().ToUpperInvariant())).Substring(0,16);}}
    static string HostPath {get{return Path.Combine(Base,"link-dev-host.exe");}}
    static string Flag {get{return Path.Combine(Home(),"scheduled");}}
    static dynamic Scheduler(){
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
        service.Connect();return service;
    }
    static dynamic Existing(dynamic folder){
        dynamic t;
        try{t=folder.GetTask(TaskName);}
        catch(COMException e){if(e.ErrorCode==unchecked((int)0x80070002))return null;throw;}
        catch(FileNotFoundException){return null;}
        dynamic d=t.Definition;
        Check(d.Actions.Count==1&&d.Actions[1].Type==0&&
            string.Equals((string)d.Actions[1].Path,HostPath,StringComparison.OrdinalIgnoreCase)&&
            (string)d.Actions[1].Arguments=="run"&&(string)d.RegistrationInfo.Description=="Link Dev "+TaskName&&
            d.Principal.RunLevel==0&&d.Principal.LogonType==3,"计划任务不匹配，请人工检查");
        return t;
    }
    static void Auto(string op){
        Check(op=="enable"||op=="disable"||op=="status","autostart enable | disable | status");
        dynamic service=Scheduler(), folder=service.GetFolder("\\"),task=Existing(folder);
        if(op=="enable"){
            Check(File.Exists(HostPath),"请补齐 link-dev-host.exe");
            Check(!HostPath.Contains("%")&&!HostPath.StartsWith(@"\\"),"请使用固定本机目录");
            if(!Directory.Exists(Home()))NewDir(Home());
            if(task==null){
                dynamic d=service.NewTask(0);
                d.RegistrationInfo.Description="Link Dev "+TaskName;
                d.Principal.UserId=Sid;d.Principal.LogonType=3;d.Principal.RunLevel=0;
                dynamic s=d.Settings;
                s.MultipleInstances=2;s.ExecutionTimeLimit="PT0S";
                s.DisallowStartIfOnBatteries=false;s.StopIfGoingOnBatteries=false;
                s.StartWhenAvailable=true;s.RunOnlyIfNetworkAvailable=false;
                s.RestartInterval="PT1M";s.RestartCount=5;
                dynamic trigger=d.Triggers.Create(9);trigger.UserId=Sid;trigger.Delay="PT10S";
                dynamic action=d.Actions.Create(0);action.Path=HostPath;action.Arguments="run";action.WorkingDirectory=Base;
                folder.RegisterTaskDefinition(TaskName,d,2,Sid,null,3,null);
                task=Existing(folder);
            }
            if(!task.Enabled)task.Enabled=true;
            if(!File.Exists(Flag))WriteOnce(Flag,new byte[0]);
        }else if(op=="disable"){
            if(task!=null)folder.DeleteTask(TaskName,0);
            task=null;File.Delete(Flag);
        }
        bool enabled=task!=null&&(bool)task.Enabled;
        Output(new{task=TaskName,enabled,configured=File.Exists(Flag),scheduledRunning=enabled&&(int)task.State==4,
            ready=File.Exists(Path.Combine(Home(),"self.txt")),host=HostPath});
    }
    static bool HostActive(){
        EventWaitHandle e;
        if(!EventWaitHandle.TryOpenExisting(StopName+"-host",out e))return false;
        e.Dispose();return true;
    }
    // The host sleeps on the child process handle. No recurring shell invocations.
    static int Supervise(){
        bool created;
        using(var halt=new EventWaitHandle(false,EventResetMode.ManualReset,StopName+"-host",out created)){
            if(!created)return 0;
            var psi=new ProcessStartInfo(Path.Combine(Base,"link-dev.exe"),"run"){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Base};
            int failures=0;
            while(!halt.WaitOne(0)){
                var elapsed=Stopwatch.StartNew();
                using(var child=Process.Start(psi))
                using(var exited=new ManualResetEvent(false)){
                    exited.SafeWaitHandle=new Microsoft.Win32.SafeHandles.SafeWaitHandle(child.Handle,false);
                    if(WaitHandle.WaitAny(new WaitHandle[]{exited,halt})==1){
                        for(int i=0;i<100&&!child.HasExited;i++){
                            EventWaitHandle request;
                            if(EventWaitHandle.TryOpenExisting(StopName,out request)){
                                using(request)request.Set();
                            }
                            child.WaitForExit(100);
                        }
                        if(!child.HasExited)child.WaitForExit();
                        return 0;
                    }
                    child.WaitForExit();
                    if(child.ExitCode==0||halt.WaitOne(0))return 0;
                }
                if(elapsed.Elapsed.TotalMinutes>=5)failures=0;
                if(++failures>5){Note("RETRY_LIMIT");return 0;}
                Note("COMMUNICATION_CRASH_RETRY");
                if(halt.WaitOne(1000<<failures))return 0;
            }
            return 0;
        }
    }
    static void StartManaged(Link l){
        if(File.Exists(Flag)){
            dynamic t=Existing(Scheduler().GetFolder("\\"));
            Check(t!=null&&(bool)t.Enabled,"请重新启用或关闭 autostart");
            t.Run(null);
        }else{
            var psi=new ProcessStartInfo(File.Exists(HostPath)?HostPath:System.Reflection.Assembly.GetExecutingAssembly().Location,"run"){
                UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Base};
            using(var p=Process.Start(psi)){}
        }
        for(int i=0;i<100&&l.ReadLive()==null;i++)Thread.Sleep(100);
    }
    static string LogRoot{get{return Path.Combine(DevHome,"Logs");}}
    static object journalLock=new object();
    static Dictionary<string,long> recent=new Dictionary<string,long>();
    static FileInfo[] Days(){
        return new DirectoryInfo(LogRoot).GetFiles("????-??-??.log").Where(f=>(f.Attributes&FileAttributes.ReparsePoint)==0).OrderByDescending(f=>f.Name).ToArray();
    }
    static void Note(string code,string device=""){
        try{lock(journalLock){
            string key=code+" "+device;long last;
            if(recent.TryGetValue(key,out last)&&Now-last<60&&code=="NETWORK_ERROR")return;
            recent[key]=Now;
            EnsureFolder(LogRoot);
            string today=DateTime.Now.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            var path=Path.Combine(LogRoot,today+".log");
            if(File.Exists(path)&&((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>1024*1024-256))return;
            File.AppendAllText(path,DateTimeOffset.Now.ToString("o")+" "+key.TrimEnd()+Environment.NewLine,Utf);
            long bytes=0;
            foreach(var f in Days()){
                bytes+=f.Length;
                if(bytes>8*1024*1024||String.CompareOrdinal(f.Name,DateTime.Today.AddDays(-29).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)+".log")<0)f.Delete();
            }
        }}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static void Tail(){
        int n=args.Length==1?50:int.Parse(Opt("--tail","0"));
        Check(n>=1&&n<=1000,"--tail 1..1000");
        var lines=new List<string>();
        if(Directory.Exists(LogRoot))foreach(var f in Days()){
            lines.AddRange(File.ReadLines(f.FullName,Utf).Reverse().Take(n-lines.Count));
            if(lines.Count>=n)break;
        }
        lines.Reverse();Output(new{folder=LogRoot,lines});
    }
    void Observe(){
        try{
            string last=null;
            var states=new Dictionary<string,bool>();
            while(!Stop){
                using(var db=Begin()){
                    var state=WorkerState(db);var armed=Standby(db);db.Commit();
                    if(armed.HasValue)state+=armed.Value?"_ARMED":"_UNARMED";
                    if(state!=last){Note("WORKER_"+state);last=state;}
                }
                foreach(var p in Devices){
                    bool on=DateTime.UtcNow.Ticks-Interlocked.Read(ref p.Seen)<TimeSpan.TicksPerSecond*12;
                    bool prior;if(!states.TryGetValue(p.Device,out prior)||prior!=on){
                        Note(on?"ONLINE":"OFFLINE",p.Device);states[p.Device]=on;
                    }
                }
                Thread.Sleep(2000);
            }
        }catch(Exception){Note("OBSERVER_ERROR");}
    }
}
