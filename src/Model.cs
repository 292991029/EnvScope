using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Runtime.Serialization;
using System.Threading;

namespace EnvScope
{
    // Only explicitly marked fields can enter a saved record. Never serialize user logs.
    [DataContract]
    internal sealed class Entry
    {
        [DataMember] public string Path;
        [DataMember] public bool Dir;
        [DataMember] public long Size;
        [DataMember] public long Time;
        [DataMember(EmitDefaultValue=false)] public byte[] Hash;
        [DataMember(EmitDefaultValue=false)] public byte[] Clip;
        [DataMember(EmitDefaultValue=false)] public Script Launch;
        [DataMember(EmitDefaultValue=false)] public Search Search;
        [DataMember(EmitDefaultValue=false)] public bool LibrarySource;
        [DataMember(EmitDefaultValue=false)] public string Distribution;
        [DataMember(EmitDefaultValue=false)] public PackageHeader Header;
        [DataMember(EmitDefaultValue=false)] public string[] Packed;
        [IgnoreDataMember] public References Mentions;
        [IgnoreDataMember] public string[] Imports;
        public bool Verified { get { return Dir || Hash != null; } }
    }

    [DataContract]
    internal sealed class Script
    {
        [DataMember] public string Python;
        [DataMember] public string Program;
        [DataMember] public string Note;
        [DataMember] public bool Approximate;
    }

    [DataContract]
    internal sealed class Search
    {
        [DataMember] public List<string> Roots = new List<string>();
        [DataMember] public bool Site;
        [DataMember] public bool Partial;
    }

    [DataContract]
    internal sealed class Gap
    {
        [DataMember] public string File;
        [DataMember] public string Owner;
        [DataMember] public bool Missing;
    }

    [DataContract]
    internal sealed class Card
    {
        [DataMember] public string Id;
        [DataMember] public string Root;
        [DataMember] public string Label;
        [DataMember] public string Start;
        [DataMember] public long At;
        [DataMember] public int Count;
        [DataMember] public int Clips;
        [DataMember] public long ClipSize;
        [DataMember(EmitDefaultValue=false)] public bool HasRuntime;
        public Card Copy() { return (Card)MemberwiseClone(); }
        public string LocalDate { get { return new DateTime(At,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"); } }
        public string Name { get { return System.IO.Path.GetFileName(Root); } }
        public override string ToString() { return LocalDate.Substring(0,16) + "    " + Label; }
    }

    [DataContract]
    internal sealed class InputStamp
    {
        // No user-file name, parent, arguments, raw input or last-write time is serialized.
        [DataMember] public long Bytes;
        [DataMember] public byte[] Hash;
        public const long Limit=64L*1024*1024;
        public bool Matches(InputStamp other) {
            return other!=null && Bytes==other.Bytes && Util.Same(Hash,other.Hash);
        }
        public static InputStamp Read(string path,CancellationToken cancel) {
            string file=Safe.Local(path);
            Safe.Check(file);
            var src=new FileInfo(file);
            if(!src.Exists || src.Length>Limit)
                throw new InvalidOperationException("请选择不超过 64 MB 的单个本地输入文件。");
            var entry=new Entry {Size=src.Length,Time=src.LastWriteTimeUtc.Ticks};
            return new InputStamp {Bytes=entry.Size,Hash=ReadFile.StreamChecked(file,entry,null,cancel,new byte[65536])};
        }
    }

    [DataContract]
    internal sealed class Snapshot
    {
        // An outline never enters history. It lets users inspect the launcher while hashes are pending.
        public bool Outline {get;set;}
        [IgnoreDataMember] internal LoadView Runtime;
        [IgnoreDataMember] internal string RuntimeNotice="";
        public long InventoryBytes {get;set;}
        public int SkippedImages {get;set;}
        [DataMember] public Card Info = new Card();
        // A missing field in 0.1 records means this file category was not observed yet.
        [DataMember(EmitDefaultValue=false)] public int ScopeVersion=2;
        [DataMember(EmitDefaultValue=false)] public InputStamp Input {get;set;}
        [DataMember] public List<Entry> Items = new List<Entry>();
        [DataMember] public List<Gap> Gaps = new List<Gap>();
        [DataMember] public int Checked;
        [DataMember] public int Receipts;
        [DataMember] public int Untrusted;
        [DataMember] public int Problems;
        [DataMember] public int Weak;
        [DataMember] public int Links;
        [DataMember] public int Excluded;
        [DataMember] public long Bytes;
        [DataMember] public List<string> Warnings = new List<string>();
        public Dictionary<string,Entry> Map = new Dictionary<string,Entry>(Util.Equal);
        [DataMember] public HashSet<string> Blocked = new HashSet<string>(Util.Equal);
        [DataMember(EmitDefaultValue=false)] HashSet<string> excludedArchives;
        static string ArchiveKey(string path) {
            return Convert.ToBase64String(Util.Hash(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        }
        public void NoteExcludedArchive(string path) {
            if(excludedArchives==null)excludedArchives=new HashSet<string>(StringComparer.Ordinal);
            excludedArchives.Add(ArchiveKey(path));
        }
        public void IncludeArchive(string path) {if(excludedArchives!=null)excludedArchives.Remove(ArchiveKey(path));}
        public bool Unknown(string path) {
            if(excludedArchives!=null && Util.Ends(path,".zip") && excludedArchives.Contains(ArchiveKey(path)))return true;
            for(string p=path; !String.IsNullOrEmpty(p); p=Util.Parent(p)) if(Blocked.Contains(p)) return true;
            return false;
        }
        public bool Complete { get { return Problems == 0; } }
        public Entry Get(string path) {
            Entry result;
            return !String.IsNullOrEmpty(path) && Map.TryGetValue(path,out result) ? result : null;
        }
        public bool HasFile(string path) { Entry e=Get(path); return e!=null && !e.Dir; }
        public bool HasDir(string path) { Entry e=Get(path); return path=="" || (e!=null && e.Dir); }
        public void Problem(string message) {
            Problems++;
            if (Warnings.Count < 8) Warnings.Add(message);
        }
        public void Index() {
            if(Input!=null && (Input.Bytes<0 || Input.Bytes>InputStamp.Limit || Input.Hash==null || Input.Hash.Length!=32))
                throw new InvalidDataException("输入文件摘要不完整。");
            if (Info==null || Items==null || Gaps==null || Warnings==null ||
                Items.Count>Policy.MaxEntries || Gaps.Count>Policy.MaxGaps || (excludedArchives!=null &&
                (excludedArchives.Count>512||excludedArchives.Any(x=>x==null||x.Length!=44)))) throw new InvalidDataException();
            Map = new Dictionary<string,Entry>(Util.Equal);
            Blocked = new HashSet<string>(Blocked ?? new HashSet<string>(),Util.Equal);
            int packed=0,headers=0,rules=0;
            foreach(Entry f in Items) {
                if (f==null || !Safe.Relative(f.Path) || Map.ContainsKey(f.Path) || f.Size<0 ||
                    (f.Header!=null && (!f.Header.Valid(f) || ++headers>PackageHeader.MaxPackages ||
                       (rules+=f.Header.Requires.Length)>PackageHeader.MaxRules)) ||
                    (f.Packed!=null && (!CodeArchive.Valid(f) || (packed+=f.Packed.Length)>CodeArchive.Total)) ||
                    (f.LibrarySource && (f.Dir||f.Hash==null||!Policy.LibraryModule(f.Path))) ||
                    (f.Distribution!=null && (!Safe.Relative(f.Distribution)||EnvScope.Receipts.Owner(f.Distribution)==null)) ||
                    (f.Hash!=null && f.Hash.Length!=32) || (f.Dir && (f.Hash!=null || f.Clip!=null)) ||
                    (f.Clip!=null && (f.Clip.Length!=f.Size || !Util.Same(Util.Hash(f.Clip),f.Hash) ||
                    !Policy.CanKeep(f.Path,f.Size)))) throw new InvalidDataException("记录中的文件索引不完整。");
                Map.Add(f.Path,f);
            }
            foreach (Gap g in Gaps) if(!Safe.Relative(g.File)) throw new InvalidDataException();
        }
    }

    internal sealed class Tick
    {
        public string Step;
        public int Number;
        public long Bytes;
        public Tick(string s,int n,long b) { Step=s; Number=n; Bytes=b; }
    }

    internal static class Util
    {
        public static readonly StringComparer Equal=StringComparer.OrdinalIgnoreCase;
        public static readonly UTF8Encoding Strict=new UTF8Encoding(false,true);
        public static string AppVersion {
            get {
                var v=System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major+"."+v.Minor+"."+v.Build;
            }
        }
        public static string ShortVersion {
            get {
                var v=System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major+"."+v.Minor;
            }
        }
        public static string Leaf(string path) { int i=path.LastIndexOf('/'); return i<0?path:path.Substring(i+1); }
        public static string Parent(string path) { int i=path.LastIndexOf('/'); return i<0?"":path.Substring(0,i); }
        public static string Join(string dir,string name) { return String.IsNullOrEmpty(dir)?name:dir+"/"+name; }
        public static bool Ends(string path,string s) { return path.EndsWith(s,StringComparison.OrdinalIgnoreCase); }
        public static bool Begins(string path,string s) { return path.StartsWith(s,StringComparison.OrdinalIgnoreCase); }
        public static byte[] Hash(byte[] b) { using(SHA256 s=SHA256.Create()) return s.ComputeHash(b); }
        public static bool Same(byte[] a,byte[] b) { return a!=null && b!=null && a.SequenceEqual(b); }
        public static string ShortHash(byte[] a) { return a==null?"无摘要":BitConverter.ToString(a,0,6).Replace("-","").ToLowerInvariant(); }
        public static string DataSize(long n) {
            if(n>=1073741824) return (n/1073741824.0).ToString("0.##")+" GB";
            if(n>=1048576) return (n/1048576.0).ToString("0.##")+" MB";
            if(n>=1024) return (n/1024.0).ToString("0.#")+" KB";
            return n+" B";
        }
        public static string Decode(byte[] bytes,bool allowLegacy) {
            try { return Strict.GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) {
                if(!allowLegacy) return null;
                try { return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetString(bytes); }
                catch (ArgumentException) { return null; }
            }
        }
        public static void Send(IProgress<Tick> progress,string step,int count,long size) {
            if(progress!=null) progress.Report(new Tick(step,count,size));
        }
        public static string Friendly(Exception ex) {
            if(ex is OperationCanceledException) return "已取消，没有更新成功记录。";
            if(ex is UnauthorizedAccessException) return "没有读写权限。请确认软件目录可读，并将 EnvScope 放在可写的独立文件夹。";
            if(ex is PathTooLongException) return "路径过长，请换一个层级较浅的目录。";
            if(ex is CryptographicException) return "Windows 无法保护或读取记录。请使用保存记录时的 Windows 账户和系统。";
            if(ex is DirectoryNotFoundException || ex is FileNotFoundException) return "找不到指定目录或文件，它可能已被移动。请重新选择。";
            if(ex is InvalidOperationException || ex is InvalidDataException) return ex.Message;
            if(ex is IOException) return "无法读写文件。请检查空间、文件占用情况和目录权限。";
            return "本次操作未完成。请重新扫描后再试。";
        }
    }
}
