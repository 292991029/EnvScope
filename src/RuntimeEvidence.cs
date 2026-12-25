using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace EnvScope
{
    // Only the opt-in vault sidecar persists observations. Never serialize these rows into a report.
    internal sealed class LoadedFile
    {
        internal string Name,Relative;
        internal byte[] Digest;
        internal bool Changed;
        internal bool External { get { return Relative==null; } }
        internal string Describe {
            get {
                if(External)return "包外 · "+Name+"（内容未知）";
                return Relative+" · "+(Changed?"文件已变化或无法核对，请重新检查":Digest==null?"无完整摘要":"扫描摘要 "+Util.ShortHash(Digest));
            }
        }
        internal static LoadedFile From(Snapshot scan,string path) {
            string leaf=Path.GetFileName(path);
            if(!Safe.Name(leaf))throw new InvalidDataException();
            var file=new LoadedFile{Name=leaf};
            if(!Safe.Inside(scan.Info.Root,path))return file;
            string relative=path.Substring(scan.Info.Root.Length).TrimStart('\\').Replace('\\','/');
            if(!Safe.Relative(relative))throw new InvalidDataException();
            file.Relative=relative;
            var entry=scan.Get(relative);
            if(entry==null||entry.Dir)return file;
            try {
                string local=Safe.Under(scan.Info.Root,entry.Path);
                Safe.Check(local);
                var info=new FileInfo(local);
                if(info.Exists && info.Length==entry.Size && info.LastWriteTimeUtc.Ticks==entry.Time)
                    file.Digest=entry.Hash;
                else file.Changed=true;
            } catch(Exception e) {
                if(!(e is IOException || e is InvalidOperationException || e is UnauthorizedAccessException || e is System.Security.SecurityException))throw;
                file.Changed=true;
            }
            return file;
        }
    }

    internal sealed class LoadView
    {
        internal const int Format=1;
        internal Card CapturedAgainst;
        internal string Root,Start,Image,Stage,Architecture="x64";
        internal DateTime At=DateTime.UtcNow;
        internal string Warning="";
        internal readonly List<LoadedFile> Files=new List<LoadedFile>();
        internal bool Complete {get{return Warning=="" && Files.Count>0;}}
        internal string Caption {get{return At.ToLocalTime().ToString("MM-dd HH:mm:ss")+" · "+Image+" · "+Architecture+" · "+
            (Stage==""?"未填阶段":Stage)+" · "+Files.Count+" 项"+(Complete?"":"（不完整）");}}
        internal string Barrier(LoadView prior,bool confirmed) {
            if(prior==null)return "仅显示本次观察，未设置运行对照。";
            if(!prior.Complete||!Complete)return "记录不完整，仅并列查看。";
            if(!Util.Equal.Equals(Root,prior.Root)||String.IsNullOrEmpty(Start)||!Util.Equal.Equals(Start,prior.Start))
                return "软件或入口未确认，仅并列查看。";
            if(!Util.Equal.Equals(Image,prior.Image)||Architecture!=prior.Architecture)return "工作进程不同，仅并列查看。";
            if(String.IsNullOrWhiteSpace(Stage)||Stage!=prior.Stage)return "阶段不同或未填写，仅并列查看。";
            if(!confirmed)return "确认任务与输入可比后再判断优先级。";
            return "";
        }
    }

    internal enum LoadOutcome {
        Uncompared, Ambiguous, OnlyNow, OnlyBefore, External, ToExternal, ToInternal, Unknown, Changed, Equal
    }

    internal sealed class LoadLine
    {
        public string Name {get;set;}
        public string Prior {get;set;}
        public string Now {get;set;}
        public string Note {get;set;}
        internal LoadOutcome Outcome;
        internal int Rank=4;
        public bool Priority { get {return Rank==0;} }
        internal bool Moved,Outside;
        internal bool Matches(string query) {
            return String.IsNullOrEmpty(query)||new[]{Name,Prior,Now,Note}.Any(s=>s.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
        }
        static string Show(List<LoadedFile> items) {
            return items.Count==0?"—":String.Join("\n",items.Select(x=>x.Describe));
        }
        internal static List<LoadLine> Compare(LoadView current,LoadView prior,bool confirmed) {
            bool compare=current.Barrier(prior,confirmed)=="";
            var now=current.Files.ToLookup(f=>f.Name,Util.Equal);
            var old=(prior==null?new List<LoadedFile>():prior.Files).ToLookup(f=>f.Name,Util.Equal);
            var rows=new List<LoadLine>();
            foreach(string key in now.Select(x=>x.Key).Union(old.Select(x=>x.Key),Util.Equal)) {
                var a=old[key].ToList();var b=now[key].ToList();
                var row=new LoadLine{Name=key,Prior=Show(a),Now=Show(b),Outside=a.Concat(b).Any(f=>f.External)};
                rows.Add(row);
                if(a.Count>1||b.Count>1) {row.Outcome=LoadOutcome.Ambiguous;row.Note="对应不唯一";row.Rank=2;continue;}
                if(prior==null) {row.Note=row.Outside?"包外 · 未读内容":"包内";row.Rank=row.Outside?5:3;continue;}
                if(!compare) {row.Note="仅并列";row.Rank=row.Outside?5:3;continue;}
                if(a.Count==0||b.Count==0) {
                    row.Outcome=a.Count==0?LoadOutcome.OnlyNow:LoadOutcome.OnlyBefore;
                    row.Note=a.Count==0?"仅本次观察到":"本次未观察到";row.Rank=2;continue;
                }
                var x=a[0]; var y=b[0];
                if(x.External && y.External) {row.Rank=5;row.Outcome=LoadOutcome.External;row.Note="均在包外 · 无法核对";continue;}
                row.Moved=!Util.Equal.Equals(x.Relative,y.Relative);
                if(row.Outside) {
                    row.Outcome=y.External?LoadOutcome.ToExternal:LoadOutcome.ToInternal;
                    row.Rank=1;
                    row.Note=(y.External?"包内转包外":"包外转包内")+" · 包外未知";
                    continue;
                }
                if(x.Changed||y.Changed||x.Digest==null||y.Digest==null) {
                    row.Outcome=LoadOutcome.Unknown;row.Note=row.Moved?"路径变化 · 内容待核对":"同路径 · 内容待核对";row.Rank=2;continue;
                }
                if(!Util.Same(x.Digest,y.Digest)) {
                    row.Outcome=LoadOutcome.Changed;row.Rank=0;row.Note=row.Moved?"优先核对 · 路径和摘要变化":"同路径 · 扫描摘要变化";continue;
                }
                row.Outcome=LoadOutcome.Equal;row.Rank=row.Moved?3:4;
                row.Note=row.Moved?"低优先 · 扫描内容相同":"同路径 · 扫描内容相同";
            }
            return rows.OrderBy(x=>x.Rank).ThenBy(x=>x.Name,Util.Equal).ToList();
        }
    }
}
