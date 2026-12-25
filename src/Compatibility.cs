using System;
using System.Collections.Generic;
using System.Linq;

namespace EnvScope
{
    internal sealed class VersionLine
    {
        public Entry Request,Dependency;
        public string Range { get;set; }
        public VersionLine Prior;
        public PackageChange RequestChange,DependencyChange;
        public bool LogMatch;
        public bool Fits {get;set;}
        public bool NewConflict {get{return !Fits&&Prior!=null&&Prior.Fits;}}
        public bool OldConflict {get{return !Fits&&Prior!=null&&!Prior.Fits;}}
        public bool Resolved {get{return Fits&&Prior!=null&&!Prior.Fits;}}
        public string Status {
            get {
                if(NewConflict)return "新冲突";
                if(OldConflict)return "上次已有";
                if(!Fits)return "要求不符";
                return Resolved?"已符合":"符合";
            }
        }
        public string Caller {get{return Request.Header.Name+" "+Request.Header.Version;}}
        public string Need {get{return Dependency.Header.Name+" "+Range;}}
        public string Installed {get{return Dependency.Header.Version;}}
        public string Site {get{string p=Util.Parent(Util.Parent(Request.Path));return p==""?"软件根目录":p;}}
        public string Description {get{return Caller+" 要求 "+Need+"，同一安装目录中记录的是 "+Installed+"。";}}
        public string Before {
            get {
                if(Prior==null)return "没有可比的旧声明，无法判断是否刚刚出现。";
                return Prior.Description+(Prior.Fits?"当时符合。":"当时就不符合。");
            }
        }
        internal string Id {get{return Util.Parent(Util.Parent(Request.Path))+"|"+PackageHeader.Key(Request.Header.Name)+"|"+PackageHeader.Key(Dependency.Header.Name);}}
    }

    // Pair only local, unambiguous metadata within one installation root.
    // A missing partner is unverified: it may be provided by another Python path.
    internal sealed class VersionReport
    {
        public int Total,Headers,Unmatched,Skipped,Duplicate;
        public readonly List<VersionLine> Lines=new List<VersionLine>();
        public int Conflicts,NewConflicts,Resolved;
        public bool Visible {get{return Total>0;}}
        public string Summary {
            get {return "核对 "+Lines.Count+" 组要求    ·    不符 "+Conflicts+" 组    ·    其中新增 "+NewConflicts+" 组";}
        }
        public string Limits {
            get {
                return "仅比较同一安装目录的无条件数字版本要求。已读 "+Headers+"/"+Total+" 份元数据，跳过 "+Skipped+
                    " 条声明，"+Unmatched+" 组未找到可比版本，"+Duplicate+" 个包名重复。实际加载版本仍需确认。";
            }
        }
        static string Key(string site,string name) {return Util.Join(site,PackageHeader.Key(name));}
        static VersionReport Inspect(Snapshot snapshot) {
            var result=new VersionReport();
            if(snapshot==null||snapshot.Outline)return result;
            var packages=new Dictionary<string,Entry>(Util.Equal);
            var folders=new Dictionary<string,string>(Util.Equal);
            foreach(Entry e in snapshot.Items) {
                bool header=!e.Dir&&PackageHeader.IsHeader(e.Path);
                if(!header && !(e.Dir&&Util.Ends(e.Path,".dist-info")))continue;
                if(header)result.Total++;
                string dir=header?Util.Parent(e.Path):e.Path,owner=Receipts.Owner(dir);
                if(owner==null)continue;
                string id=Key(Util.Parent(dir),owner.Split(' ')[0]);
                if(header&&e.Header!=null) {result.Headers++;result.Skipped+=e.Header.Ignored;}
                // Even a partial second installation with no readable METADATA makes
                // choosing the first package by directory order unreliable.
                string seen;
                if(!folders.TryGetValue(id,out seen))folders.Add(id,dir);
                else if(!Util.Equal.Equals(seen,dir)) {
                    if(seen!=null)result.Duplicate++;
                    folders[id]=null;
                    packages.Remove(id);
                    continue;
                }
                if(header)packages.Add(id,e);
            }
            foreach(Entry e in packages.Values) {
                if(e==null||e.Header==null)continue;
                string site=Util.Parent(Util.Parent(e.Path));
                foreach(var group in e.Header.Requires.GroupBy(q=>PackageHeader.Key(q.Name))) {
                    Entry other;
                    if(!packages.TryGetValue(Key(site,group.Key),out other)||other==null||other.Header==null||other==e) {
                        result.Unmatched++;continue;
                    }
                    bool matches=true;
                    foreach(var q in group) {
                        bool ok;
                        if(!ReleaseNumber.Check(other.Header.Version,q.Range,out ok))throw new System.IO.InvalidDataException("版本要求无法核对。");
                        matches&=ok;
                    }
                    var row=new VersionLine { Request=e, Dependency=other, Fits=matches, Range=String.Join(", ",group.Select(q=>q.Range)) };
                    result.Lines.Add(row);
                    if(!matches)result.Conflicts++;
                }
            }
            return result;
        }
        static int Order(VersionLine x) {
            return x.NewConflict?0:!x.Fits?1:x.Resolved?2:3;
        }
        public static VersionReport Compare(Snapshot now,Snapshot old,IList<PackageChange> changes,Signal signal=null) {
            var report=Inspect(now);
            if(report.Lines.Count==0)return report;
            var known=Inspect(old).Lines.ToDictionary(r=>r.Id,Util.Equal);
            var changed=new Dictionary<string,PackageChange>(Util.Equal);
            foreach(var p in changes)if(p.After!=null)changed[p.After]=p;
            foreach(var r in report.Lines) {
                r.LogMatch=!r.Fits && signal!=null && signal.Mentions(r.Dependency.Header);
                known.TryGetValue(r.Id,out r.Prior);
                if(r.NewConflict)report.NewConflicts++;
                if(r.Resolved)report.Resolved++;
                changed.TryGetValue(Util.Parent(r.Dependency.Path),out r.DependencyChange);
                changed.TryGetValue(Util.Parent(r.Request.Path),out r.RequestChange);
            }
            report.Lines.Sort((x,y)=>{
                int c=y.LogMatch.CompareTo(x.LogMatch);
                if(c==0)c=Order(x).CompareTo(Order(y));
                if(c==0)c=Util.Equal.Compare(x.Request.Path,y.Request.Path);
                if(c==0)c=Util.Equal.Compare(x.Dependency.Path,y.Dependency.Path);
                return c;
            });
            return report;
        }
        public void Explain(Result r,bool compared) {
            if(!Visible)return;
            r.Fact("依赖版本",Summary);
            if(Headers<Total || Unmatched>0 || Skipped>0 || Duplicate>0)r.Fact("核对范围",Limits);
            foreach(var row in Lines.Where(x=>!x.Fits).Take(3))
                r.Fact(row.Status,row.Description+(compared?row.Before:"")+(row.LogMatch?"兼容性报错中也有这个包名和版本号。":""));
        }
        // Compare like with like. Removing METADATA cannot count as fixing a requirement.
        public string Preview(Plan plan) {
            if(plan.Reason!="" || !plan.Chosen.Any(c=>PackageHeader.IsHeader(c.Path)||
                Util.Ends(c.Path,".dist-info") || c.Package!=null))return "";
            var possible=Inspect(plan.View);
            var later=possible.Lines.ToDictionary(x=>x.Id,Util.Equal);
            int improved=0,lost=0,worse=0,still=0;
            foreach(var row in Lines) {
                VersionLine x;
                if(!later.TryGetValue(row.Id,out x)) {if(!row.Fits)lost++;continue;}
                if(row.Fits && !x.Fits)worse++;
                if(!row.Fits) {if(x.Fits)improved++;else still++;}
            }
            if(improved+lost+worse+still==0&&possible.Conflicts==0)return "";
            var parts=new List<string>();
            if(improved>0)parts.Add(improved+" 组从不符变为符合");
            if(still>0)parts.Add(still+" 组仍不符");
            if(worse>0)parts.Add(worse+" 组从符合变为不符");
            if(lost>0)parts.Add(lost+" 组原有冲突无法再核对");
            if(possible.Conflicts>still+worse)parts.Add((possible.Conflicts-still-worse)+" 组不符，原来无法核对");
            return String.Join("，",parts)+"。仅推算安装声明，任务能否完成仍需实测。";
        }
        public bool ShowFirst(Result r,bool compared) {
            if(Conflicts==0 || r.Signal.Conflicts || r.Lead!=null || r.Tied>1 || r.Kind==FindingKind.InputChanged)return false;
            var s=r.Signal;
            if(s.HasText && s.Kind!="api" && s.Kind!="symbol" && s.Kind!="version")return false;
            var first=Lines[0];
            if(s.Kind=="version"&&!first.LogMatch)return false;
            if(s.Kind=="symbol") {
                string module=PackageHeader.Key(s.Module.Split('.')[0]);
                if(module!=PackageHeader.Key(first.Request.Header.Name) && module!=PackageHeader.Key(first.Dependency.Header.Name))return false;
            }
            if(!first.LogMatch&&compared&&NewConflicts==0&&Lines.Take(Conflicts).All(x=>x.OldConflict))return false;
            int relevant=first.LogMatch?Lines.Count(x=>x.LogMatch):NewConflicts>0?NewConflicts:Lines.Count(x=>!x.Fits&&!x.OldConflict);
            if(relevant>1) {
                r.Show("多组要求不符",relevant+" 组版本要求需要核对",first.LogMatch?
                    "报错中的包名和版本号对应多组不符的声明。":NewConflicts>0?
                    "多组版本要求从符合变为不符，尚无依据单独选择其中一项。":"仅凭安装信息无法确认哪些依赖与本次任务相关。",
                    "请在「版本核对」逐组查看安装目录、依赖要求和历史状态。",true,FindingKind.Compatibility);
                return true;
            }
            string title=first.Dependency.Header.Name+" "+first.Installed+" 不符合 "+first.Request.Header.Name+" 的要求";
            r.Show(first.NewConflict?"新版本冲突":first.OldConflict?"上次已有":"版本要求",title,first.Description+
                (first.NewConflict?"上次记录符合要求。":first.OldConflict?"上次任务成功时也不符合要求。":"无法确认这项差异何时出现。"),
                first.LogMatch?"报错也提到了这个包名和版本号。请核对实际使用的入口和安装目录。":
                "在「版本核对」查看前后要求。安装记录无法证明任务实际使用了这个版本。",true,FindingKind.Compatibility);
            return true;
        }
    }
}
