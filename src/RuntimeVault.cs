using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace EnvScope
{
    // Separate from the static snapshot: loss, bad format or unreadable ciphertext does not break .esc.
    internal sealed partial class Vault
    {
        internal const int RuntimeLimit=1024*1024;
        internal string RuntimePath(string id) {
            if(!IsId(id))throw new InvalidDataException();
            return Safe.Under(home,id+".esr");
        }
        static bool LabelAllowed(string stage) {
            return !String.IsNullOrWhiteSpace(stage)&&stage.Length<=44&&stage==stage.Trim()&&
                !stage.Any(Char.IsControl)&&stage.IndexOfAny(new[]{'\\','/',':','@','%','\u202e','\u202d'})<0;
        }
        static bool KnownFile(Snapshot s,LoadedFile file) {
            if(file==null || !Safe.Name(file.Name) || file.Changed ||
                !(Util.Ends(file.Name,".dll")||Util.Ends(file.Name,".pyd")))return false;
            if(file.External)return file.Digest==null;
            if(!Safe.Relative(file.Relative)||!Util.Equal.Equals(Util.Leaf(file.Relative),file.Name))return false;
            var found=s.Get(file.Relative);
            return found!=null && !found.Dir && (file.Digest==null ? found.Hash==null : Util.Same(file.Digest,found.Hash));
        }
        internal static string AttachmentIssue(Snapshot s,LoadView view) {
            if(view==null)return "先在「实际加载」里将本次成功观察设为对照。";
            if(s==null || s.Outline || !s.Complete || !view.Complete || view.Architecture!="x64" ||
               view.Files.Count>4096 || !Util.Equal.Equals(view.Root,s.Info.Root) ||
               !Safe.Relative(view.Image)||!Util.Ends(view.Image,".exe")||!s.HasFile(view.Image) ||
               !s.HasFile(view.Start)||!Util.Equal.Equals(view.Start,s.Info.Start))
                return "请确认入口和工作进程，再重新记录完整的成功观察。";
            if(!LabelAllowed(view.Stage))return "请填写简短任务阶段，避免路径、账号和命令，再重新记录。";
            if(view.Files.Any(f=>!KnownFile(s,f)))return "有组件已变化、未扫描或无法核对。请重扫后重新观察，或只存文件记录。";
            return "";
        }
        static byte[] PackRuntime(Snapshot s,LoadView view) {
            string problem=AttachmentIssue(s,view);
            if(problem!="")throw new InvalidOperationException(problem);
            using(var stream=new MemoryStream())
            using(var writer=new BinaryWriter(stream,Util.Strict,true)) {
                writer.Write(LoadView.Format);
                writer.Write(s.Info.At);
                writer.Write(view.At.ToUniversalTime().Ticks);
                writer.Write(view.Architecture);
                writer.Write(view.Image);
                writer.Write(view.Stage);
                writer.Write(view.Files.Count);
                // Root and start are in the bound static card. Digests are resolved from that snapshot.
                foreach(var file in view.Files) {
                    writer.Write(file.External);
                    writer.Write(file.External?file.Name:file.Relative);
                    if(stream.Length>RuntimeLimit)throw new InvalidOperationException("运行观察超过大小限制，请只保存静态记录。");
                }
                writer.Flush();
                byte[] data=ProtectedData.Protect(stream.ToArray(),Context(s.Info.Id,typeof(LoadView)),DataProtectionScope.CurrentUser);
                if(data.Length>RuntimeLimit)throw new InvalidOperationException("运行观察超过大小限制，请只保存静态记录。");
                return data;
            }
        }
        static LoadView UnpackRuntime(Snapshot s,byte[] bytes) {
            byte[] plain=ProtectedData.Unprotect(bytes,Context(s.Info.Id,typeof(LoadView)),DataProtectionScope.CurrentUser);
            if(plain.Length>RuntimeLimit)throw new InvalidDataException();
            using(var stream=new MemoryStream(plain))
            using(var r=new BinaryReader(stream,Util.Strict)) {
                if(r.ReadInt32()!=LoadView.Format || r.ReadInt64()!=s.Info.At)throw new InvalidDataException();
                var view=new LoadView{Root=s.Info.Root,Start=s.Info.Start,At=new DateTime(r.ReadInt64(),DateTimeKind.Utc),
                    Architecture=r.ReadString(),Image=r.ReadString(),Stage=r.ReadString()};
                int count=r.ReadInt32();
                if(count<1||count>4096)throw new InvalidDataException();
                for(int i=0;i<count;i++) {
                    byte category=r.ReadByte();
                    if(category>1)throw new InvalidDataException();
                    string rel=r.ReadString();
                    if(category==1)view.Files.Add(new LoadedFile{Name=rel});
                    else {
                        var entry=s.Get(rel);
                        if(entry==null)throw new InvalidDataException();
                        view.Files.Add(new LoadedFile{Name=Util.Leaf(rel),Relative=rel,Digest=entry.Hash});
                    }
                }
                if(stream.Position!=stream.Length||AttachmentIssue(s,view)!="")throw new InvalidDataException();
                return view;
            }
        }
        void ReadRuntime(Snapshot s) {
            s.Runtime=null;
            s.RuntimeNotice="";
            if(!s.Info.HasRuntime)return;
            try {
                var path=RuntimePath(s.Info.Id);
                Safe.Check(path);
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var reader=new BinaryReader(file)) {
                    if(file.Length<=0||file.Length>RuntimeLimit)throw new InvalidDataException();
                    s.Runtime=UnpackRuntime(s,reader.ReadBytes((int)file.Length));
                }
            } catch(Exception e) {
                if(e is OutOfMemoryException||e is OperationCanceledException)throw;
                s.RuntimeNotice="运行附件缺失或无法读取，静态记录仍可用。";
            }
        }
    }
}
