using System;
using System.IO;
using System.Linq;
using System.Text;

namespace EnvScope
{
    internal static partial class Tests
    {
        static string Metadata(string owner,string version,params string[] list) {
            return "Metadata-Version: 2.3\r\nName: "+owner+"\r\nVersion: "+version+
                "\r\nSummary: sample\r\nLicense: demo\r\n  continuation\r\n"+
                String.Concat(list.Select(x=>"Requires-Dist: "+x+"\r\n"))+
                "\r\nRequires-Dist: hidden>=100\r\n";
        }
        static string MetaPath(string site,string project,string version) {
            return Util.Join(site,project+"-"+version+".dist-info/METADATA");
        }
        static void ReleaseChecks() {
            foreach(var item in new[]{"1.0|==1","1.0.0|==1.0.*","1.5.4|~=1.5","1.5.12|~=1.5.0","1.15|>1.7, <2",
                "2.2.0+cpu|>=2.1,==2.2","6.3|!=6.2.*","01.0003|==1.3","0|<= 0.0","2.0|!=1.0, >=1.9.1, <=2.0"}) {
                string[] z=item.Split('|');bool ok;
                Is(ReleaseNumber.Check(z[0],z[1],out ok)&&ok,"version pass "+item);
            }
            foreach(var item in new[]{"2.0|~=1.5","1.8|~=1.5.0","1.3|==1.2.*","1.3|!=1.3.0","1.3.5|!=1.3.*",
                "1.0.2|==1.0","1.5|>1.5", "1.0+gpu|<1","2.1|<2,>=1","1.1|>=1.2"}) {
                string[] z=item.Split('|');bool ok;
                Is(ReleaseNumber.Check(z[0],z[1],out ok)&&!ok,"version fail "+item);
            }
            foreach(string spec in new[]{"<1,>3a1","<=3.*","~=1","~=3.5.*","===2","==2+local",">=1.3rc1",">-2","==",null,"","==1.*.*","<=12,,!=1",">=1; unknown","<1,\n>0","<2147483648","<1,",",>=1","=1"}) {
                bool ok;
                Is(!ReleaseNumber.Check("1",spec,out ok),"unknown version spec "+spec);
            }
            foreach(string num in new string[]{"1.6rc1","0!1.2","1.2.dev4","1.2.post0","1.8b2","2+","2+..2",null,"1..1","17-3","4.1\n"}) {
                bool ok;
                Is(!ReleaseNumber.Check(num,"<1",out ok),"unknown release "+num);
            }
        }
        static void PrepareCompatible(string root) {
            Put(root,"tool.exe","stand-in");
            Put(root,MetaPath("site","brush_set","1.1"),Metadata("brush-set","1.1","canvas.core (>=1.0)","Canvas-Core<2",
                "optional>20 ; extra == 'render'","password @ https://not-a-host.invalid/DO_NOT_KEEP","preview>=5rc1","x[opt]>=1","normal"));
            Put(root,MetaPath("site","canvas_core","1.9"),Metadata("Canvas.Core","1.9"));
            Put(root,MetaPath("local","canvas_core","2.5"),Metadata("canvas-core","2.5"));
        }
        static void VersionSwitch(string root) {
            string from=Util.Parent(MetaPath("site","canvas_core","1.9"));
            string to=Util.Parent(MetaPath("site","canvas_core","2.3"));
            Directory.Move(Safe.Under(root,from),Safe.Under(root,to));
            Put(root,MetaPath("site","canvas_core","2.3"),Metadata("canvas-core","2.3"));
        }
        static void VersionChecks() {
            ReleaseChecks();
            var root=New("版本检测");
            PrepareCompatible(root);
            var v=new Vault(Path.Combine(top,"requirement-vault"));
            var scan=new Scanner(v.Home);
            Func<Snapshot> read=()=>scan.Read(root,"tool.exe",off,null);
            var a=read();
            string caller=MetaPath("site","brush_set","1.1");
            var header=a.Get(caller).Header;
            Is(header!=null && header.Requires.Length==2 && header.Ignored==5,"preserve repeated, ignore conditional or unknown data");
            Is(header.Requires.All(q=>!q.Range.Contains("DO_NOT_KEEP")),"no free text");
            var profile=Diagnose.Review(a,null,"").Versions;
            Is(profile.Total==3&&profile.Headers==3&&profile.Lines.Count==1,"only rules in same site compared");
            Is(profile.Conflicts==0&&profile.Lines[0].Fits && profile.Skipped==5,"valid combination");
            var old=v.Open(v.Save(a,"exact",off).Id);
            Is(old.Get(caller).Header.Requires.Length==2,"compatibility facts survive encrypted history");
            VersionSwitch(root);
            var mark=Mark(root);
            var b=read();
            var issue=Diagnose.Review(b,old,"TypeError: got an unexpected keyword argument 'shape'");
            Is(issue.Versions.NewConflicts==1 && issue.Kind==FindingKind.Compatibility,"new version mismatch highlighted");
            var line=issue.Versions.Lines.Single();
            Is(line.Need.Contains("canvas-core") && line.Installed=="2.3" && line.Before.Contains("1.9"),"unambiguous metadata before and after");
            Is(line.DependencyChange.Switched && line.DependencyChange.Related.Count==4,"linked to entire package");
            var trial=new Plan{Chosen=issue.Changes,View=old};
            Is(issue.Versions.Preview(trial).Contains("1 组从不符变为符合"),"preview requirements after selected change");
            trial.View=b;
            Is(issue.Versions.Preview(trial).Contains("仍不符"),"preview conflict persists");
            Is(profile.Preview(trial).Contains("从符合变为不符"),"preview would cause conflict");
            trial.View=new Snapshot();
            Is(issue.Versions.Preview(trial).Contains("无法再核对")&&!issue.Versions.Preview(trial).Contains("变为符合"),"removed metadata is not a fix");
            Is(issue.Changes.All(q=>q.Score==0),"conflict alone cannot identify one file");
            Is(!Share.Text(b,old,issue,false).Contains("canvas")&&!Share.Text(b,old,issue,false).Contains("shape"),"generic summary");
            Is(Diagnose.Review(b,old,"").Badge=="新版本冲突","observed without a log");
            Is(Diagnose.Review(b,old,"MemoryError: out of memory").Kind==FindingKind.Direction,"unrelated error remains primary");
            var diagnostic="ImportError: version mismatch for canvas_core (2.3) but expected 1.9.";
            var log=Diagnose.Review(b,old,diagnostic);
            Is(log.Kind==FindingKind.Compatibility&&log.Versions.Lines[0].LogMatch&&log.Lead==null,"same-line version corroboration is package-level");
            Is(Diagnose.Review(b,old,"Installed Canvas-Core version (2.3) is incompatible with the client.").Kind==FindingKind.Compatibility,"version in narrative error");
            Is(Diagnose.Review(b,old,"版本不兼容 canvas.core 2.3").Kind==FindingKind.Compatibility,"localized mismatch");
            Is(Diagnose.Review(b,old,diagnostic.Replace("canvas_core","other")).Kind==FindingKind.Direction,"version belongs to another package");
            Is(Diagnose.Review(b,old,diagnostic.Replace("2.3","2.30")).Kind==FindingKind.Direction,"other version of same package");
            Is(Diagnose.Review(b,old,"canvas_core\nversion mismatch 2.3").Kind==FindingKind.Direction,"no cross-line join");
            Is(Diagnose.Review(b,old,"ImportError: cannot import name 'shape' from 'different'").Kind!=FindingKind.Compatibility,"unrelated import");
            Is(!Share.Text(b,old,log,false).Contains("canvas"),"no package or error in summary");
            Is(Diagnose.Review(b,null,"").Versions.Lines.Single().Prior==null,"no invented history");
            var saved=v.Open(v.Save(b,"still worked",off).Id);
            var after=Diagnose.Review(b,saved,"");
            Is(after.Versions.Lines.Single().OldConflict&&after.Kind!=FindingKind.Compatibility,"preexisting conflict");
            var known=Diagnose.Review(b,saved,diagnostic);
            Is(known.Badge=="上次已有"&&known.Versions.Lines[0].LogMatch,"explicitly reported known conflict does not look new");
            var more=New("多项声明");
            Put(more,MetaPath("lib","driver","2"),Metadata("driver","2","aa>2","bb>3"));
            Put(more,MetaPath("lib","aa","1"),Metadata("aa","1"));
            Put(more,MetaPath("lib","bb","2"),Metadata("bb","2"));
            var multi=scan.Read(more,null,off,null);
            Is(Diagnose.Review(multi,null,"").Badge=="多组要求不符","several mismatches without unique evidence");
            var pinpoint=Diagnose.Review(multi,null,"Error: version conflict for bb 2.");
            Is(pinpoint.Versions.Lines.First().Dependency.Header.Name=="bb"&&pinpoint.Headline.Contains("bb"),"logged mismatch ordered first");
            Is(Diagnose.Review(old,saved,"").Versions.Resolved==1,"resolved requirement");
            old.Get(caller).Header=null;
            after=Diagnose.Review(b,old,"");
            Is(after.Versions.Lines.Single().Prior==null&&after.Versions.NewConflicts==0,"older record lacks metadata");
            Same(mark,root);
            Put(root,"site/canvas_core-1.4.dist-info/RECORD","missing");
            var partial=Diagnose.Review(read(),old,"").Versions;
            Is(partial.Duplicate==1&&partial.Lines.Count==0&&partial.Unmatched==1,"partial duplicate makes selection ambiguous");
            Put(root,MetaPath("site","canvas_core","1.4"),Metadata("canvas-core","1.4"));
            var duplicate=Diagnose.Review(read(),old,"").Versions;
            Is(duplicate.Duplicate==1&&duplicate.Lines.Count==0&&duplicate.Unmatched==1,"ambiguous target skipped");
            var malformed=New("声明边界");
            string key=MetaPath("lib","grid","1");
            foreach(string content in new[]{Metadata("other","1"),Metadata("grid","2"),Metadata("grid","1").Replace("2.3","9.2"),
                "Name: grid\nVersion: 1", "Name: grid\n"+Metadata("grid","1"), "Foo\n"+Metadata("grid","1"),
                Metadata("grid","1").Replace("demo","abc\0xyz"),new string('x',PackageHeader.MaxHeader+1)}) {
                Put(malformed,key,content);
                Is(scan.Read(malformed,null,off,null).Get(key).Header==null,"bogus header not used");
            }
            var huge=Metadata("grid","1",Enumerable.Range(1,350).Select(x=>"paint>="+x).ToArray());
            Put(malformed,key,huge);
            var limited=scan.Read(malformed,null,off,null);
            Is(limited.Get(key).Header.Requires.Length==PackageHeader.PerPackage,"bounded rules");
            limited.Get(key).Header.Requires[0].Range="@ file:///something";
            Reject(()=>limited.Index(),"malformed saved requirements");
            Put(malformed,key,Metadata("grid","1","tone>=1","cards<5; sys_platform=='win32'"));
            Put(malformed,MetaPath("site","tone","0.1"),Metadata("tone","0.1"));
            var mixed=Diagnose.Review(scan.Read(malformed,null,off,null),null,"").Versions;
            Is(mixed.Unmatched==1 && mixed.Skipped==1 && mixed.Conflicts==0,"no cross-folder false alert");
            Console.WriteLine("Compatibility checks OK: "+passed+" cumulative checks");
        }
    }
}
