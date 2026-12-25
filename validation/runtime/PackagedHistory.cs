// Run only in the disposable folder created by packaged.ps1. UI Automation scoped to this test process.
using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Automation;
using System.Security.Principal;
using System.Linq;
using System.Security.Cryptography;
class Packaged {
    static AutomationElement window;
    static void Check(bool ok,string why) {if(!ok)throw new Exception(why);}
    static void Wait(Func<bool> test,string reason) {
        var clock=Stopwatch.StartNew();
        do {
            try {if(test())return;}catch(ElementNotAvailableException){}
            Thread.Sleep(80);
        }while(clock.ElapsedMilliseconds<8500);
        throw new Exception(reason);
    }
    static AutomationElement Find(string key) {
        return window.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,key));
    }
    static AutomationElement Ready(string key) {
        AutomationElement found=null;
        Wait(()=>{found=Find(key);return found!=null && found.Current.IsEnabled && !found.Current.IsOffscreen;},"not ready "+key);
        return found;
    }
    static void Click(string key) {
        ((InvokePattern)Ready(key).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Thread.Sleep(170);
    }
    static void Single(string key) {
        var box=Ready(key);
        if(key=="RuntimeTargets")((ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        AutomationElementCollection all=null;
        Wait(()=>{all=box.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem));return all.Count==1;},"missing choice "+key);
        ((SelectionItemPattern)all[0].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        if(key=="RuntimeTargets")((ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Collapse();
        Thread.Sleep(250);
    }
    static string Fingerprint(string where) {
        using(var hash=SHA256.Create())return String.Join("|",Directory.GetFiles(where,"*",SearchOption.AllDirectories).OrderBy(x=>x)
            .Select(x=>Path.GetFileName(x)+"="+Convert.ToBase64String(hash.ComputeHash(File.ReadAllBytes(x)))));
    }
    const string Original="unpacked/Previous.exe";
    static void Exercise(int trial,string program="unpacked/EnvScope.exe") {
        using(var p=Process.Start(new ProcessStartInfo(Path.GetFullPath(program)){
            WorkingDirectory=Path.GetFullPath("unpacked"),UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden
        }))try {
            Wait(()=>{p.Refresh();return p.MainWindowHandle!=IntPtr.Zero;},"no app window");
            window=AutomationElement.FromHandle(p.MainWindowHandle);
            Check(window.Current.ProcessId==p.Id,"wrong window");
            if(trial==4) {
                Click("Try");Check(Ready("Headline").Current.Name.Contains("Python"),"launcher");
                Click("Swap");Check(Ready("Badge").Current.Name.Contains("搜索"),"launcher alternative");
                Click("HomeButton");Click("TryLibrary");Click("SeeChain");
                Check(Ready("DialogTitle").Current.Name.Length>0,"chain");
                Click("Accept");Click("Accept");Click("HomeButton");
                Click("TryVersion");Ready("VersionList");Click("HomeButton");
                Click("TryPair");Click("Accept");
                Check(Ready("DialogTitle").Current.Name.Contains("模拟"),"pair example");Click("Accept");
                Single("Saved");
                var row=Ready("Changes").FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox));
                Check(row!=null&&row.Current.Name.Contains("task.py"),"real change");
                ((TogglePattern)row.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
                Click("Preview");Click("Other");Click("Accept");
                Wait(()=>Ready("DialogTitle").Current.Name.Contains("两份副本已生成"),"copies");
                string copies=((ValuePattern)Ready("DialogPath").GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
                Check(Path.GetFullPath(copies).StartsWith(Path.GetFullPath("unpacked/EnvScope.data/Copies") + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"outside lab");
                Check(File.ReadAllText(Path.Combine(copies,"A","task.py"))=="print(2)"&&
                      File.ReadAllText(Path.Combine(copies,"B","task.py"))=="print(1)"&&
                      File.ReadAllText("app/task.py")=="print(2)","incorrect pair output");
                Click("Back");return;
            }
            Single("Saved");
            Click("OpenRuntime");
            bool restored=Ready("PinnedLoad").Current.Name.Contains("Export phase");
            Check(restored==(trial==2),"wrong historical state "+trial);
            Check(Ready("LatestLoad").Current.Name.Contains("等待记录"),"unexpected current observation");
            if(trial==3) {
                Check(Ready("LoadMessage").Current.Name.Contains("无法读取"),"missing corruption warning");
                Click("CloseRuntime");Click("Manage");Click("Accept");
                Check(Ready("DialogTitle").Current.Name.Contains("删除"),"delete confirmation");
                Click("Accept");return;
            }
            Click("RefreshTargets");Single("RuntimeTargets");
            ((ValuePattern)Ready("LoadStage").GetCurrentPattern(ValuePattern.Pattern)).SetValue("Export phase");
            Click("CaptureLoad");
            if(trial==1) {
                Click("PinLoad");Click("Accept");Click("SaveWithLoad");
                var check=(TogglePattern)Ready("IncludeLoad").GetCurrentPattern(TogglePattern.Pattern);
                Check(check.Current.ToggleState==ToggleState.Off,"attachment must default off");
                check.Toggle();
                Click("Accept");Wait(()=>Ready("DialogTitle").Current.Name.Contains("已保存"),"not saved");
                Click("Accept");return;
            }
            if(trial==0){Click("PinLoad");Click("Accept");Click("CaptureLoad");}
            var choice=(TogglePattern)Ready("ConfirmTask").GetCurrentPattern(TogglePattern.Pattern);
            Check(choice.Current.ToggleState==ToggleState.Off,"must confirm comparability");
            choice.Toggle();
            Wait(()=>Ready("LoadMessage").Current.Name.Contains("来源变化 0"),"unexpected change");
            if(FileVersionInfo.GetVersionInfo(program).FilePrivatePart>=3) {
                Click("PreviewBrief");
                string brief=((ValuePattern)Ready("DialogPath").GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
                Check(brief.Contains("运行对照 v1")&&!brief.Contains("Export phase")&&!brief.Contains(".dll")&&!brief.Contains("CheckTarget"),"brief privacy");
                Click("Back");
                var stage=(ValuePattern)Ready("LoadStage").GetCurrentPattern(ValuePattern.Pattern);
                stage.SetValue("different");
                Wait(()=>Ready("LoadMessage").Current.Name.Contains("阶段已编辑"),"missing edit warning");
                Check(Find("PreviewBrief")==null||Find("PreviewBrief").Current.IsOffscreen,"edited stage still exports");
                stage.SetValue("Export phase");
                choice=(TogglePattern)Ready("ConfirmTask").GetCurrentPattern(TogglePattern.Pattern);
                Check(choice.Current.ToggleState==ToggleState.Off,"restored stage still confirmed");
                choice.Toggle();
                Click("PreviewBrief");
                Check(brief==((ValuePattern)Ready("DialogPath").GetCurrentPattern(ValuePattern.Pattern)).Current.Value,"unstable report");
                Click("Back");
                Click("RefreshTargets");
                Wait(()=>!Find("PinLoad").Current.IsEnabled&&Ready("LatestLoad").Current.Name.Contains("等待记录"),"detached observation");
                Check(Ready("PinnedLoad").Current.Name.Contains("Export phase"),"lost baseline");
                Console.WriteLine("PASS brief preview, cancel and refresh "+trial);
            }
            Click("CloseRuntime");Click("Share");
            string txt=((ValuePattern)Ready("DialogPath").GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
            Check(!txt.Contains("Export phase")&&!txt.Contains("KERNEL32.dll"),"summary leaking observation");
            Click("Back");
        }finally {
            if(!p.HasExited) {p.CloseMainWindow();if(!p.WaitForExit(6000)){p.Kill();throw new Exception("not closed");}}
            Check(p.ExitCode==0,"abnormal exit");
        }
    }
    static int Main(string[] args) {
        if(args.Length==1&&args[0]=="--own-child"){Console.WriteLine("ready");Console.ReadLine();return 0;}
        try {
            using(var me=WindowsIdentity.GetCurrent())
                Check(!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator),"run without elevation");
            var old=Assembly.LoadFrom(args[0]);
            string store=Path.GetFullPath("unpacked/EnvScope.data");
            Check(!Directory.Exists(store),"test folder must be empty");
            Directory.CreateDirectory("app");
            File.Copy(typeof(Packaged).Assembly.Location,"app/CheckTarget.exe");
            File.WriteAllText("app/task.py","print(1)");
            var vault=Activator.CreateInstance(old.GetType("EnvScope.Vault"),new object[]{store});
            var scanner=Activator.CreateInstance(old.GetType("EnvScope.Scanner"),new object[]{store});
            var scan=scanner.GetType().GetMethod("Read").Invoke(scanner,new object[]{Path.GetFullPath("app"),"CheckTarget.exe",CancellationToken.None,null,false});
            scanner.GetType().GetMethod("Keep").Invoke(null,new object[]{scan,CancellationToken.None,null,null});
            var card=vault.GetType().GetMethod("Save").Invoke(vault,new object[]{scan,"Legacy trial",CancellationToken.None});
            string before=Fingerprint(store);
            using(var child=Process.Start(new ProcessStartInfo(Path.GetFullPath("app/CheckTarget.exe"),"--own-child"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
            }))try {
                Check(child.StandardOutput.ReadLine()=="ready","child");
                Exercise(0);
                Check(Fingerprint(store)==before,"default persisted a load");
                Exercise(1);
                string side=Directory.GetFiles(store,"*.esr").Single();
                string id=Path.GetFileNameWithoutExtension(side);
                Check(vault.GetType().GetMethod("Open").Invoke(vault,new object[]{id})!=null,"legacy reader cannot open P2 static record");
                string saved=Fingerprint(store);
                Exercise(2);
                if(File.Exists(Original))Exercise(2,Original);
                Check(saved==Fingerprint(store),"reopening modified files");
                File.WriteAllBytes(side,new byte[]{0,0,0,1});
                Exercise(3);
                Check(!File.Exists(side),"sidecar not removed");
                if(File.Exists(Original)) {
                    Check(Fingerprint(store)==before,"first round changed original record");
                    Exercise(1,Original);
                    string second=Directory.GetFiles(store,"*.esr").Single();
                    string snapshot=Fingerprint(store);
                    Exercise(2);
                    Check(snapshot==Fingerprint(store),"candidate changed P2 files");
                    File.WriteAllBytes(second,new byte[]{0,0,0,1});
                    Exercise(3);
                    Check(!File.Exists(second),"P2 sidecar not removed");
                    Console.WriteLine("PASS original P2 and candidate exchange attachments in both directions");
                }
            }finally {child.StandardInput.Close();if(!child.WaitForExit(5000))child.Kill();}
            Check(Fingerprint(store)==before,"data changed");
            File.WriteAllText("app/task.py","print(2)");
            Exercise(4);
            vault.GetType().GetMethod("Forget").Invoke(vault,new object[]{card});
            Check(Directory.GetFiles(store,"*.esc").Length==0,"remaining card");
            Console.WriteLine("PASS non-elevated, packaged history UI, five runs, nonpersistent default, opt-in, reload, 0.3.0 both ways, summary, corruption, deletion, original record unchanged, four samples, real A/B outputs");
            return 0;
        }catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
}
