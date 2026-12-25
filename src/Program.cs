using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;

[assembly:AssemblyTitle("EnvScope")]
[assembly:AssemblyDescription("本地软件状态检查与历史对照")]
[assembly:AssemblyProduct("EnvScope")]
[assembly:AssemblyVersion("0.3.0.0")]
[assembly:AssemblyFileVersion("0.3.0.4")]
[assembly:AssemblyInformationalVersion("0.3.0-P3-preview.2")]
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]
namespace EnvScope
{
    internal static class Program
    {
        [STAThread]
        public static int Main() {
            try {
                var app=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
                var screen=SystemParameters.WorkArea;
                var ui=new Shell(new Vault(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"EnvScope.data")));
                var surface=new System.Windows.Controls.Grid {ClipToBounds=true,Background=Brushes.White};
                surface.Children.Add(ui.Root);
                surface.SizeChanged+=delegate(object sender,SizeChangedEventArgs e) {ui.Fit(e.NewSize);};
                var window=new Window {
                    Title="EnvScope  ·  本地软件检查", Content=surface,
                    Width=Math.Min(1150,screen.Width), Height=Math.Min(795,screen.Height),
                    MinWidth=Math.Min(968,screen.Width),MinHeight=Math.Min(616,screen.Height),
                    WindowStartupLocation=WindowStartupLocation.CenterScreen,
                    Background=Brushes.White, UseLayoutRounding=true
                };
                WireClose(window,ui);
                window.PreviewKeyDown+=ui.KeyDown;
                return app.Run(window);
            }
            catch(Exception e) {
                MessageBox.Show("未能继续运行 EnvScope。\n\n"+Util.Friendly(e)+"\n\n"+e.GetType().Name,
                    "EnvScope",MessageBoxButton.OK,MessageBoxImage.Warning);
                return 1;
            }
        }
        internal static void WireClose(Window window,Shell ui) {
            bool closeAfterCancel=false;
            ui.OperationEnded+=delegate {
                if(closeAfterCancel && !ui.Busy) {
                    closeAfterCancel=false;
                    window.Close();
                }
            };
            window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
                ui.StopReading();
                if(ui.Busy) { e.Cancel=true; closeAfterCancel=true; ui.Cancel(); }
            };
        }
    }

    // Windows' own folder picker. No shell execution, current-directory changes or recent-file entry.
    internal static class FolderPicker
    {
        [ComImport,Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class DialogClass {}
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint type,[MarshalAs(UnmanagedType.LPWStr)] out string name);
        }
        [ComImport,Guid("42f85136-db7e-439c-85f1-e4075d135fc8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Dialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder();
            void SetFolder();
            void GetFolder();
            void GetCurrentSelection();
            void SetFileName();
            void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
            void SetFileNameLabel();
            void GetResult(out ShellItem result);
        }
        static void Configure(Dialog dlg,bool folder,string title,string accept) {
            uint flags;
            dlg.GetOptions(out flags);
            const uint noChange=8,folders=0x20,localFileSystem=0x40,exists=0x800,filesExist=0x1000,noShortcuts=0x100000,noRecent=0x2000000;
            dlg.SetOptions(flags|noChange|localFileSystem|exists|noShortcuts|noRecent|(folder?folders:filesExist));
            dlg.SetTitle(title??(folder?"选择要检查的软件文件夹":"选择 BAT、CMD、EXE 或 PY 启动文件"));
            dlg.SetOkButtonLabel(accept??"选择并检查");
        }
        public static string Choose(Window window,bool folder,string title=null,string accept=null) {
            Dialog dlg=(Dialog)new DialogClass();
            ShellItem item=null;
            try {
                Configure(dlg,folder,title,accept);
                int result=dlg.Show(window==null?IntPtr.Zero:new WindowInteropHelper(window).Handle);
                if(result==unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(result);
                dlg.GetResult(out item);
                string path;
                item.GetDisplayName(0x80058000,out path);
                return path;
            }
            finally {
                if(item!=null) Marshal.FinalReleaseComObject(item);
                Marshal.FinalReleaseComObject(dlg);
            }
        }
    }
}
