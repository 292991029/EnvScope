using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Collections.Generic;

namespace EnvScope
{
    internal static partial class Tests
    {
        static byte[] Archive(params string[] names) {
            using(var stream=new MemoryStream()) {
                using(var z=new ZipArchive(stream,ZipArchiveMode.Create,true)) {
                    foreach(var n in names)using(var w=new StreamWriter(z.CreateEntry(n).Open()))w.Write("# sample");
                }
                return stream.ToArray();
            }
        }
        static void EvidenceTests() {
            const string syntax="SyntaxError: unexpected EOF while parsing";
            var vault=new Vault(Path.Combine(top,"new-evidence"));
            var scan=new Scanner(vault.Home);
            var root=New("证据规则");
            var read=new Func<Snapshot>(()=>scan.Read(root,"launch.exe",off,null));
            Put(root,"launch.exe","fixture");
            Put(root,"bin/selectable.exe","fixture");
            Put(root,"kit/pulse.cp314t-win_amd64.pyd","old");
            Put(root,"kit/canvas/__init__.py","pass");
            Put(root,"kit/canvas/view.py","pass");
            Put(root,"kit/canvas/main.py","pass");
            Put(root,"kit/icons.js","old");
            Put(root,"kit/chart/__init__.pyc","old");
            Put(root,"kit/widget.dll","old");
            Put(root,"kit/sample.pyd","old");
            Put(root,"kit/unrelated.dll","old");
            var a=read();
            Is(Launcher.Options(a).Contains("bin/selectable.exe"),"nested native entry");
            Is(a.HasFile("kit/chart/__init__.pyc"),"sourceless module");
            Is(Provider.Candidate("a/bc/lib.cp313-win_arm64.pyd","bc.lib"),"ABI extension");
            Is(Provider.Candidate("code/p/paint.abi3.pyd","p.paint"),"stable ABI extension");
            Is(Provider.Candidate("lib/pulse.cpython-311-x86_64-linux-gnu.so","pulse"),"full CPython suffix");
            Is(!Provider.Candidate("code/helpulse.pyd","pulse"),"no partial stem");
            Is(!Provider.Candidate("code/a.pyd.bak","a"),"anchored extension");
            Is(!Provider.Candidate("code/a.random.pyd","a"),"unknown tag");
            Is(!Provider.Candidate("code/a.cp312"+new String('_',207)+".pyd","a"),"tag bound");
            Is(!Provider.Candidate("code/p/__init__.pyi","p"),"stub not executable");
            Is(!Provider.Candidate("code/p/q.py","q.py"),"literal extension is not module hierarchy");
            File.Delete(Path.Combine(root,"kit/pulse.cp314t-win_amd64.pyd"));
            File.Delete(Path.Combine(root,"kit/canvas/view.py"));
            File.Delete(Path.Combine(root,"kit/widget.dll"));
            File.Delete(Path.Combine(root,"kit/chart/__init__.pyc"));
            Put(root,"kit/canvas/main.py","format(");
            Put(root,"kit/icons.js","new");
            var b=read();
            string load="ModuleNotFoundError: No module named 'pulse'";
            Result best=Diagnose.Review(b,a,"\x1b[31m"+load+"\x1b[0m");
            Is(best.Lead!=null && best.Lead.Path=="kit/pulse.cp314t-win_amd64.pyd" && best.Headline.Contains("pulse."),"binary name from error");
            best=Diagnose.Review(b,a,"ModuleNotFoundError: No module named 'chart'");
            Is(best.Lead!=null && best.Lead.Path=="kit/chart/__init__.pyc","bytecode package");
            best=Diagnose.Review(b,a,"ImportError: cannot import name 'view' from partially initialized module 'canvas' (unknown location)");
            Is(best.Signal.Module=="canvas" && best.Signal.Child=="canvas.view" && best.Lead.Path=="kit/canvas/view.py","partially initialized child");
            best=Diagnose.Review(b,a,"ImportError: cannot import name 'view' from 'canvas' (unknown location)");
            Is(best.Lead.Path=="kit/canvas/view.py","missing child");
            best=Diagnose.Review(b,a,load+"\nModuleNotFoundError: No module named 'chart'");
            Is(best.Lead==null && best.Changes.All(x=>x.Score==0) && best.Signal.Conflicts,"no singular recommendation for mixed modules");
            string frame="  File \""+root+"\\kit\\canvas\\main.py\", line 2\n";
            best=Diagnose.Review(b,a,frame+syntax);
            Is(best.Lead.Path=="kit/canvas/main.py" && best.Signal.Kind=="syntax" && best.Headline.Contains("main.py"),"syntax points to exact last frame");
            Is(!Share.Text(b,a,best,false).Contains("main.py"),"share remains generic");
            Is(Diagnose.Review(b,null,frame+syntax).Headline.Contains("main.py"),"syntax without baseline");
            best=Diagnose.Review(b,a,frame+"ValueError: bad option");
            Is(best.Lead.Path=="kit/canvas/main.py" && best.Headline.Contains("main.py"),"frame matches usable headline");
            best=Diagnose.Review(b,a,frame+" File \"..\\other.py\", line 35\n"+syntax);
            Is(best.Lead==null&&best.Signal.Target=="","outside syntax frame must not blame caller");
            best=Diagnose.Review(b,a,frame+" File \"output\\report.py\", line 1\n"+syntax);
            Is(best.Lead==null&&best.Badge=="范围受限","excluded file is described, not opened");
            foreach(string text in new[]{frame+"PermissionError: not allowed",frame+"ConnectionError: failure",
                frame+"MemoryError: allocation",frame+"JSONDecodeError: line 2",frame+"success",frame+"UserWarning: check version",
                frame+"Traceback (most recent call last):\n File \"<string>\", line 1\nValueError: bad option",
                @"FileNotFoundError: 'X:\external\view.py'",@"FileNotFoundError: '../view.py'"}) {
                best=Diagnose.Review(b,a,text);
                Is(best.Lead==null,"no frame escalation "+text);
            }
            best=Diagnose.Review(b,a,"FileNotFoundError: [Errno 2] No such file or directory: 'canvas/view.py'");
            Is(best.Lead!=null&&best.Lead.Path=="kit/canvas/view.py","unique relative suffix");
            best=Diagnose.Review(b,a,"FileNotFoundError: 'chart.bin'\nFileNotFoundError: 'view.py'");
            Is(best.Signal.Conflicts && best.Lead==null,"mixed file errors");
            best=Diagnose.Review(b,a,"Traceback (most recent call last):\nNameError: name 'timer' is not defined");
            Is(best.Changes.All(x=>x.Score==0) && best.Text.Contains("第一项"),"unrelated assets are not evidence");
            best=Diagnose.Review(b,a,"OSError: [WinError 126] Error loading 'widget.dll'");
            Is(best.Lead.Path=="kit/widget.dll","DLL name");
            best=Diagnose.Review(b,a,@"OSError: [WinError 126] Error loading 'X:\outside\widget.dll'");
            Is(best.Lead==null,"outside DLL not a relative target");
            b.Get("kit/sample.pyd").Imports=new[]{"widget.dll","unrelated.dll"};
            best=Diagnose.Review(b,a,"ImportError: DLL load failed while importing sample: not found");
            Is(best.Lead.Path=="kit/widget.dll" && best.Lead.Why.Contains("依赖"),"direct native dependency");
            b.Get("launch.exe").Imports=new[]{"widget.dll"};
            best=Diagnose.Review(b,a,"");
            Is(best.Lead==null && best.Changes[0].Score<70,"no loader error makes dependencies provisional");
            Put(root,"other/widget.dll","other");
            var moved=read();
            moved.Get("kit/sample.pyd").Imports=new[]{"widget.dll"};
            Is(Diagnose.Review(moved,a,"ImportError: DLL load failed while importing sample: reason").Lead==null,"duplicate library basename");
            using(var input=File.OpenRead(typeof(Tests).Assembly.Location)) {
                var names=NativeImports.ReadNames(input);
                Is(names!=null&&names.Any(n=>Util.Equal.Equals(n,"mscoree.dll"))&&input.Position==0,"read imports of the test runner without loading");
                var prefix=new byte[2048];
                input.Read(prefix,0,prefix.Length);
                foreach(int n in new[]{0,1,61,64,103,260,512,1024,2048}) {
                    using(var ms=new MemoryStream(prefix.Take(n).ToArray())) {
                        NativeImports.ReadNames(ms);Is(ms.Position==0,"truncated metadata "+n);
                    }
                }
            }
            root=New("运行库");
            Put(root,"bundle/python399.dll","inert file");
            Put(root,"bundle/helper.exe","inert file");
            var pack=Archive("widget/__init__.pyc","widget/tint.pyc","render.py");
            File.WriteAllBytes(Path.Combine(root,"bundle/stdlib.zip"),pack);
            File.WriteAllBytes(Path.Combine(root,"bundle/photos.zip"),Archive("document.txt","widget/__init__.py","widget/ui.py"));
            File.WriteAllBytes(Path.Combine(root,"bundle/passwords.zip"),pack);
            File.WriteAllBytes(Path.Combine(root,"other.zip"),pack);
            Put(root,"extra.pyc","pyc");
            Put(root,"__pycache__/cache.pyc","private");
            Put(root,"lib/__init__.py","import os");
            Put(root,"lib/paint/__init__.py","pass");
            Put(root,"lib/paint/auth.py","pass");
            Put(root,"lib/paint-4.dist-info/RECORD",Receipt("paint/auth.py","pass"));
            Put(root,"lib/nopkg/auth.py","pass");
            Put(root,"lib/nopkg-4.dist-info/RECORD",Receipt("nopkg/auth.py","pass"));
            var part=scan.Read(root,null,off,null);
            Is(part.HasFile("bundle/stdlib.zip") && part.Get("bundle/stdlib.zip").Packed.Contains("widget.tint"),"runtime code index");
            Is(!part.HasFile("bundle/passwords.zip")&&!part.HasFile("bundle/photos.zip")&&!part.HasFile("other.zip"),"no ordinary archives");
            Is(!part.HasFile("__pycache__/cache.pyc"),"no interpreter cache");
            Is(part.HasFile("lib/paint/auth.py")&&!part.HasFile("lib/nopkg/auth.py"),"nonstandard library requires package markers and matching RECORD");
            Scanner.Keep(part,off,null);
            Is(part.Get("lib/paint/auth.py").Clip==null && part.Get("bundle/stdlib.zip").Clip==null,"never clip exceptional modules or archives");
            Is(CodeArchive.Index(Archive("x/__init__.py","../x.py"),true)==null,"reject traversal");
            Is(CodeArchive.Index(pack.Take(pack.Length-1).ToArray(),true)==null,"truncated archive");
            var written=vault.Save(part,"valid",off);
            var saved=vault.Open(written.Id);
            Is(saved.ScopeVersion==2 && saved.Get("bundle/stdlib.zip").Packed.Length==3,"module index round trip");
            Is(saved.Unknown("bundle/photos.zip") && !saved.Blocked.Contains("bundle/photos.zip") &&
                !saved.Unknown("bundle/stdlib.zip"),"mixed archive name is not indexed in plain text");
            Is(saved.Get("bundle/helper.exe").Imports==null,"no PE names persisted");
            File.Delete(Path.Combine(root,"bundle/stdlib.zip"));
            var without=scan.Read(root,null,off,null);
            best=Diagnose.Review(without,saved,"ModuleNotFoundError: No module named 'widget.tint'");
            Is(best.Lead.Path=="bundle/stdlib.zip"&&best.Lead.Why.Contains("归档"),"identify missing code archive");
            Is(Compare.Diff(without,part).Count==1,"current schema sees new archive");
            without.ScopeVersion=0;
            without.Items.Remove(without.Get("extra.pyc"));without.Map.Remove("extra.pyc");
            Is(Compare.Diff(without,part).Count==0,"legacy scope does not report newly tracked categories as additions");
            Is(Diagnose.Review(part,without,"").Facts.Any(f=>f.Label=="较早的记录"),"scope limitation shown");
            Is(Signal.Relative(root,root+"\\bin\\..\\lib\\config.json")=="lib/config.json","normalize internal parent segment");
            Is(Signal.Relative(root,"bin/../../outside.py")=="" && Signal.Relative(root,"kit/")=="","reject escaping or dir log path");
            best=Diagnose.Review(b,a,"FileNotFoundError: [Errno 2] No such file or directory: 'kit/canvas/../widget.dll'");
            Is(best.Lead!=null && best.Lead.Path=="kit/widget.dll","file error with normalized parent path");
            var caseRoot=New("大小写路径");
            Put(caseRoot,"run.bat","@echo off\r\ncd /d \"%~dp0\"\r\n\".\\rt\\python.exe\" \"App\\Main.py\"\r\n");
            Put(caseRoot,"rt/python.exe","fixture");
            Put(caseRoot,"rt/python312._pth","../LIB/SITE-PACKAGES");
            Put(caseRoot,"Lib/site-packages/demo/__init__.py","ok");
            Put(caseRoot,"app/main.py","print(1)");
            var caseA=scan.Read(caseRoot,null,off,null);
            Put(caseRoot,"app/main.py","print(2)");
            var caseRoute=Launcher.Trace(caseA,caseA.Info.Start);
            Is(Provider.Locate(caseA,caseRoute,"demo").File=="Lib/site-packages/demo/__init__.py","locate returns canonical path casing");
            var caseB=scan.Read(caseRoot,null,off,null);
            var caseRes=Diagnose.Review(caseB,caseA,"Traceback (most recent call last):\nValueError: boom");
            Is(caseRes.Changes.Single(x=>x.Path=="app/main.py").Score==49,"case-insensitive program scoring");
            var archiveFlood=New("归档预算");
            Put(archiveFlood,"python399.dll","inert");
            var nonCode=Archive("document.txt","widget/__init__.py","widget/ui.py");
            for(int i=0;i<35;i++)File.WriteAllBytes(Path.Combine(archiveFlood,"a"+i.ToString("00")+".zip"),nonCode);
            File.WriteAllBytes(Path.Combine(archiveFlood,"zzz_stdlib.zip"),pack);
            var floodSnap=scan.Read(archiveFlood,null,off,null);
            Is(floodSnap.HasFile("zzz_stdlib.zip") && floodSnap.Get("zzz_stdlib.zip").Packed.Contains("widget.tint"),"non-code archives do not starve code budget");
            Console.WriteLine("Generic evidence OK: "+passed+" cumulative checks");
        }
    }
}
