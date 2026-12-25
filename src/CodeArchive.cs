using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace EnvScope
{
    // Only index module names from a bounded ZIP directory. No inflation, extraction or imports.
    internal static class CodeArchive
    {
        internal const int Total=12000;
        const int MaxNames=4096,MaxBytes=16*1024*1024;
        static readonly Regex Identifier=new Regex(@"^[A-Za-z_][A-Za-z_0-9]{0,100}$",RegexOptions.CultureInvariant);
        static readonly Regex Runtime=new Regex(@"^python[0-9]{1,4}t?(?:_d)?\.dll$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        public static bool Optional(string p) {
            return Util.Ends(p,".zip")&&!Util.Leaf(p).StartsWith(".")&&!Policy.PrivateLeaf(p)&&!Policy.Track(p);
        }
        static bool GoodName(string s) {
            return !String.IsNullOrEmpty(s)&&s.Length<=200&&s.Split('.').All(part=>Identifier.IsMatch(part));
        }
        public static bool Valid(Entry f) {
            return f!=null && f.Packed!=null && f.Packed.Length>0 && f.Packed.Length<=MaxNames &&
                f.Size>0 && f.Size<=MaxBytes && f.Hash!=null && !f.Dir && f.Clip==null &&
                (Util.Ends(f.Path,".zip") || Util.Ends(f.Path,".pyz")) && f.Packed.All(GoodName);
        }
        public static bool VerifiedLibrary(Entry f) {
            return Valid(f) && Optional(f.Path) && f.Packed.Length>=2;
        }
        static int Word(byte[] b,int i) {return BitConverter.ToUInt16(b,i);}
        static uint Dword(byte[] b,int i) {return BitConverter.ToUInt32(b,i);}
        // A ZIP beside an interpreter may just be a user's document. Look at its directory
        // first and reject mixed archives before reading any member data for the digest.
        static bool CodeOnly(string root,Entry f) {
            string path=Safe.Under(root,f.Path);
            Safe.Check(path);
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.RandomAccess))
            using(var reader=new BinaryReader(file)) {
                if(file.Length!=f.Size)return false;
                file.Position=f.Size-22;
                var end=reader.ReadBytes(22);
                if(end.Length!=22 || Dword(end,0)!=0x06054b50 || Dword(end,4)!=0 ||
                    Word(end,20)!=0 || Word(end,8)!=Word(end,10))return false;
                int count=Word(end,10);
                long offset=Dword(end,16),size=Dword(end,12);
                if(count<2||count>MaxNames||size>2*1024*1024 || offset+size!=f.Size-22)return false;
                file.Position=offset;
                var entries=reader.ReadBytes((int)size);
                int at=0;
                bool package=false;
                for(int i=0;i<count;i++) {
                    if(at+46>entries.Length || Dword(entries,at)!=0x02014b50)return false;
                    int n=Word(entries,at+28);
                    if(n<1||n>512||at+46+n>entries.Length)return false;
                    string name=Encoding.ASCII.GetString(entries,at+46,n);
                    if(!name.EndsWith("/",StringComparison.Ordinal)) {
                        if(!Util.Ends(name,".py")&&!Util.Ends(name,".pyc"))return false;
                        if(!Safe.Relative(name)||!GoodName(name.Substring(0,name.LastIndexOf('.')).Replace('/','.')))return false;
                        if(Util.Ends(name,"/__init__.py")||Util.Ends(name,"/__init__.pyc"))package=true;
                    }
                    at+=46+n+Word(entries,at+30)+Word(entries,at+32);
                }
                return package && at==entries.Length;
            }
        }
        internal static string[] Index(byte[] b,bool strict) {
            if(b==null||b.Length<22||b.Length>MaxBytes)return null;
            int end=b.Length-22; // skip split, commented, ZIP64 and non-standard archives
            if(Dword(b,end)!=0x06054b50||Dword(b,end+4)!=0||Word(b,end+20)!=0)return null;
            int count=Word(b,end+10);
            if(count<1||count>MaxNames||Word(b,end+8)!=count)return null;
            long start=Dword(b,end+16);
            if(start+Dword(b,end+12)!=end)return null;
            var modules=new HashSet<string>(Util.Equal);
            int at=(int)start;
            bool package=false;
            for(int i=0;i<count;i++) {
                if(at+46>end || Dword(b,at)!=0x02014b50 || (Word(b,at+8)&1)!=0)return null;
                int size=Word(b,at+28),extra=Word(b,at+30),comment=Word(b,at+32);
                long local=Dword(b,at+42);
                if(size<1||size>512||at+46+size+extra+comment>end||local+30>start)return null;
                int a=(int)local;
                if(Dword(b,a)!=0x04034b50 || Word(b,a+26)!=size || a+30L+size+Word(b,a+28)+Dword(b,at+20)>start)return null;
                for(int j=0;j<size;j++)if(b[at+46+j]!=b[a+30+j])return null;
                string file=Encoding.ASCII.GetString(b,at+46,size);
                at+=46+size+extra+comment;
                if(file.EndsWith("/",StringComparison.Ordinal)) {
                    if(!Safe.Relative(file.TrimEnd('/')))return null;
                    continue;
                }
                if(!Util.Ends(file,".pyc")&&!Util.Ends(file,".py")) {
                    if(strict)return null;
                    continue;
                }
                string stem=file.Substring(0,file.LastIndexOf('.'));
                if(Util.Ends(stem,"/__init__")) {
                    stem=Util.Parent(stem);package=true;
                }
                string key=stem.Replace('/','.');
                if(!Safe.Relative(file)||stem.Contains(".")||!GoodName(key)) {
                    if(strict)return null;
                    continue;
                }
                modules.Add(key);
            }
            if(at!=end||modules.Count==0 || (strict && (modules.Count<2||!package)))return null;
            return modules.OrderBy(s=>s,Util.Equal).ToArray();
        }
        public static void Collect(Snapshot doc,List<Entry> optional,CancellationToken cancel) {
            var folders=new HashSet<string>(Util.Equal);
            var configured=new HashSet<string>(Util.Equal);
            var queue=new List<Entry>();
            foreach(var f in doc.Items) {
                if(f.Dir)continue;
                if(Runtime.IsMatch(Util.Leaf(f.Path)))folders.Add(Util.Parent(f.Path));
                if(f.Search!=null)foreach(var path in f.Search.Roots)configured.Add(path);
                if(f.Hash!=null && (Util.Ends(f.Path,".zip")||Util.Ends(f.Path,".pyz")))queue.Add(f);
            }
            queue.AddRange(optional.Where(f=>folders.Contains(Util.Parent(f.Path))||configured.Contains(f.Path)));
            long budget=48L*1024*1024;
            int remaining=Total,candidates=0,inspected=0;
            var buffer=new byte[65536];
            foreach(var f in queue.OrderBy(v=>configured.Contains(v.Path)?0:1).ThenBy(v=>v.Path,Util.Equal)) {
                cancel.ThrowIfCancellationRequested();
                bool extra=f.Hash==null;
                if(extra)doc.NoteExcludedArchive(f.Path);
                if(candidates>=32||f.Size<22||f.Size>MaxBytes||f.Size>budget||remaining==0 ||
                   (extra&&(doc.Items.Count>=Policy.MaxEntries||doc.Bytes+f.Size>Policy.MaxTotal)))continue;
                if(extra && ++inspected>128)continue;
                try {
                    if(extra&&!CodeOnly(doc.Info.Root,f))continue;
                    candidates++;
                    budget-=f.Size;
                    byte[] bytes=ReadFile.Again(doc.Info.Root,f,cancel,buffer);
                    var modules=Index(bytes,extra);
                    if(modules==null || modules.Length>remaining)continue;
                    remaining-=modules.Length;
                    f.Packed=modules;
                    if(extra) {
                        f.Hash=Util.Hash(bytes);
                        doc.Items.Add(f);doc.Map.Add(f.Path,f);doc.IncludeArchive(f.Path);
                        doc.Excluded--;doc.Bytes+=f.Size;doc.Info.Count++;doc.InventoryBytes+=f.Size;
                    }
                } catch(Exception e) {
                    if(!ReadFile.Recoverable(e))throw;
                    if(extra)doc.Untrusted++;else doc.Problem("运行库在核对时发生变化  "+f.Path);
                }
            }
        }
        public static void Relate(Signal signal,List<Change> changes) {
            if(signal.Conflicts || (!signal.Bootstrap && signal.Kind!="missing" && signal.Kind!="symbol"))return;
            foreach(var c in changes) {
                if(c.Old==null||c.Old.Dir||(!Util.Ends(c.Path,".zip")&&!Util.Ends(c.Path,".pyz")))continue;
                bool previous=c.Old.Packed!=null&&c.Old.Packed.Contains(signal.Module,Util.Equal);
                bool gone=c.Now==null||c.Now.Packed==null||!c.Now.Packed.Contains(signal.Module,Util.Equal);
                if(previous&&gone)c.Vote(88,"上次的代码归档包含报错模块，本次无法核实该模块");
                if(signal.Bootstrap && signal.Containers.Contains(c.Path))
                    c.Vote(81,"初始化失败时列出的运行库发生了变化");
            }
        }
    }
}
