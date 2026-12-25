#if !LAB07 || !TEST
#error Only for an isolated test profile
#endif
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Collections.Generic;

partial class Link {
    // Fixed exercises only. The remote side cannot choose a command, path or native thread.
    static void Exercise(string session,string text){
        Check(Regex.IsMatch(session??"", @"\A[A-Za-z0-9_-]{1,48}\z"),"Invalid session");
        Check(Regex.IsMatch(text??"", @"\A(remember [A-Z0-9]{6,24}|recall)\z"),"Only memory exercises allowed");
    }
    static Job RouteSubmission(Ledger db,string device,Job previous){
        var seen=new HashSet<string>();
        for(int i=2;i<args.Length;i+=2){
            Check(new[]{"--worker","--session","--text","--id"}.Contains(args[i])&&seen.Add(args[i]),"Invalid lab option");
            Arg(i+1);
        }
        var id=Opt("--id",Token());
        var worker=Opt("--worker",previous!=null&&!IsLegacy(previous)?"codex":"workbuddy");
        Check(worker=="codex"||worker=="workbuddy","Unknown worker");
        Check(previous==null||(worker=="workbuddy")==IsLegacy(previous),"Cannot change worker");
        var alias=Opt("--session",previous==null?id:previous.session);
        if(worker=="codex"){
            Exercise(alias,Opt("--text"));
            Check(previous==null||previous.session==alias,"Cannot change session");
        }else Check(!Has("--session"),"WorkBuddy owns its session");
        return Submit(db,device,new Packet{kind=worker=="codex"?"codex07":"submit",
            id=id,session=worker=="codex"?alias:null,parent=previous==null?null:previous.id,
            text=Opt("--text"),files=new Attachment[0]});
    }
    static bool Allowed(Ledger db,string device){
        return Trusted(db,device)&&db.Get("codex-grant:"+device)==Grant(device);
    }
    static void AcceptCodex(Ledger db,string device,Packet p){
        Check(Allowed(db,device),"No Codex grant");
        VerifyContent(p);Exercise(p.session,p.text);
        Check(p.files.Length==0&&p.expected==null&&db.Get("job:"+p.id)==null,"Invalid lab packet");
        db.Put("input:"+p.id,Encode(p));
        Change(db,new Job{id=p.id,device=device,session=p.session,role="worker",created=Now,files=new string[0]},"QUEUED");
    }
    static string Slot(Job j){return j.device+":"+j.session;}
    static string ThreadKey(Job j){return "lab-thread:"+Grant(j.device)+":"+Slot(j);}
    object CodexCommand(Ledger db){
        var op=Arg(1);
        if(op=="allow"){
            string device=Resolve(Arg(2)).Device;
            Check(CanClaim(db,device),"Dev trust required first");
            db.Put("codex-grant:"+device,Grant(device));
            return new{device,enabled=true};
        }
        // Ledger begins IMMEDIATE. Recompute the eligible heads on every claim.
        var jobs=Jobs(db).Where(x=>!IsLegacy(x)&&x.role=="worker").ToArray();
        var busy=jobs.Where(x=>new[]{"RUNNING","INTERRUPTED"}.Contains(x.state)).ToArray();
        var ready=jobs.Where(x=>x.state=="QUEUED").GroupBy(Slot).Select(g=>g.First())
            .Where(x=>!busy.Any(b=>Slot(b)==Slot(x))&&CanClaim(db,x.device)&&Allowed(db,x.device)).ToArray();
        if(op=="status")return new{ready=ready.Select(x=>new{x.id,x.device,x.session}).ToArray(),
            busy=busy.Select(x=>new{x.id,x.device,x.session,x.state}).ToArray(),
            queued=jobs.Count(x=>x.state=="QUEUED")};
        var j=JobFor(db,Arg(2));
        Check(!IsLegacy(j)&&j.role=="worker"&&Allowed(db,j.device),"Not an authorized Codex job");
        if(op=="claim"){
            Check(busy.Length<3&&ready.Any(x=>x.id==j.id),"Unavailable session or slot");
            var p=Decode<Packet>(db.Get("input:"+j.id));
            Exercise(j.session,p.text);
            Change(db,j,"RUNNING");
            return new{j.id,j.device,j.session,p.text,thread=db.Get(ThreadKey(j))};
        }
        Check(j.state=="RUNNING","No active claim");
        if(op=="interrupt"){Change(db,j,"INTERRUPTED");return j;}
        Check(op=="complete"||op=="fail","Unknown operation");
        if(j.cancel){Change(db,j,"CANCELLED");return j;}
        bool ok=op=="complete";
        string text=ok?Arg(4):"Codex exercise failed";
        if(ok){
            Guid g;
            string thread=Arg(3),old=db.Get(ThreadKey(j));
            Check(Guid.TryParseExact(thread,"D",out g)&&(old==null||old==thread),"Thread mismatch");
            Check(Regex.IsMatch(text,@"\A[A-Z0-9]{6,24}\z"),"Unexpected result");
            db.Put(ThreadKey(j),thread);
        }
        Out(db,j.device,new Packet{kind="result",id=j.id,state=ok?"COMPLETED":"FAILED",text=text,files=new Attachment[0]});
        j.state="DELIVERING";Save(db,j);return j;
    }
}
