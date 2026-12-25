using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace EnvScope
{
    // One digest binds the names, types and sizes, another binds their contents. No raw files,
    // user arguments, output or additional paths enter the encrypted trial record.
    [DataContract]
    internal sealed class TreeStamp
    {
        [DataMember] public int Count;
        [DataMember] public long Bytes;
        [DataMember] public byte[] Layout;
        [DataMember] public byte[] Contents;
        public void Validate() {
            if(Count<1||Count>Policy.MaxEntries||Bytes<0||Bytes>Policy.CopyLimit||
                Layout==null||Contents==null||Layout.Length!=32||Contents.Length!=32)
                throw new InvalidDataException("对照副本摘要不完整。");
        }
        internal static byte[] Fingerprint(IEnumerable<Entry> items,bool contents,CancellationToken cancel) {
            using(var hash=SHA256.Create())
            using(var sink=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write))
            using(var w=new BinaryWriter(sink,Util.Strict,true)) {
                w.Write(contents?"contents/1":"layout/1");
                foreach(var file in items.OrderBy(f=>f.Path,StringComparer.Ordinal)) {
                    cancel.ThrowIfCancellationRequested();
                    w.Write(file.Path);w.Write(file.Dir);
                    if(file.Dir)continue;
                    w.Write(file.Size);
                    if(contents) {
                        if(file.Hash==null || file.Hash.Length!=32)throw new InvalidDataException("无法核对副本内容。");
                        w.Write(file.Hash);
                    }
                }
                w.Flush();sink.FlushFinalBlock();
                return hash.Hash;
            }
        }
        public static TreeStamp From(Plan plan,CancellationToken cancel) {
            var stamp=new TreeStamp{Count=plan.Count,Bytes=plan.Bytes,
                Layout=Fingerprint(plan.View.Items,false,cancel),Contents=Fingerprint(plan.View.Items,true,cancel)};
            stamp.Validate();
            return stamp;
        }
    }

    [DataContract]
    internal sealed class PairProof
    {
        [DataMember] public TreeStamp A;
        [DataMember] public TreeStamp B;
        [DataMember] public string EntryPoint;
        [DataMember] public int Original;
        [DataMember] public int Tried;
        [DataMember] public bool SameTask;
        [DataMember] public int Integrity;
        [DataMember] public int Revision;
        [DataMember] public long At;
        public const int Intact=1, Different=2, Unavailable=3;
        public string When {get{return At==0?"尚未记录":new DateTime(At,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);}}
        public void Validate(Attempt item) {
            if(A==null||B==null||item.Outcome!=0||!ValidChoice(Original)||!ValidChoice(Tried)||
               Integrity<0||Integrity>Unavailable||Revision<0||At<0||At>DateTime.MaxValue.Ticks||
               (EntryPoint!=""&&!Safe.Relative(EntryPoint))||
               (Revision==0&&(Original!=0||Tried!=0||At!=0||SameTask||Integrity!=0))||
               (Revision>0&&(At==0||Integrity==0)))
                throw new InvalidDataException("对照复验记录无效。");
            A.Validate();B.Validate();
            if(A.Bytes+B.Bytes>Policy.CopyLimit || item.Count!=B.Count || item.Bytes!=B.Bytes || Util.Same(A.Contents,B.Contents))
                throw new InvalidDataException("对照复验的两份文件摘要异常。");
        }
        internal static bool ValidChoice(int n) {return n>=0&&n<Attempt.Choices.Length;}
        public bool Supported {get{return Integrity==Intact && Original==2 && Tried==1 && SameTask;}}
        public string Status {
            get {
                if(Integrity==Different)return "副本有变化";
                if(Integrity==Unavailable)return "副本未核实";
                if(Original==3||Tried==3)return "无法比较";
                if(Original==0||Tried==0)return Original==Tried?"等待对照":"待测另一份";
                if(!SameTask || Integrity!=Intact)return "条件待核对";
                if(Supported)return "支持所选变化";
                if(Original==1)return Tried==1?"未复现":"换回后失败";
                return "仍然失败";
            }
        }
        public string Explanation(int count) {
            if(Integrity==Different)return "核对时发现文件增减或内容变化，无法把结果只归于所选项。建议重新生成，将输出保存在两份副本之外。";
            if(Integrity==Unavailable)return "副本已移动、包含链接，或无法完整读取。这次只能保留你的标记。";
            if(Original==3||Tried==3)return "有一份副本的结果无法与原任务比较。请先核对入口、所需资源和输出标准。";
            if(Original==0||Tried==0)return "请分别用 A 和 B 做同一件事，再记录结果。只打开窗口不算整个任务成功。";
            if(!SameTask || Integrity!=Intact)return "尚未确认两次任务的输入、参数、失败表现与判断标准可比，暂不归因。";
            if(Supported)return "你标记 A 重现故障，B 完成任务。"+(count>1?
                "结果支持所选的 "+count+" 项作为一组影响任务，不能确定是哪一项。":"结果支持所选变化与故障有关。")+
                "可再用 A 复测，排除偶发因素。";
            if(Original==1)return Tried==1?"两份副本都成功，A 没有复现本次问题。请核对原入口、外部路径和运行条件。":
                "A 成功，换回后的 B 失败。当前结果不支持换回这些内容，请先核对依赖是否成组。";
            return "两份都失败。只换回所选内容还不够，也可能是副本缺少相同的资源。";
        }
        public string Files {
            get {
                if(Integrity==Intact)return "记录结果时，两份副本的相对路径与文件内容均与生成时一致。";
                if(Integrity==Different)return "核对时副本与生成时的内容或目录不同。";
                if(Integrity==Unavailable)return "记录时无法完成文件核对。";
                return "生成时已核对。保存验证结果时会重新检查两份副本。";
            }
        }

        internal static void CheckPlan(Plan control,Plan plan,Snapshot now,Snapshot baseline) {
            if(control.Reason!="")throw new InvalidOperationException(control.Reason);
            if(plan.Reason!="")throw new InvalidOperationException(plan.Reason);
            if(control.Bytes+plan.Bytes>Policy.CopyLimit)throw new InvalidOperationException("两份对照副本合计超过 2 GB。可以返回，改用一份独立副本。");
            if(baseline==null || !Util.Equal.Equals(baseline.Info.Root,now.Info.Root) || plan.Chosen.Count==0)
                throw new InvalidOperationException("需要与当前软件对应的成功记录和所选变化。");
            var selected=new HashSet<string>(Util.Equal);
            var allowedParents=new HashSet<string>(Util.Equal);
            foreach(var c in plan.Chosen) {
                if(!selected.Add(c.Path)||c.Old!=baseline.Get(c.Path)||c.Now!=now.Get(c.Path)||!c.CanTry||
                   plan.View.Get(c.Path)!=c.Old)throw new InvalidOperationException("所选变化已失效，请重新检查。");
                for(string parent=Util.Parent(c.Path);parent!="";parent=Util.Parent(parent))allowedParents.Add(parent);
            }
            foreach(var d in Compare.Diff(control.View,plan.View)) {
                if(selected.Remove(d.Path))continue;
                if(d.Type==Delta.Added && d.Now.Dir && allowedParents.Contains(d.Path))continue;
                throw new InvalidOperationException("两份副本之间还有未选中的变化，无法对照。");
            }
            if(selected.Count!=0)throw new InvalidOperationException("所选变化没有形成可比较的差异。");
        }
        internal static PairProof Create(Plan control,Plan plan,string start,CancellationToken cancel) {
            return new PairProof{A=TreeStamp.From(control,cancel),B=TreeStamp.From(plan,cancel),EntryPoint=start??""};
        }
        // Inspect only the exact children of the app-created trial. Check both rosters
        // against the sealed layouts before opening any file for a post-run comparison.
        static List<Entry> Inventory(string root,CancellationToken cancel) {
            var all=new List<Entry>();
            var todo=new Stack<string>();todo.Push("");
            while(todo.Count>0) {
                cancel.ThrowIfCancellationRequested();
                var parent=todo.Pop();
                string folder=parent==""?root:Safe.Under(root,parent);
                Safe.Check(folder);
                foreach(var file in new DirectoryInfo(folder).EnumerateFileSystemInfos()) {
                    cancel.ThrowIfCancellationRequested();
                    string path=Util.Join(parent,file.Name);
                    if(!Safe.Relative(path)||Safe.Linked(file.Attributes)||all.Count>=Policy.MaxEntries)
                        throw new InvalidDataException("副本中有未支持的目录项。");
                    var entry=new Entry{Path=path,Dir=(file.Attributes&FileAttributes.Directory)!=0,Time=file.LastWriteTimeUtc.Ticks};
                    if(entry.Dir)todo.Push(path);
                    else entry.Size=((FileInfo)file).Length;
                    all.Add(entry);
                }
            }
            return all;
        }
        internal static void EnsureLayout(string path,Plan control,Plan plan,CancellationToken token) {
            foreach(string side in new[]{"A","B"}) {
                var items=Inventory(Safe.Under(path,side),token);
                if(!Util.Same(TreeStamp.Fingerprint(items,false,token),TreeStamp.Fingerprint((side=="A"?control:plan).View.Items,false,token)))
                    throw new InvalidDataException("生成期间目录发生变化，未完成对照。");
            }
        }
        static bool ReadBack(string path,List<Entry> list,TreeStamp expected,string label,CancellationToken token,IProgress<Tick> progress) {
            int n=0;long bytes=0;
            var buffer=new byte[65536];
            var timer=System.Diagnostics.Stopwatch.StartNew();
            foreach(var f in list.Where(e=>!e.Dir)) {
                token.ThrowIfCancellationRequested();
                string p=Safe.Under(path,f.Path);Safe.Check(p);
                f.Hash=ReadFile.StreamChecked(p,f,null,token,buffer);
                bytes+=f.Size;n++;
                if(timer.ElapsedMilliseconds>=140) { Util.Send(progress,"核对副本 "+label,n,bytes);timer.Restart(); }
            }
            return n==expected.Count && bytes==expected.Bytes && Util.Same(TreeStamp.Fingerprint(list,true,token),expected.Contents);
        }
        internal int Inspect(Vault vault,Attempt item,CancellationToken token,IProgress<Tick> progress) {
            token.ThrowIfCancellationRequested();
            string path=vault.CopyLocation(item);
            string a=Safe.Under(path,"A"),b=Safe.Under(path,"B");
            try {
                var x=Inventory(a,token);var y=Inventory(b,token);
                if(!Util.Same(TreeStamp.Fingerprint(x,false,token),A.Layout)||
                   !Util.Same(TreeStamp.Fingerprint(y,false,token),B.Layout))return Different;
                if(!ReadBack(a,x,A,"A",token,progress)||!ReadBack(b,y,B,"B",token,progress))return Different;
                if(!Unchanged(a,x,token)||!Unchanged(b,y,token))return Different;
                return Intact;
            } catch(Exception e) {
                if(!ReadFile.Recoverable(e)&&!(e is InvalidOperationException)&&!(e is InvalidDataException))throw;
                return Unavailable;
            }
        }
        static bool Unchanged(string root,List<Entry> prior,CancellationToken token) {
            var now=Inventory(root,token);
            if(now.Count!=prior.Count)return false;
            var index=prior.ToDictionary(f=>f.Path,StringComparer.Ordinal);
            foreach(var entry in now) {
                Entry before;
                if(!index.TryGetValue(entry.Path,out before)||before.Dir!=entry.Dir||
                    (!entry.Dir&&(before.Size!=entry.Size || before.Time!=entry.Time)))return false;
            }
            return true;
        }
    }
}
