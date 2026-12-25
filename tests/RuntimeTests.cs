using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace EnvScope
{
    internal static partial class RuntimeReader
    {
        internal static Action OnFirst;
        static partial void FirstModuleRead() { if(OnFirst!=null)OnFirst(); }
        internal static bool DenialFromWindows(uint id) {
            // This handle can wait only. GetProcessTimes must reject the real query.
            using(var h=OpenProcess(0x100000,false,id)) {
                if(h.IsInvalid)return false;
                try {Started(h);return false;}
                catch(InvalidOperationException e){return e.Message==Denied;}
            }
        }
    }
    internal static partial class Tests
    {
        static LoadView TrialView(params LoadedFile[] files) {
            var v=new LoadView{Root="x",Image="app.exe",Stage="导出",Start="start.cmd"};
            v.Files.AddRange(files);return v;
        }
        static void LoadRules(Vault v) {
            Is(RuntimeReader.Failure(5).Message.Contains("当前权限无法读取此进程"),"denied status does not ask to elevate");
            var root=New("运行组件映射");
            Put(root,"good/lib.dll","first");Put(root,"alias/lib.dll","first");Put(root,"other/lib.dll","second");
            var scan=new Scanner(v.Home).Read(root,null,off,null);
            Func<string,LoadedFile> map=path=>LoadedFile.From(scan,Safe.Under(root,path));
            var first=map("good/lib.dll");var same=map("alias/lib.dll");var second=map("other/lib.dll");
            var outside=LoadedFile.From(scan,Path.Combine(root+"-private","lib.dll"));
            Is(outside.External&&outside.Relative==null&&!outside.Describe.Contains("private"),"no external path or content");
            var ok=TrialView(first);
            Func<LoadView,LoadLine> diff=x=>LoadLine.Compare(x,ok,true).Single();
            Is(diff(TrialView(same)).Rank==3 && diff(TrialView(same)).Moved,"same bytes lower priority");
            Is(diff(TrialView(second)).Rank==0 && diff(TrialView(second)).Moved,"different binary");
            Is(diff(TrialView(outside)).Rank==1,"outside unknown");
            Is(diff(TrialView(same,second)).Note=="对应不唯一","no forced pairing");
            Is(!LoadLine.Compare(TrialView(second),ok,false).Single().Moved,"unconfirmed task");
            var view=TrialView(second);
            view.Stage="启动";Is(diff(view).Note=="仅并列","stage guard");
            view.Stage=ok.Stage;view.Image="child.exe";Is(diff(view).Note=="仅并列","worker guard");
            view.Image=ok.Image;view.Start="";Is(diff(view).Note=="仅并列","entry guard");
            view.Start=ok.Start;view.Root="y";Is(diff(view).Note=="仅并列","root guard");
            view.Root=ok.Root;view.Warning="partial";Is(diff(view).Note=="仅并列","partial guard");
            Is(LoadLine.Compare(TrialView(second),null,true).Single().Note=="包内","no previous");
            Is(LoadLine.Compare(TrialView(new LoadedFile{Name="new.dll"}),ok,true).Any(f=>f.Note=="本次未观察到"),"absence is not deletion");
            Put(root,"other/lib.dll","changed after scanning");
            Is(map("other/lib.dll").Changed&&map("other/lib.dll").Digest==null,"refuse stale digest");
            scan.Get("alias/lib.dll").Hash=null;
            Is(diff(TrialView(map("alias/lib.dll"))).Rank==2,"unknown digest");
        }
        static Process Fixture(string path) {
            var child=Process.Start(new ProcessStartInfo(path,"--load-fixture"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
                WorkingDirectory=Path.GetDirectoryName(path)
            });
            if(child.StandardOutput.ReadLine()!="ready")throw new Exception("Child did not start");
            return child;
        }
        static void RuntimeFlow(Vault v) {
            LoadRules(v);
            var root=New("运行观察");
            var file=Path.Combine(root,"StageLab.exe");
            File.Copy(typeof(Tests).Assembly.Location,file);
            using(var a=Fixture(file))
            using(var b=Fixture(file))try {
                var doc=new Scanner(v.Home).Read(root,null,off,null);
                var list=RuntimeReader.Find(doc,off);
                Is(list.Items.Count==2,"two same name instances in scope");
                var target=list.Items.Single(t=>t.Id==a.Id);
                Is(RuntimeReader.DenialFromWindows(target.Id),"real query rejected by Windows on a wait-only lab handle");
                using(var third=Fixture(file))try {
                    var ticket=RuntimeReader.Find(doc,off).Items.Single(t=>t.Id==third.Id);
                    RuntimeReader.OnFirst=()=>{third.StandardInput.Close();if(!third.WaitForExit(5000))throw new Exception("fixture stuck");};
                    bool gone=false;
                    try {RuntimeReader.Capture(doc,ticket,"导出",off);}
                    catch(InvalidOperationException e){gone=e.Message.Contains("退出");}
                    Is(gone && third.HasExited,"reject exit during enumeration");
                } finally {RuntimeReader.OnFirst=null;if(!third.HasExited)third.StandardInput.Close();}
                target.Birth++;
                Reject(()=>RuntimeReader.Capture(doc,target,"",off),"stale instance");
                target.Birth--;
                Reject(()=>RuntimeReader.Capture(doc,target,"",new CancellationToken(true)),"cancel");
                ui.Load(root,"StageLab.exe",null,"");Wait();
                Click("Share");string share=ui.N<TextBox>("DialogPath").Text;Click("Back");
                Click("OpenRuntime");Click("RefreshTargets");
                var picker=ui.N<ComboBox>("RuntimeTargets");
                Is(picker.Items.Count==2 && picker.SelectedIndex==-1 && !ui.N<Button>("CaptureLoad").IsEnabled,"target never auto-selected");
                picker.SelectedItem=picker.Items.Cast<RunningTarget>().Single(t=>t.Id==a.Id);
                ui.N<TextBox>("LoadStage").Text="测试阶段";
                Click("CaptureLoad");
                if(!ui.N<Button>("PinLoad").IsEnabled)throw new Exception(ui.N<TextBlock>("TargetMessage").Text+" "+ui.N<TextBlock>("LoadMessage").Text);
                picker.SelectedItem=picker.Items.Cast<RunningTarget>().Single(t=>t.Id==b.Id);
                Is(!ui.N<Button>("PinLoad").IsEnabled,"never pin A while B is selected");
                picker.SelectedItem=picker.Items.Cast<RunningTarget>().Single(t=>t.Id==a.Id);
                Click("CaptureLoad");
                Click("PinLoad");Click("Accept");
                Click("CaptureLoad");
                var same=ui.N<CheckBox>("ConfirmTask");
                Is(same.Visibility==Visibility.Visible && same.IsChecked!=true,"explicit comparison");
                same.IsChecked=true;
                Is(ui.N<TextBlock>("LoadMessage").Text.Contains("来源变化 0"),"same task no invented differences");
                int w=width,h=height;
                width=1140;height=736;Render("runtime");
                width=950;height=570;Render("runtime-small");
                Is(ui.N<ListBox>("LoadRows").ActualHeight>76,"compact layout remains usable");
                width=w;height=h;
                ui.N<TextBox>("LoadQuery").Text="absent.pyd";Is(ui.N<ListBox>("LoadRows").Items.Count==0,"runtime filter");
                Click("CloseRuntime");Click("Share");Is(share==ui.N<TextBox>("DialogPath").Text,"share unchanged");Click("Back");
                Click("Refresh");
                Is(ui.N<TextBlock>("PinnedLoad").Text.Contains("测试阶段")&&picker.Items.Count==0,"same entry rescan keeps pinned only");
                Click("OpenRuntime");
                Click("RefreshTargets");
                picker.SelectedItem=picker.Items.Cast<RunningTarget>().Single(t=>t.Id==a.Id);
                a.StandardInput.Close();Is(a.WaitForExit(5000),"fixture exit");
                Click("CaptureLoad");
                Is(ui.N<TextBlock>("TargetMessage").Text.Contains("退出")&&!ui.N<Button>("PinLoad").IsEnabled,"exit not empty success");
                Click("ClearRuntime");Click("Accept");
                Is(picker.Items.Count==0&&ui.N<ListBox>("LoadRows").Items.Count==0,"memory cleared");
                Click("RefreshTargets");picker.SelectedIndex=0;
                var button=ui.N<Button>("CaptureLoad");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));ui.Cancel();Wait();
                Is(!ui.Busy && !ui.Modal && ui.N<ListBox>("LoadRows").Items.Count==0,"cancel suppresses late capture");
                using(var entered=new ManualResetEvent(false))
                using(var release=new ManualResetEvent(false))try {
                    RuntimeReader.OnFirst=()=>{entered.Set();if(!release.WaitOne(5000))throw new Exception("timeout");};
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                    Is(entered.WaitOne(4000)&&ui.Busy,"read in flight");
                    var window=new Window{ShowActivated=false,ShowInTaskbar=false};
                    Program.WireClose(window,ui);
                    bool closed=false;
                    window.Closed+=delegate{closed=true;};
                    window.Close();
                    Is(!closed&&ui.Busy,"defer close while enumerating");
                    release.Set();Wait();
                    Is(closed&&!ui.Busy&&!ui.Modal&&ui.N<ListBox>("LoadRows").Items.Count==0,"close after cancellation discards result");
                } finally {RuntimeReader.OnFirst=null;release.Set();}
                Click("CaptureLoad");Click("CloseRuntime");
                ui.N<ComboBox>("EntryPoint").SelectedIndex=0;
                Is(ui.N<ListBox>("LoadRows").Items.Count==0&&picker.Items.Count==0,"changing entry drops observations");
                Click("OpenRuntime");Click("RefreshTargets");picker.SelectedIndex=0;
                Click("CaptureLoad");Click("HomeButton");
                Is(picker.Items.Count==0 && ui.N<ListBox>("LoadRows").Items.Count==0 &&
                    ui.N<Grid>("RuntimePage").Visibility==Visibility.Collapsed,"home releases observations");
            } finally {
                foreach(var proc in new[]{a,b})if(!proc.HasExited) {proc.StandardInput.Close();proc.WaitForExit(5000);}
            }
        }
    }
}
