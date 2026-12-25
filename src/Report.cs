using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        static Brush Paint(string value) {
            var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+value));
            brush.Freeze();
            return brush;
        }
        void Tab(int tab) {
            Show("ChangesPanel",tab==0);
            Show("SearchBox",tab==0);
            Show("DetailsPanel",tab==1);
            Show("VersionsPanel",tab==4);
            Show("HistoryPanel",tab==2);
            Show("AttemptsPanel",tab==3);
            if(tab==3)ListAttempts();
            if(result!=null)Show("Original",tab==0&&!demo&&result.Changes.Any(d=>d.CanSupply && d.Supplied==null));
        }
        internal void TabCounts(int changes,int gaps,int conflicts) {
            foreach(string key in new[]{"ChangesTab","DetailsTab","VersionsTab"}) {
                var button=N<RadioButton>(key);
                int count=key=="ChangesTab"?changes:key=="DetailsTab"?gaps:conflicts;
                string title=key=="ChangesTab"?"文件变化":key=="DetailsTab"?"启动与依赖":"版本核对";
                string full=count<0?title:title+"  "+count.ToString("N0");
                button.Content=count>999?title+"  999+":full;
                button.ToolTip=count>999?full:null;
                System.Windows.Automation.AutomationProperties.SetName(button,full);
            }
        }
        void Render(bool resetTab) {
            if(current==null)return;
            result=Diagnose.Review(current,baseline,error);
            ApplyMaterials();
            UpdateInputRow();
            var r=result;
            Text("Badge",r.Badge);
            Text("Headline",r.Headline);
            Text("Advice",r.Text);
            Text("NextStep",r.Step);
            N<TextBlock>("Headline").ToolTip=r.Headline;
            N<TextBlock>("Advice").ToolTip=r.Text;
            N<TextBlock>("NextStep").ToolTip=r.Step;
            Text("LogTitle",r.Signal.HasText?"查看报错":"粘贴报错");
            Show("SeeChain",Trail()!=null);
            var tone=Paint(r.Attention?"8B4C12":"096459");
            N<Border>("StatusWell").Background=Paint(r.Attention?"FFF8E9":"EEF8F4");
            N<Border>("BadgeBox").Background=Paint(r.Attention?"F9E5BB":"D4EDE6");
            foreach(string key in new[]{"Badge","Arrow","NextStep"}) N<TextBlock>(key).Foreground=tone;
            changing=true;
            N<TextBox>("Query").Clear();
            N<TextBox>("VersionSearch").Clear();
            changing=false;
            filterTimer.Stop();
            TabCounts(baseline==null||current.Outline?-1:r.Changes.Count,current.Gaps.Count==0?-1:current.Gaps.Count,
                r.Versions.Conflicts==0?-1:r.Versions.Conflicts);
            Show("VersionsTab",r.Versions.Visible);
            Text("VersionSummary",r.Versions.Summary);
            FilterVersions();
            Filter();
            var facts=new List<Fact>(result.Facts);
            facts.Add(Row("检查范围",current.Info.Count.ToString("N0")+" 个文件  ·  "+(current.Outline?"仅查看了入口和路径配置，合计 ":"已核对内容 ")+Util.DataSize(current.Bytes)+
                "  ·  按规则跳过 "+current.Excluded.ToString("N0")+" 个文件或目录。"));
            facts.Add(Row("能判断什么","根据文件、安装清单和可见启动路径推算。没有运行目标程序，也无法核实系统设置、硬件、输入数据或隐藏在 EXE 内的启动过程。"));
            if(current.Gaps.Count>0) facts.Add(Row("清单差异",current.Gaps.Count>100?"以下列出前 100 项。":"下列项目与软件自带的安装清单不同。"));
            N<ItemsControl>("Facts").ItemsSource=facts;
            var earlier=new HashSet<string>(baseline==null?Enumerable.Empty<string>():baseline.Gaps.Select(g=>g.File+"|"+g.Missing),Util.Equal);
            N<ItemsControl>("GapList").ItemsSource=current.Gaps.Take(100)
                .Select(g=>Row(g.Missing?"未找到":"内容不同",g.File+"   ·   "+g.Owner+
                    (earlier.Contains(g.File+"|"+g.Missing)?"   ·   上次已有该差异":""))).ToList();
            N<ScrollViewer>("DetailsPanel").ScrollToTop();
            if(resetTab || N<RadioButton>("HistoryTab").IsChecked==true || N<RadioButton>("AttemptsTab").IsChecked==true ||
               (!r.Versions.Visible&&N<RadioButton>("VersionsTab").IsChecked==true))
                N<RadioButton>(r.Kind==FindingKind.Compatibility?"VersionsTab":r.Changes.Count==0?"DetailsTab":"ChangesTab").IsChecked=true;
            UpdatePreview();
        }
        static bool Matches(string text,string query) {
            return !String.IsNullOrEmpty(text) && text.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        }
        Action<string> writeClipboard=value=>Clipboard.SetDataObject(value,true);
        void CopyText(string text) {
            for(int attempt=0;;attempt++) {
                try {
                    writeClipboard(text);
                    return;
                } catch(System.Runtime.InteropServices.ExternalException) {
                    if(attempt>=4) throw new InvalidOperationException("剪贴板暂时被其他程序占用，请稍后再试。");
                    System.Threading.Thread.Sleep(25);
                }
            }
        }
        void Filter() {
            if(result==null)return;
            string q=N<TextBox>("Query").Text.Trim().Replace('\\','/');
            var matches=q.Length==0?result.Changes:result.Changes.Where(d=>
                Matches(d.Path,q)||Matches(d.Why,q)||
                Matches(d.State,q)||Matches(d.CategoryHint,q)||Matches(d.Action,q)).ToList();
            var list=N<ListBox>("Changes");
            list.ItemsSource=matches;
            if(matches.Count>0)list.ScrollIntoView(matches[0]);
            Show("ChangeHeader",matches.Count>0);
            Show("Nothing",matches.Count==0);
            Text("Nothing",baseline==null?"还没有选择成功记录，暂时无法对照文件变化。\n你仍可在「启动与依赖」查看当前线索。":
                result.Changes.Count==0?"本次检查范围内没有发现文件变化。":"没有符合筛选条件的变化。");
        }
        void UpdatePreview() {
            if(result==null)return;
            int count=result.Changes.Count(x=>x.Picked);
            Show("Original",!demo && N<RadioButton>("ChangesTab").IsChecked==true &&
                result.Changes.Any(d=>d.CanSupply && d.Supplied==null));
            var button=N<Button>("Preview");
            button.IsEnabled=count>0;
            button.ToolTip=count==0?"先在文件变化中勾选至少一项。只有留有旧内容的文件才能换回。":"先查看推算结果和包含范围，不会直接生成。";
            Text("PreviewTitle",count==0?"预览副本":"预览副本  ("+count+")");
            if(current.Outline)return;
            Text("Footnote",count!=0?"已选 "+count+" 项  ·  筛选不会清除选择":demo?
                (exampleKind==0?"报错不变，切换 A / B 看首条线索。勾选可预览。":exampleKind==1?"点「看依赖链」查看缺失文件与报错的关系。":"点「对照」查看成功时的版本。"):
                result.Tied>1?"前 "+result.Tied+" 项线索并列  ·  同分按名称排列":
                result.Lead!=null && result.Signal.HasText?"优先项有对应证据  ·  仍需在副本中验证":
                result.Signal.HasText && result.Changes.Count>0?"没有唯一强线索  ·  请勿仅凭列表顺序换回文件":
                "已检查 "+current.Info.Count.ToString("N0")+" 个文件  ·  "+
                (current.Complete?"未运行目标程序":"有 "+current.Problems+" 项读取问题"));
        }
        void RowClick(object sender,RoutedEventArgs args) {
            if(Modal)return;
            var button=args.OriginalSource as ButtonBase;
            if(button==null)return;
            var change=button.DataContext as Change;
            if(change==null)return;
            if((string)button.Tag=="detail") Details(change);
        }
        void Details(Change c) {
            bool canOffer=!demo&&c.CanSupply && c.Supplied==null;
            bool group=c.Package!=null && c.Package.Related.Count>1;
            Dialog("文件对照  ·  "+c.State,"",canOffer?"提供原件":"关闭",canOffer?(Action)(()=>Offer(new[]{c})):null,
                group?"查看整组变化":null,group?(Action)(()=>Related(c.Package)):null);
            var rows=new List<Fact> {
                Row("相对位置",c.PrintedPath),
                Row("上次可用",c.BeforeText),Row("本次检查",c.NowText),
                Row("关联线索",c.Why),Row("副本操作",c.Action)
            };
            if(!String.IsNullOrEmpty(c.Chain))rows.Add(Row("声明依赖链",c.Chain+"。仅根据包内文件的导入表推算，无法确定 Windows 实际加载了哪一份。"));
            if(c.Package!=null)rows.Add(Row("安装记录",c.Package.Label));
            if(c.Old!=null && c.Old.Launch!=null && !String.IsNullOrEmpty(c.Old.Launch.Python))
                rows.Add(Row("上次指向",c.Old.Launch.Python));
            if(c.Now!=null && c.Now.Launch!=null && !String.IsNullOrEmpty(c.Now.Launch.Python))
                rows.Add(Row("现在指向",c.Now.Launch.Python));
            if(c.Old!=null && c.Old.Search!=null)rows.Add(Row("上次搜索目录",String.Join(" → ",c.Old.Search.Roots)));
            if(c.Now!=null && c.Now.Search!=null)rows.Add(Row("本次搜索目录",String.Join(" → ",c.Now.Search.Roots)));
            Rows(rows.ToArray());
            Note(canOffer?"历史中只有文件摘要。若有本地旧文件或对应的 WHL 安装包，可以先核对，再用于副本。":
                c.CanTry?"摘要只显示前 12 位。文件发生变化不代表它导致了报错。":
                c.Type==Delta.Unsure||c.Type==Delta.Kind?"这项变化暂时不适合用副本验证。":
                c.Old!=null&&c.Old.Size>Originals.PerFile?"旧文件超过 32 MB，当前只能对照文件摘要。":"上次只留下了验证用的文件摘要，无法据此重建旧文件。");
        }
        void AskLog() {
            Dialog("粘贴最近一次报错","请保留第一段报错、调用栈或 Windows 退出码，先去掉密码和密钥。最多 65,536 个字符。不会自动读取剪贴板。","分析报错",()=>{
                var box=N<TextBox>("ErrorInput");
                error=box.Text.Trim();
                box.Clear();
                Render(true);
            },error.Length==0?null:"清除报错",()=>{
                error=""; N<TextBox>("ErrorInput").Clear();Render(true);
            });
            Show("ErrorInput",true);
            Note("仅在本次检查中使用。不会写入成功记录或分享摘要。按 Ctrl+Enter 分析。");
            var input=N<TextBox>("ErrorInput");
            input.IsUndoEnabled=false;
            input.Text=error;input.Focus();input.SelectAll();
        }
        void Summary() {
            string text=EnvScope.Share.Text(current,baseline,result,demo);
            Dialog("脱敏摘要","下面是将要复制的全部内容。已移除目录、文件名、模块名、记录名称和报错原文。","复制摘要",()=>CopyText(text));
            Plain(text);
            Note("复制只写入 Windows 剪贴板。请先确认内容，留意系统的剪贴板历史和同步设置。");
        }
        void Preview() {
            if(result==null)return;
            var plan=Plan.Build(current,result.Changes.Where(c=>c.Picked));
            if(plan.Reason!="") {Dialog("暂时无法制作副本",plan.Reason,"知道了");return;}
            string prediction=Diagnose.Preview(result,plan);
            if(demo) Dialog("示例预览  ·  不写入文件",prediction,"完成",null,"试填 A/B 结果",()=>PracticePlan(plan));
            else Dialog("预览独立副本",prediction,"生成一份副本",()=>Create(plan),"做 A/B 对照",()=>PreviewPair(plan));
            var rows=new List<Fact>();
            rows.Add(Row("副本范围",plan.Count.ToString("N0")+" 个文件，约 "+Util.DataSize(plan.Bytes)+"。"+
                (demo?"":"按规则跳过 "+current.Excluded+" 个文件或目录。")));
            rows.Add(Row("这次试验","从记录换回 "+plan.FromRecord+" 个文件，使用原件 "+plan.FromSource.Count+" 个，排除 "+plan.Skipped+" 个新增项。"));
            string projection=result.Versions.Preview(plan);
            if(projection!="")rows.Add(Row("版本推算",projection));
            var unresolved=current.Gaps.Where(g=>g.Missing && !plan.View.HasFile(g.File)).ToList();
            if(unresolved.Count>0)rows.Add(Row("仍缺文件","按本次安装清单，仍有 "+unresolved.Count+" 项找不到，包括 "+
                unresolved[0].File+"。它们未必影响本次任务。"));
            if(baseline!=null && current.Input!=null && baseline.Input!=null && !current.Input.Matches(baseline.Input))
                rows.Add(Row("输入也变了","正在复验的软件和输入有两种变化。请用相同输入分别比较。"));
            int partial=plan.Chosen.Where(c=>c.Package!=null).Select(c=>c.Package).Distinct()
                .Count(pack=>pack.Related.Any(c=>!c.Picked));
            if(partial>0)rows.Add(Row("版本混用风险","有 "+partial+" 组依赖只选了部分变化。不同版本的文件混用可能引入新的错误。"));
            rows.AddRange(plan.Chosen.Take(10).Select(c=>Row(c.Action,c.PrintedPath)));
            if(plan.Chosen.Count>10) rows.Add(Row("其余项目","共选 "+plan.Chosen.Count+" 项，仅列出前 10 项。"));
            if(!demo)rows.Add(Row("保存位置",Path.Combine(vault.Home,"Copies")));
            Rows(rows.ToArray());
            Note(demo?"示例只展示静态推算。实际生成时也不会启动程序或修改原文件。":
                "副本为明文，可能含敏感配置，也可能缺少模型和资源。只保存加密的变更说明，不会自动运行。手动运行仍可能访问原目录或系统。");
        }
        void Create(Plan plan) {
            if(demo||baseline==null||current.Outline)return;
            Run("重新检查并制作副本",(cancel,progress)=>Replica.Make(vault,current,plan,cancel,progress),path=>{
                string trouble="";
                try {
                    vault.RecordAttempt(baseline.Info,Attempt.FromPlan(plan,path,baseline,current),null);
                    N<RadioButton>("AttemptsTab").IsChecked=true;
                    ListAttempts();
                } catch(Exception e) {trouble="这次的验证记录未能保存。"+Util.Friendly(e);}
                Dialog("副本已生成，文件核对通过","原文件保持不变。尚未运行副本，任务能否恢复仍需验证。","复制目录路径",()=>CopyText(path));
                Plain(path);
                N<Button>("Back").Content="完成";
                Note((trouble==""?"试过以后可以在「副本验证」中标记结果。":trouble)+"副本没有隔离权限。请只运行可信的软件，核对其中的路径。");
            });
        }
        void ListAttempts() {
            var list=N<ListBox>("AttemptList");
            list.ItemsSource=null;
            Show("NoAttempts",true);
            Show("PracticePair",demo);
            Text("TrialAbout","以下结果由你亲自标记。选择不同的对照记录，可查看其他任务的副本。");
            if(demo||baseline==null) {
                Text("NoAttempts",demo?"示例不生成真实副本。":"先选择一条成功记录。核对变化并生成副本后，可以在这里标记验证结果。");
                return;
            }
            try {
                var attempts=vault.Attempts(baseline.Info.Id);
                list.ItemsSource=attempts;
                Show("NoAttempts",attempts.Count==0);
                Text("NoAttempts","这次成功记录还没有生成过副本。\n在「文件变化」中勾选可核对的项目，再预览副本。");
            } catch(Exception e) { Text("NoAttempts",Util.Friendly(e)); }
        }
        void AttemptClick(object sender,RoutedEventArgs args) {
            var button=args.OriginalSource as Button;
            if(button==null||Modal||demo||baseline==null)return;
            var attempt=button.DataContext as Attempt;
            if(attempt==null)return;
            Guard(()=>{
                string path=vault.CopyLocation(attempt);
                if((string)button.Tag=="path") {
                    if(!Directory.Exists(path))throw new InvalidOperationException("这个副本已被移动或删除。验证记录仍然保留。");
                    Safe.Check(path);
                    CopyText(path);
                    Text("TrialAbout","副本目录路径已复制。你可以在资源管理器的地址栏粘贴。");
                    return;
                }
                if(attempt.Pair!=null) {EditPair(attempt,path);return;}
                var outcome=N<ComboBox>("Outcome");
                Dialog("记录副本验证结果","请使用同样的输入和成功标准。若只看见软件能打开，还不能确认任务已恢复。","保存结果",()=>{
                    vault.RecordAttempt(baseline.Info,attempt,outcome.SelectedIndex);
                    ListAttempts();
                });
                outcome.ItemsSource=Attempt.Choices;
                outcome.SelectedIndex=attempt.Outcome;
                Show("OutcomeBox",true);
                var rows=new List<Fact> {
                    Row("原任务",baseline.Info.Label),Row("生成时间",attempt.When),
                    Row("输入比较",attempt.Input==0?"创建副本时未核对输入":attempt.Input==1?"核对过的输入内容相同":"核对过的输入不同"),
                    Row("副本范围",attempt.Count+" 个文件，换回 "+attempt.Replaced+" 个文件，排除 "+attempt.Omitted+" 个新增项"),
                    Row("涉及变化",String.Join("\n",attempt.Paths)+(attempt.Changed>attempt.Paths.Length?"\n仅列前 24 项。":""))
                };
                Rows(rows.ToArray());Plain(path);
                Note("仅保留你对这次尝试的标记。不会将副本记为可用版本，也不会自动修改推荐。");
            });
        }
        void Help() {
            Dialog("怎样用 EnvScope","先用内置示例走一遍检查流程，所有示例内容都只在内存里。","关闭");
            Rows(
                Row("第一次","选具体软件的文件夹，在右侧确认启动入口。亲自确认日常任务能完成后，再点「记为可用」。"),
                Row("下次出错","从左侧选软件，自动对比上次记录。粘贴本次报错后，查看优先排在前面的文件，或在「启动与依赖」核对依据。"),
                Row("实际加载","在「启动与依赖」中刷新并选择工作进程，填写阶段后记录当前加载。设为成功对照后，只有在「记为可用」中勾选附加运行观察才随历史保存。"),
                Row("试试旧状态","勾选变化，先看预览，确认后才生成副本。旧内容来自上次勾选保留的小文件，或由你提供的原件。新增文件可从副本排除。"),
                Row("提供原件","没有旧内容时，可以提供本地原件或 WHL 安装包。只采用与历史摘要一致的文件，不安装依赖。"),
                Row("版本核对","查看同一安装位置里的版本要求。带条件的声明、无法解析的版本和重复安装可能无法比较。"),
                Row("A/B 对照","预览时可另选「做 A/B 对照」。用相同输入运行 A 和 B，在「副本验证」记录结果。请将输出放在两个目录之外。"),
                Row("适用范围","优先支持自带 Python 的便携软件、固定路径的启动脚本和 Python 安装清单。无法追溯首次记录之前的变化。"),
                Row("隐私","不联网，不主动读取剪贴板，不运行目标程序。记录受当前 Windows 账户保护，生成的副本为明文。删除记录不会删除副本。"),
                Row("数据目录",vault.Home),
                Row("快捷键","Ctrl+O 选择软件    F5 重新检查    Ctrl+F 筛选变化    Esc 返回或取消")
            );
            Note("EnvScope  "+Util.AppVersion+"  ·  本地预览版。结果只用于辅助排查。");
        }
    }
}
