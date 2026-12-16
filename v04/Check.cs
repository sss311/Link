using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Threading;
using System.Net.Sockets;
class Test{
    static void Assert(bool ok,string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);}
    static Link Node(string n,bool server){
        var l=new Link(Path.Combine(Link.Base,n),true);
        l.Init(server,"127.0.0.1");return l;
    }
    static int Main(){
        var root=Path.Combine(Path.GetTempPath(),"Link03-"+Link.Token());Link.Base=root;
        
        try{
            Directory.CreateDirectory(root);
            var left=new Link(Path.Combine(root,"left"),true);var right=new Link(Path.Combine(root,"right"),true);
            left.InitAuto(true,"192.168.143.42");right.InitAuto(false,"192.168.143.20");
            var dynamicPeer=right.Add(left.Me.Code,"auto");
            dynamicPeer.MockMask=IPAddress.Parse("255.255.255.0");
            dynamicPeer.MockLocal=IPAddress.Parse("192.168.143.89");
            dynamicPeer.MockRemote=IPAddress.Parse("192.168.143.99");
            dynamicPeer.FailedAddress=true;dynamicPeer.RefreshLan(true);
            Assert(dynamicPeer.Peer.IP.Equals(dynamicPeer.MockRemote)&&dynamicPeer.Me.IP.Equals(dynamicPeer.MockLocal),"simulated DHCP renew both endpoints");
            Assert(!dynamicPeer.SourceOk(IPAddress.Parse("192.168.144.99")),"reject off subnet");
            var a=Node("A",true);var b=Node("B",false);var e=Node("E",false);
            var bp=a.Add(b.Me.Code,"B");var ep=a.Add(e.Me.Code,"E");
            var ba=b.Add(a.Me.Code,"A");var ea=e.Add(a.Me.Code,"A");
            string f=Path.Combine(root,"file.xlsx");
            File.WriteAllText(f,"B data");var one=ba.Queue(f);
            File.WriteAllText(f,"E data");ea.Queue(f);
            File.WriteAllText(f,"B update");ba.Queue(f);
            File.WriteAllText(f,"for E");ep.Queue(f);
            a.Log=x=>{};
            var thread=new Thread(()=>a.Run()){IsBackground=true};thread.Start();Thread.Sleep(500);
            try{
                Exception err=null;
                var t=new Thread(()=>{try{ba.Cycle();}catch(Exception ex){err=ex;}});
                t.Start();ea.Cycle();t.Join();if(err!=null)throw err;
                Assert(a.All("inbox").Count()==3&&a.Devices.Count()==2,"concurrent senders");
                Assert(File.ReadAllText(Path.Combine(ep.Inbox,"file.xlsx"))=="E data"&&bp.Inbox!=ep.Inbox&&Directory.GetFiles(bp.Inbox).Length==2,"separate folders, no overwrite");
                Assert(!ba.Rows("inbox").Any()&&File.ReadAllText(ea.Rows("inbox").Single().path)=="for E","isolated outbound");
                var spy=Node("spy",false);var client=spy.Add(a.Me.Code,"A");bool blocked=false;
                try{client.Cycle();}catch{blocked=true;}Assert(blocked,"unknown client");
                Assert(a.All("inbox").All(r=>r.status=="unread"),"unread on arrival");
                try{bp.OpenDocument(one.id,p=>{throw new IOException("no association");});}catch(IOException){}
                Assert(a.All("inbox").All(r=>r.status=="unread"),"failed open stays unread");
                bp.OpenDocument(one.id,p=>Assert(File.ReadAllText(p)=="B data","open correct file"));
                Assert(new Link(a.Root,true).All("inbox").Count(r=>r.status=="read")==1,"one read persisted after restart");
                bp.Mark(one.id,false);
                Assert(a.All("inbox").All(r=>r.status=="unread"),"undo read");
                var bytes=new byte[Link.Block*6+123];new Random(1216).NextBytes(bytes);
                var large=Path.Combine(root,"large.csv");File.WriteAllBytes(large,bytes);
                var up=ba.Queue(large);var down=bp.Queue(large);File.Delete(large);
                int pushed=0,pulled=0;
                ba.Progress=(kind,count)=>{if(kind=="push")pushed++;else pulled++;if(count==2*Link.Block)throw new IOException("simulated loss");};
                try{ba.Cycle();}catch(IOException){}
                Assert(pushed==2&&pulled==2&&!bp.Rows("inbox").Any(r=>r.id==up.id)&&!ba.Rows("inbox").Any(),"both directions interrupted after 4 MiB, partial hidden");
                a.Stop=true;thread.Join();
                a=new Link(a.Root,true);bp=a.Find(bp.Device);ep=a.Find(ep.Device);
                thread=new Thread(()=>a.Run()){IsBackground=true};thread.Start();Thread.Sleep(500);
                var again=new Link(b.Root,true).Find(ba.Device);
                int firstUp=0,firstDown=0;
                again.Progress=(kind,count)=>{if(kind=="push"&&firstUp==0)firstUp=count;if(kind=="pull"&&firstDown==0)firstDown=count;};
                again.Cycle();
                Assert(firstUp==3*Link.Block&&firstDown==3*Link.Block,"restart resumes both at byte 4194304");
                Assert(Link.HashFile(bp.Rows("inbox").Single(r=>r.id==up.id).path)==up.sha256&&Link.HashFile(again.Rows("inbox").Single(r=>r.id==down.id).path)==down.sha256,"12 MiB+123 source removed, SHA-256 both directions");
                Assert(!again.Rows("pending").Any()&&!bp.Rows("pending").Any(),"signed-in peer receipts clear queues");
                File.WriteAllText(f,"lost response");var lost=again.Queue(f);
                again.Progress=(kind,count)=>{throw new IOException("lost ack");};
                try{again.Cycle();}catch(IOException){}
                Assert(again.Rows("pending").Count==1,"lost final response keeps sender queued");
                again.Progress=delegate{};again.Cycle();
                Assert(!again.Rows("pending").Any()&&bp.Rows("inbox").Count(r=>r.id==lost.id)==1,"replay after lost response does not duplicate");
                File.WriteAllText(f,"hash mismatch");var bad=again.Queue(f);
                string cache=Path.Combine(again.Box,"pending",bad.id,"data-"+bad.name);
                File.WriteAllText(cache,"HASH MISMATCH");
                try{again.Cycle();}catch(InvalidDataException err400){if(!err400.Message.Contains("400"))throw;}
                Assert(!bp.Rows("inbox").Any(r=>r.id==bad.id)&&again.Rows("pending").Any(),"wrong hash never published");
                File.WriteAllText(cache,"hash mismatch");again.Cycle();
                Assert(bp.Rows("inbox").Any(r=>r.id==bad.id),"retry after bad data");
                if(Environment.GetEnvironmentVariable("LINK_LIMIT_TEST")=="1"){
                    var max=Path.Combine(root,"max.csv");
                    using(var tmp=File.Create(max))tmp.SetLength(Link.Max+1L);
                    bool tooLarge=false;
                    try{again.Queue(max);}catch(InvalidDataException){tooLarge=true;}
                    Assert(tooLarge,"reject 512 MiB + 1");
                    using(var tmp=File.Create(max))tmp.SetLength(Link.Max);
                    var edge=again.Queue(max);File.Delete(max);again.Cycle();
                    Assert(Link.HashFile(bp.Rows("inbox").Single(r=>r.id==edge.id).path)==edge.sha256,"512 MiB exact, 256 blocks verified");
                }
                a.Remove(ep.Device);blocked=false;try{ea.Cycle();}catch{blocked=true;}
                Assert(blocked&&Directory.GetFiles(ep.Inbox).Length==1,"revoked, archive retained");
                ba.Cycle();Assert(a.Devices.Count()==1,"other peer unaffected");
            }finally{a.Stop=true;thread.Join();}
            return 0;
        }catch(Exception e){Console.WriteLine(e.ToString());return 1;}
        finally{
            for(int attempt=0;attempt<40&&Directory.Exists(root);attempt++){
                try{Directory.Delete(root,true);}catch(IOException){if(attempt==39)throw;Thread.Sleep(250);}
            }
        }
    }
}
