using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        internal readonly Grid Root;
        readonly Vault vault;
        List<Card> catalog=new List<Card>();
        Snapshot current,baseline;
        Result result;
        string error="";
        string inputFile;
        readonly Dictionary<string,byte[]> supplied=new Dictionary<string,byte[]>(Util.Equal);
        bool demo,changing;
        int exampleKind;
        CancellationTokenSource operation;
        Action confirm,alternative;
        IInputElement previousFocus;
        readonly DispatcherTimer filterTimer;
        internal event Action OperationEnded;
        internal bool Busy {get{return operation!=null;}}
        internal void Fit(Size size) {
            if(size.Width<=0||size.Height<=0)return;
            double ratio=Math.Min(1,Math.Min(size.Width/950.0,size.Height/570.0));
            Root.LayoutTransform=ratio>=1?Transform.Identity:new ScaleTransform(ratio,ratio);
        }
        internal bool Modal {get{return N<Grid>("Overlay").Visibility==Visibility.Visible;}}
        internal T N<T>(string name) where T:FrameworkElement {
            var obj=Root.FindName(name) as T;
            if(obj==null) throw new InvalidOperationException("无法找到界面元素 "+name);
            return obj;
        }
        void Text(string name,string value) {
            var el=N<TextBlock>(name);
            el.Text=value??"";
            if(el.TextTrimming!=TextTrimming.None) el.ToolTip=el.Text;
        }
        void Show(string name,bool enabled) {
            N<FrameworkElement>(name).Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
        }
        void On(string name,Action action) {
            N<Button>(name).Click+=delegate { Guard(action); };
        }
        void Guard(Action action) {
            if(action==null) return;
            try { action(); }
            catch(Exception e) { Failure(e); }
        }
        internal Shell(Vault storage) {
            vault=storage;
            using(Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Shell.xaml")) {
                if(stream==null)throw new InvalidDataException("窗口资源缺失。");
                Root=(Grid)XamlReader.Load(stream);
            }
            filterTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(160)};
            filterTimer.Tick+=delegate { filterTimer.Stop(); Guard(Filter); };
            On("HomeButton",Home);
            On("StartButton",()=>Browse(true));
            On("Choose",Choose);
            On("Try",Example);
            On("TryLibrary",()=>ShowSample(1));
            On("TryVersion",()=>ShowSample(2));
            On("TryPair",PracticePair);
            On("PracticePair",PracticePair);
            On("Swap",()=>{if(demo&&exampleKind==0)Display(current,Sample.Build(true,baseline.Info.Id=="demo-a"),error,true);});
            On("SeeChain",ShowChain);
            On("VersionScope",ShowCoverage);
            On("SampleButton",Example);
            On("HelpButton",Help);
            On("Manage",Manage);
            On("Refresh",Refresh);
            On("Save",AskSave);
            On("Log",AskLog);
            On("Preview",Preview);
            On("Original",()=>Offer(result.Changes));
            On("SelectInput",SelectInput);
            On("CompareInput",CompareInput);
            foreach(string side in new[]{"AResult","BResult"})
                N<ComboBox>(side).SelectionChanged+=delegate {N<CheckBox>("SameConditions").IsChecked=false;};
            On("Share",Summary);
            WireRuntime();
            On("Accept",()=>{var action=confirm; if(!Busy) {Close(); if(action!=null) action();}});
            On("Other",()=>{var action=alternative; if(!Busy) {Close(); if(action!=null) action();}});
            On("Back",()=>{if(Busy)Cancel(); else Dismiss();});
            N<ListBox>("Saved").SelectionChanged+=delegate {
                if(changing||Modal) return;
                var chosen=N<ListBox>("Saved").SelectedItem as Card;
                if(chosen!=null) { ReflectSaved(); Load(chosen.Root,chosen.Start,chosen.Id,""); }
            };
            N<ComboBox>("Basis").SelectionChanged+=delegate {
                if(changing||Modal) return;
                var chosen=N<ComboBox>("Basis").SelectedItem as Card;
                if(chosen!=null) { ReflectBasis(); UseRecord(chosen); }
            };
            N<ComboBox>("EntryPoint").SelectionChanged+=delegate {
                if(changing||Modal||current==null) return;
                var dropdown=N<ComboBox>("EntryPoint");
                if(dropdown.SelectedIndex<0)return;
                current.Info.Start=dropdown.SelectedIndex==0?"":(string)dropdown.SelectedItem;
                ResetRuntime(false);
                dropdown.ToolTip=dropdown.SelectedItem;
                Guard(()=>Render(false));
            };
            N<RadioButton>("ChangesTab").Checked+=delegate { Tab(0); };
            N<RadioButton>("DetailsTab").Checked+=delegate { Tab(1); };
            N<RadioButton>("VersionsTab").Checked+=delegate { Tab(4); };
            var versions=N<ListBox>("VersionList");
            versions.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(VersionClick));
            versions.KeyDown+=delegate(object sender,KeyEventArgs e) {
                var row=versions.SelectedItem as VersionLine;
                if(e.Key==Key.Enter&&row!=null&&!Modal){e.Handled=true;Guard(()=>VersionInfo(row));}
            };
            N<TextBox>("VersionSearch").TextChanged+=delegate {
                Show("VersionHint",N<TextBox>("VersionSearch").Text=="");
                if(!changing)Guard(FilterVersions);
            };
            N<RadioButton>("HistoryTab").Checked+=delegate { Tab(2); };
            N<RadioButton>("AttemptsTab").Checked+=delegate { Tab(3); };
            var changes=N<ListBox>("Changes");
            // UI Automation can toggle CheckBox without raising ButtonBase.Click.
            System.Windows.Data.Binding.AddSourceUpdatedHandler(changes,delegate {UpdatePreview();});
            changes.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(RowClick));
            changes.KeyDown+=delegate(object sender,KeyEventArgs e) {
                var row=changes.SelectedItem as Change;
                if(e.Key==Key.Enter && row!=null && !Modal) {e.Handled=true; Details(row);}
            };
            N<ListBox>("History").AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(HistoryClick));
            N<ListBox>("AttemptList").AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(AttemptClick));
            N<TextBox>("Query").TextChanged+=delegate {
                Show("QueryHint",String.IsNullOrEmpty(N<TextBox>("Query").Text));
                filterTimer.Stop();
                if(!changing) filterTimer.Start();
            };
            Root.PreviewDragOver+=delegate(object sender,DragEventArgs args){
                if(!Modal && args.Data.GetDataPresent(DataFormats.FileDrop)) {
                    args.Effects=DragDropEffects.Copy; args.Handled=true;
                }
            };
            Root.PreviewDrop+=delegate(object sender,DragEventArgs args) {
                if(!args.Data.GetDataPresent(DataFormats.FileDrop))return;
                args.Handled=true;
                if(Modal)return;
                Guard(delegate {
                    var paths=args.Data.GetData(DataFormats.FileDrop) as string[];
                    if(paths==null||paths.Length!=1)throw new InvalidOperationException("请一次拖入一个软件目录或启动文件。");
                    Load(paths[0],null,null,"");
                });
            };
            Text("VersionLabel","v"+Util.AppVersion+" P3.2");
            LoadCatalog();
            Home();
        }
        internal void KeyDown(object sender,KeyEventArgs e) {
            if(e.Handled)return;
            bool ctrl=Keyboard.Modifiers==ModifierKeys.Control;
            if(Modal) {
                if(e.Key==Key.Escape) {
                    if(Busy)Cancel(); else Dismiss();
                    e.Handled=true;
                } else if(ctrl && e.Key==Key.Enter && !Busy && N<TextBox>("ErrorInput").Visibility==Visibility.Visible) {
                    e.Handled=true;
                    N<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                return;
            }
            if(N<Grid>("RuntimePage").Visibility==Visibility.Visible) {
                if(e.Key==Key.Escape) {e.Handled=true;LeaveRuntime();return;}
                if(ctrl && e.Key==Key.F) {e.Handled=true;N<TextBox>("LoadQuery").Focus();N<TextBox>("LoadQuery").SelectAll();return;}
            }
            if(ctrl && e.Key==Key.O) {e.Handled=true;Guard(Choose);}
            if(e.Key==Key.F5 && current!=null) {e.Handled=true;Guard(Refresh);}
            if(ctrl && e.Key==Key.F && current!=null && !current.Outline) {
                e.Handled=true;
                if(N<RadioButton>("VersionsTab").IsChecked==true) {
                    N<TextBox>("VersionSearch").Focus();N<TextBox>("VersionSearch").SelectAll();return;
                }
                N<RadioButton>("ChangesTab").IsChecked=true;
                N<TextBox>("Query").Focus(); N<TextBox>("Query").SelectAll();
            }
        }
        void Dialog(string title,string body,string label,Action yes=null,string other=null,Action more=null) {
            if(!Modal) previousFocus=Keyboard.FocusedElement;
            confirm=yes; alternative=more;
            Text("DialogTitle",title); Text("DialogBody",body);
            Show("DialogBody",!String.IsNullOrEmpty(body));
            N<ItemsControl>("DialogFacts").ItemsSource=null;
            foreach(string name in new[]{"SaveOptions","ErrorInput","DialogPath","Bar","DialogNote","OutcomeBox","PairOptions","RecordChoice"}) Show(name,false);
            Show("Accept",label!=null); Show("Back",yes!=null||Busy);
            Show("Other",other!=null);
            N<Button>("Accept").Content=label;
            N<Button>("Back").Content="取消";
            N<Button>("Back").IsEnabled=true;
            N<Button>("Other").Content=other;
            Show("Overlay",true);
            N<Grid>("Frame").IsEnabled=false;
            N<ScrollViewer>("DialogScroll").ScrollToTop();
            N<Button>(yes!=null||Busy?"Back":"Accept").Focus();
        }
        static Fact Row(string name,string text) {return new Fact{Label=name,Value=text};}
        void Note(string message) {
            Show("DialogNote",true);
            Text("DialogNote",message);
        }
        void Rows(params Fact[] rows) { N<ItemsControl>("DialogFacts").ItemsSource=rows; }
        void Plain(string value) {
            Show("DialogPath",true);
            var preview=N<TextBox>("DialogPath");
            preview.Text=value;
            preview.ScrollToHome();
        }
        void Dismiss() {
            inputFile=null;
            N<TextBox>("ErrorInput").Clear();
            N<TextBox>("DialogPath").Clear();
            N<TextBox>("NameInput").Clear();
            Close();
        }
        void Close() {
            confirm=alternative=null;
            Text("IncludeLoadInfo","");
            N<ItemsControl>("DialogFacts").ItemsSource=null;
            Show("Overlay",false);
            N<Grid>("Frame").IsEnabled=true;
            N<ProgressBar>("Bar").IsIndeterminate=false;
            if(previousFocus!=null) Keyboard.Focus(previousFocus);
            previousFocus=null;
        }
        void Failure(Exception e) {
            Dialog("这次检查未完成",Util.Friendly(e),"知道了");
        }
        internal void Cancel() {
            if(operation==null) return;
            operation.Cancel();
            N<Button>("Back").IsEnabled=false;
            Text("DialogBody","正在安全停止，请稍候。");
        }
        async void Run<T>(string caption,Func<CancellationToken,IProgress<Tick>,T> action,Action<T> done) {
            if(Busy)return;
            var cts=new CancellationTokenSource();
            operation=cts;
            Dialog(caption,"正在准备…",null);
            Show("Bar",true);
            N<ProgressBar>("Bar").IsIndeterminate=true;
            var progress=new Progress<Tick>(tick=>{
                if(operation==cts && !cts.IsCancellationRequested)
                    Text("DialogBody",tick.Step+"    "+tick.Number.ToString("N0")+" 个文件  ·  "+Util.DataSize(tick.Bytes));
            });
            try {
                T value=await Task.Run(()=>action(cts.Token,progress));
                operation=null;
                Close();
                done(value);
            } catch(OperationCanceledException) {
                operation=null; Close();
            } catch(Exception e) {
                operation=null; Close(); Failure(e);
            } finally {
                cts.Dispose();
                if(!Busy) {
                    var ended=OperationEnded;
                    if(ended!=null) ended();
                }
            }
        }
    }
}
