using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace EnvScope
{
    internal static partial class Tests
    {
        sealed class CancelOnBranch:IProgress<Tick> {
            public CancellationTokenSource Stop=new CancellationTokenSource();
            public void Report(Tick item) {if(item.Step=="正在生成副本 B")Stop.Cancel();}
        }
        static void PairedChecks() {
            var root=New("双份复验");
            var v=new Vault(Path.Combine(top,"duo"));
            var scan=new Scanner(v.Home);
            Put(root,"app.py","before");Put(root,"setup.ini","old");
            Put(root,"models/keep.py","skip");
            var good=scan.Read(root,"app.py",off,null);
            Scanner.Keep(good,off,null);
            var card=v.Save(good,"正常生成",off);
            good=v.Open(card.Id);
            Put(root,"app.py","broken");Put(root,"addon.py","new");Put(root,"setup.ini","new");
            var bad=scan.Read(root,"app.py",off,null);
            var marked=Mark(root);
            var changes=Compare.Diff(good,bad);
            var pick=changes.Where(c=>c.Path=="app.py");
            var plan=Plan.Build(bad,pick);
            string copies=Path.Combine(v.Home,"Copies");
            Is(!Directory.Exists(copies)&&Plan.Build(bad,new Change[0]).Reason!="","pair requires explicit choice");
            Reject(()=>Replica.MakePair(v,bad,good,Plan.Build(bad,new Change[0]),off,null),"empty pair");
            Reject(()=>Replica.MakePair(v,bad,bad,plan,off,null),"stale record");
            var huge=Plan.Control(bad);huge.Bytes=Policy.CopyLimit;
            Reject(()=>PairProof.CheckPlan(huge,plan,bad,good),"sum of both copies bounded");
            var stop=new CancelOnBranch();
            Reject(()=>Replica.MakePair(v,bad,good,plan,stop.Stop.Token,stop),"cancel before B after writing A");
            Is(!Directory.EnumerateFileSystemEntries(copies).Any(),"cancel leaves neither half");
            var a=Replica.MakePair(v,bad,good,plan,off,null);
            string folder=v.CopyLocation(a);
            string left=Path.Combine(folder,"A"),right=Path.Combine(folder,"B");
            Is(Directory.GetDirectories(folder).Length==2&&Directory.GetFiles(folder).Length==0,"no extras at pair root");
            Is(File.ReadAllText(Path.Combine(left,"app.py"))=="broken" && File.ReadAllText(Path.Combine(right,"app.py"))=="before","only B restores selected bytes");
            foreach(var sub in new[]{left,right}) {
                Is(File.ReadAllText(Path.Combine(sub,"setup.ini"))=="new"&&File.ReadAllText(Path.Combine(sub,"addon.py"))=="new","other changes retained");
                Is(!Directory.Exists(Path.Combine(sub,"models")),"no models in either branch");
            }
            var originalA=Mark(left);var originalB=Mark(right);
            Is(a.Pair!=null&&a.Status=="等待对照"&&!a.Pair.Supported,"fresh pair state");
            v.RecordAttempt(card,a,null);
            var first=new Vault(v.Home).Attempts(card.Id).Single();
            Is(first.Pair.A.Count==3&&first.Pair.B.Count==3&&first.Pair.Revision==0,"pair persists");
            Reject(()=>v.RecordAttempt(card,first,1),"no single outcome for pair");
            Reject(()=>v.RecordPair(card,first,2,1,true,new CancellationToken(true),null),"cancel postcheck");
            Is(v.Attempts(card.Id).Single().Pair.Revision==0,"cancel does not save conclusion");
            Reject(()=>v.RecordPair(card,first,4,1,true,off,null),"invalid outcome");
            var result=v.RecordPair(card,first,2,1,false,off,null);
            Is(!result.Pair.Supported&&result.Status=="条件待核对","same task explicitly confirmed");
            Reject(()=>v.RecordPair(card,first,2,1,true,off,null),"stale A/B edit");
            result=v.RecordPair(card,result,2,0,true,off,null);
            Is(result.Status=="待测另一份","partial result saved");
            result=v.RecordPair(card,result,2,1,true,off,null);
            Is(result.Pair.Supported && result.Status=="支持所选变化" && result.Pair.Integrity==PairProof.Intact,"matched failure/success observation");
            Is(v.Attempts(card.Id).Single().Pair.Supported&&v.List().Count==1,"pair cannot promote success");
            result=v.RecordPair(card,result,1,2,true,off,null);
            Is(result.Status=="换回后失败"&&!result.Pair.Supported,"opposite result");
            result=v.RecordPair(card,result,1,1,true,off,null);
            Is(result.Status=="未复现"&&!result.Pair.Supported,"both successes");
            result=v.RecordPair(card,result,2,2,true,off,null);
            Is(result.Status=="仍然失败"&&!result.Pair.Supported,"neither works");
            result=v.RecordPair(card,result,3,1,true,off,null);
            Is(result.Status=="无法比较"&&!result.Pair.Supported,"incomparable");
            Same(originalA,left);Same(originalB,right);Same(marked,root);
            string touched=Path.Combine(right,"app.py");
            var stamp=File.GetLastWriteTimeUtc(touched);
            Put(right,"app.py","BEFORE");File.SetLastWriteTimeUtc(touched,stamp);
            result=v.RecordPair(card,result,2,1,true,off,null);
            Is(result.Pair.Integrity==PairProof.Different&&!result.Pair.Supported,"same-size same-time mutation defeats a positive mark");
            Put(right,"app.py","before");Put(left,"unknown.log","extra");
            result=v.RecordPair(card,result,2,1,true,off,null);
            Is(result.Status=="副本有变化"&&!result.Pair.Supported,"unexpected file blocks positive result");
            File.Delete(Path.Combine(left,"unknown.log"));
            Directory.Move(left,Path.Combine(folder,"moved"));
            result=v.RecordPair(card,result,2,1,true,off,null);
            Is(result.Pair.Integrity==PairProof.Unavailable&&!result.Pair.Supported,"missing branch cannot be comparable");
            var mixed=Plan.Build(bad,changes.Where(c=>c.Path!="setup.ini"));
            var second=Replica.MakePair(v,bad,good,mixed,off,null);
            v.RecordAttempt(card,second,null);
            var changed=v.RecordPair(card,second,2,1,true,off,null);
            Is(changed.Pair.Supported&&changed.Pair.Explanation(changed.Changed).Contains("一组"),"multiple changes only support a group");
            string path=v.CopyLocation(second);
            Is(File.Exists(Path.Combine(path,"A/addon.py"))&&!File.Exists(Path.Combine(path,"B/addon.py")),"omission only on side B");
            var single=Replica.Make(v,bad,plan,off,null);
            var attempt=Attempt.FromPlan(plan,single,good,bad);
            v.RecordAttempt(card,attempt,null);v.RecordAttempt(card,attempt,1);
            var all=v.Attempts(card.Id);
            Is(all.Count==3&&all.Count(x=>x.Pair!=null)==2&&all.Single(x=>x.Pair==null).Outcome==1,"old and paired attempts coexist");
            Same(marked,root);
            v.Forget(card);
            Is(Directory.Exists(path)&&Directory.Exists(folder)&&Directory.Exists(single)&&v.Attempts(card.Id).Count==0,"forget leaves both trees and old copy");
            Console.WriteLine("A/B trials OK: "+passed+" cumulative checks");
        }
    }
}
