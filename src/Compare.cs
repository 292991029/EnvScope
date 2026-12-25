using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace EnvScope
{
    internal enum Delta { Added, Gone, Changed, Unsure, Kind }
    internal sealed class Change
    {
        public Entry Old,Now;
        public PackageChange Package;
        public byte[] Supplied {get;set;}
        public bool CanSupply {get{return Old!=null&&!Old.Dir&&Old.Clip==null&&Old.Hash!=null&&Old.Size<=Originals.PerFile&&
            (Type==Delta.Gone||Type==Delta.Changed);}}
        public Delta Type;
        public string Why {get;set;}
        public string[] ChainPaths;
        public string Chain {get{return ChainPaths==null?null:String.Join(" → ",ChainPaths);}}
        public int Score {get;set;}
        public string Priority {get;set;}
        public string CategoryHint {get{return String.IsNullOrEmpty(Priority)?Category:Priority+"  ·  "+Category;}}
        public bool Picked {get;set;}
        public string Path {get{return (Now??Old).Path;}}
        public string Category {get{return Policy.Kind(Now??Old);}}
        public string State {
            get {
                switch(Type) {
                    case Delta.Added: return "新增";
                    case Delta.Gone: return "缺失";
                    case Delta.Changed: return "已修改";
                    case Delta.Kind: return "类型变化";
                    default:return "未核实";
                }
            }
        }
        public string Limitation {
            get {
                if(Type==Delta.Unsure || Type==Delta.Kind) return "证据不足";
                if(Old==null) return "";
                if(Old.Dir || Old.Clip!=null || Supplied!=null) return "";
                return CanSupply?"可提供原件":"仅有摘要";
            }
        }
        public bool CanTry {get{return Limitation=="";}}
        public string Action {
            get {
                if(!CanTry) return Limitation;
                if(Old==null) return "副本中不放入";
                if(Supplied!=null)return "原件已核对";
                return Old.Dir?"重建目录":"副本中换回";
            }
        }
        public string PrintedPath {get{return Path.Replace('/','\\');}}
        public string BeforeText {get{return Describe(Old);}}
        public string NowText {get{return Describe(Now);}}
        static string Describe(Entry f) {
            if(f==null) return "未发现";
            return f.Dir?"文件夹":Util.DataSize(f.Size)+" · "+Util.ShortHash(f.Hash);
        }
        public void Vote(int score,string reason) {
            if(score>Score && Type!=Delta.Unsure) {Score=score;Why=reason;}
        }
    }
    internal static class Compare
    {
        public static List<Change> Diff(Snapshot old,Snapshot current) {
            var result=new List<Change>();
            if(old==null) return result;
            if(old.Outline||current.Outline)throw new InvalidOperationException("请等待完整检查后再对照历史。");
            if(!Util.Equal.Equals(current.Info.Root,old.Info.Root))
                throw new InvalidOperationException("只能比较同一位置的成功记录。");
            foreach(Entry a in old.Items) {
                Entry b=current.Get(a.Path);
                Delta type;
                if(b==null) type=current.Unknown(a.Path)?Delta.Unsure:Delta.Gone;
                else if(a.Dir!=b.Dir) type=Delta.Kind;
                else if(a.Dir) continue;
                else if(!a.Verified||!b.Verified) {
                    if(a.Size==b.Size && a.Time==b.Time) continue;
                    type=Delta.Unsure;
                } else if(Util.Same(a.Hash,b.Hash)) continue;
                else type=Delta.Changed;
                result.Add(new Change{Old=a,Now=b,Type=type});
            }
            foreach(Entry b in current.Items) {
                if(old.ScopeVersion<2 && (Util.Ends(b.Path,".pyc") || (b.Packed!=null&&!Policy.Track(b.Path)) ||
                    (b.LibrarySource && !Policy.LibraryLocation(b.Path,"",current)))) continue;
                if(old.Get(b.Path)==null) result.Add(new Change{Now=b,Type=old.Unknown(b.Path)?Delta.Unsure:Delta.Added});
            }
            return result;
        }
    }

    internal sealed class Plan
    {
        public List<Change> Chosen;
        public Snapshot View;
        public string Reason="";
        public int Count;
        public long Bytes;
        public int FromRecord;
        public readonly Dictionary<string,byte[]> FromSource=new Dictionary<string,byte[]>(Util.Equal);
        public int Skipped;
        public static Plan Build(Snapshot now,IEnumerable<Change> selection) {
            return Prepare(now,selection,false);
        }
        internal static Plan Control(Snapshot now) {return Prepare(now,new Change[0],true);}
        static Plan Prepare(Snapshot now,IEnumerable<Change> selection,bool control) {
            var plan=new Plan {Chosen=selection.ToList()};
            var v=plan.View=new Snapshot{Info=now.Info};
            v.Map=new Dictionary<string,Entry>(now.Map,Util.Equal);
            if(!control&&!plan.Chosen.Any()) plan.Reason="请先选择要验证的变化。";
            if(now.Problems>0 || now.Links>0) plan.Reason="目录中有读取失败、链接或离线占位项，无法生成可靠副本。";
            if(now.Outline) plan.Reason="快速查看不能制作副本。";
            if(!now.Complete) plan.Reason="当前扫描不完整，不能制作副本。";
            if(plan.Chosen.Any(x=>!x.CanTry)) plan.Reason="所选内容不完整。修改或缺失的文件需要有旧内容才能换回。";
            if(plan.Chosen.Where(c=>c.Supplied!=null).Sum(c=>c.Supplied.LongLength)>Originals.Total)
                plan.Reason="所选原件的总大小超过 32 MB。";
            foreach(var change in plan.Chosen) {
                if(!change.CanTry) continue;
                if(change.Old==null) {v.Map.Remove(change.Path); plan.Skipped++;}
                else {
                    v.Map[change.Path]=change.Old;
                    if(change.Supplied!=null) {
                        if(!change.CanSupply||change.Supplied.LongLength!=change.Old.Size||
                            !Util.Same(Util.Hash(change.Supplied),change.Old.Hash))
                            plan.Reason="提供的原件与记录不匹配。";
                        else plan.FromSource.Add(change.Old.Path,change.Supplied);
                    } else if(!change.Old.Dir) plan.FromRecord++;
                }
            }
            var directories=new HashSet<string>(Util.Equal);
            var omitted=new HashSet<string>(plan.Chosen.Where(x=>x.Old==null && x.Now.Dir).Select(x=>x.Path),Util.Equal);
            foreach(var pair in v.Map) {
                Entry item=pair.Value;
                string parent=Util.Parent(item.Path);
                while(parent!="") {
                    if(omitted.Contains(parent)) plan.Reason="新增目录仍有保留的内容。可只勾选要排除的文件，或同时勾选该目录下的所有项目。";
                    if(v.Map.ContainsKey(parent)) {
                        if(!v.Map[parent].Dir) plan.Reason="旧文件和现有目录发生路径冲突。";
                        break;
                    }
                    directories.Add(parent);
                    parent=Util.Parent(parent);
                }
                if(!item.Dir) {
                    if(item.Hash==null) plan.Reason="包含只核对了大小和时间的文件，无法保证副本一致。";
                    plan.Count++; plan.Bytes+=item.Size;
                }
            }
            foreach(string d in directories) v.Map[d]=new Entry{Path=d,Dir=true};
            if(v.Map.Count>Policy.MaxEntries)plan.Reason="目录项过多，无法完整验证副本。";
            if(plan.Bytes>Policy.CopyLimit) plan.Reason="副本超过 2 GB，本版只允许对小型目录复验。";
            if(plan.Count==0) plan.Reason="副本中没有可用的程序文件。";
            v.Items=v.Map.Values.OrderBy(f=>f.Path,Util.Equal).ToList();
            return plan;
        }
    }

    internal static class Replica
    {
        static void VerifyState(Snapshot expected,Snapshot actual) {
            if(!actual.Complete || actual.Links>0 || actual.Items.Count!=expected.Items.Count ||
                Compare.Diff(expected,actual).Count!=0) throw new InvalidOperationException("检查后原目录又发生了变化。请重新扫描，再选择要复验的项目。");
        }
        public static string Make(Vault vault, Snapshot current,Plan plan,CancellationToken cancel,IProgress<Tick> progress) {
            return Commit(vault,current,plan,null,cancel,progress);
        }
        public static Attempt MakePair(Vault vault,Snapshot current,Snapshot baseline,Plan plan,CancellationToken cancel,IProgress<Tick> progress) {
            var control=Plan.Control(current);
            PairProof.CheckPlan(control,plan,current,baseline);
            var proof=PairProof.Create(control,plan,current.Info.Start,cancel);
            string path=Commit(vault,current,plan,control,cancel,progress);
            var trial=Attempt.FromPlan(plan,path,baseline,current);
            trial.Pair=proof;trial.Validate();
            return trial;
        }
        static string Commit(Vault vault,Snapshot current,Plan plan,Plan control,CancellationToken cancel,IProgress<Tick> progress) {
            if(plan.Reason!="") throw new InvalidOperationException(plan.Reason);
            cancel.ThrowIfCancellationRequested();
            string root=Safe.Folder(current.Info.Root,vault.Home);
            var fresh=new Scanner(vault.Home).Read(root,current.Info.Start,cancel,progress);
            VerifyState(current,fresh);
            cancel.ThrowIfCancellationRequested();
            vault.EnsureHome();
            string copies=Safe.Under(vault.Home,"Copies");
            if(!Directory.Exists(copies)) Safe.NewDir(copies);
            Safe.Check(copies);
            var drive=new DriveInfo(Path.GetPathRoot(copies));
            if(drive.AvailableFreeSpace<plan.Bytes+(control==null?0:control.Bytes)+33554432)
                throw new InvalidOperationException("剩余空间不足，未生成副本。");
            string id=Guid.NewGuid().ToString("N");
            string stage=Safe.Under(copies,"partial-"+id);
            string output=Safe.Under(copies,DateTime.Now.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+"-"+id.Substring(0,8));
            var owned=new List<string>();
            var dirs=new List<string>();
            try {
                Safe.NewDir(stage);
                dirs.Add(stage);
                if(control==null)WriteTree(root,stage,current,fresh,plan,owned,dirs,cancel,progress,"独立副本");
                else {
                    // One final rename publishes both verified trees together.
                    foreach(string side in new[]{"A","B"}) {
                        cancel.ThrowIfCancellationRequested();
                        string branch=Safe.Under(stage,side);
                        Safe.NewDir(branch);dirs.Add(branch);
                        WriteTree(root,branch,current,fresh,side=="A"?control:plan,owned,dirs,cancel,progress,"副本 "+side);
                    }
                    PairProof.EnsureLayout(stage,control,plan,cancel);
                }
                cancel.ThrowIfCancellationRequested();
                Safe.Check(stage);
                Directory.Move(stage,output);
                return output;
            } catch {
                // Remove only files and empty directories created by this operation.
                foreach(string p in owned) try { Safe.Check(p); File.Delete(p); } catch(Exception) { }
                foreach(string p in dirs.AsEnumerable().Reverse()) try { Safe.Check(p); Directory.Delete(p,false); } catch(Exception) { }
                throw;
            }
        }
        static void WriteTree(string root,string stage,Snapshot current,Snapshot fresh,Plan plan,List<string> owned,List<string> dirs,
            CancellationToken cancel,IProgress<Tick> progress,string label) {
            long sum=0;
            int count=0;
            var buffer=new byte[65536];
            var timer=System.Diagnostics.Stopwatch.StartNew();
            foreach(var f in plan.View.Items.Where(x=>x.Dir).OrderBy(x=>x.Path.Length)) {
                cancel.ThrowIfCancellationRequested();
                var path=Safe.Under(stage,f.Path);
                if(f.Path.Split('/').Any(Policy.SkipFolder)) throw new InvalidDataException("副本包含排除目录。");
                Safe.NewDir(path);
                dirs.Add(path);
            }
            Util.Send(progress,"正在生成"+label,0,0);
            foreach(Entry f in plan.View.Items.Where(x=>!x.Dir)) {
                cancel.ThrowIfCancellationRequested();
                if((!Policy.Track(f.Path) && !(f.LibrarySource && Policy.LibraryModule(f.Path) &&
                     f.Distribution!=null && Policy.LibraryLocation(f.Path,Util.Parent(f.Distribution),plan.View))
                     && !CodeArchive.VerifiedLibrary(f))||!f.Verified)
                    throw new InvalidOperationException("该文件不在安全复验范围。");
                string dest=Safe.Under(stage,f.Path);
                Safe.Check(Path.GetDirectoryName(dest));
                using(var file=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    owned.Add(dest);
                    byte[] material;
                    if(plan.FromSource.TryGetValue(f.Path,out material)) {
                        if(material.LongLength!=f.Size || !Util.Same(Util.Hash(material),f.Hash))
                            throw new InvalidDataException("原件与历史摘要不一致。");
                        file.Write(material,0,material.Length);
                    } else if(f.Clip!=null && !Object.ReferenceEquals(current.Get(f.Path),f)) {
                        if(!Policy.CanKeep(f.Path,f.Size)||!Util.Same(Util.Hash(f.Clip),f.Hash))
                            throw new InvalidDataException("成功记录中的文件副本不完整。");
                        file.Write(f.Clip,0,f.Clip.Length);
                    } else {
                        var source=fresh.Get(f.Path);
                        if(source==null || !Util.Same(source.Hash,f.Hash)) throw new InvalidOperationException("无法取得所选文件的旧内容。");
                        string src=Safe.Under(root,f.Path);
                        Safe.Check(src);
                        ReadFile.StreamChecked(src,source,file,cancel,buffer);
                    }
                }
                Safe.Check(dest);
                var verify=new Entry{Size=f.Size,Hash=f.Hash,Time=File.GetLastWriteTimeUtc(dest).Ticks};
                ReadFile.StreamChecked(dest,verify,null,cancel,buffer);
                count++; sum+=f.Size;
                if(timer.ElapsedMilliseconds>=130) {Util.Send(progress,"已写入并核对"+label,count,sum); timer.Restart();}
            }
            if(count!=plan.Count || sum!=plan.Bytes) throw new InvalidOperationException("未能核对所有文件。");
        }
    }
}
