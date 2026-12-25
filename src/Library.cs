using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        void LoadCatalog() {
            string warning="";
            try {
                catalog=vault.List();
                if(vault.Unreadable>0) warning=vault.Unreadable+" 条记录无法读取";
            } catch(Exception) {
                catalog=new List<Card>();
                warning="无法读取记录目录";
            }
            Text("CatalogWarning",warning);
            Show("CatalogWarning",warning!="");
            var roots=catalog.GroupBy(c=>c.Root,Util.Equal).Select(g=>g.First()).ToList();
            changing=true;
            N<ListBox>("Saved").ItemsSource=roots;
            Text("SavedCount",roots.Count.ToString());
            Show("SavedEmpty",roots.Count==0);
            Show("Manage",roots.Count>0);
            changing=false;
            ReflectSaved();
        }
        void ReflectSaved() {
            changing=true;
            N<ListBox>("Saved").SelectedItem=current==null||demo?null:
                catalog.FirstOrDefault(c=>Util.Equal.Equals(c.Root,current.Info.Root));
            changing=false;
        }
        void ReflectBasis() {
            var box=N<ComboBox>("Basis");
            changing=true;
            box.SelectedItem=baseline==null?box.Items.Cast<object>().FirstOrDefault(x=>x is string):
                box.Items.OfType<Card>().FirstOrDefault(c=>c.Id==baseline.Info.Id);
            box.ToolTip=box.SelectedItem;
            changing=false;
        }
        void Home() {
            ResetRuntime(false);
            Show("RuntimePage",false);
            Text("RuntimeRoot","");
            StopReading();
            filterTimer.Stop();
            changing=true;
            result=null;
            current=null;
            baseline=null;
            demo=false;
            error="";
            inputFile=null;
            supplied.Clear();
            foreach(string s in new[]{"Changes","History","EntryPoint","Basis","Facts","GapList","DialogFacts","AttemptList","VersionList"})
                N<ItemsControl>(s).ItemsSource=null;
            foreach(string s in new[]{"Query","ErrorInput","DialogPath","NameInput","VersionSearch"}) N<TextBox>(s).Clear();
            changing=false;
            Show("Workspace",false);
            Show("Welcome",true);
            N<Button>("Manage").IsEnabled=true;
            ReflectSaved();
        }
        void Example() { ShowSample(0); }
        void ShowSample(int kind) {
            exampleKind=kind;
            if(kind==1)Display(Sample.Native(false),Sample.Native(true),Sample.NativeLog,true);
            else if(kind==2)Display(Sample.Versions(false),Sample.Versions(true),Sample.VersionLog,true);
            else Display(Sample.Build(false),Sample.Build(true),Sample.Log,true);
        }
        void Choose() {
            Dialog("选择要检查的软件",
                "选择一个具体的软件目录，里面可以有启动脚本、程序和依赖。也可以选择启动文件，先查看将要检查的范围。",
                "选择文件夹",()=>Browse(true),"选择启动文件",()=>Browse(false));
            Note("支持本地磁盘。请避开个人资料、下载目录和整个磁盘。也可以直接把文件夹拖进窗口。");
        }
        void Browse(bool folder) {
            string path=FolderPicker.Choose(Window.GetWindow(Root),folder);
            if(path!=null)Load(path,null,null,"");
        }
        internal void Load(string selected,string start,string id,string log) {
            if(Busy || Modal)return;
            Guard(delegate {
                string path=Safe.Local(selected);
                Safe.Check(path);
                if(File.Exists(path)) {
                    string file=Path.GetFileName(path);
                    if(!Launcher.IsScript(file) && !Util.Ends(file,".exe") && !Util.Ends(file,".py"))
                        throw new InvalidOperationException("请选择文件夹，或 BAT、CMD、EXE、PY 类型的启动文件。");
                    string parent=Safe.Folder(Path.GetDirectoryName(path),vault.Home);
                    Dialog("检查这个启动文件所在的目录？","会读取下方目录及其子目录中的程序、脚本和部分配置，跳过不在检查范围内的文件。不会启动它。","确认检查",
                        ()=>Load(parent,file,null,""));
                    Rows(Row("启动文件",file),Row("检查范围",parent));
                    Note("如果这里混放了个人资料或其他软件，请取消，改选单独的软件文件夹。");
                    return;
                }
                var options=catalog.Where(c=>Util.Equal.Equals(c.Root,path)).ToList();
                Card selectedCard=options.FirstOrDefault(c=>c.Id==id)??options.FirstOrDefault();
                string preferred=start??(selectedCard==null?null:selectedCard.Start);
                StopReading();
                Run("只读检查软件目录",(cancel,progress)=>{
                    var scan=new Scanner(vault.Home).FirstLook(path,preferred,cancel,progress);
                    Snapshot prior=null;
                    string warning="";
                    if(selectedCard!=null) {
                        try { prior=vault.Open(selectedCard.Id); }
                        catch(Exception e) {
                            if(e is OutOfMemoryException || e is OperationCanceledException)throw;
                            warning=Util.Friendly(e);
                        }
                    }
                    cancel.ThrowIfCancellationRequested();
                    return new {scan,prior,warning};
                },data=>{
                    Display(data.scan,data.prior,log,false);
                    if(data.scan.Outline) CompleteReading();
                    if(data.warning!="") Dialog("已检查当前目录，未能载入对照记录",
                        data.warning+" 可以在「成功记录」中选择另一条记录。","知道了");
                });
            });
        }
        void Refresh() {
            if(current==null)return;
            if(Reading){ StopReading();return; }
            if(current.Outline){ CompleteReading();return; }
            if(demo)ShowSample(exampleKind);
            else Load(current.Info.Root,current.Info.Start,baseline==null?null:baseline.Info.Id,error);
        }
        void Display(Snapshot scan,Snapshot previous,string log,bool sample) {
            StopReading();
            bool switched=(previous==null?null:previous.Info.Id)!=(baseline==null?null:baseline.Info.Id);
            bool refresh=current!=scan;
            bool keep=!switched&&!sample&&current!=null&&!demo&&Util.Equal.Equals(scan.Info.Root,current.Info.Root)&&
                Util.Equal.Equals(scan.Info.Start,current.Info.Start)&&pinned!=null&&pinned.CapturedAgainst!=null;
            LeaveRuntime();
            current=scan;baseline=previous;demo=sample;error=log;
            if(refresh||switched||sample) {
                ResetRuntime(keep);
                if(!keep&&HasSavedLoad&&!scan.Outline){pinned=baseline.Runtime;DrawRuntime();}
            }
            Show("RuntimeBanner",!sample&&!scan.Outline);
            supplied.Clear();
            inputFile=null;
            Show("Welcome",false);
            Show("Workspace",true);
            Show("Example",demo);
            Show("Swap",demo&&exampleKind==0);Show("Save",!demo);
            if(demo)Text("SwapTitle",previous.Info.Id=="demo-a"?"换成记录 B":"换成记录 A");
            N<Button>("Manage").IsEnabled=!scan.Outline;
            Text("Product",scan.Info.Name);
            Text("Location",scan.Info.Root);
            Text("RefreshTitle",demo?"重新体验":"重新检查");
            N<Button>("Refresh").ToolTip=demo?"重置内置示例":"重新读取文件并对照现有记录   F5";
            var save=N<Button>("Save");
            save.IsEnabled=!demo&&current.Complete&&!scan.Outline;
            save.ToolTip=demo?"示例只在内存中演示，无法保存":scan.Outline?"完整检查结束后可以保存":current.Complete?"确认软件正常使用后，再保存这次状态":"检查不完整，请解决读取问题后再试。";
            foreach(string name in new[]{"ChangesTab","HistoryTab","AttemptsTab","Share","CompareInput"}) N<Control>(name).IsEnabled=!scan.Outline;
            ToolTipService.SetShowOnDisabled(save,true);
            ReflectSaved();
            changing=true;
            var cards=demo?(exampleKind==0?new List<Card>{Sample.Build(true).Info,Sample.Build(true,true).Info}:new List<Card>{previous.Info}):
                catalog.Where(c=>Util.Equal.Equals(c.Root,current.Info.Root)).ToList();
            var basis=N<ComboBox>("Basis");
            var choices=new List<object>();
            if(previous==null)choices.Add(cards.Count==0?"暂无成功记录":"请选择可用的记录");
            choices.AddRange(cards);
            basis.ItemsSource=choices;
            basis.IsEnabled=choices.Count>1&&!scan.Outline;
            N<ListBox>("History").ItemsSource=cards;
            Show("NoHistory",cards.Count==0);
            var points=Launcher.Options(scan);
            string start=scan.Info.Start;
            if(!String.IsNullOrEmpty(start)&&!points.Contains(start,Util.Equal)) points.Insert(0,start);
            points.Insert(0,points.Count>0?"未指定 · 请选择入口":"没有可识别的入口");
            var entry=N<ComboBox>("EntryPoint");
            entry.ItemsSource=points;
            entry.IsEnabled=points.Count>1;
            entry.SelectedIndex=String.IsNullOrEmpty(start)?0:points.FindIndex(x=>Util.Equal.Equals(x,start));
            entry.ToolTip=entry.SelectedItem;
            changing=false;
            ReflectBasis();
            Render(true);
        }
        void UseRecord(Card card) {
            if(demo) {
                if(exampleKind!=0){Render(true);return;}
                Display(current,Sample.Build(true,card.Id=="demo-b"),error,true);
                return;
            }
            if(baseline!=null && baseline.Info.Id==card.Id) {
                N<RadioButton>(result.Changes.Count==0?"DetailsTab":"ChangesTab").IsChecked=true;
                return;
            }
            Run("读取对照记录",(cancel,progress)=>{
                var prior=vault.Open(card.Id);
                if(!Util.Equal.Equals(prior.Info.Root,current.Info.Root)) throw new InvalidDataException("记录属于另一份软件。");
                cancel.ThrowIfCancellationRequested();
                return prior;
            },old=>Display(current,old,error,false));
        }
        void AskSave() {
            if(demo || current==null || !current.Complete || current.Outline)return;
            Dialog("记下这次可用状态","只有在你确认刚才的任务正常完成时才保存。EnvScope 会重新核对文件，不会替你运行软件。","确认可用并保存",Save);
            Show("SaveOptions",true);
            var label=N<TextBox>("NameInput");
            label.Text="运行正常";
            N<CheckBox>("Keep").IsChecked=false;
            var attach=N<CheckBox>("IncludeLoad");
            attach.IsChecked=false;
            var issue=PinIssue();
            attach.IsEnabled=issue=="";
            Text("IncludeLoadInfo",issue!=""?issue:pinned.Caption+"。会记录阶段、时间、包内相对路径及包外组件名。请勿填写个人信息或命令。");
            inputFile=null;
            UpdateInput();
            Note("记录保存在 EnvScope.data，由当前 Windows 账户加密。重装系统或更换账户后可能无法读取。它不能替代完整备份。");
            label.Focus();label.SelectAll();
        }
        void Save() {
            if(demo || current==null)return;
            string title=N<TextBox>("NameInput").Text;
            bool keep=N<CheckBox>("Keep").IsChecked==true;
            bool include=N<CheckBox>("IncludeLoad").IsChecked==true;
            if(include&&PinIssue()!="")throw new InvalidOperationException(PinIssue());
            LoadView attached=include?pinned:null;
            string chosen=inputFile;
            inputFile=null;
            var shown=current;
            Run("核对并保存可用状态",(cancel,progress)=>{
                var fresh=new Scanner(vault.Home).Read(shown.Info.Root,shown.Info.Start,cancel,progress);
                if(!fresh.Complete || fresh.Links!=shown.Links || fresh.Weak!=shown.Weak || !shown.Blocked.SetEquals(fresh.Blocked) ||
                    Compare.Diff(shown,fresh).Count!=0)
                    throw new InvalidOperationException("文件在检查后又有变化，未保存。请重新检查，并确认任务仍能成功。");
                if(chosen!=null)fresh.Input=InputStamp.Read(chosen,cancel);
                if(keep) Scanner.Keep(fresh,cancel,progress,chosen);
                Util.Send(progress,"使用当前账户保护记录",fresh.Info.Count,fresh.Bytes);
                var saved=vault.SaveWithRuntime(fresh,title,attached,cancel);
                return vault.Open(saved.Id);
            },prior=>{
                LoadCatalog();
                shown.Input=prior.Input;
                Display(shown,prior,"",false);
                var c=prior.Info;
                Dialog("已保存「"+c.Label+"」","下次遇到问题，从左侧选择这份软件即可重新检查。","完成");
                Rows(Row("已记录",c.Count.ToString("N0")+" 个文件"),
                     Row("保留的内容",c.Clips==0?"仅保存摘要和路径等信息，无旧文件内容。":c.Clips+" 个小文件，共 "+Util.DataSize(c.ClipSize)),
                     Row("入口",c.Start==""?"未指定":c.Start),
                     Row("任务输入",prior.Input==null?"未关联":Util.DataSize(prior.Input.Bytes)+"  ·  仅保留大小和摘要"),
                     Row("运行观察",prior.Runtime!=null?prior.Runtime.Caption:prior.Info.HasRuntime?prior.RuntimeNotice:"未附加"));
            });
        }
        void HistoryClick(object sender,RoutedEventArgs args) {
            var button=args.OriginalSource as Button;
            if(button==null || Modal)return;
            var card=button.DataContext as Card;
            if(card==null)return;
            if((string)button.Tag=="compare"){UseRecord(card);return;}
            if(demo) {Dialog("这是一条示例记录","示例只存在于内存中，回到首页就会退出。","知道了");return;}
            DeleteCard(card);
        }
        void Manage() {
            LoadCatalog();
            if(catalog.Count==0){Dialog("管理本地记录","当前没有可管理的记录。","关闭");return;}
            var box=N<ComboBox>("RecordChoice");
            var records=catalog.ToList();
            Dialog("管理本地记录","即使原软件已移动或卸载，也能在这里清理历史。先选择记录，下一步会显示完整路径供你核对。","查看删除详情",()=>{
                int index=box.SelectedIndex;
                if(index>=0 && index<records.Count)DeleteCard(records[index]);
            });
            box.ItemsSource=records.Select(c=>c.Name+"    "+c.LocalDate+"    "+c.Label).ToList();
            box.SelectedIndex=0;
            Show("RecordChoice",true);
            Note("数据保存在 "+vault.Home+"。删除历史不会删除软件和副本。");
        }
        void DeleteCard(Card card) {
            Dialog("删除这条成功记录？","将永久删除该记录、保留的旧内容、运行附件和关联的验证记录。软件、其他成功记录和已生成的明文副本都会保留。","删除记录",()=>{
                vault.Forget(card);
                N<ComboBox>("RecordChoice").ItemsSource=null;
                LoadCatalog();
                if(current==null||demo||!Util.Equal.Equals(current.Info.Root,card.Root))return;
                bool active=baseline!=null&&baseline.Info.Id==card.Id;
                Display(current,active?null:baseline,error,false);
                N<RadioButton>("HistoryTab").IsChecked=true;
            });
            Rows(Row("名称",card.Label),Row("保存时间",card.LocalDate),Row("软件目录",card.Root));
        }
    }
}
