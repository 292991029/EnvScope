using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace EnvScope
{
    // Collect narrow, non-executing hints from the visible entry script. These hints are not
    // serialized. A mention can live in an inactive branch and never proves that a file ran.
    internal sealed class References
    {
        internal readonly HashSet<string> Files=new HashSet<string>(Util.Equal);
        readonly HashSet<string> modules=new HashSet<string>(Util.Equal);
        static readonly Regex Literal=new Regex(@"(?:^|[\s=,(])(?:pathlib\.)?(?:Path|open)\(\s*[rR]?['""]([^""'\r\n]{1,260})['""]\s*(?:,|\))",RegexOptions.CultureInvariant);
        static readonly Regex ImportLine=new Regex(@"^\s*(?:from\s+([A-Za-z_][A-Za-z0-9_.]{0,148})\s+import\s+|import\s+([A-Za-z_][A-Za-z0-9_.]{0,148})(?:\s|,|$))",RegexOptions.CultureInvariant);
        static bool IsCode(string p) {return Util.Ends(p,".py")||Util.Ends(p,".pyw");}
        internal static References Parse(byte[] content) {
            var refs=new References();
            string text=Util.Decode(content,false);
            if(text==null||text.Contains('\0'))return refs;
            string block=null;
            foreach(string raw in text.Split('\n')) {
                if(raw.Length>2400 || refs.Files.Count+refs.modules.Count>256)continue;
                string line=raw.Trim();
                if(block!=null) {
                    if(line.Contains(block))block=null;
                    continue;
                }
                int comment=line.IndexOf('#');
                if(comment>=0)line=line.Substring(0,comment);
                if(line.Length==0)continue;
                string triple=line.Contains("\"\"\"")?"\"\"\"":line.Contains("'''")?"'''":null;
                if(triple!=null) {
                    if(line.IndexOf(triple,StringComparison.Ordinal)==line.LastIndexOf(triple,StringComparison.Ordinal))block=triple;
                    continue;
                }
                foreach(Match m in Literal.Matches(line)) {
                    string name=Safe.Resolve("",m.Groups[1].Value);
                    if(!String.IsNullOrEmpty(name) && Policy.Track(name))refs.Files.Add(name);
                }
                var imp=ImportLine.Match(line);
                if(imp.Success) {
                    string key=imp.Groups[1].Value+imp.Groups[2].Value;
                    if(!key.Contains("..") && !key.EndsWith(".") && key.Split('.').Length<=12)refs.modules.Add(key);
                }
            }
            return refs;
        }
        internal static void Collect(Snapshot s,CancellationToken cancel) {
            var targets=new HashSet<string>(Util.Equal);
            foreach(var f in s.Items) {
                if(f.Dir)continue;
                if(f.Launch!=null && !String.IsNullOrEmpty(f.Launch.Program))targets.Add(f.Launch.Program);
                if(!f.Path.Contains("/") && IsCode(f.Path))targets.Add(f.Path);
            }
            string chosen=s.Info.Start??"";
            var primary=s.Get(chosen);
            if(primary!=null && primary.Launch!=null)chosen=primary.Launch.Program??"";
            long budget=2L*1024*1024;
            var buffer=new byte[32768];
            foreach(string path in targets.OrderBy(p=>Util.Equal.Equals(p,chosen)?0:1).ThenBy(p=>p,Util.Equal).Take(48)) {
                cancel.ThrowIfCancellationRequested();
                Entry f=s.Get(path);
                if(f==null||f.Dir||f.Hash==null||!IsCode(path)||f.Size>Policy.MaxScript||f.Size>budget)continue;
                try {
                    f.Mentions=Parse(ReadFile.Again(s.Info.Root,f,cancel,buffer));
                    budget-=f.Size;
                } catch(Exception e) {
                    if(!ReadFile.Recoverable(e))throw;
                    s.Problem("入口脚本可能在检查中发生了变化  "+f.Path);
                }
            }
        }
        internal static References At(Snapshot s,Route route) {
            Entry file=s.Get(String.IsNullOrEmpty(route.Program)?route.Start:route.Program);
            return (file==null?null:file.Mentions)??new References();
        }
        internal HashSet<string> Modules(Snapshot s,Route route) {
            var paths=new HashSet<string>(Util.Equal);
            if(route.HasSearch) foreach(string key in modules) {
                var match=Provider.Locate(s,route,key);
                if(match.Found)paths.Add(match.File);
            }
            return paths;
        }
    }
}
