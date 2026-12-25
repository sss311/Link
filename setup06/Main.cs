using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Drawing;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using Microsoft.Win32;
[assembly: System.Reflection.AssemblyVersion("0.6.2.0")]
partial class Setup {
#if DEV
    static bool Dev=true;
#else
    static bool Dev=false;
#endif
    static string[] args;
    static bool Has(string key){return args.Contains("/"+key,CI);}
    static string Option(string key){
        int i=Array.FindIndex(args,a=>CI.Equals(a,"/"+key));
        if(i<0)return null;
        Require(i+1<args.Length,"缺少路径");return Normalize(args[i+1]);
    }
    static bool silent;
    static void Write(object result){
        using(var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)))output.WriteLine(Json.Serialize(result));
    }
    static string Describe(Instance item){
        if(item==null)return "新安装   ·   请选择空目录。已有便携版可手动选择原目录。";
        if(!item.confirmed)return "无法自动升级   ·   "+item.issue;
        return String.Format("{0}   ·   文件版 {1}  {2}   ·   {3}\n{4}    已配对 {5} 台    待发 {6}    未收全 {7}    未结任务 {8}    待交付 {9}",
          item.source,item.version,item.devVersion==null?"":" / Dev "+item.devVersion,item.running?"运行中":"已退出",
          item.identity?"保留原身份":"未初始化",item.paired,item.pending,item.partial,item.jobs,item.outgoing);
    }
    static string SelectTarget(Instance[] all,string target,bool uninstall,bool upgrade){
        string chosen=null;
        using(var form=new Form{Text="Link   /   安装助手 0.6.2",ClientSize=new Size(685,380),StartPosition=FormStartPosition.CenterScreen,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,Font=new Font("Microsoft YaHei UI",10),BackColor=Color.White}){
            var headline=new Label{Left=28,Top=23,Width=615,Height=42,Text=uninstall?"卸载 Link":Dev?"安装 Link Dev  ·  文件与任务":"安装 Link  ·  文件收发",Font=new Font("Microsoft YaHei UI",17,FontStyle.Bold)};
            var caption=new Label{Left=30,Top=86,Width=630,Height=26,Text="已找到 "+all.Length+" 个候选目录   ·   选中原目录可保留配对和历史"};
            var list=new ComboBox{Left=30,Top=119,Width=520,DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=760};
            var browse=new Button{Left=560,Top=117,Width=92,Height=32,Text="浏览…"};
            var detail=new Label{Left=30,Top=172,Width=623,Height=66,ForeColor=Color.FromArgb(47,64,86)};
            var note=new Label{Left=30,Top=247,Width=620,Height=56,ForeColor=Color.FromArgb(137,75,29)};
            var ok=new Button{Left=486,Top=312,Width=166,Height=42,BackColor=Color.FromArgb(26,91,182),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
            var cancel=new Button{Left=360,Top=312,Width=111,Height=42,Text="取消",DialogResult=DialogResult.Cancel};
            form.Controls.AddRange(new Control[]{headline,caption,list,browse,detail,note,ok,cancel});form.CancelButton=cancel;
            bool switching=false;
            list.SelectedIndexChanged+=delegate{
                string d=(string)list.SelectedItem;
                var r=all.FirstOrDefault(x=>CI.Equals(d,x.path));
                if(r==null&&File.Exists(Join(d,"link-cli.exe")))r=Inspect(d,"手动选择");
                detail.Text=Describe(r);
                switching=r!=null&&(r.edition=="Dev")!=Dev;
                note.Text=uninstall?"将移除程序和任务授权，保留身份、历史和收件。":
                    switching&&!Dev?"切换到普通版将移除任务组件、登录任务和委托授权。":
                    Dev?"文件始终双向收发。新装或从普通版升级不会自动授权委托。":"普通版仅安装文件通信组件。";
                ok.Text=uninstall?"确认卸载":switching?"切换版本":r!=null?"原位更新":"安装";
                ok.Enabled=r==null?!upgrade&&!uninstall:r.confirmed;
            };
            foreach(var r in all)list.Items.Add(r.path);
            if(target==null&&all.Length==0&&!uninstall&&!upgrade)target=Join(Local,@"Programs\LinkDesk");
            if(target!=null){
                if(!list.Items.Contains(target))list.Items.Add(target);
                list.SelectedItem=target;
            }else if(all.Length==1)list.SelectedIndex=0;
            else{ok.Enabled=false;ok.Text="选择目录";detail.Text="请选择要操作的实例，或浏览到旧版所在文件夹。";}
            browse.Click+=delegate{
                using(var dlg=new FolderBrowserDialog{Description="选择原安装目录或新空目录"}){
                    if(dlg.ShowDialog(form)==DialogResult.OK){
                        if(!list.Items.Contains(dlg.SelectedPath))list.Items.Add(dlg.SelectedPath);
                        list.SelectedItem=dlg.SelectedPath;
                    }
                }
            };
            ok.Click+=delegate{
                if(switching&&!uninstall&&MessageBox.Show(form,note.Text+"\n确认切换？","Link",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                chosen=(string)list.SelectedItem;form.Close();
            };
            form.ShowDialog();
        }
        return chosen;
    }
    [STAThread] static int Main(string[] argv){
        args=argv;silent=Has("S")||Has("Detect")||Has("Json");
        try{
            for(int i=0;i<args.Length;i++){
                if(CI.Equals(args[i],"/Dir")||CI.Equals(args[i],"/Scan")){i++;continue;}
                Require(new[]{"/Detect","/Json","/S","/Upgrade","/Switch","/Portable","/Uninstall"}.Contains(args[i],CI),"未知参数 "+args[i]);
            }
            Require(!Has("Json")||Has("Detect")||Has("S"),"请指定 /Detect 或 /S");
            string target=Option("Dir"),extra=Option("Scan");
            Require(!Has("Uninstall")||(!Has("Switch")&&!Has("Upgrade")),"卸载不能与更新参数混用");
            if(silent&&!Has("Detect")&&Has("Uninstall"))Require(target!=null,"静默卸载需要 /Dir 指定实例");
            bool remove=Has("Uninstall"),upgrade=Has("Upgrade");
#if MAINT
            remove=true;
            var self=Application.ExecutablePath;
            if(!Has("Detect")&&CI.Equals(Path.GetFileName(self),"Link-Maintenance.exe")){
                string exe=Join(Path.GetTempPath(),"LinkRemove-"+Guid.NewGuid().ToString("N")+".exe");
                File.Copy(self,exe);
                Process.Start(new ProcessStartInfo(exe,"/Uninstall /Dir \""+Path.GetDirectoryName(self)+"\""+(silent?" /S":"")){UseShellExecute=false,CreateNoWindow=true});
                return 0;
            }
            if(!Has("Detect"))Require(target!=null&&File.Exists(Join(target,"Link-Maintenance.exe"))&&FileHash(self)==FileHash(Join(target,"Link-Maintenance.exe")),"卸载程序与目标不匹配");
            known["Link-Maintenance.exe|"+FileHash(self)]="0.6.2";
            managed.Add("Link-Maintenance.exe");
#endif
            Load();
            Discover(extra);
            if(target!=null)Hint(target,"指定路径");
            var rows=hints.Select(x=>Inspect(x.Key,x.Value)).ToArray();
            var root=Join(Local,"LinkDesk-v03");
            var unresolved=Directory.Exists(root)?Directory.GetDirectories(root).Count(x=>File.Exists(Join(x,"identity.dpapi"))&&!rows.Any(r=>CI.Equals(Profile(r.path),x))):0;
            if(Has("Detect")){
                Write(new{installed=rows.Any(x=>x.confirmed),targetEdition=Dev?"Dev":"Link",instances=rows,unmatchedProfiles=unresolved,warnings});return 0;
            }
            if(!silent){
                Application.EnableVisualStyles();
                if(rows.Length==0&&target==null&&unresolved>0&&MessageBox.Show("发现未定位的历史身份。若有旧版，请点浏览选择旧目录。是否继续？","Link",MessageBoxButtons.YesNo)!=DialogResult.Yes)return 1;
                if(remove&&target!=null){
                    if(MessageBox.Show("卸载 "+target+" ？任务授权将撤销，身份和收件保留。","Link",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 1;
                }else target=SelectTarget(rows,target,remove,upgrade);
                if(target==null)return 1;
            }else if(target==null){
                Require(rows.Length<=1,"发现多个候选，请用 /Dir 指定");
                Require(rows.Length==1||!upgrade&&!remove&&unresolved==0,"未定位到唯一原目录，请用 /Dir 指定");
                target=rows.Length==1?rows[0].path:Join(Local,@"Programs\LinkDesk");
            }
            target=Normalize(target);
            if(!Has("Detect")&&extra!=null&&Option("Dir")==null&&silent)
                Require(CI.Equals(target,extra)||CI.Equals(Path.GetDirectoryName(target),extra),"目标不在扫描范围中，请指定 /Dir");
            if(!silent&&!File.Exists(Join(target,"link-cli.exe"))&&File.Exists(Join(Profile(target),"identity.dpapi"))&&MessageBox.Show("该路径仍有旧身份。确认沿用？","Link",MessageBoxButtons.YesNo)!=DialogResult.Yes)return 1;
            using(var gate=new Mutex(false,@"Local\LinkSetup-"+Key(target))){
                bool own;
                try{own=gate.WaitOne(0);}catch(AbandonedMutexException){own=true;}
                Require(own,"该目录正在更新");
                try{Apply(target,remove,Has("Portable"),!silent||Has("Switch"),upgrade);}
                finally{gate.ReleaseMutex();}
            }
            if(silent)Write(new{ok=true,path=target,edition=remove?"removed":Dev?"Dev":"Link",warnings});
            else{
                MessageBox.Show((remove?"程序已卸载，保留用户数据。":"安装完成。请从原目录启动 Link.exe。\n"+target)+"\n"+String.Join("\n",warnings),"Link");
                if(!remove)Process.Start(new ProcessStartInfo("explorer.exe","\""+target+"\""){UseShellExecute=false});
            }
            return 0;
        }catch(Exception e){
            if(silent)Write(new{ok=false,error=e.Message});else MessageBox.Show(e.Message,"Link",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 2;
        }
    }
}
