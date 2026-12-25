using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace EnvScope
{
    internal static class ReadFile
    {
        public static byte[] StreamChecked(string path, Entry f, Stream copy, CancellationToken cancel, byte[] buffer,bool imports=false) {
            var before=new FileInfo(path);
            if(!before.Exists || Safe.Linked(before.Attributes) || before.Length!=f.Size || before.LastWriteTimeUtc.Ticks!=f.Time)
                throw new IOException("文件在扫描后已变化。");
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,32768,FileOptions.SequentialScan))
            using(var h=SHA256.Create()) {
                if(imports)f.Imports=NativeImports.ReadNames(input);
                long count=0;
                int n;
                while((n=input.Read(buffer,0,buffer.Length))!=0) {
                    cancel.ThrowIfCancellationRequested();
                    count+=n;
                    if(count>f.Size) throw new IOException();
                    h.TransformBlock(buffer,0,n,buffer,0);
                    if(copy!=null) copy.Write(buffer,0,n);
                }
                h.TransformFinalBlock(buffer,0,0);
                if(count!=f.Size || (f.Hash!=null && !Util.Same(f.Hash,h.Hash))) throw new IOException("内容摘要与扫描时不同。");
                return h.Hash;
            }
        }
        public static byte[] Again(string root,Entry f,CancellationToken token,byte[] buffer) {
            string path=Safe.Under(root,f.Path);
            Safe.Check(path);
            using(var bytes=new MemoryStream()) {
                StreamChecked(path,f,bytes,token,buffer);
                return bytes.ToArray();
            }
        }
        public static bool Recoverable(Exception ex) {
            return ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is NotSupportedException;
        }
    }

    internal sealed class Scanner
    {
        readonly string data;
        public Scanner(string dataFolder) { data=dataFolder; }
        public Snapshot FirstLook(string selected,string start,CancellationToken cancel,IProgress<Tick> progress) {
            var quick=Read(selected,start,cancel,progress,true);
            if(quick.Info.Count>=1200 || quick.InventoryBytes>=128L*1024*1024)return quick;
            return Read(quick.Info.Root,start,cancel,progress);
        }
        public Snapshot Read(string selected,string start,CancellationToken cancel,IProgress<Tick> progress,bool outline=false) {
            var doc=new Snapshot{Outline=outline};
            string root=Safe.Folder(selected,data);
            doc.Info.Root=root;
            doc.Info.At=DateTime.UtcNow.Ticks;
            var queue=new Stack<string>();
            queue.Push("");
            var buffer=new byte[65536];
            var receipts=new List<KeyValuePair<string,byte[]>>();
            var pending=new Dictionary<string,Entry>(Util.Equal);
            var timer=Stopwatch.StartNew();
            int parsed=0,seen=0,images=0;
            var archives=new List<Entry>();
            long receiptBytes=0;
            int headerCount=0,headerBytes=0,clauses=0;
            Util.Send(progress,outline?"正在识别启动入口":"正在读取文件",0,0);
            while(queue.Count>0) {
                cancel.ThrowIfCancellationRequested();
                string parent=queue.Pop();
                string absolute=parent==""?root:Safe.Under(root,parent);
                try {
                    if(parent!="" && Safe.Linked(File.GetAttributes(absolute)))
                        throw new InvalidOperationException("为避免访问目录外的文件，无法穿过链接或离线占位文件。");
                    foreach(var item in new DirectoryInfo(absolute).EnumerateFileSystemInfos()) {
                        cancel.ThrowIfCancellationRequested();
                        if(++seen>400000 || doc.Items.Count>=Policy.MaxEntries)
                            throw new InvalidOperationException("此目录包含太多文件。请只选择需要检查的那份软件，或单个插件文件夹。");
                        if(timer.ElapsedMilliseconds>=130) {
                            Util.Send(progress,outline?"正在读取目录结构":"正在核对文件",doc.Info.Count,doc.Bytes); timer.Restart();
                        }
                        string relative=Util.Join(parent,item.Name);
                        try {
                            if(!Safe.Name(item.Name) || relative.Length>=2048) { doc.Blocked.Add(relative); doc.Problem("路径过长或名称无法处理"); continue; }
                            FileAttributes attrs=item.Attributes;
                            if(Safe.Linked(attrs)) { doc.Links++; doc.Blocked.Add(relative); continue; }
                            bool directory=(attrs&FileAttributes.Directory)!=0;
                            if(directory && Policy.SkipFolder(item.Name)) { doc.Excluded++; continue; }
                            if(!directory && !Policy.Track(relative)) {
                                if(!outline && CodeArchive.Optional(relative) && archives.Count<512)
                                    archives.Add(new Entry{Path=relative,Time=item.LastWriteTimeUtc.Ticks,Size=((FileInfo)item).Length});
                                if(Policy.LibraryModule(relative) && pending.Count<4096) {
                                    if(pending.ContainsKey(relative))throw new InvalidOperationException("无法安全识别同名模块。");
                                    pending.Add(relative,new Entry{Path=relative,Time=item.LastWriteTimeUtc.Ticks,Size=((FileInfo)item).Length});
                                    doc.Blocked.Add(relative);
                                }
                                doc.Excluded++; continue;
                            }
                            if(doc.Map.ContainsKey(relative)) throw new InvalidOperationException("发现仅大小写不同的同名文件，暂不能安全比较此目录。");
                            var f=new Entry{Path=relative,Dir=directory,Time=item.LastWriteTimeUtc.Ticks};
                            if(directory) queue.Push(relative);
                            else {
                                f.Size=((FileInfo)item).Length;
                                doc.InventoryBytes+=Math.Min(f.Size,Policy.MaxFile+1);
                                bool script=Launcher.IsScript(relative) || Util.Ends(relative,"._pth");
                                if(outline && (!script || f.Size>Policy.MaxScript || parsed>=1024 || doc.Bytes+f.Size>4194304)) {
                                    // Names and metadata are sufficient for static launcher inspection.
                                } else if(f.Size>Policy.MaxFile || f.Size+doc.Bytes>Policy.MaxTotal) {
                                    doc.Weak++;
                                } else {
                                    bool record=Util.Ends(relative,".dist-info/RECORD");
                                    bool collect=record && f.Size<=Policy.MaxReceipt && receiptBytes+f.Size<=32*1024*1024;
                                    bool metadata=!outline && PackageHeader.IsHeader(relative) && f.Size<=PackageHeader.MaxFile &&
                                        headerBytes+f.Size<=PackageHeader.TotalBytes && headerCount<PackageHeader.MaxPackages;
                                    bool parse=script && f.Size<=Policy.MaxScript && parsed<1024;
                                    if((record && !collect)||(script && !parse)) doc.Untrusted++;
                                    using(var bytes=collect||parse||metadata ? new MemoryStream() : null) {
                                        bool image=!outline && NativeImports.Image(relative);
                                        bool readImports=image && images++<NativeImports.MaxImages;
                                        if(image && !readImports)doc.SkippedImages++;
                                        f.Hash=ReadFile.StreamChecked(item.FullName,f,bytes,cancel,buffer,readImports);
                                        if(collect) {
                                            receipts.Add(new KeyValuePair<string,byte[]>(relative,bytes.ToArray()));
                                            receiptBytes+=f.Size;
                                        } else if(metadata) {
                                            headerCount++;headerBytes+=(int)f.Size;
                                            f.Header=PackageHeader.Parse(f,bytes.ToArray(),PackageHeader.MaxRules-clauses);
                                            if(f.Header!=null)clauses+=f.Header.Requires.Length;
                                        } else if(parse) { Launcher.Parse(f,bytes.ToArray()); parsed++; }
                                    }
                                    doc.Bytes+=f.Size;
                                }
                                doc.Info.Count++;
                            }
                            doc.Map.Add(relative,f);
                            doc.Items.Add(f);
                        } catch(Exception e) {
                            if(!ReadFile.Recoverable(e)) throw;
                            doc.Blocked.Add(relative);
                            doc.Problem("未能读取  "+relative);
                        }
                    }
                } catch(Exception e) {
                    if(!ReadFile.Recoverable(e)) throw;
                    if(parent=="") throw new InvalidOperationException("这个目录无法读取，请检查权限或重新选择。");
                    doc.Blocked.Add(parent);
                    doc.Problem("未能展开目录  "+parent);
                }
            }
            if(doc.Info.Count==0) throw new InvalidOperationException("没有找到支持的程序、脚本或配置文件。请选择软件的安装文件夹。");
            if(outline) {
                doc.Info.Start=Launcher.Select(doc,start);
                cancel.ThrowIfCancellationRequested();
                return doc;
            }
            Util.Send(progress,"核对安装清单",doc.Info.Count,doc.Bytes);
            var special=Receipts.Inspect(doc,receipts,cancel);
            foreach(var pair in pending) {
                cancel.ThrowIfCancellationRequested();
                Entry f=pair.Value;
                Tuple<string,byte[]> row;
                if(f.Size>1024*1024 || doc.Bytes+f.Size>Policy.MaxTotal || doc.Items.Count>=Policy.MaxEntries ||
                   !special.TryGetValue(pair.Key,out row))continue;
                string path=Safe.Under(root,f.Path);
                try {
                    Safe.Check(path);
                    f.Hash=row.Item2;
                    ReadFile.StreamChecked(path,f,null,cancel,buffer);
                    f.LibrarySource=true;
                    f.Distribution=row.Item1;
                    doc.Items.Add(f);doc.Map.Add(f.Path,f);
                    doc.Blocked.Remove(f.Path);
                    doc.Excluded--;doc.Checked++;doc.Info.Count++;doc.Bytes+=f.Size;doc.InventoryBytes+=Math.Min(f.Size,Policy.MaxFile+1);
                } catch(Exception e) {
                    if(!ReadFile.Recoverable(e)) throw;
                    doc.Untrusted++;
                }
            }
            CodeArchive.Collect(doc,archives,cancel);
            doc.Items.Sort((a,b)=>Util.Equal.Compare(a.Path,b.Path));
            doc.Info.Start=Launcher.Select(doc,start);
            References.Collect(doc,cancel);
            cancel.ThrowIfCancellationRequested();
            return doc;
        }

        public static void Keep(Snapshot doc, CancellationToken cancel,IProgress<Tick> progress,string skipInput=null) {
            if(doc.Outline)throw new InvalidOperationException("需要先完成文件核对。");
            var buffer=new byte[32768];
            int clips=0;
            long total=0;
            var timer=Stopwatch.StartNew();
            foreach(Entry f in doc.Items.Where(f=>!f.Dir && f.Hash!=null && Policy.CanKeep(f.Path,f.Size)).OrderBy(f=>Policy.Priority(f.Path))) {
                cancel.ThrowIfCancellationRequested();
                if(total+f.Size>Policy.ClipTotal || clips>=2500) continue;
                if(skipInput!=null&&Util.Equal.Equals(Safe.Under(doc.Info.Root,f.Path),skipInput))continue;
                f.Clip=ReadFile.Again(doc.Info.Root,f,cancel,buffer);
                clips++;
                total+=f.Size;
                if(timer.ElapsedMilliseconds>=130) { Util.Send(progress,"收集选定范围的小文件",clips,total); timer.Restart(); }
            }
            doc.Info.Clips=clips;
            doc.Info.ClipSize=total;
        }
    }

    internal static class Receipts
    {
        static readonly Regex PackageDir=new Regex(@"^([A-Za-z0-9_.]+)-([A-Za-z0-9_.+!]+)\.dist-info$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        public static string Owner(string rel) {
            Match m=PackageDir.Match(Util.Leaf(rel));
            return m.Success?m.Groups[1].Value+" "+m.Groups[2].Value:null;
        }
        static string[] Fields(string line) {
            if(line.Length>4096 || line.Length<3) return null;
            var fields=new string[3];
            int i=0;
            for(int c=0;c<3;c++) {
                if(i<line.Length && line[i]=='"') {
                    ++i;
                    var part=new StringBuilder();
                    bool closed=false;
                    while(i<line.Length) {
                        char t=line[i++];
                        if(t!='"') { part.Append(t); continue; }
                        if(i<line.Length && line[i]=='"') { part.Append('"'); ++i; }
                        else { closed=true; break; }
                    }
                    if(!closed) return null;
                    fields[c]=part.ToString();
                } else {
                    int a=i;
                    while(i<line.Length && line[i]!=',') {
                        if(line[i]=='"') return null;
                        i++;
                    }
                    fields[c]=line.Substring(a,i-a);
                }
                if(c<2 && (i==line.Length || line[i++]!=',')) return null;
            }
            return i==line.Length?fields:null;
        }
        static byte[] Decode(string code) {
            if(!Regex.IsMatch(code,@"^sha256=[a-zA-Z0-9_-]{43}$")) return null;
            try {
                string value=code.Substring(7).Replace('-','+').Replace('_','/')+"=";
                byte[] bytes=Convert.FromBase64String(value);
                return bytes.Length==32 && Convert.ToBase64String(bytes)==value?bytes:null;
            } catch(FormatException) { return null; }
        }
        public static Dictionary<string,Tuple<string,byte[]>> Inspect(Snapshot doc,IEnumerable<KeyValuePair<string,byte[]>> records,CancellationToken token) {
            var found=new Dictionary<string,Gap>(Util.Equal);
            var library=new Dictionary<string,Tuple<string,byte[]>>(Util.Equal);
            var used=new HashSet<string>(Util.Equal);
            int total=0;
            foreach(var kv in records) {
                string package=Util.Parent(kv.Key), site=Util.Parent(package), owner=Owner(package);
                string raw=Util.Decode(kv.Value,false);
                if(owner==null || raw==null || raw.IndexOf('\0')>=0) {doc.Untrusted++; continue;}
                doc.Receipts++;
                using(var reader=new StringReader(raw)) {
                    string line;
                    while((line=reader.ReadLine())!=null) {
                        token.ThrowIfCancellationRequested();
                        if(++total>300000) { doc.Untrusted++; break; }
                        string[] parts=Fields(line);
                        if(parts==null) { doc.Untrusted++; continue; }
                        if(parts[1].Length==0) continue;
                        string inner=parts[0].Replace('\\','/');
                        if(!Safe.Relative(inner) || inner.Split('/').Any(x=>Util.Ends(x,".data")) ||
                           (parts[2]!="" && !Regex.IsMatch(parts[2],@"^[0-9]{1,14}$"))) { doc.Untrusted++; continue; }
                        string rel=Util.Join(site,inner);
                        // RECORD is untrusted. No path obtained here is ever opened, even if valid.
                        bool special=Policy.LibraryModule(rel) && !Policy.Track(rel) && Policy.LibraryLocation(rel,site,doc);
                        if(!Safe.Relative(rel) || (!special && !Policy.Track(rel)) || Util.Parent(rel).Split('/').Any(Policy.SkipFolder)) continue;
                        if(!used.Add(rel)) {
                            var shared=doc.Get(rel);
                            if(shared!=null)shared.Distribution=null;
                            found.Remove(rel); library.Remove(rel); doc.Untrusted++; continue;
                        }
                        byte[] hash=Decode(parts[1]);
                        if(hash==null) { doc.Untrusted++; continue; }
                        if(special) {library.Add(rel,Tuple.Create(package,hash));continue;}
                        Entry f=doc.Get(rel);
                        if(f!=null && !f.Verified) continue;
                        if(f==null && doc.Unknown(rel)) continue;
                        doc.Checked++;
                        if(f==null || !Util.Same(hash,f.Hash)) {
                            if(found.Count>=Policy.MaxGaps) { doc.Untrusted++; continue; }
                            found.Add(rel,new Gap { File=rel,Owner=owner,Missing=f==null });
                        } else if(!f.Dir) f.Distribution=package;
                    }
                }
                if(total>300000) break;
            }
            doc.Gaps=found.Values.OrderBy(g=>g.File,Util.Equal).ToList();
            return library;
        }
    }
}
