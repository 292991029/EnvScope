using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace EnvScope
{
    internal sealed class PackageChange
    {
        public string Before,After;
        public string Label {
            get {
                if(Before==null)return "新增 "+Receipts.Owner(After);
                if(After==null)return "不再找到 "+Receipts.Owner(Before);
                return Receipts.Owner(Before)+" → "+Receipts.Owner(After).Split(' ')[1];
            }
        }
        public bool Switched {get{return Before!=null && After!=null;}}
        public readonly List<Change> Related=new List<Change>();
        // Version labels describe changes in .dist-info paths, not proof of what was imported.
        static Dictionary<string,string> Packages(Snapshot s) {
            var map=new Dictionary<string,string>(Util.Equal);
            if(s==null)return map;
            foreach(var dir in s.Items.Where(f=>f.Dir && Util.Ends(f.Path,".dist-info"))) {
                string owner=Receipts.Owner(dir.Path);
                if(owner==null||(!s.HasFile(dir.Path+"/METADATA")&&!s.HasFile(dir.Path+"/RECORD"))) continue;
                string key=Util.Join(Util.Parent(dir.Path),PackageHeader.Key(owner.Split(' ')[0]));
                map[key]=map.ContainsKey(key)?null:dir.Path;
            }
            return map;
        }
        internal static string Source(Entry entry) {
            if(entry==null)return null;
            if(entry.Dir && Util.Ends(entry.Path,".dist-info"))return entry.Path;
            string parent=Util.Parent(entry.Path);
            return Util.Ends(parent,".dist-info")?parent:entry.Distribution;
        }
        public static List<PackageChange> Link(Snapshot old,Snapshot now,List<Change> changes) {
            var result=new List<PackageChange>();
            if(old==null || changes.Count==0)return result;
            var a=Packages(old);
            var b=Packages(now);
            var keys=a.Keys.Union(b.Keys,Util.Equal);
            var byDir=new Dictionary<string,PackageChange>(Util.Equal);
            foreach(string key in keys) {
                string first,second;
                bool had=a.TryGetValue(key,out first);
                bool has=b.TryGetValue(key,out second);
                if((had && first==null)||(has && second==null)||Util.Equal.Equals(first,second)) continue;
                if((first!=null&&now.Unknown(first))||(second!=null&&old.Unknown(second)))continue;
                var p=new PackageChange{Before=first,After=second};
                if(first!=null)byDir[first]=p;
                if(second!=null)byDir[second]=p;
                result.Add(p);
            }
            foreach(Change c in changes) {
                string first=Source(c.Old),second=Source(c.Now);
                PackageChange left=null,right=null;
                if(first!=null)byDir.TryGetValue(first,out left);
                if(second!=null)byDir.TryGetValue(second,out right);
                if(left!=null && right!=null && left!=right)continue;
                var pack=left??right;
                if(pack==null)continue;
                c.Package=pack;
                pack.Related.Add(c);
            }
            return result;
        }
    }

    // A user-selected source supplies bytes only. A path in an archive is never used as
    // a destination. Every accepted byte sequence must match the old snapshot's size and SHA-256.
    internal static class Originals
    {
        // One native dependency can consume the whole allowance. Never raise the
        // session total or allocate from untrusted ZIP sizes.
        public const long Total=32L*1024*1024, PerFile=Total;
        static byte[] Match(Stream input,Entry old,CancellationToken token) {
            if(old.Size>PerFile||old.Size<0||old.Hash==null)return null;
            var data=new byte[(int)old.Size];
            int pos=0;
            while(pos<data.Length) {
                token.ThrowIfCancellationRequested();
                int n=input.Read(data,pos,Math.Min(32768,data.Length-pos));
                if(n<=0)return null;
                pos+=n;
            }
            if(input.ReadByte()!=-1||!Util.Same(Util.Hash(data),old.Hash))return null;
            return data;
        }
        static string ArchivePath(Entry old) {
            string source=PackageChange.Source(old);
            if(source==null)return "";
            string site=Util.Parent(source);
            if(site=="")return old.Path;
            if(!Util.Begins(old.Path,site+"/"))return "";
            return old.Path.Substring(site.Length+1);
        }
        public static Dictionary<string,byte[]> Read(string selected,IList<Change> pool,long already,CancellationToken cancel) {
            string file=Safe.Local(selected);
            Safe.Check(file);
            if(already<0||already>Total)throw new InvalidOperationException("本次提供的内容总计不能超过 32 MB。");
            var result=new Dictionary<string,byte[]>(Util.Equal);
            var missing=pool.Where(d=>d.CanSupply && d.Supplied==null).Select(d=>d.Old).ToList();
            if(!missing.Any())throw new InvalidOperationException("没有需要补充旧内容的文件。");
            long size=already;
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                cancel.ThrowIfCancellationRequested();
                if(!Util.Ends(file,".whl")) {
                    if(input.Length>PerFile||size+input.Length>Total)
                        throw new InvalidOperationException("本次提供的旧内容累计不能超过 32 MB。");
                    var candidates=missing.Where(f=>f.Size==input.Length&&
                       (missing.Count==1||Util.Equal.Equals(Util.Leaf(f.Path),Path.GetFileName(file)))).ToList();
                    if(candidates.Count==0)throw new InvalidOperationException("文件名或大小与待补充的旧文件不匹配。可从单项详情中指定改过名字的原件。");
                    byte[] bytes=new byte[(int)input.Length];
                    int at=0;
                    while(at<bytes.Length) {
                        cancel.ThrowIfCancellationRequested();
                        int n=input.Read(bytes,at,Math.Min(32768,bytes.Length-at));
                        if(n<=0)throw new InvalidDataException("旧文件没有读完。");
                        at+=n;
                    }
                    byte[] hash=Util.Hash(bytes);
                    foreach(Entry e in candidates.Where(e=>Util.Same(hash,e.Hash))) {
                        if(size+e.Size>Total||result.Count>=4096)break;
                        result.Add(e.Path,bytes);
                        size+=e.Size;
                    }
                } else {
                    if(input.Length>16*1024*1024)throw new InvalidOperationException("当前只支持 16 MB 以内的本地 WHL 安装包。");
                    try {
                        using(var zip=new ZipArchive(input,ZipArchiveMode.Read,true)) {
                            if(zip.Entries.Count>8192)throw new InvalidOperationException("安装包条目太多，未读取。");
                            var index=new Dictionary<string,ZipArchiveEntry>(Util.Equal);
                            foreach(var item in zip.Entries) {
                                cancel.ThrowIfCancellationRequested();
                                string name=item.FullName;
                                if(name.EndsWith("/") && Safe.Relative(name.TrimEnd('/'))) continue;
                                if(!Safe.Relative(name)||index.ContainsKey(name))
                                    throw new InvalidOperationException("安装包有不明确的路径或同名条目，未使用。");
                                index.Add(name,item);
                            }
                            long expanded=0;
                            foreach(var e in missing) {
                                cancel.ThrowIfCancellationRequested();
                                ZipArchiveEntry item;
                                if(!index.TryGetValue(ArchivePath(e),out item) || item.Length!=e.Size)continue;
                                expanded+=e.Size;
                                if(expanded>Total||size+e.Size>Total||result.Count>=4096)
                                    throw new InvalidOperationException("要核对的旧内容太多。每次最多 32 MB、4,096 项。");
                                using(Stream stream=item.Open()) {
                                    byte[] bytes=Match(stream,e,cancel);
                                    if(bytes!=null) {result.Add(e.Path,bytes);size+=e.Size;}
                                }
                            }
                        }
                    } catch(InvalidDataException) {
                        throw new InvalidDataException("无法读取这个 WHL 安装包，请核对文件是否完整。");
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
            if(result.Count==0)throw new InvalidOperationException("没有找到与成功记录逐字节匹配的旧内容。请核对版本和来源，未使用这个文件。");
            return result;
        }
    }
}
