#if !TEST
#error Compile with TEST and /main:Audit using run.ps1
#endif
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

// Small test hooks for storage and consumer methods shared by the GUI and CLI.
partial class Link {
    internal int ProbeResume(Item item) { return Resume(item); }
    internal string ProbeClaim(string source) {
        Consume(new[]{"subscribe","--consumer","audit","--from",source,"--start","all"});
        var result=Consume(new[]{"claim","--consumer","audit"});
        return Parse<Dictionary<string,object>>(Json(result))["id"].ToString();
    }
}

class Audit {
    static int passed,failed;
    static readonly byte[] data=Link.Utf.GetBytes("sample");
    static void Require(bool condition,string reason) {
        if(!condition)throw new Exception(reason);
    }
    static Link.Item Item(string name) {
        return new Link.Item{id=Guid.NewGuid().ToString("D"),name=name,
            size=data.Length,sha256=Link.Hash(data)};
    }
    static Link.Item Receive(Link peer,string name) {
        var item=Item(name);
        peer.Store(item,data,true);
        return item;
    }
    static void Case(string title,Action<Link,Link> test) {
        var dir=Path.Combine(Path.GetTempPath(),"LA-"+Link.Token());
        Directory.CreateDirectory(dir);
        Link.Base=dir;
        try {
            var a=new Link(Path.Combine(dir,"a"),true);
            var b=new Link(Path.Combine(dir,"b"),true);
            using(a.Cert)using(b.Cert) {
                a.Init(true,"127.0.0.1");
                var peer=a.Add(b.Init(false,"127.0.0.2"),"reports");
                test(a,peer);
            }
            passed++;
            Console.WriteLine("PASS "+title);
        } catch(Exception ex) {
            failed++;
            Console.WriteLine("FAIL "+title+" | "+ex.GetType().Name+" | "+ex.Message);
        } finally {
            Directory.Delete(dir,true);
        }
    }
    static void Collision(Link peer,bool sameBytes) {
        var item=Item("report.csv");
        var original=Path.Combine(peer.Inbox,item.name);
        var fallback=Path.Combine(peer.Inbox,"report ("+item.id.Substring(0,10)+").csv");
        File.WriteAllText(original,"original");
        File.WriteAllBytes(fallback,sameBytes?data:Link.Utf.GetBytes("other"));
        var before=Link.HashFile(fallback);
        peer.Store(item,data,true);
        peer.Store(item,data,true);
        var row=peer.Rows("inbox").Single();
        Require(File.ReadAllText(original)=="original"&&Link.HashFile(fallback)==before,"local file changed");
        Require(row.path!=original&&row.path!=fallback&&Link.HashFile(row.path)==item.sha256,
            "delivery points to a pre-existing local file");
    }
    static void PullWithDamagedCache(Link server,Link sender) {
        var original=Path.Combine(Link.Base,"small.csv");
        File.WriteAllBytes(original,data);
        var item=sender.Queue(original);
        var client=new Link(Path.Combine(Link.Base,"b"),true);
        using(client.Cert) {
            var receiver=client.Add(server.Me.Code,"sender");
            Require(receiver.ProbeResume(item)==0,"missing initial partial");
            File.WriteAllBytes(Path.Combine(receiver.Box,"partial",item.id,"held.bin"),new byte[Link.Block]);
            var thread=new Thread(()=>server.Run()){IsBackground=true};
            thread.Start();
            try {
                Require(SpinWait.SpinUntil(()=>server.Network.StartsWith("正在接收"),5000),
                    "loopback server did not start: "+server.Network);
                try { receiver.Pull(); }
                catch(InvalidDataException) { /* A rejected transfer must remain pending. */ }
                bool sent=sender.Rows("sent").Any(x=>x.id==item.id);
                var row=receiver.Rows("inbox").SingleOrDefault(x=>x.id==item.id);
                bool verified=row!=null&&File.Exists(row.path)&&Link.HashFile(row.path)==item.sha256;
                bool retained=sender.Rows("pending").Any(x=>x.id==item.id&&File.Exists(x.path));
                Require(verified&&sent&&!retained,
                    "sent="+sent+" inboxRecord="+(row!=null)+" receiverVerified="+verified+" pendingPayload="+retained);
            } finally {
                server.Stop=true;
                thread.Join();
            }
        }
    }
    static int Main() {
        Link.Testing=true;
        Case("same ID replay and distinct IDs with same name",(node,p)=>{
            var item=Receive(p,"daily.json");
            p.Mark(item.id,true);
            p.Store(item,data,true);
            Receive(p,item.name);
            var rows=p.Rows("inbox");
            Require(rows.Count==2&&rows.Select(x=>x.path).Distinct().Count()==2&&
                rows.Single(x=>x.id==item.id).status=="read","deduplication or read state lost");
        });
        Case("same ID with different content is rejected",(node,p)=>{
            var item=Receive(p,"daily.json");
            bool rejected=false;
            try { p.Store(item,Link.Utf.GetBytes("change"),true); }
            catch(InvalidDataException) { rejected=true; }
            Require(rejected&&Link.HashFile(p.Rows("inbox").Single().path)==Link.Hash(data),"conflict not isolated");
        });
        Case("occupied fallback name with different bytes",(node,p)=>Collision(p,false));
        Case("occupied fallback name with identical bytes",(node,p)=>Collision(p,true));
        Case("missing and held files do not block a valid claim",(node,p)=>{
            Receive(p,"missing.json");
            File.Delete(Path.Combine(p.Inbox,"missing.json"));
            Receive(p,"held.bin");
            var good=Receive(p,"valid.json");
            Require(node.ProbeClaim(p.Device)==good.id,"expected valid.json");
        });
        Case("an invalid historical record does not block new deliveries",(node,p)=>{
            var old=Receive(p,"old.csv");
            var record=Path.Combine(p.Box,"inbox",old.id,"record.json");
            File.WriteAllText(record,"{");
            var valid=Receive(p,"new.csv");
            Require(p.Rows("inbox").Single().id==valid.id,"bad metadata broke listing");
            Require(node.ProbeClaim(p.Device)==valid.id,"bad metadata blocked claim");
            Require(Link.HashFile(Path.Combine(p.Inbox,"new.csv"))==Link.Hash(data),"new file missing");
            Require(File.ReadAllText(record)=="{","damaged record overwritten");
        });
        Case("replay honors an interrupted publication and reserves missing historical names",(node,p)=>{
            var item=Item("existing.csv");
            p.ProbeResume(item);
            var stage=Path.Combine(p.Box,"partial",item.id);
            File.WriteAllBytes(Path.Combine(stage,"held.bin"),data);
            File.WriteAllText(Path.Combine(stage,"publish.txt"),item.name);
            var file=Path.Combine(p.Inbox,item.name);
            File.WriteAllBytes(file,data);
            Require(p.ProbeResume(item)==data.Length&&p.Rows("inbox").Single().path==file,"duplicate on recovery");
            File.Delete(file);
            var next=Receive(p,item.name);
            Require(!File.Exists(file)&&p.Rows("inbox").Single(r=>r.id==next.id).path!=file,"historical path reused");
        });
        Case("interrupted short block is discarded",(node,p)=>{
            var item=Item("small.csv");
            Require(p.ProbeResume(item)==0,"unexpected initial offset");
            File.WriteAllBytes(Path.Combine(p.Box,"partial",item.id,"held.bin"),new byte[3]);
            Require(p.ProbeResume(item)==0,"wrong resume position");
            p.Store(item,data,true);
            Require(Link.HashFile(p.Rows("inbox").Single().path)==item.sha256,"incorrect file");
        });
        Case("oversized partial never returns a position past EOF",(node,p)=>{
            var item=Item("small.csv");
            p.ProbeResume(item);
            File.WriteAllBytes(Path.Combine(p.Box,"partial",item.id,"held.bin"),new byte[Link.Block]);
            try {
                int offset=p.ProbeResume(item);
                Require(offset>=0&&offset<item.size,"offset="+offset+" size="+item.size);
            } catch(InvalidDataException) { /* Explicit rejection is safe too. */ }
        });
        Case("loopback pull never acknowledges a missing delivery",PullWithDamagedCache);
        Case("re-pair using a new label after the old label was reused",(node,p)=>{
            var old=Receive(p,"keep.csv");
            node.Remove(p.Device);
            var other=new Link(Path.Combine(Link.Base,"c"),true);
            using(other.Cert)node.Add(other.Init(false,"127.0.0.3"),p.Label);
            var restored=node.Add(p.Peer.Code,"original");
            restored=new Link(node.Root,true).Find(p.Device);
            Require(restored.Label=="original"&&restored.Inbox==p.Inbox,"label or archive changed after restart");
            Require(restored.Rows("inbox").Single().id==old.id&&
                Link.HashFile(restored.Rows("inbox").Single().path)==old.sha256,"history lost");
        });
        Case("serialize a large inbox using the CLI row format",(node,p)=>{
            Receive(p,"report.json");
            var sample=p.Rows("inbox").Single();
            // Only the serialized size matters. Avoid seeding thousands of files.
            var rows=Enumerable.Repeat(sample,8000).ToArray();
            Require(Link.Json(rows).EndsWith("]"),"incomplete JSON");
        });
        Console.WriteLine("Summary: {0} passed, {1} failed",passed,failed);
        return failed==0?0:1;
    }
}
