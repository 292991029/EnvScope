using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using System.Xml;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.IO.Compression;
using System.Security.Cryptography;

namespace EnvScope
{
    // An encrypted, bounded header supports browsing without decrypting every snapshot body.
    internal sealed partial class Vault
    {
        readonly string home;
        public string Home { get { return home; } }
        const int MaxRecord=96*1024*1024;
        const int Magic=0x31535645;
        public int Unreadable { get; private set; }
        public Vault(string value) { home=Safe.Local(value); }
        static byte[] Context(string id, Type t) { return Encoding.UTF8.GetBytes("EnvScope/v1/"+id+"/"+t.Name); }
        static DataContractSerializer Codec(Type type) {
            return new DataContractSerializer(type,new DataContractSerializerSettings {MaxItemsInObjectGraph=2500000});
        }
        static byte[] Encode<T>(T value,string id) {
            using(var buf=new MemoryStream()) {
                using(var zip=new DeflateStream(buf,CompressionLevel.Fastest,true))
                using(var w=XmlDictionaryWriter.CreateBinaryWriter(zip,null,null,false)) {
                    Codec(typeof(T)).WriteObject(w,value);
                }
                if(buf.Length>MaxRecord) throw new InvalidOperationException("记录体积过大，请缩小选定范围。");
                return ProtectedData.Protect(buf.ToArray(),Context(id,typeof(T)),DataProtectionScope.CurrentUser);
            }
        }
        static T Decode<T>(byte[] bytes,string id) {
            var limits=new XmlDictionaryReaderQuotas { MaxArrayLength=Policy.MaxClip+128,MaxBytesPerRead=65536,MaxDepth=48,
                MaxNameTableCharCount=65536,MaxStringContentLength=65536 };
            using(var buf=new MemoryStream(ProtectedData.Unprotect(bytes,Context(id,typeof(T)),DataProtectionScope.CurrentUser)))
            using(var zip=new DeflateStream(buf,CompressionMode.Decompress))
            using(var rd=XmlDictionaryReader.CreateBinaryReader(zip,limits)) return (T)Codec(typeof(T)).ReadObject(rd);
        }
        static byte[] Block(BinaryReader r,int limit) {
            int count=r.ReadInt32();
            if(count<=0 || count>limit || count>r.BaseStream.Length-r.BaseStream.Position) throw new InvalidDataException();
            byte[] result=r.ReadBytes(count);
            if(result.Length!=count) throw new InvalidDataException();
            return result;
        }
        public static bool IsId(string id) { Guid g; return Guid.TryParseExact(id,"N",out g); }
        public string RecordPath(string id) {
            if(!IsId(id)) throw new InvalidDataException("记录编号无效。");
            return Safe.Under(home,id+".esc");
        }
        Card Read(string id,bool complete,out Snapshot value) {
            string path=RecordPath(id);
            Safe.Check(path);
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var r=new BinaryReader(input)) {
                if(r.ReadInt32()!=Magic) throw new InvalidDataException();
                Card c=Decode<Card>(Block(r,512*1024),id);
                if(c==null || c.Id!=id || String.IsNullOrWhiteSpace(c.Root) || String.IsNullOrEmpty(c.Label) ||
                    c.At<0 || c.At>DateTime.MaxValue.Ticks || c.Count<0 || c.Count>Policy.MaxEntries ||
                    (c.Start!="" && !Safe.Relative(c.Start))) throw new InvalidDataException();
                value=null;
                if(complete) {
                    value=Decode<Snapshot>(Block(r,MaxRecord),id);
                    if(input.Position!=input.Length || value==null || value.Info==null ||
                       value.Info.Id!=id || value.Info.Root!=c.Root || value.Info.Start!=c.Start || value.Info.At!=c.At || value.Info.HasRuntime!=c.HasRuntime ||
                       value.Info.Count!=c.Count || value.Info.Label!=c.Label || value.Info.Clips!=c.Clips || value.Info.ClipSize!=c.ClipSize)
                        throw new InvalidDataException();
                    value.Index();
                    if(value.Items.Count(x=>!x.Dir)!=c.Count || value.Items.Count(x=>x.Clip!=null)!=c.Clips ||
                       value.Items.Where(x=>x.Clip!=null).Sum(x=>x.Size)!=c.ClipSize) throw new InvalidDataException();
                } else {
                    int remaining=r.ReadInt32();
                    if(remaining<=0 || remaining>MaxRecord || remaining!=input.Length-input.Position) throw new InvalidDataException();
                }
                return c;
            }
        }
        public Snapshot Open(string id) {
            Snapshot s;
            try { Read(id,true,out s); ReadRuntime(s);return s; }
            catch(Exception e) {
                if(e is OutOfMemoryException || e is OperationCanceledException || e is CryptographicException) throw;
                throw new InvalidDataException("记录不可用或内容不完整，请选择另一条记录。",e);
            }
        }
        public List<Card> List() {
            var all=new List<Card>();
            Unreadable=0;
            if(!Directory.Exists(home)) return all;
            Safe.Check(home);
            foreach(string f in Directory.EnumerateFiles(home,"*.esc",SearchOption.TopDirectoryOnly)) {
                string id=Path.GetFileNameWithoutExtension(f);
                if(!IsId(id)|| !Util.Equal.Equals(f,RecordPath(id))) continue;
                try { Snapshot ignored; all.Add(Read(id,false,out ignored)); }
                catch(Exception e) { if(e is OutOfMemoryException) throw; Unreadable++; }
            }
            return all.OrderByDescending(c=>c.At).ToList();
        }
        public void EnsureHome() {
            if(!Directory.Exists(home)) Safe.NewDir(home);
            Safe.Check(home);
        }
        public Card Save(Snapshot s,string title,CancellationToken cancel) {
            return SaveWithRuntime(s,title,null,cancel);
        }
        partial void RuntimeFlushed();
        internal Card SaveWithRuntime(Snapshot s,string title,LoadView runtime,CancellationToken cancel) {
            if(s.Outline)throw new InvalidOperationException("快速查看不能保存为成功记录。");
            if(!s.Complete) throw new InvalidOperationException("有些位置无法读取。请解决读写问题后再记为可用，避免把缺失的内容误当成正常状态。");
            if(s.Info.Count==0) throw new InvalidOperationException("没有可记录的文件。");
            if(String.IsNullOrWhiteSpace(title)) title="确认可用";
            title=title.Trim();
            if(title.Length>80 || title.Any(Char.IsControl)) throw new InvalidOperationException("请使用 80 个字符以内的单行名称。");
            s.Info.Label=title;
            s.Info.HasRuntime=runtime!=null;
            s.Info.Id=Guid.NewGuid().ToString("N");
            string id=s.Info.Id;
            string destination=RecordPath(id);
            string temp=Safe.Under(home,id+".writing");
            cancel.ThrowIfCancellationRequested();
            byte[] extra=runtime==null?null:PackRuntime(s,runtime);
            byte[] a=Encode(s.Info,id);
            byte[] b=Encode(s,id);
            if(b.Length>MaxRecord) throw new InvalidOperationException("记录过大，未能保存。");
            cancel.ThrowIfCancellationRequested();
            EnsureHome();
            bool mine=false,wroteRuntime=false;
            try {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    mine=true;
                    using(var writer=new BinaryWriter(stream,Encoding.UTF8,true)) {
                        writer.Write(Magic); writer.Write(a.Length); writer.Write(a);
                        writer.Write(b.Length); writer.Write(b);writer.Flush();stream.Flush(true);
                    }
                }
                cancel.ThrowIfCancellationRequested();
                Safe.Check(temp);
                if(extra!=null) {
                    using(var file=new FileStream(RuntimePath(id),FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        wroteRuntime=true;
                        file.Write(extra,0,extra.Length);
                        file.Flush(true);
                    }
                    RuntimeFlushed();
                    cancel.ThrowIfCancellationRequested();
                }
                File.Move(temp,destination);
                mine=false;wroteRuntime=false;
                return s.Info.Copy();
            } finally {
                if(wroteRuntime)try {Safe.Check(RuntimePath(id));File.Delete(RuntimePath(id));}catch(Exception){}
                if(mine) try { Safe.Check(temp); File.Delete(temp); } catch (Exception) { }
            }
        }
        // Acquire the whole set before unlinking any member. A shared reader on
        // the main record or journal must not cost the user their attachment.
        static FileStream ReserveRemoval(string path,bool optional) {
            try {
                Safe.Check(path);
                if((File.GetAttributes(path)&FileAttributes.ReadOnly)!=0)
                    throw new InvalidOperationException("记录文件为只读，未删除。");
                return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Delete);
            } catch(FileNotFoundException) {
                if(!optional)throw;
                return null;
            }
        }
        public void Forget(Card card) {
            if(card==null || !IsId(card.Id))throw new InvalidDataException();
            using(RecordLock(card.Id)) {
                Snapshot ignored;
                Card current=Read(card.Id,false,out ignored);
                if(!Util.Equal.Equals(current.Root,card.Root) || current.At!=card.At) throw new InvalidOperationException("记录已经改变，请重新打开。");
                string path=RecordPath(card.Id);
                string journal=Journal(card.Id);
                using(var record=ReserveRemoval(path,false))
                using(var attempts=ReserveRemoval(journal,true))
                using(var attachment=current.HasRuntime?ReserveRemoval(RuntimePath(card.Id),true):null) {
                    if(attachment!=null)File.Delete(attachment.Name);
                    if(attempts!=null)File.Delete(attempts.Name);
                    File.Delete(record.Name);
                }
            }
        }
    }
}
