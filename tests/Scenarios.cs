using System;
using System.Text;
using System.Linq;
using System.IO;
using System.Threading;
using System.Collections.Generic;
namespace EnvScope
{
    internal static partial class Tests
    {
        static partial void More(string[] args) {
            var a=Sample.Build(true);
            var b=Sample.Build(false);
            var answer=Diagnose.Review(b,a,Sample.Log);
            Is(answer.Changes.Count==4 && answer.Changes.First().Path=="run.bat","sample ranking");
            Is(answer.There.Found && !answer.Here.Found && answer.Signal.Module=="PIL","find previous provider");
            var plan=Plan.Build(b,answer.Changes.Take(1));
            Is(Diagnose.Preview(answer,plan).Contains("PIL/__init__.py"),"restore old path in preview");
            Is(answer.Step.Length>0,"actionable");
            Is(!Share.Text(b,a,answer,true).Contains("PIL"),"no module in summary");
            var mixed=Signal.From("ModuleNotFoundError: No module named 'foo'\nModuleNotFoundError: No module named 'bar'",top);
            Is(mixed.Conflicts && mixed.Module=="","multiple exceptions");
            var phase=Signal.From("No module named 'foo'\ngot prompt\nModuleNotFoundError: No module named 'bar'",top);
            Is(!phase.Conflicts && phase.Module=="bar","filter early noise");
            Is(Signal.From("RuntimeError: CUDA out of memory",top).Kind=="memory","memory");
            Is(Signal.From("ValueError: mystery",top).Kind=="","unknown message");
            Is(Signal.From(@"FileNotFoundError: [Errno 2] No such file: '../outside.py'",top).Target=="","trace paths stay relative");
            Is(Signal.From(@"FileNotFoundError: [Errno 2] No such file: 'templates\\main.j2'",top).Target=="templates/main.j2","escaped Windows trace path");
            Is(Signal.From(@"FileNotFoundError: [Errno 2] No such file: '\\server\one\main.j2'",top).Target=="","UNC trace not a file reference");
            Is(Signal.From(@"ModuleNotFoundError: No module named 'lib.part'; 'lib' is not a package",top).ParentModule=="lib","blocked parent module");
            Is(Signal.From("FileNotFoundError: 'missing.json'\nMemoryError: x",top).Target=="","stale target removed");
            var hints=References.Parse(Encoding.UTF8.GetBytes("a=Path('options.json').read_bytes()\nb=open('theme.ini','rb')\n# Path('commented.json')\npath=Path('../other.json')\n'''text\nopen('doc.json')\n'''\n"));
            Is(hints.Files.SetEquals(new[]{"options.json","theme.ini"}),"only simple internal literal references");
            var pair=New("并列线索");
            var history=new Vault(Path.Combine(top,"pairs-data"));
            var inspect=new Scanner(history.Home);
            Put(pair,"run.bat",Batch("rt"));
            Put(pair,"rt/python.exe","fixture only");
            Put(pair,"app/job.py","import json\nopen('a.json')\nopen('b.json')");
            Put(pair,"a.json","{}");Put(pair,"b.json","{}");
            var left=inspect.Read(pair,null,off,null);
            var written=history.Save(left,"无异常",off);
            var prior=history.Open(written.Id);
            Is(prior.Get("app/job.py").Mentions==null,"temporary code references not serialized");
            Put(pair,"a.json","{");Put(pair,"b.json","{");
            var right=inspect.Read(pair,null,off,null);
            var both=Diagnose.Review(right,prior,"JSONDecodeError: invalid");
            Is(both.Tied==2 && both.Step.Contains("关联程度相同")&&!both.Text.Contains("a.json"),"two equal signals do not choose a file");
            var silent=Diagnose.Review(right,prior,"");
            Is(silent.Tied==2 && silent.Facts.Any(f=>f.Label=="并列线索"),"unknown cause when both paths changed");
            Is(!Share.Text(right,prior,both,false).Contains("a.json"),"no literal in share");
            var script=new Entry{Path="工具/启动.bat"};
            Launcher.Parse(script,Encoding.GetEncoding(936).GetBytes("@echo off\ncd /d \"%~dp0\"\n\".\\内置 环境\\python.exe\" -s \"程序\\主页.py\"\npause"));
            Is(script.Launch.Python=="工具/内置 环境/python.exe","GBK literal path");
            Launcher.Parse(script,Encoding.UTF8.GetBytes(@"..\ext\python.exe job.py"));
            Is(script.Launch.Python=="ext/python.exe","parent inside selection");
            foreach(var text in new[]{@"..\..\ext\python.exe job.py",@"python.exe job.py",@"%ANY%\python.exe job.py",@"X:\system\python.exe job.py",@"\\network\x\python.exe job.py",@"echo hi & python.exe job.py"}) {
                Launcher.Parse(script,Encoding.UTF8.GetBytes(text));
                Is(String.IsNullOrEmpty(script.Launch.Python),"do not run arbitrary syntax");
            }
            string root=New("局部 核对");
            var vault=new Vault(Path.Combine(top,"records2"));
            var scan=new Scanner(vault.Home);
            Put(root,"python.exe","inert");
            Put(root,"python312._pth","addons\nsite\n");
            Put(root,"site/PIL/__init__.py","ok");
            Put(root,"site/pillow-11.3.0.dist-info/RECORD","PIL/ImageCms.py,sha256="+Checksum("# test")+",6\nPIL/../unsafe.py,sha256="+Checksum("a")+",1\n");
            Put(root,"addons/readme.py","a");
            var clean=scan.Read(root,null,off,null);
            const string missing="ModuleNotFoundError: No module named 'PIL.ImageCms'";
            var rec=Diagnose.Review(clean,null,missing);
            Is(clean.Gaps.Count==1&&clean.Gaps[0].Missing && rec.Text.Contains("pillow 11.3.0"),"import vs distribution");
            Put(root,"addons/PIL.py","bogus");
            var bad=scan.Read(root,null,off,null);
            var changed=Diagnose.Review(bad,clean,"AttributeError: module 'PIL' has no attribute 'something'");
            Is(changed.Here.File=="addons/PIL.py" && changed.There.File=="site/PIL/__init__.py","shadow");
            Is(changed.Changes.Count==1 && changed.Changes[0].CanTry,"new file can be omitted");
            var replica=Replica.Make(vault,bad,Plan.Build(bad,changed.Changes),off,null);
            Is(!File.Exists(Path.Combine(replica,"addons/PIL.py"))&&File.Exists(Path.Combine(root,"addons/PIL.py")),"omit only in replica");
            Directory.CreateDirectory(Path.Combine(root,"site/idna"));
            var empty=scan.Read(root,null,off,null);
            var state=Diagnose.Review(empty,bad,"AttributeError: module 'idna' has no attribute 'encode'");
            Is(state.Here.Space=="site/idna" && state.Changes[0].Score>90,"notice new namespace");
            Put(root,"site/name.py","p");
            Directory.CreateDirectory(Path.Combine(root,"addons/name"));
            var valid=scan.Read(root,null,off,null);
            Is(Provider.Locate(valid,Launcher.Trace(valid,"python.exe"),"name").File=="site/name.py","real module can win over empty directory");
            string pasted="Traceback (most recent call last):\n File \""+root+"\\site\\name.py\", line 3\nNo module named 'lab_SECRET_sample'";
            var demo=Diagnose.Review(valid,empty,pasted);
            string summary=Share.Text(valid,empty,demo,false);
            Is(!summary.Contains(top) && !summary.Contains("SECRET")&&!summary.Contains("name.py"),"share excludes content");
            Is(demo.Signal.Frames.Contains("site/name.py"),"frame under selected folder");
            Console.WriteLine("Diagnostics OK: "+passed+" cumulative checks");
            EvidenceTests();
            NativeChecks();
            VersionChecks();
            Materials();
            PairedChecks();
            Gui(args);
        }
        static partial void Gui(string[] args);
    }
}
