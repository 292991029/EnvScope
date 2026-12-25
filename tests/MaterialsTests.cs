using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Linq;
using System.Collections.Generic;

namespace EnvScope
{
    internal static partial class Tests
    {
        static string Wheel(string name,params string[] entries) {
            string path=Path.Combine(top,name+".whl");
            using(var fs=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
            using(var z=new ZipArchive(fs,ZipArchiveMode.Create)) {
                for(int i=0;i<entries.Length;i+=2) {
                    var e=z.CreateEntry(entries[i]);
                    using(var w=new StreamWriter(e.Open(),new UTF8Encoding(false)))w.Write(entries[i+1]);
                }
            }
            return path;
        }
        static string Receipt(string name,string source) {
            return name+",sha256="+Checksum(source)+","+Encoding.UTF8.GetByteCount(source)+"\n";
        }
        static void Materials() {
            string root=New("原件 测试");
            var v=new Vault(Path.Combine(top,"materials-vault"));
            var scan=new Scanner(v.Home);
            const string old="def run(): return 1";
            const string api="painter/api.py";
            const string lib="site/"+api;
            const string token="def split(): return 'ok'";
            const string report="site/painter-1.0.dist-info/RECORD";
            string record=Receipt(api,old)+Receipt("painter/token.py",token);
            Put(root,lib,old);
            Put(root,"site/painter/token.py",token);
            Put(root,"site/painter/cookies.py","private cookies");
            Put(root,"auth.py","do not include");
            Put(root,"site/painter/tokens.json","private key");
            Put(root,report,record);
            Put(root,"workflow.json","some private input");
            Put(root,"myapp.py","from painter import api");
            var a=scan.Read(root,null,off,null);
            Is(a.Get("site/painter/token.py").LibrarySource && a.Checked==2,"allow listed module checked against RECORD");
            Is(!a.HasFile("auth.py")&&!a.HasFile("site/painter/cookies.py")&&!a.HasFile("site/painter/tokens.json"),"other sensitive files excluded");
            string selected=Path.Combine(root,"workflow.json");
            a.Input=InputStamp.Read(selected,off);
            Scanner.Keep(a,off,null,selected);
            Is(a.Get("workflow.json").Clip==null,"input bypasses optional retention");
            Is(a.Get(lib).Distribution=="site/painter-1.0.dist-info","RECORD identifies verified owner");
            var saved=v.Save(a,"导出成功",off);
            var prior=v.Open(saved.Id);
            Is(prior.Input.Matches(a.Input),"input hash roundtrip");
            Put(root,"workflow.json","some private inpuT");
            Put(root,lib,"def run(): return 2");
            Put(root,"site/painter/token.py","unverified");
            var b=scan.Read(root,null,off,null);
            b.Input=InputStamp.Read(selected,off);
            Is(!prior.Input.Matches(b.Input) && prior.Input.Bytes==b.Input.Bytes,"input content differs with same size");
            Is(!b.HasFile("site/painter/token.py") && b.Unknown("site/painter/token.py"),"unverified token.py withheld");
            var review=Diagnose.Review(b,prior,"JSONDecodeError: invalid value");
            Is(review.Badge=="输入变化","input warning");
            var item=review.Changes.Single(d=>d.Path==lib);
            Is(item.CanSupply&&!item.CanTry&&item.Old.Clip==null,"old content required");
            var set=new List<Change>{item};
            var raw=New("外部原件");
            var largeFile=new Entry{Path="media.dll",Size=Originals.Total,Hash=Util.Hash(new byte[0])};
            var big=new Change{Old=largeFile,Type=Delta.Gone};
            Is(big.CanSupply,"one library may consume the 32 MiB source budget");
            largeFile.Size++;
            Is(!big.CanSupply,"library over total allowance is not eligible");
            largeFile.Size=9*1024*1024;
            byte[] blob=new byte[(int)largeFile.Size];
            largeFile.Hash=Util.Hash(blob);
            File.WriteAllBytes(Path.Combine(raw,"media.dll"),blob);
            Is(Originals.Read(Path.Combine(raw,"media.dll"),new[]{big},0,off)["media.dll"].Length==blob.Length,"large native original");
            Reject(()=>Originals.Read(Path.Combine(raw,"media.dll"),new[]{big},Originals.Total-blob.Length+1,off),"one byte over remaining allowance");
            Put(raw,"renamed.py",old);
            var match=Originals.Read(Path.Combine(raw,"renamed.py"),set,0,off);
            Is(match.Count==1 && Encoding.UTF8.GetString(match[lib])==old,"single renamed source exact hash");
            Put(raw,"renamed.py","def run(): return 3");
            Reject(()=>Originals.Read(Path.Combine(raw,"renamed.py"),set,0,off),"same size wrong hash");
            var wrong=Wheel("wrong",api,"def run(): return 3");
            var good=Wheel("good",api,old,"unrelated.py","unused");
            var alias=Wheel("alias",api,old,"painter/API.py",old);
            var escape=Wheel("invalid",api,old,"../unexpected.txt","never read");
            Reject(()=>Originals.Read(wrong,set,0,off),"different wheel contents");
            Reject(()=>Originals.Read(alias,set,0,off),"ambiguous entry");
            Reject(()=>Originals.Read(escape,set,0,off),"invalid zip path");
            Reject(()=>Originals.Read(good,set,Originals.Total,off),"origin budget");
            Reject(()=>Originals.Read(good,set,0,new CancellationToken(true)),"cancel source");
            var material=Originals.Read(good,set,0,off);
            Is(material.Count==1 && material.ContainsKey(lib),"WHL digest match");
            item.Supplied=material[lib];
            Is(item.CanTry,"matched original allowed");
            var plan=Plan.Build(b,set);
            Is(plan.FromSource.Count==1 && plan.Reason=="","source entered plan");
            var mark=Mark(root);
            string copy=Replica.Make(v,b,plan,off,null);
            Is(File.ReadAllText(Path.Combine(copy,lib))==old && !File.Exists(Path.Combine(copy,"unrelated.py")),"only wanted verified bytes used");
            Same(mark,root);
            item.Supplied[0]^=1;
            Is(Plan.Build(b,set).Reason!="","wrong source rejected before write");
            Reject(()=>Replica.Make(v,b,plan,off,null),"changed material cannot be committed");
            Is(Directory.GetDirectories(Path.Combine(v.Home,"Copies")).Length==1,"incomplete copy cleaned");
            Put(root,"site/painter/token.py",token);
            Put(root,report,record+Receipt("painter/token.py",token));
            Is(!scan.Read(root,null,off,null).HasFile("site/painter/token.py"),"ambiguous ownership denies exception");
            string newer="def run(): return 4";
            Put(root,lib,newer);
            Directory.Move(Path.Combine(root,"site/painter-1.0.dist-info"),Path.Combine(root,"site/painter-2.0.dist-info"));
            Put(root,"site/painter-2.0.dist-info/RECORD",Receipt(api,newer)+Receipt("painter/token.py",token));
            var next=scan.Read(root,null,off,null);
            var version=Diagnose.Review(next,prior,"TypeError: got an unexpected keyword argument 'x'");
            Is(version.Packages.Count==1 && version.Packages[0].Label=="painter 1.0 → 2.0","version change");
            Is(version.Badge=="版本线索" && version.Changes[0].Path==lib,"suspect implementation before metadata");
            var group=version.Packages[0].Related;
            var package=Wheel("bundle",api,old,"painter-1.0.dist-info/RECORD",record);
            var incomplete=Originals.Read(good,group,0,off);
            Is(incomplete.Count==1 && group.Count(x=>x.CanSupply)==2,"partial original covers no metadata");
            var found=Originals.Read(package,group,0,off);
            foreach(var d in group)if(found.ContainsKey(d.Path))d.Supplied=found[d.Path];
            var recovered=Plan.Build(next,group);
            Is(recovered.Reason==""&&recovered.FromSource.Count==2,"all group material available");
            var groupCopy=Replica.Make(v,next,recovered,off,null);
            Is(File.ReadAllText(Path.Combine(groupCopy,lib))==old && File.Exists(Path.Combine(groupCopy,report)) &&
                !Directory.Exists(Path.Combine(groupCopy,"site/painter-2.0.dist-info")),"old metadata and program together");
            Console.WriteLine("Input and originals OK: "+passed+" cumulative checks");
        }
    }
}
