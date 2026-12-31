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
    internal sealed partial class Shell {
        // Replace only the OS write during tests. Exercise the production retry loop and dialog.
        internal Action<string> ClipboardSink {get{return writeClipboard;}set{writeClipboard=value;}}
    }

    internal static partial class Tests
    {
        static LoadView TrialView(params LoadedFile[] files) {
            var v=new LoadView{Root="x",Image="app.exe",Stage="导出",Start="start.cmd"};
            v.Files.AddRange(files);return v;
        }
        static void LoadRules(Vault v) {
            Is(RuntimeReader.Failure(5).Message.Contains("当前权限无法读取此进程"),"denied status does not ask to elevate");
            const string device=@"\Device\HarddiskVolume7";
            Is(RuntimeReader.MappedDosPath(@"D:\????\stage.dll",device,device+@"\运行观察\Stage.dll")==@"D:\运行观察\Stage.dll","exact mapped Unicode name");
            Is(RuntimeReader.MappedDosPath(@"D:\????\stage.dll",device,device+@"0\运行观察\Stage.dll")==null,"reject adjacent device prefix");
            Is(RuntimeReader.MappedDosPath(@"D:\????\stage.dll",device,device+@"\运行观察\Other.dll")==null,"reject unrelated mapped module");
            Is(RuntimeReader.MappedDosPath(@"D:\????\stage.dll",device,device+@"\????\Stage.dll")==null,"reject unresolved loss");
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
            Func<LoadView,string> brief=x=>RuntimeBrief.Create(x,ok,true);
            Reject(()=>RuntimeBrief.Create(TrialView(second),ok,false),"no unconfirmed brief");
            Reject(()=>RuntimeBrief.Create(TrialView(second),null,true),"no unpaired brief");
            Is(brief(TrialView(second)).Contains("包内扫描摘要不同 1（路径不同 1，同路径 0）"),"source switch");
            Is(brief(TrialView(same)).Contains("包内扫描摘要相同 1（其中路径不同 1）"),"byte-identical copy");
            Is(brief(TrialView(outside)).Contains("包内外切换 1"),"external transition");
            Is(brief(TrialView(first,same)).Contains("同名不唯一 1"),"duplicate group counts once");
            Is(brief(TrialView(new LoadedFile{Name="other.dll"})).Contains("仅对照观察到 1，仅本次观察到 1"),"one-sided observations");
            Is(brief(TrialView(new LoadedFile{Name=first.Name,Relative=first.Relative})).Contains("包内摘要待核对 1"),"unknown digest");
            Is(brief(TrialView(new LoadedFile{Name=first.Name,Relative=first.Relative,Digest=second.Digest})).Contains("路径不同 0，同路径 1"),"same path changed digest");
            Is(brief(TrialView(outside)).Contains("包内转包外 1")&&
               RuntimeBrief.Create(ok,TrialView(outside),true).Contains("包外转包内 1"),"brief preserves transition direction");
            Is(brief(TrialView(new LoadedFile{Name=first.Name,Relative=second.Relative})).Contains("待核对 1（路径不同 1）"),"unknown digest still reports moved source");
            Is(brief(TrialView(same)).Contains("不同路径的扫描内容相同"),"copy not presumed broken");
            Is(RuntimeBrief.Create(TrialView(outside),TrialView(outside),true).Contains("没有可核对摘要的包内组件"),"all external is inconclusive");
            var secret=TrialView(new LoadedFile{Name="PRIVATE.pyd"});
            secret.Stage="SECRET_STAGE";secret.Image="PERSONAL.exe";
            string summary=RuntimeBrief.Create(secret,secret,true);
            Is(summary.Contains("均在包外 1")&&!summary.Contains("SECRET")&&!summary.Contains("PRIVATE")&&!summary.Contains("PERSONAL"),"brief excludes user text");
            Is(summary==RuntimeBrief.Create(TrialView(outside),TrialView(outside),true),"different names identical output");
            var local=new LoadedFile{Name="UPPER.dll",Relative="plugins/UPPER.dll",Digest=first.Digest};
            var ext=new LoadedFile{Name="upper.DLL"};
            var mixed=RuntimeBrief.Create(TrialView(local,outside),TrialView(ext,first),true);
            Is(mixed.Contains("共 2 组")&&mixed.Contains("包内转包外 1，包外转包内 1"),"both directions, case-insensitive grouping");
            Is(!mixed.Contains("UPPER")&&!mixed.Contains("plugins")&&!mixed.Contains("lib.dll")&&!mixed.Contains(Util.ShortHash(first.Digest)),"no path, name or digest in mixed report");
            var noise=new LoadedFile{Name="background.dll"};
            var noisy=RuntimeBrief.Create(TrialView(same),TrialView(first,noise),true);
            Is(noisy.Contains("其中包外 1")&&noisy.Contains("不同路径的扫描内容相同"),"external noise does not hide equal copy");
            Is(RuntimeBrief.Create(ok,TrialView(first,noise),true).Contains("仅包外组件出现单侧观察"),"external noise separated");
            Is(RuntimeBrief.Create(TrialView(local,same),TrialView(first,noise),true).Contains("重新采集"),"local single-sided evidence still matters");
            var many=TrialView(Enumerable.Range(0,4096).Select(i=>new LoadedFile{Name="Sensitive"+i+".dll"}).ToArray());
            var big=RuntimeBrief.Create(many,many,true);
            Is(big.Contains("均在包外 4096")&&!big.Contains("Sensitive")&&big.Length<600,"bounded report at collection limit");
            var view=TrialView(second);
            view.Architecture="x86";Reject(()=>brief(view),"reject architecture mismatch");view.Architecture="x64";
            Reject(()=>RuntimeBrief.Create(null,ok,true),"reject missing current");
            Reject(()=>brief(TrialView()),"reject empty current");
            Reject(()=>RuntimeBrief.Create(ok,TrialView(),true),"reject empty previous");
            view.Stage=" ";Reject(()=>brief(view),"reject blank stage");
            view.Stage="启动";Reject(()=>brief(view),"stage mismatch rejected");Is(diff(view).Note=="仅并列","stage guard");
            view.Stage=ok.Stage;view.Image="child.exe";Reject(()=>brief(view),"reject worker mismatch");Is(diff(view).Note=="仅并列","worker guard");
            view.Image=ok.Image;view.Start="";Reject(()=>brief(view),"reject missing entry");Is(diff(view).Note=="仅并列","entry guard");
            view.Start=ok.Start;view.Root="y";Reject(()=>brief(view),"reject root mismatch");Is(diff(view).Note=="仅并列","root guard");
            view.Root=ok.Root;view.Warning="partial";Reject(()=>brief(view),"partial brief rejected");Is(diff(view).Note=="仅并列","partial guard");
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
                Click("RefreshTargets");
                Is(picker.SelectedIndex==-1&&!ui.N<Button>("PinLoad").IsEnabled&&ui.N<ListBox>("LoadRows").Items.Count==0,"refresh clears detached observation");
                picker.SelectedItem=picker.Items.Cast<RunningTarget>().Single(t=>t.Id==a.Id);
                Click("CaptureLoad");
                Click("PinLoad");Click("Accept");
                Click("CaptureLoad");
                var same=ui.N<CheckBox>("ConfirmTask");
                Is(same.Visibility==Visibility.Visible && same.IsChecked!=true,"explicit comparison");
                var preview=ui.N<Button>("PreviewBrief");
                Is(preview.Visibility==Visibility.Collapsed,"no diagnosis until confirmed");
                same.IsChecked=true;
                Click("PreviewBrief");
                string unfiltered=ui.N<TextBox>("DialogPath").Text;
                Is(unfiltered.Contains("运行对照 v1")&&!unfiltered.Contains("测试阶段"),"brief preview");
                Click("Back");
                Is(ui.N<TextBox>("DialogPath").Text=="","cancel clears preview");
                var sink=ui.ClipboardSink;
                int attempts=0;
                string written=null;
                try {
                    ui.ClipboardSink=text=>{
                        attempts++;
                        if(attempts<=6)throw new System.Runtime.InteropServices.ExternalException("busy");
                        var data=new System.Windows.DataObject();
                        data.SetText(text);
                        written=data.GetText();
                    };
                    Click("PreviewBrief");Click("Back");
                    Is(attempts==0,"preview and cancel never copy");
                    Click("PreviewBrief");Click("Accept");
                    Is(attempts==5&&written==null&&ui.Modal,"clipboard retries bounded");
                    Is(ui.N<TextBox>("DialogPath").Text==unfiltered&&ui.N<TextBlock>("DialogNote").Text.Contains("未能复制"),"busy preview kept for retry");
                    Click("Accept");
                    Is(attempts==7&&written==unfiltered&&!ui.Modal,"retry transfers exact preview via Unicode text");
                    Is(ui.N<TextBox>("DialogPath").Text==""&&ui.N<TextBlock>("TargetMessage").Text.Contains("已复制"),"success clears preview and confirms");
                } finally {ui.ClipboardSink=sink;}
                same.IsChecked=false;
                Is(preview.Visibility==Visibility.Collapsed,"revoking consent hides brief");
                same.IsChecked=true;
                Is(ui.N<TextBlock>("LoadMessage").Text.Contains("来源变化 0"),"same task no invented differences");
                ui.N<TextBox>("LoadStage").Text="另一个阶段";
                Is(preview.Visibility==Visibility.Collapsed,"hide brief when stage edited");
                Is(same.Visibility==Visibility.Collapsed&&!ui.N<Button>("PinLoad").IsEnabled&&ui.N<TextBlock>("LoadMessage").Text.Contains("阶段已编辑"),"editing stage never relabels an observation");
                var priorRows=ui.N<ListBox>("LoadRows").ItemsSource;
                ui.N<TextBox>("LoadStage").Text="另一个阶段补充";
                Is(priorRows==ui.N<ListBox>("LoadRows").ItemsSource,"typing in dirty stage does not rebind every row");
                ui.N<TextBox>("LoadStage").Text="测试阶段";
                Is(same.Visibility==Visibility.Visible&&same.IsChecked==false,"restore requires confirmation again");
                same.IsChecked=true;
                int w=width,h=height;
                width=1140;height=736;Render("runtime");
                width=950;height=570;Render("runtime-small");
                Is(ui.N<ListBox>("LoadRows").ActualHeight>76,"compact layout remains usable");
                Click("PreviewBrief");Render("brief-small");
                Is(ui.N<TextBox>("DialogPath").ActualHeight>70&&ui.N<Button>("Accept").ActualWidth>55,"compact brief layout");
                Click("Back");
                width=w;height=h;
                ui.N<TextBox>("LoadQuery").Text="absent.pyd";Is(ui.N<ListBox>("LoadRows").Items.Count==0,"runtime filter");
                Click("PreviewBrief");
                Is(unfiltered==ui.N<TextBox>("DialogPath").Text,"filter never changes totals");Click("Back");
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
                Click("CaptureLoad");
                Is(ui.N<Button>("PinLoad").IsEnabled,"observation before cancelled retry");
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
