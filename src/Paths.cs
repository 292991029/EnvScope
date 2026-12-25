using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace EnvScope
{
    internal static class Safe
    {
        static readonly Regex Device = new Regex(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:LPT|COM)[0-9¹²³])(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static readonly char[] Invalid=Path.GetInvalidFileNameChars();
        public static bool Name(string part) {
            return !String.IsNullOrEmpty(part) && part.Length<=255 && part!="." && part!=".." &&
                !part.EndsWith(".") && !part.EndsWith(" ") && part.IndexOfAny(Invalid)<0 && !Device.IsMatch(part) &&
                !part.Any(c=>c=='\u202e'||c=='\u202d'||c=='\u2066'||c=='\u2067'||c=='\u2068'||c=='\u2069');
        }
        public static bool Relative(string path) {
            return !String.IsNullOrEmpty(path) && path.Length<2048 && path.IndexOf('\\')<0 && path.Split('/').All(Name);
        }
        // Resolve literal launcher paths in the virtual tree. Never let a script select a disk path.
        public static string Resolve(string dir,string text) {
            if(String.IsNullOrWhiteSpace(text) || text.Length>1024) return null;
            text=text.Trim().Replace('\\','/');
            if(text.StartsWith("/")||text.Contains(":")) return null;
            List<string> parts=new List<string>();
            if(!String.IsNullOrEmpty(dir)) {
                if(!Relative(dir)) return null;
                parts.AddRange(dir.Split('/'));
            }
            foreach(string p in text.Split('/')) {
                if(p=="" || p==".") continue;
                if(p=="..") {
                    if(parts.Count==0) return null;
                    parts.RemoveAt(parts.Count-1);
                } else if(Name(p)) parts.Add(p);
                else return null;
            }
            return String.Join("/",parts);
        }
        public static bool Linked(FileAttributes a) {
            return (a & (FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x00400000|(FileAttributes)0x00040000))!=0;
        }
        public static bool Inside(string parent,string path) {
            return Util.Equal.Equals(path,parent) || Util.Begins(path,parent.TrimEnd('\\')+"\\");
        }
        public static string Local(string value) {
            if(String.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("请先选择一个软件文件夹。");
            value=value.Trim().Replace('/','\\');
            if(!Regex.IsMatch(value,@"^[A-Za-z]:\\") || value.IndexOf(':',2)>=0) throw new InvalidOperationException("仅支持本机磁盘路径，暂不支持共享目录或网络位置。");
            string full=Path.GetFullPath(value);
            string drive=Path.GetPathRoot(full);
            var type=new DriveInfo(drive).DriveType;
            if(type!=DriveType.Fixed && type!=DriveType.Removable && type!=DriveType.Ram)
                throw new InvalidOperationException("请使用本机磁盘或移动磁盘上的软件文件夹。");
            if(full.Length<=drive.Length) throw new InvalidOperationException("请选择单个软件所在的文件夹，不要选整个磁盘。");
            full=full.TrimEnd('\\');
            if(!full.Substring(drive.Length).Split('\\').All(Name)) throw new InvalidOperationException("路径含有不支持的名称。");
            return full;
        }
        public static void Check(string full) {
            string root=Path.GetPathRoot(full), here=root;
            foreach(string part in full.Substring(root.Length).Split('\\')) {
                if(!Name(part)) throw new InvalidOperationException("路径不符合本地读取规则。");
                here=Path.Combine(here,part);
                if(Linked(File.GetAttributes(here))) throw new InvalidOperationException("为避免访问目录外的文件，无法穿过链接或离线占位文件。");
            }
        }
        public static string Folder(string full,string data) {
            string root=Local(full);
            if(Inside(root,data)||Inside(data,root)) throw new InvalidOperationException("软件目录与 EnvScope 数据目录重叠。请将 EnvScope 放在单独的文件夹，再选择目标软件。");
            string system=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if((system!="" && Inside(system,root)) || (profile!="" && Inside(root,profile)) ||
                new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,
                      Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.DesktopDirectory,
                      Environment.SpecialFolder.ApplicationData,Environment.SpecialFolder.LocalApplicationData,
                      Environment.SpecialFolder.CommonApplicationData}.Any(k=>Util.Equal.Equals(Environment.GetFolderPath(k),root)))
                throw new InvalidOperationException("为保护隐私，请选择具体软件的文件夹，避开系统目录和个人资料根目录。");
            Check(root);
            if(!Directory.Exists(root)) throw new DirectoryNotFoundException();
            return root;
        }
        public static string Under(string root,string relative) {
            if(!Relative(relative)) throw new InvalidDataException("文件名不符合目录范围限制。");
            string value=Path.GetFullPath(Path.Combine(root,relative.Replace('/','\\')));
            if(!Inside(root,value)||Util.Equal.Equals(root,value)) throw new InvalidDataException("文件不在选择的目录内。");
            return value;
        }
        public static void NewDir(string dir) {
            string full=Local(dir);
            var parent=Path.GetDirectoryName(full);
            Check(parent);
            if(Directory.Exists(full)||File.Exists(full)) throw new InvalidOperationException("目标已存在，未覆盖任何文件。");
            Directory.CreateDirectory(full);
            Check(full);
        }
    }

    internal static class Policy
    {
        public const int MaxEntries=120000, MaxGaps=2000, MaxClip=256*1024, ClipTotal=8*1024*1024;
        public const long MaxFile=512L*1024*1024, MaxTotal=8L*1024*1024*1024;
        public const long CopyLimit=2L*1024*1024*1024;
        public const int MaxScript=128*1024, MaxReceipt=4*1024*1024;
        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '),Util.Equal); }
        static readonly HashSet<string> Ignore=Set(
          ".git .svn .hg .idea .vscode .cache .mypy_cache .pytest_cache .ruff_cache .tox .ssh .aws .azure .gnupg .env .secrets __pycache__ node_modules "+
          "cache caches tmp temp logs log output outputs input inputs results downloads checkpoints weights models model datasets dataset data huggingface "+
          "private secrets keys credentials tokens sessions profiles user users cookies history backups backup envscope.data $recycle.bin");
        static readonly HashSet<string> Extensions=Set(
            ".py .pyw .pyi .pyc .pyd .dll .exe .bat .cmd .ps1 .sh .pth ._pth .whl .pyz .cfg .ini .toml .json .yaml .yml .lock .manifest .config .so .js .mjs .qss .css .html .jinja .j2");
        static readonly HashSet<string> Small=Set(".py .pyw .bat .cmd .pth ._pth .cfg .toml .ini .yaml .yml .json .ps1");
        static readonly HashSet<string> Metadata=Set("RECORD METADATA WHEEL top_level.txt entry_points.txt INSTALLER");
        static readonly HashSet<string> ModuleNames=Set("token.py tokens.py auth.py cookies.py sessions.py history.py pip.py");
        static readonly Regex Sensitive=new Regex(@"(?:^|[-_. ])(?:api[-_]?keys?|secrets?|private|credentials?|passwords?|passwd|tokens?|cookies?|auth|sessions?|oauth|id_rsa|signing|keyring|wallet|pip|pypirc|history|last[-_]?inputs?|user[-_]?config|unattend)(?:$|[-_. ])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        public static bool SkipFolder(string name) {
            return Ignore.Contains(name) || Util.Begins(name,".env.") || name.StartsWith(".") && !Util.Equal.Equals(name,".venv");
        }
        public static bool Track(string relative) {
            string leaf=Util.Leaf(relative);
            if(leaf.StartsWith(".") || Util.Equal.Equals(leaf,"desktop.ini") || Util.Equal.Equals(leaf,"autorun.inf")) return false;
            string ext=Path.GetExtension(leaf);
            if(Sensitive.IsMatch(leaf) && !Util.Equal.Equals(ext,".exe") && !Util.Equal.Equals(ext,".dll") && !Util.Equal.Equals(ext,".pyd")) return false;
            if(Util.Ends(Util.Parent(relative),".dist-info")) return Metadata.Contains(leaf);
            return Extensions.Contains(ext) || (Util.Begins(leaf,"python") && Util.Ends(leaf,".zip")) ||
                (Util.Ends(leaf,".txt") && (Util.Begins(leaf,"requirements")||Util.Begins(leaf,"constraints")||Util.Begins(leaf,"license")));
        }
        public static bool PrivateLeaf(string path) {return Sensitive.IsMatch(Util.Leaf(path));}
        // This only nominates files. Admission also requires a uniquely verified RECORD row
        // and a conventional library root or a visible installed package under that record.
        public static bool LibraryModule(string relative) {
            if(!ModuleNames.Contains(Util.Leaf(relative)))return false;
            string[] parts=relative.Split('/');
            return parts.Length>2;
        }
        public static bool LibraryLocation(string relative,string site,Snapshot doc) {
            string[] parts=relative.Split('/');
            if(parts.Take(parts.Length-2).Any(p=>Util.Equal.Equals(p,"site")||
                Util.Equal.Equals(p,"site-packages")||Util.Equal.Equals(p,"dist-packages")))return true;
            if(String.IsNullOrEmpty(site)||!Util.Begins(relative,site+"/"))return false;
            string inner=relative.Substring(site.Length+1);
            int slash=inner.IndexOf('/');
            return slash>0 && doc.HasFile(Util.Join(site,inner.Substring(0,slash)+"/__init__.py"));
        }
        public static bool CanKeep(string path,long size) {
            if(size>MaxClip || !Small.Contains(Path.GetExtension(path)) || !Track(path)) return false;
            if(Sensitive.IsMatch(Util.Leaf(path))) return false;
            return !path.Split('/').Any(x=>Util.Equal.Equals(x,"site-packages") || Util.Equal.Equals(x,"dist-packages") ||
               Util.Equal.Equals(x,"site") || Util.Ends(x,".dist-info") || Util.Equal.Equals(x,"lib") || Util.Equal.Equals(x,"libs"));
        }
        public static int Priority(string path) {
            if(Util.Ends(path,".bat") || Util.Ends(path,".cmd") || Util.Ends(path,"._pth")) return 0;
            if(!path.Contains("/")) return 1;
            if(Util.Begins(path,"config/") || path.IndexOf("/custom_nodes/",StringComparison.OrdinalIgnoreCase)>=0) return 2;
            return 3;
        }
        public static string Kind(Entry f) {
            if(f.Dir) return "目录";
            string p=f.Path;
            if(Util.Ends(p,".bat")||Util.Ends(p,".cmd")||Util.Ends(p,".ps1")) return "启动脚本";
            if(Util.Ends(p,"._pth")||Util.Ends(p,".pth")||Util.Ends(p,"pyvenv.cfg")) return "搜索路径";
            if(p.IndexOf(".dist-info/",StringComparison.OrdinalIgnoreCase)>=0) return "安装记录";
            if(p.IndexOf("custom_nodes/",StringComparison.OrdinalIgnoreCase)>=0 || p.IndexOf("addons/",StringComparison.OrdinalIgnoreCase)>=0) return "插件";
            if(Util.Ends(p,".py")||Util.Ends(p,".pyw")||Util.Ends(p,".pyc")) return "代码";
            if(Util.Ends(p,".exe")||Util.Ends(p,".pyd")||Util.Ends(p,".dll")||Util.Ends(p,".zip")) return "运行文件";
            return "配置与资源";
        }
    }
}
