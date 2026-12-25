// Exercise the embedded resources and native picker setup of the actual Windows EXE.
// No dialog is shown. No clipboard, target directory or real history is accessed.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading;

public static class ProductionCheck
{
    [STAThread]
    public static int Main(string[] args) {
        try {
            if(args.Length!=1 || !File.Exists(args[0]))throw new ArgumentException();
            var executable=Assembly.LoadFrom(Path.GetFullPath(args[0]));
            if(executable.EntryPoint.DeclaringType.FullName!="EnvScope.Program")throw new Exception("Unexpected entry point");
            var flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var vault=executable.GetType("EnvScope.Vault",true);
            string empty=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-"+Guid.NewGuid().ToString("N"));
            object storage=Activator.CreateInstance(vault,flags,null,new object[]{empty},null);
            var shell=executable.GetType("EnvScope.Shell",true);
            var instance=Activator.CreateInstance(shell,flags,null,new object[]{storage},null);
            var root=(Grid)shell.GetField("Root",flags).GetValue(instance);
            root.Measure(new Size(1110,720));
            root.Arrange(new Rect(0,0,1110,720));
            root.UpdateLayout();
            Action<string> click=name=>{
                var button=(Button)root.FindName(name);
                if(!button.IsEnabled||button.Visibility!=Visibility.Visible)throw new Exception("Inactive control "+name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                root.UpdateLayout();
            };
            click("TryPair");click("Accept");
            if(!((TextBlock)root.FindName("DialogTitle")).Text.Contains("模拟结果"))throw new Exception("Pair example failed");
            click("Accept");click("TryLibrary");click("SeeChain");
            if(((ItemsControl)root.FindName("DialogFacts")).Items.Count!=3)throw new Exception("Dependency flow failed");
            click("Accept");click("Accept");click("HomeButton");click("TryVersion");
            if(((ListBox)root.FindName("VersionList")).Items.Count!=2)throw new Exception("Version flow failed");
            click("HomeButton");click("Try");
            var headline=(TextBlock)root.FindName("Headline");
            if(!headline.Text.Contains("Python") || ((ListBox)root.FindName("Changes")).Items.Count!=4 ||
               !((Grid)root.FindName("Workspace")).IsEnabled || Directory.Exists(empty))throw new Exception("Example flow failed");
            var picker=executable.GetType("EnvScope.FolderPicker",true);
            var com=picker.GetNestedType("DialogClass",BindingFlags.NonPublic);
            var setup=picker.GetMethod("Configure",BindingFlags.Static|BindingFlags.NonPublic);
            foreach(bool folder in new[]{true,false}) {
                object dlg=Activator.CreateInstance(com,true);
                try {setup.Invoke(null,new object[]{dlg,folder,null,null});}
                finally {Marshal.FinalReleaseComObject(dlg);}
            }
            app.Shutdown();
            Console.WriteLine("Production EXE OK: entry, embedded UI, 4 samples, both native picker configurations.");
            return 0;
        } catch(Exception ex) {Console.WriteLine(ex);return 1;}
    }
}
