using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;

namespace EnvScope
{
    // A self-reported observation about an explicit experiment. Never used as an automatic
    // "known good" state. The software cannot know whether the user's task really succeeded.
    [DataContract]
    internal sealed class Attempt
    {
        internal static readonly string[] Choices={"尚未验证","同一任务成功","仍然失败","无法比较"};
        [DataMember] public string DirectoryName;
        [DataMember] public long At;
        [DataMember] public int Count;
        [DataMember] public long Bytes;
        [DataMember] public int Changed;
        [DataMember] public int Replaced;
        [DataMember] public int Omitted;
        [DataMember] public string[] Paths;
        [DataMember] public int Outcome;
        [DataMember] public int Input;
        [DataMember(EmitDefaultValue=false)] public PairProof Pair;
        public string Status {get{return Pair==null?Choices[Outcome]:Pair.Status;}}
        public string When {get{return new DateTime(At,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");}}
        public string Summary {get{return (Pair==null?"":"A/B    ·    ")+When+"    ·    "+Changed+" 项变化    ·    "+Util.DataSize(Bytes+(Pair==null?0:Pair.A.Bytes));}}
        public string First {get{return Paths[0].Replace('/','\\')+(Changed>1?"  等 "+Changed+" 项":"");}}
        public void Validate() {
            if(String.IsNullOrEmpty(DirectoryName) || !Regex.IsMatch(DirectoryName,@"^[0-9]{8}-[0-9]{6}-[0-9a-f]{8}\z") ||
                Count<1 || Bytes<0 || At<0 || At>DateTime.MaxValue.Ticks || Changed<1 || Replaced<0 || Omitted<0 ||
                Outcome<0 || Outcome>=Choices.Length || Input<0 || Input>2 || Paths==null || Paths.Length==0 ||
                Paths.Length>24 || Paths.Length>Changed || Paths.Any(p=>!Safe.Relative(p)))
                throw new InvalidDataException("复验记录有误，已停止读取。");
            if(Pair!=null)Pair.Validate(this);
        }
        internal static Attempt FromPlan(Plan plan,string folder,Snapshot old,Snapshot now) {
            var a=new Attempt { DirectoryName=Path.GetFileName(folder),At=DateTime.UtcNow.Ticks,Count=plan.Count,Bytes=plan.Bytes,
                Changed=plan.Chosen.Count,Replaced=plan.FromRecord+plan.FromSource.Count,Omitted=plan.Skipped,
                Paths=plan.Chosen.Take(24).Select(c=>c.Path).ToArray(),
                Input=old.Input==null||now.Input==null?0:old.Input.Matches(now.Input)?1:2,Outcome=0 };
            a.Validate();
            return a;
        }
    }
    [DataContract]
    internal sealed class AttemptList
    {
        [DataMember] public List<Attempt> Items=new List<Attempt>();
    }
    internal sealed partial class Vault
    {
        const int MaxJournalBytes=4*1024*1024;
        string Journal(string id) {
            if(!IsId(id))throw new InvalidDataException();
            return Safe.Under(home,id+".esv");
        }
        public string CopyLocation(Attempt attempt) {
            attempt.Validate();
            return Safe.Under(home,"Copies/"+attempt.DirectoryName);
        }
        public List<Attempt> Attempts(string id) {
            string path=Journal(id);
            Safe.Check(home);
            if(!File.Exists(path))return new List<Attempt>();
            Safe.Check(path);
            if(new FileInfo(path).Length>MaxJournalBytes)throw new InvalidDataException("复验记录过大。");
            var book=Decode<AttemptList>(File.ReadAllBytes(path),id);
            if(book==null||book.Items==null||book.Items.Count>2000)throw new InvalidDataException("无法读取复验记录。");
            var seen=new HashSet<string>(Util.Equal);
            foreach(var a in book.Items) {
                if(a==null)throw new InvalidDataException();
                a.Validate();
                if(!seen.Add(a.DirectoryName))throw new InvalidDataException();
            }
            return book.Items.OrderByDescending(a=>a.At).ToList();
        }
        FileStream RecordLock(string id) {
            string file=Safe.Under(home,id+".busy");
            Safe.Check(home);
            if(File.Exists(file)) Safe.Check(file);
            return new FileStream(file,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,64,FileOptions.DeleteOnClose);
        }
        public void RecordAttempt(Card card,Attempt item,int? outcome) {
            UpdateAttempt(card,item,outcome,null,CancellationToken.None);
        }
        public Attempt RecordPair(Card card,Attempt item,int a,int b,bool matched,CancellationToken cancel,IProgress<Tick> progress) {
            item.Validate();
            if(item.Pair==null||!PairProof.ValidChoice(a)||!PairProof.ValidChoice(b)||item.Pair.Revision==Int32.MaxValue)
                throw new InvalidOperationException("对照结果无效。");
            // Resolve and verify the persisted pair only. Do not trust paths or digests from a stale view.
            var prior=Attempts(card.Id).SingleOrDefault(t=>t.DirectoryName==item.DirectoryName);
            if(prior==null||prior.Pair==null||prior.At!=item.At||prior.Pair.Revision!=item.Pair.Revision)
                throw new InvalidOperationException("对照记录已改变，请重新查看。");
            var updated=prior.Pair;
            int checkedState=updated.Inspect(this,prior,cancel,progress);
            cancel.ThrowIfCancellationRequested();
            updated.Original=a;updated.Tried=b;updated.SameTask=matched;
            updated.At=DateTime.UtcNow.Ticks;updated.Integrity=checkedState;updated.Revision++;
            updated.Validate(prior);
            UpdateAttempt(card,item,null,updated,cancel);
            return prior;
        }
        void UpdateAttempt(Card card,Attempt item,int? outcome,PairProof proof,CancellationToken cancel) {
            item.Validate();
            string path=Journal(card.Id);
            using(RecordLock(card.Id)) {
                Snapshot unused;
                var owner=Read(card.Id,false,out unused);
                if(!Util.Equal.Equals(card.Root,owner.Root)||card.At!=owner.At)
                    throw new InvalidOperationException("关联记录已改变。");
                var entries=Attempts(card.Id);
                var existing=entries.SingleOrDefault(a=>a.DirectoryName==item.DirectoryName);
                if(proof!=null) {
                    if(existing==null||existing.At!=item.At||existing.Pair==null||item.Pair==null||
                       existing.Pair.Revision!=item.Pair.Revision||proof.Revision!=existing.Pair.Revision+1||
                       !Util.Same(existing.Pair.A.Contents,proof.A.Contents)||!Util.Same(existing.Pair.B.Contents,proof.B.Contents))
                        throw new InvalidOperationException("另一处已更新这次对照，请重新查看。");
                    existing.Pair=proof;
                    existing.Validate();
                } else if(outcome.HasValue) {
                    if(existing==null||existing.Pair!=null||item.Pair!=null||existing.At!=item.At||existing.Outcome!=item.Outcome)
                        throw new InvalidOperationException("另一处已更新这次复验，请重新查看。");
                    existing.Outcome=outcome.Value;
                    existing.Validate();
                } else {
                    if(item.Outcome!=0||existing!=null||(item.Pair!=null&&item.Pair.Revision!=0))
                        throw new InvalidOperationException("复验记录已经存在或状态无效。");
                    if(entries.Count>=2000)throw new InvalidOperationException("此任务已有 2,000 条复验记录。");
                    entries.Add(item);
                }
                byte[] bytes=Encode(new AttemptList{Items=entries},card.Id);
                if(bytes.Length>MaxJournalBytes)throw new InvalidOperationException("复验记录过大，无法继续追加。");
                string temp=Safe.Under(home,Guid.NewGuid().ToString("N")+".writing");
                bool ours=false;
                try {
                    using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        ours=true;file.Write(bytes,0,bytes.Length);file.Flush(true);
                    }
                    Safe.Check(temp);
                    cancel.ThrowIfCancellationRequested();
                    if(File.Exists(path)) {
                        Safe.Check(path);
                        File.Replace(temp,path,null);
                    } else File.Move(temp,path);
                    ours=false;
                } finally {if(ours)try {Safe.Check(temp); File.Delete(temp);} catch(Exception) { }}
            }
        }
    }
}
