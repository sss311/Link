using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

partial class Link {
    public class Item {
        public string id,name,sha256,created,saved;
        public int size;
    }
    public static string Json(object x){return new JavaScriptSerializer{RecursionLimit=10,MaxJsonLength=int.MaxValue}.Serialize(x);}
    public static T Parse<T>(string x){return new JavaScriptSerializer{RecursionLimit=10}.Deserialize<T>(x);}
    public static string Token(){return Guid.NewGuid().ToString("N");}
    public static void Valid(Item i){
        Guid g;
        Check(i!=null&&Guid.TryParseExact(i.id,"D",out g)&&i.size>0&&i.size<=Max,"仅支持非空文件，上限 512 MiB");
        Check(i.name!=null&&Regex.IsMatch(i.name,@"\A[\p{L}\p{N}_-][\p{L}\p{N}_. ()-]{0,75}\.[A-Za-z0-9]{1,10}\z")
          && !Regex.IsMatch(i.name,@"(?i)\A(?:con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]) *\.") && !i.name.Contains(".."),"文件名不支持");
        Check(i.sha256==null||Regex.IsMatch(i.sha256,@"\A[A-Fa-f0-9]{64}\z"),"无效摘要");
    }
    public static bool Held(Item i){
        return !Regex.IsMatch(i.name,@"(?i)\.(csv|xlsx|xls|txt|json|pdf|docx|doc|png|jpg|jpeg)\z");
    }
    string Folder(string bucket,string id){
        Guid g;Check(Guid.TryParseExact(id,"D",out g),"无效编号");
        return Path.Combine(Box,bucket,g.ToString("D"));
    }
    static Item Meta(string d){return Parse<Item>(File.ReadAllText(Path.Combine(d,"record.json"),Utf));}
    string Payload(string d,Item i){
        if(i.saved==null)return Path.Combine(d,Held(i)?"held.bin":"data-"+i.name);
        Check(Path.GetFileName(i.saved)==i.saved && Path.GetExtension(i.saved)==Path.GetExtension(i.name),"文件索引异常");
        return Path.Combine(Inbox,i.saved);
    }
    public IEnumerable<string> Dirs(string bucket){
        return Directory.GetDirectories(Path.Combine(Box,bucket)).Where(p=>!Path.GetFileName(p).StartsWith(".")).OrderByDescending(p=>Directory.GetCreationTimeUtc(p));
    }
    const long Capacity=2L*1024*1024*1024;
    void Reserve(int length){
        var files=new DirectoryInfo(Box).GetFiles("*",SearchOption.AllDirectories);
        long used=files.Sum(f=>f.Length)+new DirectoryInfo(Inbox).GetFiles().Sum(f=>f.Length);
        Check(used+length<=Capacity,"收发区超过每台设备 2 GiB 限制");
    }
    public Item Queue(string path,string deliveryId=null){
        var f=new FileInfo(path);
        Check(!f.FullName.StartsWith(@"\\")&&new DriveInfo(Path.GetPathRoot(f.FullName)).DriveType==DriveType.Fixed&&f.Exists&&f.Length>0&&f.Length<=Max&&(f.Attributes&FileAttributes.ReparsePoint)==0,"请选择本地非空文件，最大 512 MiB");
        var i=new Item{id=deliveryId??Guid.NewGuid().ToString(),size=(int)f.Length,name=f.Name};
        Valid(i);
        using(var gate=new System.Threading.Mutex(false,@"Local\LinkQueue-"+Hash(Utf.GetBytes(Box)))){
            try{gate.WaitOne();}catch(System.Threading.AbandonedMutexException){}
            try{
                if(deliveryId!=null){
                    Check(Guid.Parse(i.id).ToString("D")==i.id,"--id 使用小写 UUID，含横线");
                    Item existing=null;
                    try{existing=Meta(Folder("pending",i.id));}
                    catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
                    if(existing==null&&Directory.Exists(Folder("sent",i.id)))existing=Meta(Folder("sent",i.id));
                    if(existing!=null){i.sha256=HashFile(f.FullName);Match(existing,i);return existing;}
                }
                Reserve(i.size);
                var tmp=Path.Combine(Box,"pending","."+Token());
                Directory.CreateDirectory(tmp);
                try{
                    var target=Payload(tmp,i);
                    using(var input=File.OpenRead(f.FullName))
                    using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        Check(input.Length==i.size,"文件大小已变化");
                        input.CopyTo(output);output.Flush(true);
                    }
                    i.sha256=HashFile(target);i.created=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    WriteOnce(Path.Combine(tmp,"record.json"),Utf.GetBytes(Json(i)));
                    Directory.Move(tmp,Folder("pending",i.id));return i;
                }finally{if(Directory.Exists(tmp))Directory.Delete(tmp,true);}
            }finally{gate.ReleaseMutex();}
        }
    }
    string Stage(Item i){return Folder("partial",i.id);}
    string Part(Item i){return Path.Combine(Stage(i),"held.bin");}
    static void Match(Item prior,Item i){
        Check(prior.name==i.name&&prior.size==i.size&&prior.sha256==i.sha256,"编号冲突或文件已变更");
    }
    // Only a fully verified, published delivery earns a final receipt.
    int Resume(Item i){
        Valid(i);Check(i.sha256!=null,"缺少摘要");
        i.saved=null;i.sha256=i.sha256.ToUpperInvariant();
        string final=Folder("inbox",i.id);
        if(Directory.Exists(final)){Match(Meta(final),i);return i.size;}
        string d=Stage(i), record=Path.Combine(d,"record.json");
        if(!File.Exists(record)){
            Reserve(i.size);
            Check(Dirs("partial").Take(64).Count()<64,"未完成收件数量过多");
            Directory.CreateDirectory(d);
            i.created=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            WriteOnce(record,Utf.GetBytes(Json(i)));
        }
        Match(Meta(d),i);
        var file=new FileInfo(Part(i));
        if(!file.Exists)return 0;
        // An oversized cache cannot establish a valid block boundary or a receipt.
        if(file.Length>i.size){File.Delete(file.FullName);return 0;}
        if(file.Length==i.size)return Publish(i);
        int n=(int)(file.Length/Block)*Block;
        if(file.Length!=n)using(var f=File.Open(file.FullName,FileMode.Open,FileAccess.Write)){f.SetLength(n);}
        return n;
    }
    int Append(Item i,int offset,byte[] bytes){
        Check(offset>=0&&offset<i.size&&bytes.Length==Math.Min(Block,i.size-offset),"分块大小异常");
        Reserve(bytes.Length);
        using(var f=new FileStream(Part(i),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None)){
            Check(f.Length==offset,"续传位置不匹配");
            f.Position=offset;f.Write(bytes,0,bytes.Length);f.Flush(true);
        }
        int n=offset+bytes.Length;
        return n==i.size?Publish(i):n;
    }
    // Only history enumeration may skip broken metadata. Never bypass validation
    // of the actual ID being resumed, signed for, opened or sent.
    Item HistoryItem(string dir,string bucket){
        try{
            var item=Meta(dir);
            Valid(item);
            Check(item.sha256!=null&&item.created!=null&&Guid.Parse(item.id).ToString("D")==Path.GetFileName(dir),"文件索引不一致");
            Check((item.saved!=null)==(bucket=="inbox"&&!Held(item)),"归档路径异常");
            Payload(dir,item);
            return item;
        }catch(Exception e){
            if(!(e is IOException||e is InvalidDataException||e is ArgumentException||
                                 e is InvalidOperationException||e is FormatException||e is UnauthorizedAccessException))throw;
            Log("跳过异常记录 "+bucket+"/"+Path.GetFileName(dir)+" "+e.Message);
            return null;
        }
    }
    string FreeName(Item item){
        var taken=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var dir in Dirs("inbox").Concat(Dirs("partial"))){
            if(String.Equals(dir,Stage(item),StringComparison.OrdinalIgnoreCase))continue;
            var marker=Path.Combine(dir,"publish.txt");
            if(File.Exists(marker)){
                try{taken.Add(File.ReadAllText(marker,Utf));continue;}
                catch(ArgumentException){}
            }
            if(Path.GetFileName(Path.GetDirectoryName(dir))=="inbox"){
                var old=HistoryItem(dir,"inbox");
                if(old!=null)taken.Add(old.saved);
            }
        }
        string name=item.name;
        for(int n=1;;n++){
            var path=Path.Combine(Inbox,name);
            if(!taken.Contains(name)&&!File.Exists(path)&&!Directory.Exists(path))return name;
            name=Path.GetFileNameWithoutExtension(item.name)+" ("+item.id.Substring(0,10)+
                (n==1?"":"-"+n)+")"+Path.GetExtension(item.name);
        }
    }
    int Publish(Item i){
        var d=Stage(i);var src=Part(i);
        if(HashFile(src)!=i.sha256){File.Delete(src);throw new InvalidDataException("摘要不符，重新接收");}
        var meta=Meta(d);Match(meta,i);
        if(!Held(i)){
            EnsureFolder(Inbox);
            var marker=Path.Combine(d,"publish.txt");
            // Reuse a persisted publication only on recovery, never just because
            // an independently owned file has the same digest.
            while(true){
                bool recovering=File.Exists(marker);
                if(!recovering)WriteOnce(marker,Utf.GetBytes(FreeName(i)));
                meta.saved=File.ReadAllText(marker,Utf);
                string dst=Payload(d,meta);
                if(recovering&&File.Exists(dst)&&(File.GetAttributes(dst)&FileAttributes.ReparsePoint)==0&&HashFile(dst)==i.sha256)break;
                if(File.Exists(dst)||Directory.Exists(dst)){File.Delete(marker);continue;}
                string tmp=Path.Combine(Inbox,"."+Token()+".part");
                try{
                    File.Copy(src,tmp);
                    try{File.Move(tmp,dst);}
                    catch(IOException){
                        if(!File.Exists(dst)&&!Directory.Exists(dst))throw;
                        File.Delete(marker);continue;
                    }
                }finally{if(File.Exists(tmp))File.Delete(tmp);}
                Check((File.GetAttributes(dst)&FileAttributes.ReparsePoint)==0&&HashFile(dst)==i.sha256,"归档文件有冲突");
                break;
            }
            var update=Path.Combine(d,Token()+".tmp");
            WriteOnce(update,Utf.GetBytes(Json(meta)));
            File.Replace(update,Path.Combine(d,"record.json"),null);
        }
        var final=Folder("inbox",i.id);
        Directory.Move(d,final);
        if(!Held(i))File.Delete(Path.Combine(final,"held.bin"));
        return i.size;
    }
    public void Store(Item i,byte[] bytes,bool incoming){
        Check(incoming&&bytes.Length==i.size&&i.size<=Block,"示例数据异常");
        i.sha256=Hash(bytes);if(Resume(i)==0)Append(i,0,bytes);
    }
    public class Row {
        public string id,name,sha256,created,status,path,device,source;
        public int size;
    }
    public List<Row> Rows(string bucket){
        var rows=new List<Row>();
        foreach(var dir in Dirs(bucket)){
            try{
                var i=HistoryItem(dir,bucket);if(i==null)continue;
                bool held=Held(i);
                string state=bucket!="inbox"?bucket:held?"held":File.Exists(Path.Combine(dir,"read"))?"read":"unread";
                rows.Add(new Row{device=Device,source=Label,id=i.id,name=i.name,sha256=i.sha256,created=i.created,size=i.size,status=state,path=held||bucket=="sent"?null:Payload(dir,i)});
            }catch(DirectoryNotFoundException){}catch(FileNotFoundException){}
        }return rows;
    }
    public void Mark(string id,bool read){
        var dir=Folder("inbox",id);Check(!Held(Meta(dir)),"隔离文件不可操作");
        string flag=Path.Combine(dir,"read");
        if(read)File.WriteAllText(flag,"1");else File.Delete(flag);
    }
    public void OpenDocument(string id,Action<string> open){
        var dir=Folder("inbox",id);var i=Meta(dir);Valid(i);
        Check(!Held(i)&&i.saved!=null,"此文件不能直接打开");
        EnsureFolder(Inbox);
        var path=Payload(dir,i);
        Check(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"文件已移走或为链接");
        open(path);Mark(id,true);
    }
    void Delivered(string d,Item i){
        string sent=Folder("sent",i.id);
        Directory.Move(d,sent);File.Delete(Payload(sent,i));
    }
}
