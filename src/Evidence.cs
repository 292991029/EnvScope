using System;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Linq;
using System.IO;

namespace EnvScope
{
    internal sealed class Provider
    {
        public string File="",Space="",Blocks="";
        public bool Found {get{return File.Length>0;}}
        public string Describe {
            get {
                if(Found) return File;
                if(Blocks!="") return "上级模块被 "+Blocks+" 占用";
                if(Space!="") return "仅有目录 "+Space+"，可能是命名空间包";
                return "可见路径中未找到";
            }
        }
        // Look up a conventional file layout only. No import hooks, DLL loading, registry or user PATH.
        public static Provider Locate(Snapshot s,Route route,string module) {
            Provider result=new Provider();
            if(String.IsNullOrEmpty(module) || !route.HasSearch) return result;
            string[] names=module.Split('.');
            var roots=route.Roots.Where(r=>s.HasDir(r)).ToList();
            for(int i=0;i<names.Length;i++) {
                bool last=i==names.Length-1;
                var pending=new List<string>();
                bool normal=false;
                foreach(string d in roots) {
                    string stem=Util.Join(d,names[i]);
                    Entry initEntry=s.Get(Util.Join(stem,"__init__.py"));
                    if(initEntry==null || initEntry.Dir) initEntry=s.Get(Util.Join(stem,"__init__.pyc"));
                    if(initEntry!=null && !initEntry.Dir) {
                        if(last) { result.File=initEntry.Path;return result; }
                        pending.Clear();pending.Add(Util.Parent(initEntry.Path));normal=true;break;
                    }
                    Entry modEntry=s.Get(stem+".pyd");
                    if(modEntry==null || modEntry.Dir) modEntry=s.Get(stem+".py");
                    if(modEntry==null || modEntry.Dir) modEntry=s.Get(stem+".pyc");
                    if(modEntry!=null && !modEntry.Dir) {
                        if(last) result.File=modEntry.Path; else result.Blocks=modEntry.Path;
                        return result;
                    }
                    Entry dirEntry=s.Get(stem);
                    if(dirEntry!=null && dirEntry.Dir) pending.Add(dirEntry.Path);
                }
                if(pending.Count==0) return result;
                if(last && !normal) result.Space=pending.First();
                roots=pending;
            }
            return result;
        }
        // A versioned extension is a filename match, not proof that this interpreter can load it.
        static readonly Regex Tag=new Regex(@"^(?<stem>[a-z_][a-z0-9_]*)\.(?:cp[0-9]{2,4}[td]*|cpython-[0-9]{2,4}[td]*|abi3|pypy[0-9_]+)(?:[-_][a-z0-9_-]{1,128})?\.(?:pyd|so)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        public static bool Candidate(string path,string module) {
            if(String.IsNullOrEmpty(module))return false;
            string stem="/"+module.Replace('.','/');
            string full="/"+path;
            if(Util.Ends(full,stem+".py")||Util.Ends(full,stem+".pyc")||Util.Ends(full,stem+"/__init__.py")||
               Util.Ends(full,stem+"/__init__.pyc") || Util.Ends(full,stem+".pyd") || Util.Ends(full,stem+".so")||
               Util.Ends(full,stem))return true;
            if(!Util.Ends(path,".pyd")&&!Util.Ends(path,".so"))return false;
            var name=Tag.Match(Util.Leaf(path));
            return name.Success && Util.Ends("/"+Util.Join(Util.Parent(path),name.Groups["stem"].Value),stem);
        }
    }

    internal enum FindingKind { Other, Observed, InputChanged, PathChanged, SearchOrderChanged, Compared, Direction, Multiple, Lead, Compatibility }

    internal sealed class Fact
    {
        public string Label {get;set;}
        public string Value {get;set;}
    }
    internal sealed class Result
    {
        public Route Current,Previous;
        public Provider Here,There;
        public Signal Signal;
        public List<Change> Changes;
        public List<PackageChange> Packages;
        public VersionReport Versions;
        public List<Fact> Facts=new List<Fact>();
        public string Headline,Text,Step,Badge;
        public FindingKind Kind;
        public bool Attention;
        public int Tied;
        public Change Lead {get{return Tied==0 && Changes.Count>0 && Changes[0].Score>=70 ? Changes[0]:null;}}
        public void Fact(string key,string message) { if(!String.IsNullOrWhiteSpace(message)) Facts.Add(new Fact{Label=key,Value=message}); }
        public void Show(string badge,string headline,string text,string step,bool caution,FindingKind kind=FindingKind.Other) {
            Badge=badge;Headline=headline;Text=text;Step=step;Attention=caution;Kind=kind;
        }
    }

    internal static class Diagnose
    {
        public static Result Review(Snapshot now,Snapshot old,string raw) {
            var s=Signal.From(raw,now.Info.Root);
            var a=Launcher.Trace(now,now.Info.Start);
            var b=old==null?new Route():Launcher.Trace(old,old.Info.Start);
            var current=Provider.Locate(now,a,s.Module);
            var prior=old==null?new Provider():Provider.Locate(old,b,s.Module);
            var diff=now.Outline?new List<Change>():Compare.Diff(old,now);
            Result r=new Result{Current=a,Previous=b,Here=current,There=prior,Signal=s,Changes=diff};
            r.Packages=PackageChange.Link(old,now,diff);
            r.Versions=VersionReport.Compare(now,old,r.Packages,s);
            var switches=r.Packages.Where(p=>p.Switched).ToArray();
            bool inputKnown=old!=null && old.Input!=null && now.Input!=null;
            bool inputChanged=inputKnown&&!old.Input.Matches(now.Input);
            bool moved=old!=null && a.Python!="" && b.Python!="" && !Util.Equal.Equals(a.Python,b.Python);
            bool scriptSwitch=old!=null && !Util.Equal.Equals(a.Start,b.Start);
            bool alteredSearch=old!=null && !a.Roots.SequenceEqual(b.Roots,Util.Equal);
            bool providerChanged=prior.Found && !Util.Equal.Equals(current.File,prior.File);
            var direct=now.Gaps.Where(g=>Provider.Candidate(g.File,s.Module) || Provider.Candidate(g.File,s.Child)).ToList();
            Gap gap=direct.Count==1?direct[0]:null;
            bool preexisting=old!=null && gap!=null && old.Gaps.Any(g=>Util.Equal.Equals(g.File,gap.File)&&g.Missing==gap.Missing);
            bool absentBefore=old!=null && a.HasSearch && b.HasSearch && s.Kind=="missing" && s.Module!="" &&
                !prior.Found && !current.Found && !prior.Space.Any() && !prior.Blocks.Any() && old.Complete && now.Complete;
            bool removedProvider=prior.Found && !now.HasFile(prior.File) && !now.Unknown(prior.File);
            var locations=now.Items.Where(f=>!f.Dir && Provider.Candidate(f.Path,s.Module)).Take(4).ToList();
            if(s.HasText) r.Fact("报错信号",s.Caption+(s.Module==""?"":"  ·  "+s.Module));
            if(old!=null && old.Input!=null)r.Fact("任务输入",!inputKnown?"上次留有文件摘要，本次尚未核对。":
                inputChanged?"选定的输入文件内容变了。需要分别核对软件和输入。":"两次选定的输入文件内容相同，其他参数仍需确认。");
            if(b.Start!="") r.Fact("上次入口",b.Summary);
            r.Fact("本次入口",a.Summary);
            if(a.Note!="")r.Fact("判断依据",a.Note.Trim());
            if(b.Pth!="" && (alteredSearch || moved))r.Fact("上次顺序",Paths(b));
            if(a.Pth!="") r.Fact("现在顺序",Paths(a));
            r.Versions.Explain(r,old!=null);
            foreach(var change in r.Packages.OrderByDescending(p=>p.Switched).Take(8))
                r.Fact("安装记录变化",change.Label+"  ·  关联 "+change.Related.Count+" 项文件或目录变化");
            if(r.Packages.Count>8)r.Fact("其他依赖","还有 "+(r.Packages.Count-8)+" 组安装记录变化。");
            if(s.Module!="") {
                if(b.HasSearch) r.Fact("上次推算",prior.Describe);
                if(a.HasSearch) r.Fact("本次推算",current.Describe);
                if(locations.Any()) r.Fact("目录中找到",String.Join("  ·  ",locations.Select(f=>f.Path)));
                foreach(var g in direct.Take(4)) r.Fact("对应清单",g.Owner+"  ·  "+g.File+(g.Missing?"  缺失":"  内容不同"));
            }
            r.Fact("安装清单",now.Outline?"快速查看仅识别可见的启动路径。完整检查后才能核对安装清单。":
                now.Receipts==0?"没有找到支持的 Python 安装清单。":
                String.Format("读取 {0} 份，核对 {1:N0} 项，有 {2:N0} 项与当前清单不一致。",now.Receipts,now.Checked,now.Gaps.Count));
            if(now.Untrusted>0) r.Fact("未使用的线索",now.Untrusted+" 项清单或脚本信息没有通过解析条件。");
            if(now.Weak>0 || now.Links>0 || now.Problems>0)
                r.Fact("检查限制",String.Format("只核对大小和时间 {0} 项，跳过链接或离线文件 {1} 项，读取问题 {2} 项。",now.Weak,now.Links,now.Problems));
            if(old!=null && (old.Weak>0||old.Links>0)) r.Fact("上次限制","上次有只记录大小和时间的文件或被跳过的链接。");
            foreach(string w in now.Warnings) r.Fact("读取问题",w);
            var affected=new HashSet<string>(direct.Select(g=>g.File),Util.Equal);
            var mentions=References.At(now,a);
            var imports=mentions.Modules(now,a);
            var named=NamedPath(old,s);
            bool local=CanUseFrames(s,inputChanged);
            CodeArchive.Relate(s,diff);
            NativeLinks.Relate(now,old,r);
            var overlap=diff.FirstOrDefault(c=>s.ParentModule!=""&&c.Now!=null&&!c.Now.Dir&&
                (Util.Ends(c.Path,".py")||Util.Ends(c.Path,".pyd")) && Provider.Candidate(c.Path,s.ParentModule));
            foreach(Change d in diff) {
                string p=d.Path;
                if(s.Conflicts) {
                    d.Why="多条报错互相冲突，未单独推荐";
                    continue;
                }
                bool codeContext=!s.HasText||local||s.Json;
                if(mentions.Files.Contains(p) && codeContext && !inputChanged)
                    d.Vote(s.Json&&Util.Ends(p,".json")&&!inputChanged?84:37,"入口脚本文本提到了这个文件");
                if(imports.Contains(p) && codeContext && !inputChanged)d.Vote(36,"入口的导入语句可能用到该模块");
                if(s.ParentModule!="" && d.Now!=null && !d.Now.Dir && Provider.Candidate(p,s.ParentModule))
                    d.Vote(82,"报错指出父模块不是包，这里有同名项");
                if(affected.Contains(p)) d.Vote(95,"报错模块与安装清单都指向这里");
                if(s.Target!="" && Util.Equal.Equals(s.Target,p))
                    d.Vote(96,s.Kind=="syntax"?"语法错误的最后一帧指向这个文件":"报错明确提到这个文件");
                if(named!="" && Util.Equal.Equals(named,p) && d.Type==Delta.Gone)
                    d.Vote(78,"错误中的相对位置只匹配上次记录中的这一项");
                if(local && s.Frames.Contains(p) && d.Now!=null && !d.Now.Dir)
                    d.Vote(70,"文件有变化，且出现在本次异常调用栈");
                if(Provider.Candidate(p,s.Child) && !((d.Now??d.Old).Dir))
                    d.Vote(d.Type==Delta.Gone?91:79,"导入失败的名称与包内子模块一致");
                if(s.Kind!="native" && Provider.Candidate(p,s.Module)) d.Vote(77,"名称与报错模块相符");
                if(Util.Equal.Equals(p,current.File) && providerChanged) d.Vote(100,"现在优先找到的文件变了");
                if(Util.Equal.Equals(p,prior.File) && d.Now==null) d.Vote(100,"上次找到的模块文件已不在");
                if(Util.Equal.Equals(p,current.Space) && d.Old==null) d.Vote(96,"新增同名目录，可能改变导入结果");
                if(Util.Equal.Equals(p,current.Blocks) && d.Old==null) d.Vote(96,"这个文件可能挡住了子模块");
                if((Util.Equal.Equals(p,a.Pth) || Util.Equal.Equals(p,b.Pth)) && (codeContext||s.Bootstrap)) d.Vote(alteredSearch && providerChanged?101:
                    alteredSearch && (s.Kind=="missing"||s.Bootstrap)?80:45,
                    alteredSearch?"解释器的搜索顺序有变化":"解释器配置有变化");
                if(codeContext && (Util.Equal.Equals(p,a.Start) || Util.Equal.Equals(p,b.Start))) d.Vote(moved?105:48,moved?"脚本换用了另一个解释器":"启动入口本身有变化");
                if(codeContext && (Util.Equal.Equals(p,a.Program) || Util.Equal.Equals(p,b.Program))) d.Vote(49,"入口调用的程序有变化");
                if(r.Versions.Conflicts==0 && d.Package!=null && d.Package.Switched && (s.Kind=="api"||s.Kind=="symbol")) {
                    bool code=!(d.Now??d.Old).Dir&&d.Category!="安装记录";
                    d.Vote(63+(code?1:0),"安装记录变化  ·  "+d.Package.Label);
                }
                if(d.Type==Delta.Unsure) d.Why="缺少足够的文件证据";
                if(d.Why==null) d.Why="尚未发现与报错的直接关联";
            }
            r.Changes=diff.OrderByDescending(x=>x.Score).ThenBy(x=>x.Path,Util.Equal).ToList();
            if(r.Changes.Count>1 && r.Changes[0].Score>0 && r.Changes[0].Score==r.Changes[1].Score)
                r.Tied=r.Changes.TakeWhile(c=>c.Score==r.Changes[0].Score).Count();
            if(r.Lead!=null)r.Lead.Priority="优先核对";
            else if(r.Tied>1 && r.Changes[0].Score>=70)
                foreach(var row in r.Changes.Take(r.Tied))row.Priority="同等线索";
            string action="查看下面的变化，先核对与本次任务有关的项目。";
            string m=s.Module;
            if(!now.Complete) {
                r.Show("检查不完整","部分文件无法读取","可能有文件正在使用，或目录权限不足。缺失和变化都需要重新核对。","先查看检查详情，再重新扫描。",true);
            } else if(a.Start!=""&&!now.HasFile(a.Start)) {
                r.Show("已观察","上次选择的入口找不到了",a.Start+" 不在本次扫描范围中。","先确认打开的是同一份软件，再选择正确入口。",true,FindingKind.Observed);
            } else if(a.Python!="" && !now.HasFile(a.Python)) {
                r.Show("路径线索","脚本指向的解释器没有找到","按脚本中的相对路径推算，未找到 "+a.Python+"。","先确认启动位置。依赖终端变量的脚本可能使用其他解释器。",true);
            } else if(a.Program!="" && !now.HasFile(a.Program)) {
                r.Show("路径线索","启动脚本指向的程序没有找到","根据选定路径未找到 "+a.Program+"。","检查入口和当前工作目录，暂时不要重装依赖。",true);
            } else if(s.Conflicts) {
                r.Show("需要确认","报错中有多个不同的模块","这些异常可能来自不同阶段，暂时无法锁定一项。","只粘贴本次任务第一次失败的整段异常，再分析一次。",true);
            } else if(inputChanged && (s.Kind=="content"||s.Kind=="workflow"||preexisting||absentBefore||(!s.HasText&&diff.Count==0))) {
                r.Show("输入变化","这次选定的任务输入和上次不同",
                    preexisting?"报错提到的清单差异在上次成功时就存在。这次的输入可能用到了不同功能。":
                    "已核对两个文件的内容摘要。输入变化、配置和环境都可能影响任务结果。",
                    "先用上次的输入核对同一任务，再决定是否要换回文件。",true,FindingKind.InputChanged);
            } else if(moved && (!s.HasText || s.Kind=="missing" || s.Kind=="symbol" || s.Kind=="native")) {
                r.Show("路径变化",scriptSwitch?"选择的入口指向另一份 Python":"脚本里的 Python 路径变了",
                    "上次指向 "+b.Python+"，这次指向 "+a.Python+"。"+
                    (m!=""&&providerChanged?"按可见搜索顺序，"+m+" 的查找结果也变了。":"仅凭脚本无法确定运行时最终用的是哪一份。"),
                    scriptSwitch?"先选回上次的入口，核对能否重现同一任务。":"先核对启动脚本和包所在目录，避免在其他环境反复安装。",true,FindingKind.PathChanged);
            } else if(m!="" && gap!=null && (!current.Found || Util.Equal.Equals(current.File,gap.File))) {
                r.Show(preexisting?"早已有差异":"清单线索",preexisting?"上次能用时，清单里就有这项差异":
                    gap.Missing?"找到了报错对应的缺失文件":"报错模块的文件与清单不同",
                    gap.Owner+" 的清单列出了 "+gap.File+"。"+(preexisting?"要注意这次是否启用了别的功能。":removedProvider?
                    "上次在这里找到了文件，本次没有找到。":"清单只反映当前目录的差异。"),
                    preexisting?"先核对输入和设置变化，再考虑补文件。":"请核对这是否是实际使用的依赖。自定义修改也可能与清单不同。",true);
            } else if(m!="" && removedProvider && !current.Found) {
                r.Show("文件缺失","上次可以找到的模块文件已不在原处",prior.File+" 与报错中的 "+m+" 对应。",
                    "先核对它是否被移动，再检查是否有与成功记录一致的原件。",true);
            } else if(m!="" && alteredSearch && providerChanged) {
                r.Show("搜索顺序变化","同一模块的查找结果变了","上次找到 "+prior.File+"，现在"+(current.Found?"优先找到 "+current.File:current.Describe)+"。",
                    "先核对 "+a.Pth+" 里的目录顺序，实际运行还可能受程序代码影响。",true,FindingKind.SearchOrderChanged);
            } else if(m!="" && (current.Space!="" || current.Blocks!="")) {
                r.Show("同名项线索","发现可能影响导入的同名项",current.Describe+"。","核对这个同名项和本次报错的关系。空目录也可能是正常软件的一部分。",true);
            } else if(m!="" && current.Found && (providerChanged || locations.Any(f=>!Util.Equal.Equals(f.Path,current.File)))) {
                r.Show("加载线索",providerChanged?"优先找到的模块变了":"同一个模块有多个候选位置",
                    "按可见搜索顺序先找到 "+current.File+"。"+(prior.Found?"上次是 "+prior.File+"。":""),
                    "先核对它是不是本次任务需要的那一份，暂时不要删除同名文件。",true);
            } else if(overlap!=null && current.Found && s.Kind=="missing") {
                r.Show("顺序待确认","子模块被挡住，发现已变化的同名文件",
                    "日志指出 "+s.ParentModule+" 不是包，目录中有 "+overlap.Path+"。可见搜索路径还不能解释真实加载顺序。",
                    "检查程序是否在运行时插入了额外的目录。不要直接删除同名项。",true);
            } else if(m!="" && current.Found && s.Kind=="missing") {
                r.Show("证据冲突","能找到文件，日志却说无法导入","按当前入口推算，存在 "+current.File+"。","核对这段报错是否来自同一入口和同一次运行。",true);
            } else if(m!="" && !current.Found && locations.Any() && a.HasSearch) {
                r.Show("路径线索","包在目录里，但搜索路径没有命中","找到 "+locations[0].Path+"，当前入口的可见路径中没有找到对应模块。",
                    "先检查所选入口的 ._pth 和依赖目录。动态修改路径的程序需要进一步验证。",true);
            } else if(absentBefore) {
                r.Show("已有线索","两次检查都没在可见路径找到 "+m,
                    "上次任务能完成，未必用到了这个模块。也可能有额外的运行时路径。",
                    "先核对输入、功能开关和调用方的变化。",true);
            } else if(s.Target!="" && diff.Any(c=>Util.Equal.Equals(c.Path,s.Target) && c.Type==Delta.Gone)) {
                r.Show("文件线索","报错提到的文件也从目录中消失了",s.Target+" 在上次记录中存在。相对路径还取决于工作目录。",
                    "先核对工作目录和文件位置，再决定是否用原件做一次副本验证。",true);
            } else if(s.Json && !inputChanged && r.Changes.Count(c=>c.Score==84)==1) {
                r.Show("配置线索","入口脚本提到的 JSON 文件有变化",
                    "报错涉及 JSON 解析。"+r.Changes.First(c=>c.Score==84).Path+" 有变化，但尚未确认出错的是该文件还是其他输入。",
                    "对照报错行与本次输入，也可以单独换回这个文件做验证。",true);
            } else if((s.HasText || (!scriptSwitch&&!alteredSearch)) && r.Versions.ShowFirst(r,old!=null)) {
                // A version-pair mismatch is a package-level observation, not a vote for a file.
            } else if(s.Kind=="api" && switches.Length>0) {
                r.Show("版本线索","出现了接口参数报错，依赖版本也有变化",
                    switches.Length==1?switches[0].Label+"。安装记录无法证明运行时实际使用了哪一版。":
                    "找到 "+switches.Length+" 组版本变化，仍需确认哪一组与调用方有关。",
                    "先核对调用位置和对应依赖。只换回一个版本目录通常不够。",true);
            } else if(s.HasText) {
                Explain(s,r);
            } else if(old!=null && scriptSwitch) {
                r.Show("入口变化","本次选择的入口与上次不同","上次是 "+(b.Start==""?"未指定":b.Start)+"，这次是 "+(a.Start==""?"未指定":a.Start)+"。",action,true);
            } else if(old!=null && alteredSearch) {
                r.Show("搜索顺序变化","解释器的搜索目录变了","对比两次入口，可见的模块搜索顺序不同。这可能改变导入结果。",action,true,FindingKind.SearchOrderChanged);
            } else if(now.Outline) {
                r.Show("快速查看","已读取目录和启动入口","现在可以粘贴本次报错。文件内容和依赖清单还未核对完。",
                    "完成检查后才会显示文件变化，并允许保存记录。",false);
            } else if(old!=null && diff.Count>0) {
                r.Show("已对比","发现 "+diff.Count.ToString("N0")+" 项变化",
                    "已经和「"+old.Info.Label+"」对比。变化本身不能证明导致了故障。","可以粘贴报错缩小范围，或挑选文件在独立副本中验证。",false,FindingKind.Compared);
            } else if(now.Gaps.Count>0) {
                r.Show("当前线索","有 "+now.Gaps.Count.ToString("N0")+" 项与安装清单不一致",
                    "其中 "+now.Gaps.Count(g=>g.Missing)+" 项在当前范围中缺失。自定义过的文件也会产生差异。",
                    "核对清单详情，或粘贴报错寻找与这次任务相关的项目。",true);
            } else if(old!=null) {
                r.Show("已对比","检查范围内没有发现变化","已和「"+old.Info.Label+"」对比。外部依赖、输入以及未检查的文件仍可能影响运行。",
                    "如果任务失败，可以粘贴报错查看线索。",false,FindingKind.Compared);
            } else {
                r.Show("首次检查","已读取当前软件目录","还没有上次成功的记录。现在可以检查入口、依赖和已有的报错。",
                    "如果你刚刚成功完成了任务，可以把这次状态记下来。",false);
            }
            Clarify(r,now,old);
            if(r.Tied>1) {
                string tie=r.Tied+" 项变化的关联程度相同，按名称排列。";
                r.Fact("并列线索",tie+"顺序不代表发生时间或故障概率。");
                if(r.Kind==FindingKind.Compared || r.Kind==FindingKind.Direction || r.Kind==FindingKind.Multiple)r.Step=tie+"请结合实际任务分别核对。";
            } else if(r.Changes.Count>0 && r.Changes[0].Score>=70) r.Fact("相关变化",r.Changes[0].Path+"  ·  "+r.Changes[0].Why);
            else if(r.Changes.Any())r.Fact("排序说明","暂时没有能直接对应报错的文件。按入口、依赖、文件类型和名称排列，第一行也可能无关。");
            return r;
        }
        static bool CanUseFrames(Signal s,bool changedInput) {
            if(changedInput && (s.Kind=="content"||s.Kind=="workflow"||s.Kind=="syntax"||s.Kind=="file"))return false;
            switch(s.Kind) {
                case "syntax":case "file":case "content":
                case "memory":case "network":case "device":case "access":case "workflow":case "mixed":case "version":return false;
                default:return s.Kind!=""||s.HasException;
            }
        }
        static string NamedPath(Snapshot old,Signal s) {
            if(old==null || s.Target=="" || s.Kind!="file" || old.Get(s.Target)!=null)return "";
            string tail="/"+s.Target;
            var paths=old.Items.Where(f=>!f.Dir && Util.Ends(f.Path,tail)).Take(2).ToArray();
            return paths.Length==1?paths[0].Path:"";
        }
        static void Clarify(Result r,Snapshot now,Snapshot old) {
            var s=r.Signal;
            if(old!=null && old.ScopeVersion<2)
                r.Fact("较早的记录","上次没有完整检查新版支持的代码归档和独立字节码。确认任务成功后，可以再记一份。");
            if(now.Outline || !now.Complete || s.Conflicts || r.Kind==FindingKind.InputChanged || r.Kind==FindingKind.PathChanged ||
               r.Kind==FindingKind.SearchOrderChanged || r.Kind==FindingKind.Observed || !s.HasText)return;
            var top=r.Lead;
            if(r.Tied>1 && r.Changes[0].Score>=70) {
                r.Show("多项相关","有 "+r.Tied+" 项同样值得核对","报错与多项变化有关，暂时无法缩小到单个文件。",
                    "请逐项核对来源，不能靠排序先后判断原因。",true,FindingKind.Multiple);
            } else if(top!=null && !(top.Now??top.Old).Dir) {
                // The main panel and the list must tell the same story. Do not present a match as proof.
                if(r.Text!=null && r.Text.Contains(top.Path) && r.Kind!=FindingKind.Direction)return;
                if(!String.IsNullOrEmpty(r.Text) && r.Kind!=FindingKind.Direction)r.Fact("其他线索",r.Text);
                string note=s.Kind=="syntax"?"检查报错行附近的内容，再与已知可用的版本核对。":
                    (s.Kind=="native"?"核对文件版本与位数。声明依赖不代表实际加载了它。":
                    "先核对这项变化，再用同一任务验证。仅凭报错无法确定原因。");
                r.Show("优先核对",Util.Leaf(top.Path)+"  ·  "+top.State,top.PrintedPath+"。"+top.Why+"。",note,true,FindingKind.Lead);
            } else if(s.Target!="" && now.Get(s.Target)==null && (old==null||old.Get(s.Target)==null) &&
                (!Policy.Track(s.Target)||s.Target.Split('/').Any(Policy.SkipFolder))) {
                r.Show("范围受限","报错提到了未追踪的文件",s.Target+" 只在报错文本中出现，当前记录不能核实它是否发生了变化。",
                    "请手动核对报错位置和工作目录。程序不会根据日志访问文件。",true);
            } else if(s.Target!="" && now.HasFile(s.Target) && s.Kind=="syntax" && old==null) {
                r.Show("文件线索","报错指向  ·  "+Util.Leaf(s.Target),s.Target+" 在检查范围内。当前没有上次成功记录，无法判断它是否改过。",
                    "请核对报错行及解释器版本，再决定是否需要更换文件。",true);
            } else if(r.Kind==FindingKind.Direction && r.Changes.Count>0 && r.Changes[0].Score<70) {
                r.Text="现有变化没有直接对应报错的证据，列表第一项也可能无关。";
            }
        }
        static void Explain(Signal s,Result r) {
            string step;
            switch(s.Kind) {
                case "syntax":step="核对报错文件及行号，确认本次脚本和解释器版本。";break;
                case "startup":step="核对应用自带的解释器、搜索配置和相邻的运行库。";break;
                case "memory":step="核对本次任务的尺寸、精度和选中的模型文件，检查是否选了同名的更大版本。";break;
                case "workflow":step="先核对失败节点要求的参数、连线与输入。程序能打开不代表任务已通过校验。";break;
                case "content":step="检查本次输入和配置能否正常读取，保留原文件。";break;
                case "device":step="核对实际选中的设备和随应用附带的计算库，单凭本段信息不能推断驱动需要重装。";break;
                case "network":step="先确认是否确实有资源缺失，连接报错也可能与任务失败无关。";break;
                case "access":step="先核对文件占用和输出位置，避免直接更改系统权限。";break;
                case "missing":step="先确认当前启动入口和依赖所在位置，仅凭报错不能断定没有安装。";break;
                case "native":step="先核对失败组件与对应的运行库，无法从本条错误推断应安装哪个 DLL。";break;
                case "version":step="先核对报错提到的包名、版本与实际入口。当前声明不足以对应到这一次报错。";break;
                case "symbol":case "api":step="核对调用方与依赖的实际版本、同名文件和最近变化，暂不建议改装软件。";break;
                case "file":step="核对报错对应的文件位置和启动工作目录，外部文件没有参与扫描。";break;
                default:step="试着粘贴包含异常类型和第一段调用栈的报错，或查看本次变化。";break;
            }
            r.Show("排查方向",s.Caption+(s.Module==""?"":"  ·  "+s.Module),"现有证据不足以确认具体原因。",step,true,FindingKind.Direction);
        }
        public static string Paths(Route r) {
            return r.Pth+"  ·  "+String.Join(" → ",r.Roots.Select(x=>x==""?"软件根目录":x));
        }
        public static string Preview(Result r,Plan plan) {
            if(plan.Reason!="")return plan.Reason;
            var future=Launcher.Trace(plan.View,plan.View.Info.Start);
            string m=r.Signal.Module;
            if(m!="" && future.HasSearch) {
                var outcome=Provider.Locate(plan.View,future,m);
                if(outcome.Describe!=r.Here.Describe) return "静态推算  ·  "+m+" 将变为 "+outcome.Describe+"。尚未运行程序。";
            }
            if(future.Summary!=r.Current.Summary) return "预计入口  ·  "+future.Summary+"。尚未运行程序。";
            return "会换回 "+(plan.FromRecord+plan.FromSource.Count)+" 个文件，并排除 "+plan.Skipped+" 个新增项。仍需核对实际任务。";
        }
    }
}
