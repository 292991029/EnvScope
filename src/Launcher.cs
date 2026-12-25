using System;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace EnvScope
{
    internal sealed class Route
    {
        public string Start="",Python="",Program="",Pth="",Note="";
        public List<string> Roots=new List<string>();
        public bool Tentative;
        public bool HasSearch { get { return Pth.Length>0 && Roots.Count>0; } }
        public string Summary {
            get {
                if(String.IsNullOrEmpty(Start)) return "未指定启动入口";
                if(String.IsNullOrEmpty(Python)) return Start;
                return Start+(Start==Python?"":"  →  "+Python)+(String.IsNullOrEmpty(Program)?"":"  →  "+Program);
            }
        }
    }

    internal static class Launcher
    {
        public static bool IsScript(string v) { return Util.Ends(v,".bat") || Util.Ends(v,".cmd"); }
        public static bool IsPython(string v) {
            string leaf=Util.Leaf(v);
            return Util.Equal.Equals(leaf,"python.exe")||Util.Equal.Equals(leaf,"pythonw.exe");
        }
        public static List<string> Options(Snapshot doc) {
            return doc.Items.Where(f=>!f.Dir && (IsScript(f.Path)||IsPython(f.Path)||
              Util.Ends(f.Path,".exe") || (!f.Path.Contains("/") && Util.Ends(f.Path,".py"))))
              .OrderBy(f=>IsScript(f.Path)?0:IsPython(f.Path)?1:2).ThenBy(f=>f.Path.Count(c=>c=='/')).ThenBy(f=>f.Path,Util.Equal)
              .Select(f=>f.Path).ToList();
        }
        public static string Select(Snapshot doc,string requested) {
            if(!String.IsNullOrWhiteSpace(requested) && Safe.Relative(requested)) return requested;
            var list=Options(doc).Where(s=>!s.Contains("/")).ToList();
            var scripts=list.Where(IsScript).ToArray();
            if(scripts.Length==1) return scripts[0];
            if(scripts.Length>1) return "";
            var pythons=doc.Items.Where(x=>!x.Dir && Util.Equal.Equals(Util.Leaf(x.Path),"python.exe")).ToList();
            if(pythons.Count==1) return pythons[0].Path;
            return list.Count==1?list[0]:"";
        }
        public static void Parse(Entry f,byte[] bytes) {
            string text=Util.Decode(bytes,true);
            if(text==null || text.IndexOf('\0')>=0) return;
            if(IsScript(f.Path)) f.Launch=ParseScript(f.Path,text);
            else if(Util.Ends(f.Path,"._pth")) {
                var search=new Search();
                foreach(string raw in text.Split('\n')) {
                    string line=raw.Trim();
                    if(line==""||line[0]=='#') continue;
                    if(line=="import site") {search.Site=true; continue;}
                    if(Util.Begins(line,"import ") || line.IndexOfAny(new[]{'%','*','?','!'})>=0) {search.Partial=true; continue;}
                    string rel=Safe.Resolve(Util.Parent(f.Path),line);
                    if(rel==null || search.Roots.Count>=128) search.Partial=true;
                    else if(!search.Roots.Contains(rel,Util.Equal)) search.Roots.Add(rel);
                }
                f.Search=search;
            }
        }
        static Script ParseScript(string path,string text) {
            var hits=new List<Script>();
            bool partial=false,rooted=false,sign=false;
            string dir=Util.Parent(path);
            foreach(string value in text.Split('\n')) {
                string line=value.Trim().TrimStart('@').Trim();
                string low=line.ToLowerInvariant();
                if(line=="" || low=="echo off" || low=="setlocal" || low=="endlocal" || low=="pause" ||
                   low.StartsWith("rem ") || low.StartsWith("::") || low.StartsWith("echo ")) continue;
                if(low=="set \"script_dir=%~dp0\"") {sign=true; continue;}
                if(sign && low=="set \"script_dir=%script_dir:~0,-1%\"") continue;
                if(low=="cd /d \"%~dp0\""||low=="cd /d %~dp0" || low=="cd \"%~dp0\"" || (sign && low=="cd /d \"%script_dir%\"")) {
                    rooted=true; continue;
                }
                if(line.Length>4096 || line.IndexOfAny("&|<>^!()".ToCharArray())>=0) {partial=true; continue;}
                if(Util.Begins(line,"call ")) line=line.Substring(5).Trim();
                string[] tokens=Regex.Matches(line,@"(?:""[^""]*""|[^\s""]+)").Cast<Match>().Select(m=>m.Value.Trim('"')).ToArray();
                if(tokens.Length==0 || line.Count(c=>c=='"')%2!=0) {partial=true;continue;}
                bool own=Util.Begins(tokens[0],"%~dp0") || (sign && Util.Begins(tokens[0],"%script_dir%"));
                string exe=Literal(dir,tokens[0],sign);
                if(exe==null || !IsPython(exe) || (!own && tokens[0].IndexOfAny(new[]{'/','\\'})<0)) {partial=true;continue;}
                int n=1;
                while(n<tokens.Length) {
                    if(Regex.IsMatch(tokens[n],@"^-[BIusESOPqv]+$")) {n++; continue;}
                    if(tokens[n]=="-X" && n+1<tokens.Length && tokens[n+1]=="utf8") {n+=2;continue;}
                    break;
                }
                string app=n<tokens.Length?Literal(dir,tokens[n],sign):null;
                if(app==null || !(Util.Ends(app,".py")||Util.Ends(app,".pyw"))) { app="";partial=true; }
                bool uncertain=!rooted && !own;
                hits.Add(new Script { Python=exe,Program=app,Approximate=uncertain,
                    Note=uncertain?"按脚本所在目录推算，实际工作目录可能不同。":"根据脚本中的固定路径推算。"});
            }
            if(hits.Count!=1) return new Script {Note=hits.Count==0?"未找到唯一的固定解释器路径。命令可能依赖终端环境。":"启动脚本包含多条 Python 命令，无法直接确定是哪一条。",Approximate=true};
            if(partial) { hits[0].Approximate=true; hits[0].Note="脚本中有动态命令，以下只列出可读的固定路径。"; }
            return hits[0];
        }
        static string Literal(string dir,string value,bool sign) {
            if(Util.Begins(value,"%~dp0")) value=value.Substring(5).TrimStart('\\','/');
            if(sign && Util.Begins(value,"%script_dir%")) value=value.Substring(12).TrimStart('\\','/');
            if(value.Contains("%")) return null;
            return Safe.Resolve(dir,value);
        }
        public static Route Trace(Snapshot doc,string chosen) {
            var r=new Route { Start=chosen??"" };
            if(r.Start=="") { r.Note="可以选择启动脚本，或直接对比整个目录。"; return r; }
            Entry start=doc.Get(r.Start);
            if(start==null||start.Dir) {r.Note="所选入口已不在当前扫描范围内。";return r;}
            if(IsPython(start.Path)) r.Python=start.Path;
            else if(start.Launch!=null) {
                r.Python=start.Launch.Python??"";
                r.Program=start.Launch.Program??"";
                r.Tentative=start.Launch.Approximate;
                r.Note=start.Launch.Note;
            } else r.Note="当前只对带固定路径的 BAT、CMD 和嵌入式 Python 做启动分析。";
            if(r.Python=="") return r;
            if(!doc.HasFile(r.Python)) {r.Note="脚本指向的解释器在检查范围内找不到。"; r.Tentative=true;return r;}
            string parent=Util.Parent(r.Python);
            var candidates=doc.Items.Where(f=>!f.Dir && Util.Equal.Equals(parent,Util.Parent(f.Path)) &&
                Regex.IsMatch(Util.Leaf(f.Path),@"^python(?:w|[0-9]{2,3}t?)?\._pth$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).ToList();
            if(candidates.Count!=1 || candidates[0].Search==null) {
                r.Note+=" 未发现唯一可读的 ._pth，无法确认完整搜索顺序。";r.Tentative=true;return r;
            }
            var pth=candidates[0]; r.Pth=pth.Path;
            r.Roots.AddRange(pth.Search.Roots);
            if(pth.Search.Site) {
                string site=Util.Join(parent,"Lib/site-packages");
                if(doc.HasDir(site) && !r.Roots.Contains(site,Util.Equal)) r.Roots.Add(site);
                r.Note+=" 启用了 site，额外的 .pth 或运行时代码可能改变顺序。";
                r.Tentative=true;
            }
            if(pth.Search.Partial) {r.Note+=" 搜索配置中有目录外路径或未识别项。"; r.Tentative=true;}
            return r;
        }
    }
}
