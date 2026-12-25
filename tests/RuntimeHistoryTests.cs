using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Threading;
using System.Security.Cryptography;

namespace EnvScope
{
    internal sealed partial class Vault {
        internal Action AfterFlush;
        partial void RuntimeFlushed() { if(AfterFlush!=null)AfterFlush(); }
    }
    internal static partial class Tests
    {
        static void RuntimeHistory() {
            var v=new Vault(New("附件测试库"));
            string root=New("历史测试软件");
            Put(root,"run.exe","runner");
            Put(root,"lib/tool.dll","one");
            var scanner=new Scanner(v.Home);
            Func<Snapshot> fresh=()=>scanner.Read(root,"run.exe",off,null);
            var snap=fresh();
            var file=LoadedFile.From(snap,Safe.Under(root,"lib/tool.dll"));
            var external=LoadedFile.From(snap,Path.Combine(top,"private","offsite.pyd"));
            var view=TrialView(file,external);
            view.Start=view.Image="run.exe";view.Root=snap.Info.Root;
            view.Stage="OUTPUT_SUCCESS";
            var a=v.SaveWithRuntime(snap,"附加",view,off);
            var b=v.Save(fresh(),"普通",off);
            var c=v.SaveWithRuntime(fresh(),"附加2",view,off);
            var fileA=v.RuntimePath(a.Id);var fileC=v.RuntimePath(c.Id);
            var loaded=v.Open(a.Id);
            Is(v.List().Count==3&&a.HasRuntime&&!b.HasRuntime&&v.Open(b.Id).Runtime==null&&!File.Exists(v.RuntimePath(b.Id)),"ordinary record stays plain static");
            Is(loaded.Runtime.Stage==view.Stage && loaded.Runtime.Files.Count==2&&loaded.Runtime.At==view.At,"runtime roundtrip");
            Is(loaded.Runtime.Files[1].External&&loaded.Runtime.Files[1].Name=="offsite.pyd"&&loaded.Runtime.Files[1].Relative==null,"external redaction");
            Is(loaded.Runtime.Files[0].Digest.SequenceEqual(file.Digest)&&loaded.Runtime.CapturedAgainst==null,"rebind static digest only");
            var cipher=File.ReadAllBytes(fileA);
            foreach(string phrase in new[]{"OUTPUT_SUCCESS","offsite.pyd","tool.dll","private"}) {
                Is(!Encoding.ASCII.GetString(cipher).Contains(phrase)&&!Encoding.Unicode.GetString(cipher).Contains(phrase),"no plaintext attachment");
            }
            string main=v.RecordPath(a.Id);
            string journal=Path.ChangeExtension(main,".esv");
            File.WriteAllText(journal,"placeholder");
            foreach(var part in new[]{main,journal,fileA}) {
                using(File.Open(part,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                    Reject(()=>v.Forget(a),"busy member blocks removal");
                    Is(File.Exists(main)&&File.Exists(journal)&&File.Exists(fileA),"no partial deletion while busy "+Path.GetExtension(part));
                }
                var attr=File.GetAttributes(part);
                try {
                    File.SetAttributes(part,attr|FileAttributes.ReadOnly);
                    Reject(()=>v.Forget(a),"readonly member blocks removal");
                    Is(File.Exists(main)&&File.Exists(journal)&&File.Exists(fileA),"no partial readonly deletion");
                } finally {File.SetAttributes(part,attr);}
            }
            Is(v.Open(a.Id).Runtime.Stage==view.Stage,"busy deletion leaves readable baseline");
            var old=File.ReadAllBytes(v.RecordPath(a.Id));
            using(var locked=File.Open(fileA,FileMode.Open,FileAccess.Read,FileShare.None)) {
                Reject(()=>v.Forget(a),"locked attachment prevents deletion");
                Is(File.Exists(v.RecordPath(a.Id))&&File.Exists(fileA),"locked record pair retained");
                Is(v.Open(a.Id).Runtime==null,"busy runtime does not block static inspection");
            }
            Action checkFallback=()=>{
                var value=v.Open(a.Id);
                Is(value.Runtime==null&&value.RuntimeNotice!=""&&value.HasFile("lib/tool.dll")&&value.Complete,"bad extension keeps static");
                Is(v.List().Count==3&&v.Unreadable==0,"bad extension keeps catalog");
            };
            File.WriteAllBytes(fileA,File.ReadAllBytes(fileC));checkFallback();
            File.WriteAllBytes(fileA,cipher.Take(cipher.Length/2).ToArray());checkFallback();
            File.WriteAllBytes(fileA,new byte[Vault.RuntimeLimit+1]);checkFallback();
            byte[] entropy=Encoding.UTF8.GetBytes("EnvScope/v1/"+a.Id+"/LoadView");
            byte[] raw=ProtectedData.Unprotect(cipher,entropy,DataProtectionScope.CurrentUser);
            Is(!Encoding.UTF8.GetString(raw).Contains(root)&&!Encoding.UTF8.GetString(raw).Contains("private"),"body excludes roots");
            foreach(byte[] malformed in new[]{raw.Concat(new byte[]{42}).ToArray(),raw.Take(raw.Length-1).ToArray()}) {
                File.WriteAllBytes(fileA,ProtectedData.Protect(malformed,entropy,DataProtectionScope.CurrentUser));checkFallback();
            }
            raw[0]=99;
            File.WriteAllBytes(fileA,ProtectedData.Protect(raw,entropy,DataProtectionScope.CurrentUser));checkFallback();
            File.Delete(fileA);checkFallback();
            Is(old.SequenceEqual(File.ReadAllBytes(v.RecordPath(a.Id))),"static never rewritten");
            foreach(string stage in new[]{"", @"D:\user\test","a@b","a\nb",new string('x',45)}) {
                view.Stage=stage;
                Reject(()=>v.SaveWithRuntime(fresh(),"bad",view,off),"bad stage");
            }
            view.Stage="导出";
            var huge=TrialView(Enumerable.Repeat(new LoadedFile{Name=new string('汉',245)+".dll"},4096).ToArray());
            huge.Root=view.Root;huge.Start=view.Start;huge.Image=view.Image;
            Reject(()=>v.SaveWithRuntime(fresh(),"oversize",huge,off),"bounded writer");
            view.Warning="incomplete";Reject(()=>v.SaveWithRuntime(fresh(),"bad",view,off),"partial record");
            view.Warning="";
            external.Name=@"C:\private\a.dll";Reject(()=>v.SaveWithRuntime(fresh(),"bad",view,off),"full external path");
            external.Name="offsite.pyd";
            var before=Directory.GetFiles(v.Home).OrderBy(x=>x).ToArray();
            using(var cancel=new CancellationTokenSource()) {
                v.AfterFlush=cancel.Cancel;
                try {Reject(()=>v.SaveWithRuntime(fresh(),"late cancel",view,cancel.Token),"cancel after attachment");}
                finally {v.AfterFlush=null;}
                Is(cancel.IsCancellationRequested&&Directory.GetFiles(v.Home).OrderBy(x=>x).SequenceEqual(before),"late cancel leaves no temporary file or orphan");
            }
            var snapshot=fresh();
            Reject(()=>v.SaveWithRuntime(snapshot,"cancel",view,new CancellationToken(true)),"cancel before commit");
            Put(root,"lib/tool.dll","changed");Reject(()=>v.SaveWithRuntime(fresh(),"stale",view,off),"rescan mismatch");
            Is(v.List().Count==3&&Directory.GetFiles(v.Home,"*.esr").Length==1,"failed saves leave no additions");
            v.Forget(a);v.Forget(b);
            File.WriteAllBytes(fileC,new byte[]{1,2,3});v.Forget(c);
            Is(Directory.GetFiles(v.Home).Length==0,"remove bad and absent attachments");
            Console.WriteLine("Runtime history checks OK: "+passed);
        }
        static void HistoryWindow() {
            var previous=ui;
            var v=new Vault(New("运行界面历史"));
            string root=New("独立历史窗口");
            var exe=Path.Combine(root,"LabHistory.exe");
            File.Copy(typeof(Tests).Assembly.Location,exe);
            using(var child=Fixture(exe))try {
                ui=new Shell(v);
                ui.Load(root,null,null,"");Wait();
                Click("OpenRuntime");Click("RefreshTargets");
                ui.N<ComboBox>("RuntimeTargets").SelectedIndex=0;
                ui.N<TextBox>("LoadStage").Text="导出完成";
                Click("CaptureLoad");Click("PinLoad");Click("Accept");
                Click("SaveWithLoad");
                var box=ui.N<CheckBox>("IncludeLoad");
                Is(box.IsEnabled&&box.IsChecked==false,"default off");
                box.IsChecked=true;Click("Back");
                Is(v.List().Count==0,"cancel no record");
                Click("SaveWithLoad");Is(box.IsChecked==false,"new save defaults off");
                box.IsChecked=true;Render("runtime-save");
                Click("Accept");Click("Accept");
                var first=v.List().Single();
                Is(first.HasRuntime&&v.Open(first.Id).Runtime.Stage=="导出完成","attached via UI");
                Click("HomeButton");
                ui=new Shell(v);
                ui.Load(root,null,first.Id,"");Wait();
                Click("OpenRuntime");
                Is(ui.N<TextBlock>("PinnedLoad").Text.Contains("导出完成"),"saved baseline restored");
                Click("CloseRuntime");
                var entry=ui.N<ComboBox>("EntryPoint");
                var priorEntry=entry.SelectedIndex;
                entry.SelectedIndex=0;
                Click("OpenRuntime");
                Is(ui.N<ListBox>("LoadRows").Items.Count==0&&ui.N<TextBlock>("LoadMessage").Text.Contains("入口不同"),"history isolated on entry change");
                Click("CloseRuntime");entry.SelectedIndex=priorEntry;Click("OpenRuntime");
                Click("UseHistoryLoad");
                Is(ui.N<TextBlock>("PinnedLoad").Text.Contains("导出完成"),"explicit history restore after entry switch");
                Click("ClearRuntime");Click("Accept");
                Is(ui.N<ListBox>("LoadRows").Items.Count==0&&File.Exists(v.RuntimePath(first.Id)),"clear memory only");
                Click("UseHistoryLoad");Click("CloseRuntime");
                Click("Save");
                Is(!ui.N<CheckBox>("IncludeLoad").IsEnabled,"cannot carry saved load into new history");
                Click("Accept");Click("Accept");
                var second=v.List().Single(x=>x.Id!=first.Id);
                Is(!second.HasRuntime&&ui.N<ListBox>("LoadRows").Items.Count==0,"switched to static");
                var basis=ui.N<ComboBox>("Basis");
                basis.SelectedItem=basis.Items.Cast<Card>().Single(x=>x.Id==first.Id);Wait();
                Is(ui.N<TextBlock>("PinnedLoad").Text.Contains("导出完成"),"select attached record");
                Click("OpenRuntime");Click("RefreshTargets");
                ui.N<ComboBox>("RuntimeTargets").SelectedIndex=0;
                ui.N<TextBox>("LoadStage").Text="导出完成";Click("CaptureLoad");
                Is(ui.N<CheckBox>("ConfirmTask").Visibility==Visibility.Visible&&ui.N<CheckBox>("ConfirmTask").IsChecked==false,"reload still requires confirmation");
                ui.N<CheckBox>("ConfirmTask").IsChecked=true;Render("runtime-reopen");
                Click("PreviewBrief");
                Is(!ui.N<TextBox>("DialogPath").Text.Contains("导出完成"),"history brief stage omitted");
                Click("Back");Click("CloseRuntime");Click("Share");
                Is(!ui.N<TextBox>("DialogPath").Text.Contains("导出完成"),"saved stage never shared");
                Click("Back");Click("Manage");
                ui.N<ComboBox>("RecordChoice").SelectedIndex=v.List().FindIndex(x=>x.Id==first.Id);
                Click("Accept");Click("Accept");
                Is(!File.Exists(v.RuntimePath(first.Id))&&ui.N<ListBox>("LoadRows").Items.Count==0&&v.List().Count==1,"UI delete drops active comparison");
                Is(ui.N<Button>("PreviewBrief").Visibility==Visibility.Collapsed,"deletion clears report availability");
                Click("HomeButton");
            } finally {
                ui=previous;
                child.StandardInput.Close();child.WaitForExit(5000);
            }
        }
    }
}
