using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace EnvScope
{
    // Ordinary PE imports form a bounded, in-memory graph. Never resolve a name through Windows.
    // A leaf which could refer to two files, even across versions, is not an edge.
    internal static class NativeLinks
    {
        internal const int MaxDepth=6, MaxNodes=320, MaxEdges=8192;
        static readonly Regex Extension=new Regex(
            @"^(?<name>[a-z_][a-z0-9_]*(?:\.[a-z_][a-z0-9_]*){0,12}?)(?:\.(?:cp[0-9]{2,4}[td]*|cpython-[0-9]{2,4}[td]*|abi3|pypy[0-9_]+)(?:[-_][a-z0-9_-]{1,128})?)?\.pyd\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        internal static bool ModuleFile(string path,string module,bool allowShort) {
            if(String.IsNullOrEmpty(module)||!Util.Ends(path,".pyd"))return false;
            if(Provider.Candidate(path,module))return true;
            var m=Extension.Match(Util.Leaf(path));
            if(!m.Success)return false;
            string name=m.Groups["name"].Value;
            return Util.Equal.Equals(name,module) ||
                (allowShort && !module.Contains(".") && Util.Ends(name,"."+module));
        }
        static bool Image(Entry f) {return !f.Dir && NativeImports.Image(f.Path);}
        static bool Selected(string path,Signal s) {
            if(s.Target!="")return Util.Equal.Equals(path,s.Target);
            if(s.NativeLeaf!="")return Util.Equal.Equals(Util.Leaf(path),s.NativeLeaf);
            return ModuleFile(path,s.Module,true);
        }
        static bool RuntimeChange(Change c) {
            return c.Old!=null && !c.Old.Dir && (c.Type==Delta.Gone || c.Type==Delta.Changed);
        }
        sealed class Step {
            public Entry File;
            public string[] Trace;
            public int Depth {get{return Trace.Length-1;}}
        }
        public static void Relate(Snapshot now,Snapshot old,Result result) {
            var s=result.Signal;
            if(now.Outline)return;
            if(now.SkippedImages>0)
                result.Fact("依赖范围","已到导入表检查上限，另有 "+now.SkippedImages+" 个组件只对照文件本身。");
            if(s.Conflicts || !now.Complete || (s.HasText && s.Kind!="native" && s.Kind!="startup"))return;
            if(s.OutsideImage) {
                result.Fact("依赖范围","报错中的加载位置超出了检查范围或指向多项，未据此推断包内依赖。");
                return;
            }
            bool named=s.Kind=="native" && (s.Module!=""||s.NativeLeaf!=""||s.Target!="");
            if(!named && (old==null || !result.Changes.Any(x=>RuntimeChange(x) && Util.Ends(x.Path,".dll"))))return;
            string start;
            if(named) {
                var matches=now.Items.Where(Image).Where(f=>Selected(f.Path,s)).Select(f=>f.Path);
                if(old!=null)matches=matches.Concat(old.Items.Where(Image).Where(f=>Selected(f.Path,s)).Select(f=>f.Path));
                var found=matches.Distinct(Util.Equal).Take(2).ToArray();
                if(found.Length!=1) {
                    if(found.Length>1)result.Fact("同名组件","同一个报错名称对应多个包内组件，无法可靠选择依赖起点。");
                    return;
                }
                start=found[0];
                if(now.Unknown(start) || (old!=null && old.Unknown(start)))return;
                var direct=result.Changes.FirstOrDefault(c=>Util.Equal.Equals(c.Path,start));
                if(direct!=null && direct.Type!=Delta.Kind && direct.Type!=Delta.Unsure)
                    direct.Vote(s.NativeLeaf!=""?87:82,"加载错误与这个已变化的组件同名，仍需核对实际加载位置");
            } else {
                var route=result.Current;
                start=route.Python!=""?route.Python:route.Start;
                if(String.IsNullOrEmpty(start) || !NativeImports.Image(start))return;
            }
            var first=now.Get(start);
            if(first==null || first.Dir || first.Imports==null)return;
            if(old==null) {
                result.Fact("报错组件",first.Path+" 声明了 "+first.Imports.Length+" 项普通导入。没有成功记录，无法判断哪一项之前在包内。");
                return;
            }
            var targets=result.Changes.Where(c=>RuntimeChange(c) && c.Old.Hash!=null &&
                Util.Ends(c.Path,".dll")).ToDictionary(c=>c.Path,Util.Equal);
            if(targets.Count==0)return;
            // Use the union rather than a directory-order tie break. A moved DLL is also ambiguous.
            var names=new Dictionary<string,string>(Util.Equal);
            foreach(var f in now.Items.Concat(old.Items)) {
                if(!Util.Ends(f.Path,".dll"))continue;
                string leaf=Util.Leaf(f.Path),seen;
                if(f.Dir || (names.TryGetValue(leaf,out seen)&&!Util.Equal.Equals(seen,f.Path)))
                    names[leaf]=null;
                else names[leaf]=f.Path;
            }
            foreach(string blocked in now.Blocked.Concat(old.Blocked))
                if(Util.Ends(blocked,".dll"))names[Util.Leaf(blocked)]=null;
            var visited=new HashSet<string>(Util.Equal){first.Path};
            var queue=new Queue<Step>();
            queue.Enqueue(new Step{File=first,Trace=new[]{first.Path}});
            var hits=new List<Tuple<Change,string[]>>();
            int edges=0;
            bool ambiguous=false,cut=false;
            while(queue.Count>0) {
                var from=queue.Dequeue();
                foreach(string leaf in from.File.Imports) {
                    if(++edges>MaxEdges || visited.Count>MaxNodes) {
                        result.Fact("依赖范围","包内导入关系过多，已停止追踪，不按部分结果选择文件。");
                        return;
                    }
                    string path;
                    if(!names.TryGetValue(leaf,out path))continue;
                    if(path==null){ambiguous=true;continue;}
                    if(visited.Contains(path))continue;
                    if(from.Depth>=MaxDepth) {cut=true;continue;}
                    visited.Add(path);
                    if(visited.Count>MaxNodes) {
                        result.Fact("依赖范围","可达组件过多，已停止追踪，不按部分结果选择文件。");
                        return;
                    }
                    if(now.Unknown(path)||old.Unknown(path))continue;
                    var chain=new string[from.Trace.Length+1];
                    Array.Copy(from.Trace,chain,from.Trace.Length);
                    chain[from.Trace.Length]=path;
                    Change changed;
                    if(targets.TryGetValue(path,out changed)) {
                        hits.Add(Tuple.Create(changed,chain));
                    }
                    var next=now.Get(path);
                    if(next==null || next.Imports==null || next.Dir)continue;
                    queue.Enqueue(new Step{File=next,Trace=chain});
                }
            }
            if(ambiguous)result.Fact("同名运行库","依赖中有同名、移动或不可读的 DLL。遇到这类名称就停止该分支。");
            if(cut)result.Fact("依赖范围","已检查至第 "+MaxDepth+" 层，更深层的依赖未核实。");
            bool changedStart=result.Changes.Any(c=>Util.Equal.Equals(c.Path,first.Path));
            bool sameStart=Util.Equal.Equals(result.Current.Start,result.Previous.Start);
            bool byCode=!named&&s.Kind=="native"&&s.MissingStatus&&sameStart&&!changedStart&&
                Util.Equal.Equals(result.Current.Start,first.Path)&&now.SkippedImages==0&&!ambiguous&&!cut&&
                hits.Count==1&&hits[0].Item1.Type==Delta.Gone;
            foreach(var hit in hits) {
                var change=hit.Item1;
                change.ChainPaths=hit.Item2;
                int depth=change.ChainPaths.Length-1;
                // Different distances are not a reliable way to choose among several changed files.
                int score=!named?(byCode?74:sameStart?47:0):changedStart?54:hits.Count>1?76:depth==1?86:81;
                string why=named?(depth==1?"报错组件直接依赖这个 DLL":"报错组件通过 "+(depth-1)+" 个中间组件依赖这个 DLL"):
                    (depth==1?"入口直接依赖这个 DLL":"入口间接依赖这个 DLL");
                change.Vote(score,(byCode?"Windows 报告缺少组件，":"")+why+"，加载位置待核对");
            }
            foreach(var hit in hits.Take(4))result.Fact("声明依赖链",hit.Item1.Chain);
            if(hits.Count!=0)result.Fact("依赖依据","从"+(named?"报错组件":"所选入口")+"的普通导入表追踪，找到 "+hits.Count+
                " 项相关变化。系统也可能从其他位置加载同名文件。"+(hits.Count>4?"每项详情可查看完整路径。":""));
        }
    }
}
