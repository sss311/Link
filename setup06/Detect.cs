using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Web.Script.Serialization;
using System.Reflection;
using Microsoft.Win32;

partial class Setup {
    const string UnKey=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string Sid=WindowsIdentity.GetCurrent().User.Value;
    static StringComparer CI=StringComparer.OrdinalIgnoreCase;
    static JavaScriptSerializer Json=new JavaScriptSerializer();
    static string Join(string d,string n){return Path.Combine(d,n);}
    static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    static string Digest(Stream s){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(s)).Replace("-","");}
    static string Hash(string s){using(var b=new MemoryStream(Encoding.UTF8.GetBytes(s)))return Digest(b);}
    static string FileHash(string path){using(var s=File.OpenRead(path))return Digest(s);}
    static string Key(string d){return Hash((d+"\\").ToUpperInvariant()).Substring(0,16);}
    static string Profile(string d){return Join(Join(Local,"LinkDesk-v03"),Key(d));}
    static string TaskId(string d){return "LinkDev-"+Hash(Sid+"|"+Profile(d).ToUpperInvariant()).Substring(0,16);}
    static string Normalize(string d){
        Require(!String.IsNullOrEmpty(d)&&Regex.IsMatch(d,@"^[a-zA-Z]:[\\/]")&&d.IndexOf(':',2)<0,"请选择本地绝对路径");
        d=Path.GetFullPath(d).TrimEnd('\\');
        Require(d.Length>3&&new DriveInfo(Path.GetPathRoot(d)).DriveType==DriveType.Fixed&&!d.Contains("%"),"需要本机固定磁盘的独立目录");
        Safe(d);return d;
    }
    static void Safe(string path){
        for(var p=path;p!=null;p=Path.GetDirectoryName(p)){
            try{Require((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"拒绝链接路径 "+p);}
            catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }
    static Dictionary<string,string> known=new Dictionary<string,string>(CI);
    static HashSet<string> managed=new HashSet<string>(CI);
    static Stream Resource(string n){return Assembly.GetExecutingAssembly().GetManifestResourceStream(n);}
    static void Load(){
        using(var reader=new StreamReader(Resource("catalog"))){
            string row;
            while((row=reader.ReadLine())!=null){
                var v=row.Split('|');managed.Add(v[0]);known[v[0]+"|"+v[1]]=v[2];
            }
        }
    }
    static string VersionOf(string root,string file){
        var path=Join(root,file);
        if(!File.Exists(path))return null;
        Safe(path);string v;
        if(new FileInfo(path).Length>16000000)return "?";
        return known.TryGetValue(file+"|"+FileHash(path),out v)?v:"?";
    }
    class Instance{
        public string path,version,devVersion,edition,source,issue;
        public bool identity,running,confirmed;
        public int paired,pending,partial,jobs,outgoing;
        public override string ToString(){return path;}
    }
    static bool Running(string d){
        foreach(string n in new[]{"Link","Link-体验","link-cli","link-dev","link-dev-host"}){
            foreach(var p in Process.GetProcessesByName(n))using(p){
                try{if(CI.Equals(Path.GetDirectoryName(p.MainModule.FileName),d))return true;}
                catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}
            }
        }
        Mutex m;if(Mutex.TryOpenExisting(@"Local\LinkDevListen-"+Hash(Profile(d)),out m)){m.Dispose();return true;}
        return false;
    }
    static void CountJobs(Instance row,Ledger db){
        row.outgoing=db.Query("SELECT k FROM kv WHERE k GLOB 'out:*'").Count;
        row.jobs=db.Query("SELECT v FROM kv WHERE k GLOB 'job:*'").Count(s=>
            !new[]{"COMPLETED","FAILED","CANCELLED","REJECTED","REVOKED"}.Contains((string)Json.Deserialize<Dictionary<string,object>>(s)["state"]));
        if(db.Get("active")!=null&&row.jobs==0)row.jobs=1;
    }
    static Instance Inspect(string d,string source){
        var row=new Instance{path=d,source=source};
        try{
            row.version=VersionOf(d,"link-cli.exe");
            row.devVersion=VersionOf(d,"link-dev.exe");
            row.edition=row.devVersion==null?"Link":"Dev";
            row.running=Running(d);
            var home=Profile(d);Safe(home);
            row.identity=File.Exists(Join(home,"identity.dpapi"));
            if(Directory.Exists(home)){
                row.paired=Directory.GetFiles(home,"*.pair").Length;
                foreach(var p in Directory.GetDirectories(home)){
                    if(!Regex.IsMatch(Path.GetFileName(p),"^[A-Fa-f0-9]{16}$"))continue;
                    foreach(var b in new[]{"pending","partial"}){
                        var q=Join(p,b);Safe(q);if(!Directory.Exists(q))continue;
                        int count=Directory.GetDirectories(q).Count(x=>!Path.GetFileName(x).StartsWith("."));
                        if(b=="pending")row.pending+=count;else row.partial+=count;
                    }
                }
                string file=Join(home,@"Dev\tasks.sqlite3");Safe(file);
                if(File.Exists(file))using(var db=new Ledger(file,false))CountJobs(row,db);
            }
            string gui=VersionOf(d,"Link.exe");
            Require(row.version!=null&&row.version!="?"&&gui!=null&&gui!="?"&&row.devVersion!="?","程序缺失或哈希不在发行清单中");
            Require(row.identity||(!File.Exists(Join(home,"self.txt"))&&row.paired==0),"旧身份文件缺失，请先恢复备份");
            row.confirmed=true;
        }catch(Exception e){row.issue=e.Message;}
        return row;
    }
    static Dictionary<string,string> hints=new Dictionary<string,string>(CI);
    static List<string> warnings=new List<string>();
    static void Hint(string dir,string source){
        try{
            var d=Normalize(dir);
            if(!hints.ContainsKey(d)&&(File.Exists(Join(d,"link-cli.exe"))||File.Exists(Join(d,"LinkDesk03.marker"))))
                hints.Add(d,source);
        }catch(Exception){}
    }
    static void Exe(string path,string source){
        if(String.IsNullOrEmpty(path))return;
        var m=Regex.Match(path,@"(?i)^\s*""?([^""]+?\.exe)(?:""|\s|$)");
        if(m.Success)Hint(Path.GetDirectoryName(m.Groups[1].Value),source);
    }
    static void Scan(string dir){
        try{
            var root=Normalize(dir);if(!Directory.Exists(root))return;
            Hint(root,"目录");
            foreach(var sub in Directory.EnumerateDirectories(root,"*Link*").Take(150))Hint(sub,"目录");
        }catch(Exception){}
    }
    static dynamic Tasks(){dynamic s=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));s.Connect();return s.GetFolder("\\");}
    static void Discover(string extra){
        hints.Clear();warnings.Clear();
        try{
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\LinkDesk03"))if(key!=null)Hint(key.GetValue("Path") as string,"历史安装记录");
            using(var key=Registry.CurrentUser.OpenSubKey(RunKey))if(key!=null)Exe(key.GetValue("LinkDesk03") as string,"登录启动");
            foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})
                using(var k=hive.OpenSubKey(UnKey.TrimEnd('\\')))if(k!=null)
                    foreach(var n in k.GetSubKeyNames().Where(x=>x.StartsWith("LinkDesk",StringComparison.OrdinalIgnoreCase)))
                        using(var sub=k.OpenSubKey(n))if(sub!=null){
                            Hint(sub.GetValue("InstallLocation") as string,"卸载记录");
                            Exe(sub.GetValue("UninstallString") as string,"卸载记录");
                        }
        }catch(Exception){warnings.Add("部分注册表不可读");}
        foreach(string n in new[]{"Link","link-cli","link-dev","link-dev-host"})
            foreach(var p in Process.GetProcessesByName(n))using(p)try{Exe(p.MainModule.FileName,"运行进程");}catch(Exception){}
        try{
            foreach(dynamic t in Tasks().GetTasks(0))if(((string)t.Name).StartsWith("LinkDev-"))
                foreach(dynamic a in t.Definition.Actions)if(a.Type==0)Exe((string)a.Path,"登录任务");
        }catch(Exception){warnings.Add("计划任务枚举不可用");}
        try{
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach(var special in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.Programs}){
                var root=Environment.GetFolderPath(special);
                foreach(var f in Directory.EnumerateFiles(root,"*Link*.lnk").Take(60))Exe((string)shell.CreateShortcut(f).TargetPath,"快捷方式");
            }
        }catch(Exception){warnings.Add("部分快捷方式无法检查");}
        foreach(var folder in new[]{Join(Local,"Programs"),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"D:\Software",@"D:\Programs",@"D:\Tools",@"C:\Tools"})Scan(folder);
        foreach(var drive in DriveInfo.GetDrives().Where(v=>v.DriveType==DriveType.Fixed)){
            Hint(Join(drive.RootDirectory.FullName,"LinkDesk"),"固定目录");
            Hint(Join(drive.RootDirectory.FullName,"Link"),"固定目录");
        }
        if(extra!=null)Scan(extra);
    }
}
