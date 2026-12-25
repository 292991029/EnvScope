// Optional lab bridge, not compiled into EnvScope or its standalone test suite.
// Only a predetermined private subtree is addressable. Never launches the app under test.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;

namespace EnvScope
{
    static class Trial
    {
        static readonly CancellationToken token=CancellationToken.None;
        sealed class Progress : IProgress<Tick> {
            readonly System.Diagnostics.Stopwatch timer=System.Diagnostics.Stopwatch.StartNew();
            public void Report(Tick tick) {
                if(timer.ElapsedMilliseconds<8000 && tick.Number>0)return;
                timer.Restart();
                Console.WriteLine("{0} {1} {2}",tick.Step,tick.Number,Util.DataSize(tick.Bytes));
            }
        }
        static void Volume(string session) {
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"volume-"+session);
            Safe.Check(folder);
            string target=Path.Combine(folder,"app");
            var v=new Vault(Path.Combine(folder,"history"));
            var scanner=new Scanner(v.Home);
            var time=System.Diagnostics.Stopwatch.StartNew();
            var progress=new Progress();
            Snapshot preview=scanner.FirstLook(target,null,token,progress);
            if(!preview.Outline)throw new Exception("Expected a preliminary view");
            Console.WriteLine("outline_ms={0} files={1} opened_bytes={2}",time.ElapsedMilliseconds,preview.Info.Count,preview.Bytes);
            time.Restart();
            Snapshot s=scanner.Read(target,null,token,progress);
            Console.WriteLine("scan_ms={0} files={1} items={2} skipped={3} bytes={4} weak={5} errors={6} links={7}",
                time.ElapsedMilliseconds,s.Info.Count,s.Items.Count,s.Excluded,s.Bytes,s.Weak,s.Problems,s.Links);
            Console.WriteLine("receipts={0} checked={1} gaps={2} unknown={3}",s.Receipts,s.Checked,s.Gaps.Count,s.Untrusted);
            foreach(string w in s.Warnings)Console.WriteLine(w);
            if(!s.Complete)return;
            time.Restart();
            Scanner.Keep(s,token,null);
            var info=v.Save(s,"大目录性能检查",token);
            Console.WriteLine("keep_save_ms={0} kept={1} clip_bytes={2} record_bytes={3}",time.ElapsedMilliseconds,s.Info.Clips,s.Info.ClipSize,
                new FileInfo(v.RecordPath(info.Id)).Length);
            time.Restart();
            Snapshot old=v.Open(info.Id);
            Console.WriteLine("open_ms={0} cards={1}",time.ElapsedMilliseconds,v.List().Count);
            time.Restart();
            var next=scanner.Read(target,s.Info.Start,token,progress);
            Console.WriteLine("scan2_ms={0}",time.ElapsedMilliseconds);
            time.Restart();
            var result=Diagnose.Review(next,old,"ModuleNotFoundError: No module named 'PIL'");
            Console.WriteLine("review_ms={0} delta={1} peak_mb={2} badge={3}",time.ElapsedMilliseconds,result.Changes.Count,
                System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64/1024/1024,result.Badge);
            if(result.Changes.Count!=0||!next.Complete)throw new InvalidDataException("False change detected.");
        }
        public static int Main(string[] args) {
            try { Execute(args);return 0; }
            catch(Exception ex) { Console.WriteLine(ex);return 1; }
        }
        static void Execute(string[] args) {
            Console.OutputEncoding=new UTF8Encoding(false);
            if(args.Length!=2 || !Vault.IsId(args[0])) throw new ArgumentException();
            if(args[1]=="volume"){Volume(args[0]);return;}
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"trial-"+args[0]);
            Safe.Check(folder);
            string target=Path.Combine(folder,"target");
            var v=new Vault(Path.Combine(folder,"data"));
            var scan=new Scanner(v.Home);
            Snapshot now=scan.Read(target,"run.bat",token,null);
            now.Input=InputStamp.Read(Path.Combine(folder,"input.json"),token);
            if(args[1]=="record") {
                Scanner.Keep(now,token,null);
                Card c=v.Save(now,"上次任务成功",token);
                Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}",c.Id,c.Count,c.Clips,now.Gaps.Count,now.Weak);
                return;
            }
            if(!Vault.IsId(args[1]))throw new ArgumentException();
            Snapshot old=v.Open(args[1]);
            string log=File.ReadAllText(Path.Combine(folder,"trace.txt"),Encoding.UTF8);
            Result report=Diagnose.Review(now,old,log);
            var first=report.Changes.FirstOrDefault();
            Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}",report.Signal.Kind,report.Signal.Module,report.Badge,report.Headline,now.Gaps.Count);
            foreach(var c in report.Changes.Take(5))
                Console.WriteLine("rank\t{0}\t{1}\t{2}\t{3}",c.Score,c.Path,c.CanTry?1:0,c.Why);
            if(first==null || !File.Exists(Path.Combine(folder,"attempt")))return;
            var tried=new HashSet<string>();
            Action<string,IEnumerable<Change>> make=(tag,set)=>{
                var picks=set.Distinct().OrderBy(c=>c.Path,Util.Equal).ToList();
                if(!picks.Any()||picks.Any(c=>!c.CanTry))return;
                string manifest=String.Join("|",picks.Select(c=>c.Path));
                if(!tried.Add(manifest))return;
                Plan p=Plan.Build(now,picks);
                if(p.Reason!="") { Console.WriteLine("blocked\t"+p.Reason); return; }
                string output=Replica.Make(v,now,p,token,null);
                Console.WriteLine("copy\t{0}\t{1}\t{2}\t{3}\t{4}",Path.GetFileName(output),p.Count,tag,manifest,p.FromSource.Count);
            };
            make("light",new[]{first});
            long total=0;
            foreach(string file in Directory.EnumerateFiles(Path.Combine(folder,"origins")).OrderBy(p=>p)) {
                if(!report.Changes.Any(c=>c.CanSupply && c.Supplied==null)) break;
                Dictionary<string,byte[]> matches;
                try {matches=Originals.Read(file,report.Changes,total,token);}
                catch(InvalidOperationException) {continue;}
                foreach(var c in report.Changes) {
                    byte[] data;
                    if(!matches.TryGetValue(c.Path,out data))continue;
                    c.Supplied=data;
                    total+=data.LongLength;
                }
            }
            var primary=first.Package!=null ? first.Package.Related : new List<Change>{first};
            make("original",primary);
            // Explicit second test arm, never performed automatically by the desktop app.
            var absent=report.Changes.Where(c=>c.Type==Delta.Gone && c.Old!=null && !c.Old.Dir &&
                now.Gaps.Any(g=>g.File==c.Path && g.Missing));
            make("extra",primary.Concat(absent));
        }
    }
}
