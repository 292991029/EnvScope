using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace EnvScope
{
    // A ticket is transient UI state. Never store it in a load observation.
    internal sealed class RunningTarget
    {
        internal uint Id,Parent;
        internal long Birth;
        internal string Image,Role;
        public override string ToString() {
            return "PID "+Id+"   ·   "+DateTime.FromFileTimeUtc(Birth).ToLocalTime().ToString("MM-dd HH:mm:ss")+"   ·   "+Role+"   ·   "+Image;
        }
    }
    internal sealed class TargetList
    {
        internal List<RunningTarget> Items=new List<RunningTarget>();
        internal bool Restricted;
    }
    internal static partial class RuntimeReader
    {
        // The test build can pause exactly between native enumeration and final identity verification.
        static partial void FirstModuleRead();
        static partial void CaptureDiagnostic(string reason);
        const string Gone="目标已退出或实例已更换，请刷新后重新选择。";
        const string Denied="当前权限无法读取此进程。仍可使用静态检查。";
        const string Unsupported="暂仅支持 x64 工作进程。仍可使用静态检查。";
        const string Partial="仅读到部分模块，不能判断未列出的组件。";
        const string Unavailable="没有取得可用的模块清单，请确认任务仍在运行。";

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct ProcessRow {
            internal uint Size,Usage,Id;
            internal UIntPtr Heap;
            internal uint Module,Threads,Parent,Priority,Flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Name;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct ModuleRow {
            internal uint Size,Module,Process,Global,Local;
            internal IntPtr Address;
            internal uint Bytes;
            internal IntPtr Image;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Path;
        }
        [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags,uint id);
        [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle OpenProcess(uint access,bool inherit,uint id);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessTimes(SafeFileHandle p,out long birth,out long exit,out long kernel,out long user);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(SafeFileHandle p,uint flags,StringBuilder path,ref int size);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool Process32First(SafeFileHandle h,ref ProcessRow item);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool Process32Next(SafeFileHandle h,ref ProcessRow item);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true,EntryPoint="Module32FirstW")] static extern bool Module32First(SafeFileHandle h,ref ModuleRow item);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true,EntryPoint="Module32NextW")] static extern bool Module32Next(SafeFileHandle h,ref ModuleRow item);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint K32GetMappedFileNameW(SafeFileHandle p,IntPtr address,StringBuilder path,uint size);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint QueryDosDeviceW(string drive,StringBuilder path,int size);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool IsWow64Process2(SafeFileHandle p,out ushort machine,out ushort native);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(SafeFileHandle p,uint access,out SafeFileHandle token);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool GetTokenInformation(SafeFileHandle token,int kind,IntPtr buffer,int bytes,out int size);

        internal static InvalidOperationException Failure(int code) {
            return new InvalidOperationException(code==5?Denied:code==87||code==6?Gone:Unavailable);
        }
        static bool SameOwner(SafeFileHandle p,SecurityIdentifier caller) {
            SafeFileHandle token;
            if(!OpenProcessToken(p,8,out token))throw new InvalidOperationException(Denied);
            using(token) {
                IntPtr buffer=Marshal.AllocHGlobal(512);
                try {
                    int size;
                    if(!GetTokenInformation(token,1,buffer,512,out size))throw new InvalidOperationException(Denied);
                    return caller.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(buffer)));
                } finally {Marshal.FreeHGlobal(buffer);}
            }
        }
        static long Started(SafeFileHandle p) {
            long born,exit,k,u;
            if(!GetProcessTimes(p,out born,out exit,out k,out u))throw Failure(Marshal.GetLastWin32Error());
            if(exit!=0)throw new InvalidOperationException(Gone);
            return born;
        }
        static string Image(SafeFileHandle p,Snapshot scan) {
            int size=32768;
            var text=new StringBuilder(size);
            if(!QueryFullProcessImageName(p,0,text,ref size))throw Failure(Marshal.GetLastWin32Error());
            string path=text.ToString();
            if(Util.Begins(path,@"\\?\"))path=path.Substring(4);
            if(!Safe.Inside(scan.Info.Root,path))return null;
            string rel=path.Substring(scan.Info.Root.Length).TrimStart('\\').Replace('\\','/');
            return Safe.Relative(rel)&&scan.HasFile(rel)&&Util.Ends(rel,".exe")?rel:null;
        }
        internal static TargetList Find(Snapshot scan,CancellationToken cancel) {
            var names=new HashSet<string>(scan.Items.Where(x=>!x.Dir && Util.Ends(x.Path,".exe")).Select(x=>Util.Leaf(x.Path)),Util.Equal);
            var list=new TargetList();
            cancel.ThrowIfCancellationRequested();
            if(names.Count==0)return list;
            // One process-name snapshot only on refresh. No module enumeration here.
            using(var owner=WindowsIdentity.GetCurrent())
            using(var all=CreateToolhelp32Snapshot(2,0)) {
                if(all.IsInvalid)throw Failure(Marshal.GetLastWin32Error());
                var item=new ProcessRow{Size=(uint)Marshal.SizeOf(typeof(ProcessRow))};
                if(!Process32First(all,ref item))throw Failure(Marshal.GetLastWin32Error());
                do {
                    cancel.ThrowIfCancellationRequested();
                    if(item.Id==0 || !names.Contains(item.Name))continue;
                    using(var p=OpenProcess(0x1000,false,item.Id)) {
                        try {
                            if(p.IsInvalid)throw Failure(Marshal.GetLastWin32Error());
                            string image=Image(p,scan);
                            if(image!=null && SameOwner(p,owner.User))list.Items.Add(new RunningTarget {
                                Id=item.Id,Parent=item.Parent,Birth=Started(p),Image=image
                            });
                        } catch(InvalidOperationException ex) {if(ex.Message==Denied)list.Restricted=true;}
                    }
                } while(Process32Next(all,ref item));
                if(Marshal.GetLastWin32Error()!=18)throw Failure(Marshal.GetLastWin32Error());
            }
            foreach(var t in list.Items) {
                var parent=list.Items.FirstOrDefault(q=>q.Id==t.Parent && q.Birth<t.Birth);
                t.Role=Util.Equal.Equals(t.Image,scan.Info.Start)?"入口":"包内程序";
                if(parent!=null)t.Role+=" · 子进程，父 PID "+parent.Id;
            }
            list.Items=list.Items.OrderByDescending(t=>Util.Equal.Equals(t.Image,scan.Info.Start)).ThenByDescending(t=>t.Birth).ToList();
            return list;
        }
        static void Verify(SafeFileHandle p,RunningTarget t,Snapshot scan) {
            if(Started(p)!=t.Birth || !Util.Equal.Equals(Image(p,scan),t.Image))throw new InvalidOperationException(Gone);
        }
        // Toolhelp can replace characters outside the system code page with '?',
        // even when Module32FirstW/NextW are used. Never match a wildcard or
        // classify such a path as external. Recover its exact mapped filename
        // using only PROCESS_QUERY_INFORMATION (no PROCESS_VM_READ).
        static string RecoverModulePath(RunningTarget target,Snapshot scan,ModuleRow item,string path) {
            if(path.Length<3 || path[1]!=':' || path[2]!='\\' || item.Address==IntPtr.Zero)return null;
            using(var query=OpenProcess(0x400,false,target.Id)) {
                if(query.IsInvalid)return null;
                Verify(query,target,scan);
                using(var caller=WindowsIdentity.GetCurrent())
                    if(!SameOwner(query,caller.User))throw new InvalidOperationException(Denied);
                var device=new StringBuilder(32768);
                if(QueryDosDeviceW(path.Substring(0,2),device,device.Capacity)==0)return null;
                var mapped=new StringBuilder(32768);
                uint size=K32GetMappedFileNameW(query,item.Address,mapped,(uint)mapped.Capacity);
                Verify(query,target,scan);
                if(size==0 || size>=mapped.Capacity)return null;
                string prefix=device.ToString().Split('\\0')[0]+"\\";
                if(!mapped.ToString().StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
                string actual=path.Substring(0,2)+mapped.ToString().Substring(prefix.Length-1);
                if(actual.Length>=259 || actual.IndexOf('?')>=0)return null;
                return actual;
            }
        }
        internal static LoadView Capture(Snapshot scan,RunningTarget target,string stage,CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            if(scan.Outline||target==null||target.Id==0||String.IsNullOrEmpty(target.Image))throw new InvalidOperationException(Gone);
            if(!Environment.Is64BitProcess)throw new InvalidOperationException(Unsupported);
            using(var p=OpenProcess(0x1000,false,target.Id)) {
                if(p.IsInvalid)throw Failure(Marshal.GetLastWin32Error());
                Verify(p,target,scan);
                using(var caller=WindowsIdentity.GetCurrent())
                    if(!SameOwner(p,caller.User))throw new InvalidOperationException(Denied);
                ushort machine,native;
                try {
                    if(!IsWow64Process2(p,out machine,out native))throw Failure(Marshal.GetLastWin32Error());
                    if(machine!=0 || native!=0x8664)throw new InvalidOperationException(Unsupported);
                } catch(EntryPointNotFoundException) {throw new InvalidOperationException(Unsupported);}
                var view=new LoadView{Image=target.Image,Stage=stage.Trim(),Root=scan.Info.Root,Start=scan.Info.Start,CapturedAgainst=scan.Info};
                string expectedImage=Safe.Under(scan.Info.Root,target.Image);
                for(int attempt=0;attempt<3;attempt++) {
                    cancel.ThrowIfCancellationRequested();
                    using(var modules=CreateToolhelp32Snapshot(8,target.Id)) {
                        if(modules.IsInvalid) {
                            int code=Marshal.GetLastWin32Error();
                            Verify(p,target,scan);
                            if(code==24 && attempt<2)continue;
                            throw Failure(code);
                        }
                        var item=new ModuleRow{Size=(uint)Marshal.SizeOf(typeof(ModuleRow))};
                        if(!Module32First(modules,ref item))throw Failure(Marshal.GetLastWin32Error());
                        FirstModuleRead();
                        bool sawImage=false;
                        do {
                            cancel.ThrowIfCancellationRequested();
                            if(item.Process!=target.Id || String.IsNullOrEmpty(item.Path)||item.Path.Length>=259) {CaptureDiagnostic("invalid row: pid="+(item.Process==target.Id)+", len="+(item.Path==null?-1:item.Path.Length));view.Warning=Partial;continue;}
                            string path=item.Path;
                            if(Util.Begins(path,@"\\?\"))path=path.Substring(4);
                            if(path.IndexOf('?')>=0) {
                                path=RecoverModulePath(target,scan,item,path);
                                if(path==null) {CaptureDiagnostic("unicode recovery unavailable");view.Warning=Partial;continue;}
                            }
                            if(Util.Equal.Equals(path,expectedImage))sawImage=true;
                            else if(Util.Equal.Equals(Path.GetFileName(path),Path.GetFileName(expectedImage)))CaptureDiagnostic("image spelling mismatch: "+String.Join(",",Enumerable.Range(0,Math.Min(path.Length,expectedImage.Length)).Where(i=>Char.ToUpperInvariant(path[i])!=Char.ToUpperInvariant(expectedImage[i])).Select(i=>i+":"+((int)path[i]).ToString("X4")+"/"+((int)expectedImage[i]).ToString("X4"))));
                            if(!Util.Ends(path,".dll")&&!Util.Ends(path,".pyd"))continue;
                            if(view.Files.Count>=4096) {view.Warning=Partial;break;}
                            try {view.Files.Add(LoadedFile.From(scan,path));}
                            catch(InvalidDataException) {CaptureDiagnostic("invalid data");view.Warning=Partial;}
                            catch(ArgumentException) {CaptureDiagnostic("invalid argument");view.Warning=Partial;}
                        } while(Module32Next(modules,ref item));
                        int endError=Marshal.GetLastWin32Error();
                        if(endError!=18||!sawImage) {CaptureDiagnostic("end="+endError+", sawImage="+sawImage);view.Warning=Partial;}
                        break;
                    }
                }
                Verify(p,target,scan);
                cancel.ThrowIfCancellationRequested();
                if(view.Files.Count==0)throw new InvalidOperationException(Unavailable);
                return view;
            }
        }
    }
}
