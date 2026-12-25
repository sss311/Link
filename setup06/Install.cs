using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Security.Principal;
using System.Threading;
using System.Diagnostics;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;

partial class Setup {
    static Dictionary<string,byte[]> Contents(){
        var content=new Dictionary<string,byte[]>(CI);
        using(var stream=Resource("payload"))
        using(var z=new ZipArchive(stream,ZipArchiveMode.Read)){
            foreach(var e in z.Entries){
                if(e.Name.Length==0)continue;
                string name=e.FullName.Replace('/','\\');
                Require(managed.Contains(name)&&!Path.IsPathRooted(name)&&!name.Contains("..")&&!name.Contains(":"),"安装清单异常");
                using(var f=e.Open())using(var buf=new MemoryStream()){
                    f.CopyTo(buf);buf.Position=0;
                    Require(known.ContainsKey(name+"|"+Digest(buf)),"安装文件校验失败 "+name);
                    content.Add(name,buf.ToArray());
                }
            }
        }
        Require(content.ContainsKey("Link.exe")&&content.ContainsKey("link-cli.exe")&&content.ContainsKey("link-dev.exe")==Dev,"组件不完整");
        return content;
    }
    class Undo {
        Stack<Action> actions=new Stack<Action>();
        public void Add(Action action){actions.Push(action);}
        public bool Rollback(){
            bool ok=true;
            while(actions.Count>0)try{actions.Pop()();}catch(Exception){ok=false;}
            return ok;
        }
        public void Set(string sub,string name,string value){
            using(var old=Registry.CurrentUser.OpenSubKey(sub)){
                bool existed=old!=null;
                var prior=existed?old.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames):null;
                if(prior==null&&value==null)return;
                var kind=prior==null?RegistryValueKind.String:old.GetValueKind(name);
                Add(delegate{
                    using(var k=Registry.CurrentUser.CreateSubKey(sub)){
                        if(prior==null)k.DeleteValue(name,false);else k.SetValue(name,prior,kind);
                    }
                    if(!existed)EmptyKey(sub);
                });
            }
            using(var key=Registry.CurrentUser.CreateSubKey(sub)){
                if(value==null)key.DeleteValue(name,false);else key.SetValue(name,value);
            }
        }
    }
    static void EmptyKey(string sub){
        using(var k=Registry.CurrentUser.OpenSubKey(sub))if(k==null||k.ValueCount!=0||k.SubKeyCount!=0)return;
        Registry.CurrentUser.DeleteSubKey(sub,false);
    }
    static void Register(string d,bool remove,Undo undo){
        var sub=UnKey+"LinkDesk-"+Key(d);
        string app=Join(d,"Link.exe");
        undo.Set(sub,"InstallLocation",remove?null:d);
        undo.Set(sub,"DisplayIcon",remove?null:app);
        undo.Set(sub,"DisplayName",remove?null:Dev?"Link Dev":"Link");
        undo.Set(sub,"DisplayVersion",remove?null:"0.5.1-preview (Setup 0.6.2)");
        undo.Set(sub,"UninstallString",remove?null:"\""+Join(d,"Link-Maintenance.exe")+"\" /Uninstall /Dir \""+d+"\"");
        if(remove)EmptyKey(sub);
        string legacy=@"Software\LinkDesk03";
        using(var k=Registry.CurrentUser.OpenSubKey(legacy)){
            if(k!=null&&CI.Equals(k.GetValue("Path") as string,d)){
                undo.Set(legacy,"Path",null);
                using(var u=Registry.CurrentUser.OpenSubKey(UnKey+"LinkDesk03")){
                    if(u!=null&&CI.Equals((string)u.GetValue("UninstallString"),"\""+Join(d,"卸载Link.exe")+"\"")){
                        foreach(var n in new[]{"DisplayName","DisplayVersion","UninstallString"})undo.Set(UnKey+"LinkDesk03",n,null);
                        EmptyKey(UnKey+"LinkDesk03");
                    }
                }
            }
        }
        if(remove)using(var k=Registry.CurrentUser.OpenSubKey(RunKey))
            if(k!=null&&CI.Equals(k.GetValue("LinkDesk03") as string,"\""+app+"\" --tray"))undo.Set(RunKey,"LinkDesk03",null);
    }
    static void DisableTask(string d,Undo undo){
        dynamic folder=Tasks(),task=null;var name=TaskId(d);
        try{task=folder.GetTask(name);}
        catch(FileNotFoundException){}
        catch(COMException e){if(e.ErrorCode!=unchecked((int)0x80070002))throw;}
        if(task!=null){
            dynamic def=task.Definition;
            Require(def.Actions.Count==1&&def.Actions[1].Type==0&&
                CI.Equals((string)def.Actions[1].Path,Join(d,"link-dev-host.exe"))&&
                (string)def.Actions[1].Arguments=="run"&&(string)def.RegistrationInfo.Description=="Link Dev "+name&&
                def.Principal.RunLevel==0&&def.Principal.LogonType==3&&(int)task.State!=4,"登录任务不符或正在运行");
            string xml=task.Xml;
            folder.DeleteTask(name,0);
            undo.Add(delegate{folder.RegisterTask(name,xml,2,Sid,null,3,null);});
        }
        var flag=Join(Profile(d),"scheduled");Safe(flag);
        if(File.Exists(flag)){
            Require(new FileInfo(flag).Length==0,"登录标记异常");File.Delete(flag);
            undo.Add(delegate{using(File.Create(flag)){}});
        }
    }
    static void Quiet(Instance r){
        Require(r.confirmed,"不能升级 "+r.issue);
        Require(!r.running,"请先退出本目录的托盘、文件后台、执行监听和 Dev 通信");
        Require(r.pending+r.partial==0,"仍有待发送或未完成的文件，请先恢复传输");
        Require(r.jobs+r.outgoing==0,"请先结清未完成任务和待交付消息");
    }
    static void Apply(string d,bool remove,bool portable,bool change,bool upgrade){
        d=Normalize(d);
        Require(!Directory.Exists(d)||!Directory.EnumerateDirectories(d,".link-update-*").Any(),"发现未完成的备份，请先核对原目录");
        var old=File.Exists(Join(d,"link-cli.exe"))?Inspect(d,"指定目录"):null;
        if(old==null){
            Require(!upgrade&&!remove,"找不到受支持的旧版，请指定原目录");
            Require(!Directory.Exists(d)||!Directory.EnumerateFileSystemEntries(d).Any(),"新安装需要空目录");
        }else{
            Quiet(old);
            Require(remove||change||Dev==(old.edition=="Dev"),"切换版本需显式使用 /Switch");
        }
        var home=Profile(d);Safe(home);
        Require(old!=null||!File.Exists(Join(home,"identity.dpapi"))||change,"此目录已有历史身份，请核对并用 /Switch 确认恢复");
        bool devBefore=old!=null&&old.edition=="Dev";
        bool reset=remove||!Dev||!devBefore;
        var items=remove?new Dictionary<string,byte[]>(CI):Contents();
        var replace=new List<string>();
        foreach(var name in managed){
            var file=Join(d,name);Safe(file);
            if(!File.Exists(file))continue;
            var v=VersionOf(d,name);
#if MAINT
            if(v=="?"&&CI.Equals(name,"SHA256.txt")&&File.ReadAllLines(file).All(line=>line.Length>66&&managed.Contains(line.Substring(66))&&known.ContainsKey(line.Substring(66)+"|"+line.Substring(0,64))))v="0.5";
#endif
            if(v=="?"){
                Require(!items.ContainsKey(name)&&!name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&
                    !name.StartsWith("Dev\\")&&!name.StartsWith("skills\\"),"文件已被修改，请先备份并移出 "+name);
                continue;
            }
            replace.Add(name);
        }
        string dbfile=Join(home,@"Dev\tasks.sqlite3");Safe(dbfile);
        var undo=new Undo();
        var work=Join(d,".link-update-"+Guid.NewGuid().ToString("N"));
        bool clear=true;
        Directory.CreateDirectory(work);
        try{
            using(var db=File.Exists(dbfile)?new Ledger(dbfile,true):null){
                if(db!=null){
                    var r=new Instance();CountJobs(r,db);
                    Require(r.jobs+r.outgoing==0,"任务状态已变化");
                    if(reset)db.Query("DELETE FROM kv WHERE k GLOB 'trust:*'");
                }
                if(reset&&(devBefore||File.Exists(Join(home,"scheduled"))))DisableTask(d,undo);
                if(old!=null)Require(!Running(d),"程序已重新启动，请先退出");
                if(old!=null&&File.Exists(Join(d,"LinkDesk03.marker"))&&File.Exists(Join(d,"卸载Link.exe"))){
                    string legacy=Join(d,"卸载Link.exe"),inactive=legacy+".disabled";
                    Safe(legacy);Safe(inactive);
                    File.Move(legacy,inactive);undo.Add(delegate{File.Move(inactive,legacy);});
                }
                foreach(var name in replace){
                    string from=Join(d,name),backup=Join(work,Guid.NewGuid().ToString("N"));
                    File.Move(from,backup);undo.Add(delegate{File.Move(backup,from);});
                }
                foreach(var pair in items){
                    string to=Join(d,pair.Key);Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using(var output=new FileStream(to,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        undo.Add(delegate{File.Delete(to);});output.Write(pair.Value,0,pair.Value.Length);output.Flush(true);
                    }
                    Require(VersionOf(d,pair.Key)!="?","写入文件校验失败");
                }
                if(!portable)Register(d,remove,undo);
#if TEST
                if(Environment.GetEnvironmentVariable("LINK_TEST_FAIL")=="1")throw new IOException("rollback-test");
#endif
                if(db!=null)db.Commit();
            }
        }catch{
            clear=undo.Rollback();
            if(!clear)throw new IOException("回滚未完成，请保留备份并人工恢复 "+work);
            throw;
        }finally{
            if(clear)try{
                foreach(var f in Directory.GetFiles(work))File.Delete(f);
                Directory.Delete(work);
            }catch(Exception){warnings.Add("备份清理失败 "+work);}
        }
    }
}
