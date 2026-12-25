using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Collections.Generic;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

class Window:Form {
    readonly WebView2 view=new WebView2{Dock=DockStyle.Fill};
    readonly System.Windows.Forms.Timer poll=new System.Windows.Forms.Timer{Interval=1800};
    readonly NotifyIcon tray=new NotifyIcon{Icon=SystemIcons.Information,Text="Link"};
    Link link;
    string last;
    bool verify,ready,exit;
    static bool minimized;
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static string TrayCommand{get{return "\""+Application.ExecutablePath+"\" --tray";}}
    static bool AutoEnabled(){
        using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
            return key!=null&&(string)key.GetValue("LinkDesk03","")==TrayCommand;
    }
    void ConfigureStartup(ContextMenuStrip menu){
        var item=new ToolStripMenuItem("登录 Windows 时自动运行");
        menu.Items.Add(item);
        menu.Opening+=(s,e)=>{try{item.Checked=AutoEnabled();}catch{item.Enabled=false;}};
        item.Click+=(s,e)=>{
            try{
                using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey)){
                    if(AutoEnabled())key.DeleteValue("LinkDesk03",false);
                    else{
                        if(key.GetValue("LinkDesk03")!=null)throw new IOException("其他安装目录已开启自启，请先关闭它。");
                        key.SetValue("LinkDesk03",TrayCommand);
                    }
                }
                item.Checked=AutoEnabled();
            }catch(Exception err){MessageBox.Show(err.Message,"Link");}
        };
    }
    Thread worker;
    HashSet<string> known;
    static byte[] Resource(string name){
        using(var input=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using(var mem=new MemoryStream()){input.CopyTo(mem);return mem.ToArray();}
    }
    void Samples(){
        if(link.Me==null)link.Init(true,"127.0.0.1");
        string[] labels={"B 服务器","D 开发机","E 数据机"};
        for(int i=0;i<3;i++){
            var p=link.Devices.FirstOrDefault(x=>x.Label==labels[i]);
            if(p==null){
                var d=Path.Combine(link.Root,"fixture"+i);var node=new Link(d,true);
                node.Init(false,"127.0.0.1");p=link.Add(node.Me.Code,labels[i]);node.Cert.Dispose();
            }
            if(!p.Rows("inbox").Any()){
                byte[] data=i==0?Resource("sample.csv"):Resource(i==1?"sample.docx":"sample.xlsx");
                var file=new Link.Item{id=Guid.NewGuid().ToString(),name=new[]{"B-to-A.csv","收件说明.docx","每日销售报表.xlsx"}[i],size=data.Length};
                p.Store(file,data,true);
            }
        }
        link.Network="离线体验 · 本地样本";
    }
    void StartNetwork(){
        if(Link.Demo||worker!=null||link.Me==null)return;
        worker=new Thread(()=>{try{link.Run();}catch(Exception e){link.Network=e.Message;}}){IsBackground=true};worker.Start();
    }
    void Reveal(){Show();WindowState=FormWindowState.Normal;Activate();}
    public Window(bool check){
        verify=check;Text=Link.Demo?"Link · 收件体验":"Link · 局域网收件箱";
        ClientSize=new Size(1230,750);MinimumSize=new Size(840,550);StartPosition=FormStartPosition.CenterScreen;
        if(verify){Opacity=0;ShowInTaskbar=false;}
        Controls.Add(view);
        Shown+=async (s,e)=>{
            try{
                link=new Link(Link.Home(),Link.Demo);
                if(Link.Demo)Samples();
                var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(link.Root,"webview"));
                await view.EnsureCoreWebView2Async(env);
                var core=view.CoreWebView2;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsStatusBarEnabled=false;
                core.NewWindowRequested+=(o,a)=>a.Handled=true;
                bool initial=true;
                core.NavigationStarting+=(o,a)=>{
                    a.Cancel=!initial||!a.Uri.StartsWith("data:text/html;charset=utf-8;base64,",StringComparison.OrdinalIgnoreCase);
                    initial=false;
                };
                core.WebMessageReceived+=(o,a)=>{if(a.Source=="about:blank")Receive(a.WebMessageAsJson);};
                core.NavigateToString(Link.Utf.GetString(Resource("Inbox.html")).TrimStart('\uFEFF'));
                StartNetwork();
                poll.Tick+=(o,a)=>{try{RefreshData();}catch(Exception err){Toast(err.Message);}};
                poll.Start();
                if(!verify&&!Link.Demo){tray.Visible=true;if(minimized&&link.Me!=null)Hide();}
                if(verify)await Verify();
            }catch(Exception ex){Fail(ex);}
        };
        var menu=new ContextMenuStrip();
        menu.Items.Add("打开收件箱",null,(s,e)=>Reveal());
        if(!Link.Demo)ConfigureStartup(menu);
        menu.Items.Add("退出",null,(s,e)=>{exit=true;Close();});
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(s,e)=>Reveal();tray.BalloonTipClicked+=(s,e)=>Reveal();
        FormClosing+=(s,e)=>{
            if(!exit&&tray.Visible&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}
            if(link!=null)link.Stop=true;
            poll.Dispose();tray.Dispose();
        };
    }
    void Fail(Exception ex){
        if(verify){File.WriteAllText("ui-check.log",ex.ToString());Environment.ExitCode=2;}
        else MessageBox.Show(this,ex.GetBaseException().Message+"\n请确认安装目录可写，并且已安装 Microsoft Edge WebView2 运行时。","Link");
        exit=true;Close();
    }
    void Toast(string msg){view.CoreWebView2.PostWebMessageAsJson(Link.Json(new{message=msg}));}
    void RefreshData(){
        if(!ready)return;
        var rows=link.All("inbox").ToArray();
        string snap=Link.Json(link.Snapshot(false,rows));
        if(last==snap)return;
        last=snap;
        if(known!=null&&tray.Visible){
            var added=rows.Where(r=>!known.Contains(r.device+r.id)).ToList();
            if(added.Count>0)tray.ShowBalloonTip(5500,"Link · "+added[0].source,added[0].name+(added.Count>1?" 等 "+added.Count+" 份":""),ToolTipIcon.Info);
        }
        known=new HashSet<string>(rows.Select(r=>r.device+r.id));
        tray.Text="Link · "+rows.Count(r=>r.status=="unread")+" 份未读";
        view.CoreWebView2.PostWebMessageAsJson(snap);
    }
    string launched="";
    static ProcessStartInfo Reader(string path){
        var ext=Path.GetExtension(path).ToLowerInvariant();
        string[] tools=ext==".xlsx"||ext==".xls"?new[]{"excel.exe","et.exe"}:
            ext==".docx"||ext==".doc"?new[]{"winword.exe","wps.exe"}:new string[0];
        foreach(string tool in tools){
            var key=@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+tool;
            var app=Microsoft.Win32.Registry.GetValue(key,"",null) as string;
            if(String.IsNullOrEmpty(app))continue;
            app=app.Trim('"');
            if(Path.IsPathRooted(app)&&!app.StartsWith(@"\\")&&File.Exists(app)&&
                tools.Contains(Path.GetFileName(app),StringComparer.OrdinalIgnoreCase))
                return new ProcessStartInfo(app,"\""+path+"\""){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(app)};
        }
        return new ProcessStartInfo(path){UseShellExecute=true,Verb="open",WorkingDirectory=Environment.SystemDirectory};
    }
    void Launch(string path){
        var action=Reader(path);
        if(verify){launched=path;return;}
        var started=Process.Start(action);if(started!=null)started.Dispose();
    }
    async void Receive(string json){
        try{
            var m=Link.Parse<Dictionary<string,object>>(json);
            Func<string,string> get=k=>m.ContainsKey(k)?Convert.ToString(m[k]):"";
            string act=get("action"),device=get("device"),id=get("id");
            if(Link.Demo)Link.Check(new[]{"ready","folder","open","locate","unread"}.Contains(act),"体验模式不联网");
            switch(act){
            case "ready":ready=true;last=null;break;
            case "open":link.Find(device).OpenDocument(id,Launch);break;
            case "locate":
                var row=link.Find(device).Rows("inbox").Single(r=>r.id==id);
                Link.Check(row.path!=null&&File.Exists(row.path),"文件已移动或被隔离");
                Process.Start("explorer.exe","/select,\""+row.path+"\"");break;
            case "folder":
                var f=device==""?Link.ArchiveRoot:link.Find(device).Inbox;Link.EnsureFolder(f);
                Process.Start("explorer.exe","\""+f+"\"");break;
            case "unread":link.Find(device).Mark(id,false);break;
            case "join":
                var from=new Link.Card(Link.Compact(get("code")),false);
                if(from.Dynamic)link.InitAuto(!from.Server,get("ip"));else link.Init(!from.Server,get("ip"));
                StartNetwork();link.Add(from.Code,get("label"));Clipboard.SetText(link.Me.Code);Toast("已添加，已复制本机码，请回发给对方");break;
            case "init":
                if(get("dynamic")=="True")link.InitAuto(get("role")=="listen",get("ip"));else link.Init(get("role")=="listen",get("ip"));
                StartNetwork();break;
            case "pair":link.Add(get("code"),get("label"));Toast("已添加设备");break;
            case "copy":Clipboard.SetText(link.Me.Code);Toast("已复制本机公开码");break;
            case "remove":link.Remove(device);break;
            case "send":
                using(var dlg=new OpenFileDialog()){if(dlg.ShowDialog(this)==DialogResult.OK){var peer=link.Find(device);string path=dlg.FileName;await Task.Run(()=>peer.Queue(path));Toast("已加入发送队列");}}break;
            default:throw new ArgumentException("未知请求");
            }
            RefreshData();
        }catch(Exception ex){Toast(ex.GetBaseException().Message);}
    }
    async Task Verify(){
        var c=view.CoreWebView2;
        for(int i=0;i<50&&!ready;i++)await Task.Delay(200);
        Link.Check(ready,"WebView 未加载");
        await Task.Delay(650);
        var n=await c.ExecuteScriptAsync("document.querySelectorAll('.filename button').length");
        Link.Check(n=="3","文件行数 "+n);
        using(var f=File.Create("界面.png"))await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
        await c.ExecuteScriptAsync("document.querySelectorAll('.row')[2].click()");
        await Task.Delay(200);
        Link.Check(link.All("inbox").All(r=>r.status=="unread"),"选择行不应已读");
        await c.ExecuteScriptAsync("document.querySelector('.filename button').click()");
        await Task.Delay(600);
        Link.Check(File.Exists(launched)&&link.All("inbox").Count(r=>r.status=="read")==1,"点击打开");
        foreach(var ext in new[]{".xlsx",".docx"}){
            await c.ExecuteScriptAsync("document.querySelectorAll('.filename button').forEach(b=>{if(b.textContent.endsWith('"+ext+"'))b.click()})");
            await Task.Delay(250);
            Link.Check(Path.GetExtension(launched)==ext&&File.Exists(launched),"文档路径");
        }
        await c.ExecuteScriptAsync("document.querySelector('.peer').click()");
        await Task.Delay(150);
        Link.Check(await c.ExecuteScriptAsync("document.querySelectorAll('.filename button').length")=="1","筛选");
        poll.Stop();
        var paired=await c.ExecuteScriptAsync(@"(()=>{
            state={...state,server:false,code:'test',demo:false};
            go(2);
            if(!state.peers.length||!Array.from(document.querySelectorAll('.guide button')).some(b=>b.textContent==='添加设备'))return false;
            state={...state,code:'',demo:false,peers:[],ips:['192.168.143.42']};
            go(2);
            document.querySelector('.guide button').click();
            let captured=null;
            window.finish=x=>captured=x;
            $('code').value='sample';
            $('alias').value='Sample';
            document.querySelector('#modal .primary').click();
            return captured.action==='join'&&captured.code==='sample'&&captured.ip==='192.168.143.42'&&captured.label==='Sample';
        })()");
        Link.Check(paired=="true","简化配对按钮异常");
        File.WriteAllText("ui-check.log","PASS WebView2 multi-dial add button, join, click, open dispatch (mock), read and filter\n"+Reader("sample.docx").FileName+"\n"+Reader("sample.xlsx").FileName);
        Close();
    }
    [STAThread]static void Main(string[] args){
        bool test=args.Contains("--verify");minimized=args.Contains("--tray");
        Link.Demo=test||args.Contains("--demo")||Application.ExecutablePath.Contains("体验");
        string tmp=null;
        if(test){tmp=Path.Combine(Path.GetTempPath(),"LinkView-"+Link.Token());Link.Base=tmp;Link.Testing=true;}
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        try{
            bool first;
            string name=@"Local\LinkWindow-"+Link.Hash(Link.Utf.GetBytes(Link.Home()));
            using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,name,out first)){
                if(!first){if(!minimized)wake.Set();return;}
                using(var window=new Window(test)){
                    window.poll.Tick+=(s,e)=>{if(wake.WaitOne(0))window.Reveal();};
                    Application.Run(window);
                }
            }
        }
        finally{if(test&&Directory.Exists(tmp)){
                for(int i=0;i<20;i++)try{Directory.Delete(tmp,true);break;}catch(IOException){Thread.Sleep(150);}catch(UnauthorizedAccessException){Thread.Sleep(150);}
            }}
    }
}
