// Off-screen STA walkthrough, loading the release's own resources and controllers.
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

class Screen {
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    static Grid root;
    static object shell;
    static T N<T>(string key) where T:FrameworkElement {return (T)root.FindName(key);}
    static void Require(bool ok,string label) {if(!ok)throw new Exception(label);}
    static void Update() {
        var watch=Stopwatch.StartNew();
        do {
            if(watch.ElapsedMilliseconds>30000)throw new TimeoutException();
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(4);
        } while((bool)shell.GetType().GetProperty("Busy",Flags).GetValue(shell,null));
        root.Measure(new Size(1160,760));root.Arrange(new Rect(0,0,1160,760));root.UpdateLayout();
    }
    static void Click(string key) {
        var b=N<Button>(key);
        Require(b.IsEnabled && b.Visibility==Visibility.Visible,"disabled "+key);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Update();
    }
    static void Image(string name) {
        Update();
        var bmp=new RenderTargetBitmap(1160,760,96,96,PixelFormats.Pbgra32);
        bmp.Render(root);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(name+".png"))png.Save(f);
    }
    [STAThread] static void Main(string[] args) {
        try { Exercise(args); }
        catch(Exception e) {Console.Error.WriteLine(e.GetType().Name+" "+e.Message); Environment.ExitCode=1;}
    }
    static void Exercise(string[] args) {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var exe=Assembly.LoadFrom(args[0]);
        var vault=Activator.CreateInstance(exe.GetType("EnvScope.Vault"),Flags,null,new object[]{Path.GetFullPath("history-ui")},null);
        shell=Activator.CreateInstance(exe.GetType("EnvScope.Shell"),Flags,null,new object[]{vault},null);
        root=(Grid)shell.GetType().GetField("Root",Flags).GetValue(shell);
        shell.GetType().GetMethod("Load",Flags).Invoke(shell,new object[]{Path.GetFullPath("app"),"lab.exe",null,""});
        Update();
        Click("Save");Click("Accept");Click("Accept");
        N<RadioButton>("DetailsTab").IsChecked=true;
        Click("OpenRuntime");Click("RefreshTargets");
        var box=N<ComboBox>("RuntimeTargets");
        Require(box.SelectedIndex==-1 && box.Items.Count==2,"must select explicitly");
        N<TextBox>("LoadStage").Text="计算完成后";
        for(int i=1;i<3;i++) {
            box.SelectedItem=box.Items.Cast<object>().Single(o=>o.GetType().GetField("Id",Flags).GetValue(o).ToString()==args[i]);
            if(i==2 && root.FindName("SaveWithLoad")!=null) {
                Require(N<TextBox>("LoadStage").Text=="","do not auto-fill current stage from history");
                Click("CaptureLoad");
                Require(N<CheckBox>("ConfirmTask").Visibility!=Visibility.Visible,"unset stage must block ranking");
                N<TextBox>("LoadStage").Text="计算完成后";
            }
            Click("CaptureLoad");
            if(i==1){
                Click("PinLoad");Click("Accept");
                if(root.FindName("SaveWithLoad")!=null) {
                    Click("SaveWithLoad");
                    Require(N<CheckBox>("IncludeLoad").IsChecked==false,"runtime opt-in");
                    N<CheckBox>("IncludeLoad").IsChecked=true;
                    Click("Accept");Click("Accept");
                    Click("HomeButton");
                    shell.GetType().GetMethod("Load",Flags).Invoke(shell,new object[]{Path.GetFullPath("app"),"lab.exe",null,""});
                    Update();
                    Click("OpenRuntime");
                    Require(N<TextBlock>("PinnedLoad").Text.Contains("计算完成后"),"history load");
                    Click("RefreshTargets");
                }
            }
        }
        Require(N<CheckBox>("ConfirmTask").Visibility==Visibility.Visible,"cannot compare");
        N<CheckBox>("ConfirmTask").IsChecked=true;
        Require(N<TextBlock>("LoadMessage").Text.Contains("来源变化 1"),"wrong delta");
        Require(N<TextBlock>("LoadCounts").Text.Contains("文件变化 0"),"wrong static delta");
        var first=N<ListBox>("LoadRows").Items[0];
        Require((string)first.GetType().GetProperty("Name").GetValue(first,null)=="LabCalc.dll","wrong rank");
        Image("runtime-pair");
        if(root.FindName("PreviewBrief")!=null) {
            Click("PreviewBrief");
            string text=N<TextBox>("DialogPath").Text;
            Require(text.Contains("包内扫描摘要不同 1（路径不同 1")&&!text.Contains("LabCalc")&&!text.Contains("计算完成后"),"bad brief");
            Image("runtime-brief");
            Click("Back");
        }
        Click("CloseRuntime");
        Click("Share");
        Require(!N<TextBox>("DialogPath").Text.Contains("LabCalc"),"sharing");
        Click("Back");Click("HomeButton");
        Console.WriteLine("Production resources: file delta 0, source delta 1, first LabCalc.dll, sharing OK");
        app.Shutdown();
    }
}
