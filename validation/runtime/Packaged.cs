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
    static void Exercise(bool second) {
        using(var p=Process.Start(new ProcessStartInfo(Path.GetFullPath("unpacked/EnvScope.exe")){
            WorkingDirectory=Path.GetFullPath("unpacked"),UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden
        }))try {
            Wait(()=>{p.Refresh();return p.MainWindowHandle!=IntPtr.Zero;},"no app window");
            window=AutomationElement.FromHandle(p.MainWindowHandle);
            Check(window.Current.ProcessId==p.Id,"wrong window");
            Single("Saved");
            Click("OpenRuntime");
            Check(!Ready("PinnedLoad").Current.Name.Contains("Export phase"),"session survived");
            Check(Ready("LatestLoad").Current.Name.Contains("等待记录"),"unexpected evidence");
            if(second)return;
            Click("RefreshTargets");Single("RuntimeTargets");
            ((ValuePattern)Ready("LoadStage").GetCurrentPattern(ValuePattern.Pattern)).SetValue("Export phase");
            Click("CaptureLoad");Click("PinLoad");Click("Accept");Click("CaptureLoad");
            ((TogglePattern)Ready("ConfirmTask").GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            Wait(()=>Ready("LoadMessage").Current.Name.Contains("来源变化 0"),"unexpected change");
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
            var vault=Activator.CreateInstance(old.GetType("EnvScope.Vault"),new object[]{store});
            var scanner=Activator.CreateInstance(old.GetType("EnvScope.Scanner"),new object[]{store});
            var scan=scanner.GetType().GetMethod("Read").Invoke(scanner,new object[]{Path.GetFullPath("app"),"CheckTarget.exe",CancellationToken.None,null,false});
            var card=vault.GetType().GetMethod("Save").Invoke(vault,new object[]{scan,"Legacy trial",CancellationToken.None});
            string before=Fingerprint(store);
            using(var child=Process.Start(new ProcessStartInfo(Path.GetFullPath("app/CheckTarget.exe"),"--own-child"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
            }))try {
                Check(child.StandardOutput.ReadLine()=="ready","child");
                Exercise(false);Exercise(true);
            }finally {child.StandardInput.Close();if(!child.WaitForExit(5000))child.Kill();}
            Check(Fingerprint(store)==before,"data changed");
            vault.GetType().GetMethod("Forget").Invoke(vault,new object[]{card});
            Check(Directory.GetFiles(store,"*.esc").Length==0,"remaining card");
            Console.WriteLine("PASS non-elevated, original 0.3.0 record, packaged UI, two captures, summary, close/reopen, unchanged data, cleanup");
            return 0;
        }catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
}
