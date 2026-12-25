using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace EnvScope
{
    // Transient only. Log paths are matched against the in-memory inventory. They are never opened.
    internal sealed class Signal
    {
        public string Module="",Kind="",Target="",ParentModule="",Child="",NativeLeaf="",LastFrame="";
        public bool Conflicts,Json,HasText,HasException,Bootstrap,OutsideImage,MissingStatus;
        public readonly HashSet<string> Frames=new HashSet<string>(Util.Equal);
        public readonly HashSet<string> Containers=new HashSet<string>(Util.Equal);
        // Only use version phrases on the same diagnostic line. Never store them in a snapshot.
        readonly HashSet<string> versionWords=new HashSet<string>(Util.Equal);
        readonly HashSet<string> versionNumbers=new HashSet<string>(Util.Equal);

        const string Ident=@"[a-zA-Z_][a-zA-Z_0-9]{0,99}";
        const string Name=Ident+@"(?:\."+Ident+@"){0,12}";
        static Regex Pattern(string p) {
            return new Regex(p,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(70));
        }
        static readonly Regex Colors=Pattern(@"\x1b\[[0-9;?]{0,30}[a-z]");
        static readonly Regex Missing=Pattern(@"\bno module named\s+['""]?("+Name+@")(?![\w.])");
        static readonly Regex Symbol=Pattern(@"\bcannot import name\s+['""]("+Ident+@")['""]\s+from\s+(?:partially initialized module\s+)?['""]("+Name+@")['""]");
        static readonly Regex Attribute=Pattern(@"\bmodule\s+['""]("+Name+@")['""]\s+has no attribute\s+['""]("+Ident+@")['""]");
        static readonly Regex Frame=Pattern(@"\bFile\s+[""']([^""']{1,1024})[""'],\s*line\s+\d{1,12}");
        static readonly Regex Native=Pattern(@"DLL load failed while importing\s+("+Name+@")(?![\w.])");
        static readonly Regex NotPackage=Pattern(@"['""]("+Name+@")['""] is not a package");
        static readonly Regex FileError=Pattern(@"(?:FileNotFoundError|can't open file|cannot open file|No such file or directory|winerror 2\]).{0,280}?['""]([^'""]{1,1024})['""]");
        static readonly Regex Quoted=Pattern(@"['""]([^'""\r\n]{1,1024})['""]");
        static readonly Regex NativeName=Pattern(@"(?:^|[\s=:('""/\\“‘：\u4e00-\u9fff])([a-z0-9_+.-]{1,180}\.(?:dll|pyd))(?=$|[ \t'""),:;，。：；”’\u4e00-\u9fff])");
        static readonly Regex MissingCode=Pattern(@"(?<![a-z0-9_])(?:0xc0000135|STATUS_DLL_NOT_FOUND)(?![a-z0-9_])");
        static readonly Regex MissingDecimal=Pattern(@"(?:exit code|exited with code|status|退出代码|退出码|返回码|状态码)[\s=：:]*(-1073741515|3221225781)(?![a-z0-9_])");
        static readonly Regex ErrorName=Pattern(@"\b(?:[A-Za-z0-9_]{0,90}(?:Error|Exception)|SystemExit):");
        static readonly Regex Boot=Pattern(@"\bfailed to import\s+['""]?("+Name+@")['""]?\s+module\b");
        static readonly Regex Syntax=Pattern(@"\b(?:SyntaxError|IndentationError|TabError):");
        static readonly Regex VersionToken=Pattern(@"(?<![a-z0-9_])([a-z0-9][a-z0-9._+-]{0,127})(?![a-z0-9_])");
        static bool VersionError(string lower) {
            return (lower.Contains("version") && (lower.Contains("incompatible")||lower.Contains("not compatible")||
                lower.Contains("mismatch")||lower.Contains("version conflict")||lower.Contains("versionconflict")||
                lower.Contains("required") && (lower.Contains("found")||lower.Contains("installed")))) ||
                (lower.Contains(" requires ") && lower.Contains(" but ") && (lower.Contains("installed")||lower.Contains("you have")))||
                lower.Contains("版本不兼容")||lower.Contains("版本不匹配")||lower.Contains("版本冲突");
        }
        void ReadVersions(string line) {
            versionWords.Clear(); versionNumbers.Clear();
            foreach(Match match in VersionToken.Matches(line)) {
                string token=match.Groups[1].Value.TrimEnd('.');
                if(ReleaseNumber.Supported(token))versionNumbers.Add(token);
                else if(PackageHeader.GoodName(token))versionWords.Add(PackageHeader.Key(token));
            }
        }
        internal bool Mentions(PackageHeader header) {
            return Kind=="version" && versionWords.Contains(PackageHeader.Key(header.Name)) &&
                versionNumbers.Contains(header.Version);
        }

        internal static string Relative(string root,string raw) {
            if(String.IsNullOrWhiteSpace(raw)||raw.StartsWith("\\")||raw.StartsWith("/"))return "";
            string p=Regex.Replace(raw.Replace('\\','/'),"/{2,}","/");
            string prefix=(root??"").Replace('\\','/').TrimEnd('/')+"/";
            if(Util.Begins(p,prefix)) p=p.Substring(prefix.Length);
            else if(p.StartsWith("./")) p=p.Substring(2);
            if(p.EndsWith("/"))return "";
            string resolved=Safe.Resolve("",p);
            return resolved!=null && Safe.Relative(resolved)?resolved:"";
        }
        static bool IsNativeError(string line) {
            return line.Contains("dll load failed") || line.Contains("winerror 126") || line.Contains("winerror 127") ||
                line.Contains("winerror 193") || line.Contains("cannot load library") || line.Contains("could not load library") ||
                line.Contains("could not load dynamic library") || line.Contains("unable to load dll") ||
                line.Contains("error loading") || line.Contains("failed to load dynamic library") ||
                ((line.Contains(".dll")||line.Contains(".pyd")) && (line.Contains("was not found")||line.Contains("is missing")||
                    line.Contains("could not be found")||line.Contains("could not find module")||line.Contains("cannot find module")||
                    line.Contains("找不到")||line.Contains("无法加载")||line.Contains("未能加载")||line.Contains("无法找到")));
        }
        public static Signal From(string raw,string root) {
            if(String.IsNullOrWhiteSpace(raw))return new Signal();
            var s=new Signal{HasText=true};
            if(raw.Length>65536) raw=raw.Substring(raw.Length-65536);
            var names=new HashSet<string>(Util.Equal);
            var targets=new HashSet<string>(Util.Equal);
            try {
                foreach(string input in raw.Replace('\r','\n').Split('\n')) {
                    if(input.Length==0||input.Length>2400)continue;
                    string line=Colors.Replace(input,"").Trim().TrimStart('\ufeff');
                    if(line.Length==0)continue;
                    string lower=line.ToLowerInvariant();
                    if(lower.Contains("got prompt") || lower.Contains("starting server") || lower.Contains("开始执行任务")) {
                        names.Clear();targets.Clear();s=new Signal{HasText=true};continue;
                    }
                    if(lower.StartsWith("warning") || lower.StartsWith("deprecated") || lower.StartsWith("userwarning"))continue;
                    if(lower.Contains("traceback (most recent call last)")) {
                        s.LastFrame="";s.Frames.Clear();continue;
                    }
                    if(lower.Contains(".zip") || lower.Contains(".pyz")) {
                        foreach(Match z in Quoted.Matches(line)) {
                            var rel=Relative(root,z.Groups[1].Value);
                            if(s.Containers.Count<32 && (Util.Ends(rel,".zip")||Util.Ends(rel,".pyz")))s.Containers.Add(rel);
                        }
                    }
                    var frame=Frame.Match(line);
                    if(frame.Success) {
                        s.LastFrame=Relative(root,frame.Groups[1].Value);
                        if(s.LastFrame!="" && s.Frames.Count<192)s.Frames.Add(s.LastFrame);
                        continue;
                    }
                    bool boot=lower.Contains("fatal python error") || lower.Contains("failed to start embedded python") ||
                        lower.Contains("zipimporterror:") || lower.Contains("failed to initialize python");
                    s.Bootstrap|=boot;
                    s.HasException|=ErrorName.IsMatch(line);
                    string type="",name="",target="",parent="",child="",leaf="";
                    bool outside=false;
                    bool missingCode=MissingCode.IsMatch(line)||MissingDecimal.IsMatch(line);
                    if(missingCode && s.Kind!="" && !lower.Contains(".dll") && !lower.Contains(".pyd")) {
                        // A trailing code should not replace a more specific diagnostic.
                        if(s.Kind=="native")s.MissingStatus=true;
                        continue;
                    }
                    if(lower.Contains("no module named")) {
                        var m=Missing.Match(line);
                        if(m.Success)name=m.Groups[1].Value;
                        type="missing";
                        var blocked=NotPackage.Match(line);
                        if(blocked.Success && Util.Begins(name,blocked.Groups[1].Value+"."))parent=blocked.Groups[1].Value;
                    } else if(lower.Contains("cannot import name") || (lower.Contains("has no attribute") && lower.Contains("module "))) {
                        var m=Symbol.Match(line);
                        if(m.Success) {
                            name=m.Groups[2].Value;
                            child=name+"."+m.Groups[1].Value;
                        } else {
                            m=Attribute.Match(line);
                            if(m.Success)name=m.Groups[1].Value;
                        }
                        type="symbol";
                    } else if(Syntax.IsMatch(line)) {
                        type="syntax";
                        target=s.LastFrame;
                    } else if(missingCode||IsNativeError(lower)) {
                        type="native";
                        s.MissingStatus|=missingCode;
                        var native=Native.Match(line);
                        if(native.Success)name=native.Groups[1].Value;
                        int quotedImages=0;
                        foreach(Match q in Quoted.Matches(line)) {
                            string value=q.Groups[1].Value;
                            if(!Util.Ends(value,".dll")&&!Util.Ends(value,".pyd"))continue;
                            if(++quotedImages>1) {outside=true;break;}
                            string p=Relative(root,value);
                            if(p!="") {
                                if(p.Contains("/")||value.Contains("/")||value.Contains("\\"))target=p;
                                leaf=Util.Leaf(p);
                            } else outside=true;
                        }
                        var dn=NativeName.Match(line);
                        if(dn.Success && dn.NextMatch().Success)outside=true;
                        if(quotedImages==0 && (lower.Contains(".dll")||lower.Contains(".pyd"))) {
                            if(dn.Success && !line.Contains("/") && !line.Contains("\\") && Safe.Name(dn.Groups[1].Value))
                                leaf=dn.Groups[1].Value;
                            else outside=true;
                        }
                        outside|=s.OutsideImage;
                        if(outside)name=target=leaf="";
                    } else if(boot) {
                        type="startup";
                        var m=Boot.Match(line);
                        if(m.Success)name=m.Groups[1].Value;
                    } else if(lower.Contains("outofmemoryerror") || lower.Contains("out of memory")||lower.Contains("memoryerror:")||lower.Contains("显存不足")) type="memory";
                    else if(lower.Contains("failed to validate prompt")||lower.Contains("prompt outputs failed validation")||lower.Contains("value not in list")||lower.Contains("invalid prompt")) type="workflow";
                    else if(VersionError(lower)) {type="version";s.ReadVersions(line);}
                    else if(lower.Contains("unexpected keyword argument")) type="api";
                    else if(lower.Contains("permissionerror:")||lower.Contains("winerror 5]")||lower.Contains("winerror 32]")) type="access";
                    else if(lower.Contains("filenotfounderror:")||lower.Contains("can't open file")||lower.Contains("cannot open file")||
                            lower.Contains("winerror 2]")||lower.Contains("no such file or directory")) {
                        type="file";
                        Match m=FileError.Match(line);
                        if(m.Success)target=Relative(root,m.Groups[1].Value);
                    } else if(lower.Contains("jsondecodeerror:")||lower.Contains("unicodedecodeerror:")||lower.Contains("tomldecodeerror:")) type="content";
                    else if(lower.Contains("cuda error:")||lower.Contains("torch not compiled with cuda")||lower.Contains("no kernel image is available")) type="device";
                    else if(lower.Contains("connectionreseterror:")||lower.Contains("connectionerror:")||lower.Contains("winerror 10054")||lower.Contains("failed to download")) type="network";
                    if(type=="")continue;
                    if(name.Length>200)name=child="";
                    if(name!="")names.Add(name);
                    if(target!="")targets.Add(target);
                    if(leaf!="")targets.Add(target!=""?target:leaf);
                    s.Kind=type;s.Module=name;s.Target=target;s.ParentModule=parent;s.Child=child;s.NativeLeaf=leaf;
                    s.OutsideImage=outside;
                    s.Json=type=="content" && lower.Contains("jsondecodeerror:");
                }
            } catch(RegexMatchTimeoutException) {
                return new Signal{HasText=true,Conflicts=true,Kind="mixed"};
            }
            if((names.Count>1 && s.Module!="") || targets.Count>1) {
                s.Conflicts=true;s.Module=s.Child=s.ParentModule=s.NativeLeaf=s.Target="";s.Kind="mixed";
            }
            return s;
        }
        public string Caption {
            get {
                switch(Kind) {
                    case "symbol":return "模块接口不一致";
                    case "missing":return "找不到模块";
                    case "native":return MissingStatus?"Windows 报告缺少组件  ·  0xC0000135":"运行库加载失败";
                    case "syntax":return "脚本语法异常";
                    case "startup":return "解释器初始化失败";
                    case "memory":return "内存或显存不足";
                    case "device":return "计算设备报错";
                    case "workflow":return "任务参数校验失败";
                    case "api":return "接口参数不匹配";
                    case "version":return "版本兼容性报错";
                    case "access":return "访问被拒绝或文件被占用";
                    case "network":return "连接或下载异常";
                    case "file":return "文件无法打开";
                    case "content":return "输入或配置无法解析";
                    case "mixed":return "多条冲突线索";
                    default:return HasException?"异常调用记录":HasText?"没有识别到明确的异常":"未提供报错";
                }
            }
        }
    }
}
