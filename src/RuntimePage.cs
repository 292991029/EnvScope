using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        LoadView latest,pinned;
        RunningTarget observedTarget;
        List<LoadLine> runtimeRows=new List<LoadLine>();
        int generation;
        RunningTarget Target {get{return N<ComboBox>("RuntimeTargets").SelectedItem as RunningTarget;}}
        bool SameEntry {get{return current!=null&&baseline!=null&&Util.Equal.Equals(current.Info.Root,baseline.Info.Root)&&
            Util.Equal.Equals(current.Info.Start,baseline.Info.Start);}}
        bool HasSavedLoad {get{return SameEntry && baseline.Runtime!=null&&!demo;}}
        string HistoryHint {
            get {
                if(baseline==null||demo)return "";
                if(!String.IsNullOrEmpty(baseline.RuntimeNotice))return baseline.RuntimeNotice;
                if(baseline.Runtime==null)return "所选历史未采集运行观察。";
                if(!SameEntry)return "所选历史的入口不同，未载入运行对照。";
                return pinned==baseline.Runtime?"已载入所选历史的运行对照。":"所选历史含运行观察，可重新载入。";
            }
        }
        string PinIssue() {
            if(pinned==null)return "只保存文件记录。要附加运行观察，请先将成功的观察设为对照。";
            if(current==null||pinned.CapturedAgainst!=current.Info||latest!=null)
                return "只保存文件记录。请在当前检查下重新观察并设为成功对照，不能沿用旧观察。";
            return Vault.AttachmentIssue(current,pinned);
        }
        bool StageEdited {get{return latest!=null&&latest.Stage!=N<TextBox>("LoadStage").Text.Trim();}}
        bool drawnEdited;
        void PreviewRuntimeBrief(string text,bool retry) {
            Dialog("运行对照 · 脱敏诊断单","以下为全部复制内容，统计所有组件，不受筛选影响。仅包含分组计数和建议。",retry?"重试复制":"复制诊断单",()=>{
                N<TextBox>("DialogPath").Clear();
                try {CopyText(text);}
                catch(InvalidOperationException) {PreviewRuntimeBrief(text,true);return;}
                Text("TargetMessage","已复制脱敏诊断单。再次记录才会更新观察。");
            });
            Plain(text);
            Note(retry?"未能复制，请关闭占用剪贴板的应用后重试，或选中文字手动复制。":
                "计数也可能反映软件特征。确认后仅写入系统剪贴板，请留意历史与同步设置。");
        }
        void WireRuntime() {
            On("SaveWithLoad",AskSave);
            On("PreviewBrief",()=>{
                if(StageEdited)return;
                string text=RuntimeBrief.Create(latest,pinned,N<CheckBox>("ConfirmTask").IsChecked==true);
                PreviewRuntimeBrief(text,false);
            });
            On("UseHistoryLoad",()=>{
                if(!HasSavedLoad)return;
                pinned=baseline.Runtime;
                ResetFilters();DrawRuntime();
            });
            On("OpenRuntime",()=>{
                if(current==null||demo||current.Outline)return;
                Show("Workspace",false);Show("RuntimePage",true);
                Text("RuntimeRoot",current.Info.Name+"    /    "+(String.IsNullOrEmpty(current.Info.Start)?"未指定入口":current.Info.Start)+"    ·    仅当前用户的包内 x64 程序");
                DrawRuntime();
                N<Button>("RefreshTargets").Focus();
            });
            On("CloseRuntime",LeaveRuntime);
            On("RefreshTargets",FindTargets);
            On("CaptureLoad",ReadTarget);
            On("PinLoad",()=>{
                var chosen=latest;
                if(chosen==null||!chosen.Complete||StageEdited)return;
                Dialog("将本次观察设为成功对照？","请确认所选进程中的任务已正常完成。"+(pinned==null?"":"这会替换当前对照，不修改历史。")+"仅在本次会话保留。需要跨次使用，可另选「记为可用」并勾选附加运行观察。","确认任务成功",()=>{
                    pinned=chosen;latest=null;observedTarget=null;ResetFilters();DrawRuntime();
                });
                Rows(Row("本次观察",chosen.Caption));
            });
            On("ClearRuntime",()=>Dialog("清空本次运行记录？","清空内存中的实例、阶段和运行观察。已保存的附件仍随成功记录保留，删除对应历史可一并移除。","清空",()=>ResetRuntime(false)));
            N<ComboBox>("RuntimeTargets").SelectionChanged+=delegate{
                // Never let an observation of another instance follow the new selection.
                if(latest!=null && (Target==null||observedTarget==null||Target.Id!=observedTarget.Id||Target.Birth!=observedTarget.Birth)) {
                    latest=null;observedTarget=null;
                    ResetFilters();DrawRuntime();
                }
                N<Button>("CaptureLoad").IsEnabled=Target!=null;
                N<ComboBox>("RuntimeTargets").ToolTip=Target==null?null:Target.ToString();
                if(Target!=null)Text("TargetMessage",latest!=null?"下方仍是上次观察。再次记录才会更新。":"确认所选实例正在执行任务。启动器与工作进程须分开选择。");
            };
            N<TextBox>("LoadStage").TextChanged+=delegate{
                Show("LoadPlaceholder",N<TextBox>("LoadStage").Text=="");
                if(latest==null||drawnEdited==StageEdited)return;
                var comparable=N<CheckBox>("ConfirmTask");
                if(comparable.IsChecked==true)comparable.IsChecked=false;
                else DrawRuntime();
            };
            N<TextBox>("LoadQuery").TextChanged+=delegate{FilterRuntime();};
            N<CheckBox>("ConfirmTask").Checked+=delegate{DrawRuntime();};
            N<CheckBox>("ConfirmTask").Unchecked+=delegate{DrawRuntime();};
        }
        void LeaveRuntime() {
            Show("RuntimePage",false);
            if(current!=null)Show("Workspace",true);
        }
        void ResetFilters() {
            N<CheckBox>("ConfirmTask").IsChecked=false;
            N<TextBox>("LoadQuery").Clear();
        }
        void ResetRuntime(bool keep) {
            generation++;
            observedTarget=null;
            latest=null;
            if(!keep) {pinned=null;N<TextBox>("LoadStage").Clear();}
            N<ComboBox>("RuntimeTargets").ItemsSource=null;
            N<Button>("CaptureLoad").IsEnabled=false;
            Text("TargetMessage","自行启动软件后点「刷新实例」，只在点击记录时读取所选实例的模块。");
            ResetFilters();DrawRuntime();
        }
        void FindTargets() {
            int revision=generation;
            var scan=current;
            Run("查找本目录中正在运行的程序",(token,progress)=>{
                var list=RuntimeReader.Find(scan,token);
                return new {list,token};
            },r=>{
                if(r.token.IsCancellationRequested||revision!=generation||scan!=current)return;
                var box=N<ComboBox>("RuntimeTargets");
                box.ItemsSource=r.list.Items;box.SelectedIndex=-1;
                string message=r.list.Items.Count==0?"未找到可选实例，请确认程序仍在运行且 EXE 在检查范围内。":
                    "找到 "+r.list.Items.Count+" 个实例。请按路径、启动时间和 PID 选择实际工作进程。";
                Text("TargetMessage",message+(r.list.Restricted?" 部分同名进程权限不足。":""));
            });
        }
        void ReadTarget() {
            var target=Target;
            if(target==null)return;
            // A cancelled retry must never leave its predecessor looking like the new sample.
            if(latest!=null) {
                latest=null;observedTarget=null;
                ResetFilters();DrawRuntime();
                Text("TargetMessage","当前观察已清除，请重新记录。");
            }
            var scan=current;
            int revision=generation;
            string stage=N<TextBox>("LoadStage").Text.Trim();
            Run("记录所选实例当前驻留的组件",(token,progress)=>{
                LoadView view=null;
                string issue="";
                try { view=RuntimeReader.Capture(scan,target,stage,token); }
                catch(InvalidOperationException e) {issue=e.Message;}
                token.ThrowIfCancellationRequested();
                return new {view,issue,token};
            },r=>{
                if(r.token.IsCancellationRequested||revision!=generation||current!=scan||Target!=target)return;
                latest=r.view;
                observedTarget=latest==null?null:target;
                ResetFilters();DrawRuntime();
                if(latest!=null)Text("TargetMessage","已记录所选实例。目标重启后，请刷新实例并重新选择。");
                if(latest==null) {
                    N<ComboBox>("RuntimeTargets").SelectedIndex=-1;
                    Text("TargetMessage",r.issue);
                    Show("LoadMessage",true);
                    Text("LoadMessage","本次未取得记录。请刷新实例后重新选择，或返回静态检查。");
                }
            });
        }
        void DrawRuntime() {
            drawnEdited=StageEdited;
            bool pair=latest!=null&&pinned!=null;
            bool confirmed=!StageEdited&&N<CheckBox>("ConfirmTask").IsChecked==true;
            runtimeRows=latest==null?new List<LoadLine>():LoadLine.Compare(latest,pinned,confirmed);
            if(latest==null&&pinned!=null) {
                runtimeRows=LoadLine.Compare(pinned,null,false);
                foreach(var line in runtimeRows){line.Prior=line.Now;line.Now="—";line.Note="成功对照";}
            }
            bool saved=HasSavedLoad && pinned==baseline.Runtime;
            Show("UseHistoryLoad",HasSavedLoad&&!saved);
            Show("SaveWithLoad",pinned!=null&&!saved&&latest==null&&current!=null&&!current.Outline&&!demo);
            N<Button>("SaveWithLoad").IsEnabled=PinIssue()=="";
            Text("RuntimeHint",HistoryHint+(latest==null&&pinned==null?"软件仍在运行？可手动核对 DLL 和 PYD 的来源。":
                (pinned==null||saved?"":"本次会话已设成功对照。")+(latest==null?"等待下次观察。":latest.Files.Count+" 项驻留组件。")));
            Text("PinnedLoad",pinned==null?"运行对照   ·   未设置":(saved?"历史 · "+baseline.Info.Label+" · ":"本次会话 · ")+pinned.Caption);
            Text("LatestLoad",latest==null?"本次   ·   等待记录":"本次   "+latest.Caption);
            N<Button>("PinLoad").IsEnabled=latest!=null&&latest.Complete&&!StageEdited;
            Show("ConfirmTask",pair && !StageEdited && latest.Barrier(pinned,true)=="");
            string message=latest==null?"":latest.Barrier(pinned,confirmed);
            Show("PreviewBrief",pair&&message=="");
            if(pair&&message=="") {
                int moved=runtimeRows.Count(x=>x.Moved);
                int changed=runtimeRows.Count(x=>x.Outcome==LoadOutcome.Changed);
                message="可确认的加载来源变化 "+moved+" 项，包内扫描摘要不同 "+changed+" 项（仅同名唯一对应，包外路径未知）。";
                if(runtimeRows.All(x=>x.Outcome==LoadOutcome.External))message+=" 全部在包外，无法核对内容。";
                else if(!runtimeRows.Any(x=>x.Rank<=2))message+=" 如任务失败，请继续核对输入、操作步骤和报错。";
                if(runtimeRows.Any(x=>x.Outside&&x.Rank<5))message+=" 包外依赖可能是额外变量。";
            }
            if(latest!=null) {
                if(!latest.Complete)message=latest.Warning+" "+message;
                if(latest.Files.Any(f=>f.Changed))message+=" 检测到文件变化或无法核对，请重新扫描。";
            }
            if(latest!=null&&pinned==null&&latest.Complete)message+=" 任务成功时可设为对照，再记录下一次。";
            if(latest!=null&&pinned==null&&String.IsNullOrEmpty(latest.Stage))message+=" 未填阶段只能并列查看。";
            if(latest!=null&&String.IsNullOrEmpty(latest.Start))message+=" 请先在静态页指定入口后重新记录，才能判断优先级。";
            if(latest==null&&pinned!=null)message=saved?"按上方历史阶段再次记录，确认条件可比后查看差异。":
                PinIssue()==""?"已设为本次会话对照。需要下次使用，请点「记为可用」并勾选附加观察。":PinIssue();
            if(latest==null&&pinned==null)message=HistoryHint;
            if(StageEdited)message="阶段已编辑，下方仍是原观察。请重新记录，或恢复原阶段文字。";
            Text("LoadMessage",message);
            Show("LoadMessage",message.Length>0);
            FilterRuntime();
        }
        void FilterRuntime() {
            string filter=N<TextBox>("LoadQuery").Text.Trim();
            var visible=runtimeRows.Where(x=>x.Matches(filter)).ToList();
            N<ListBox>("LoadRows").ItemsSource=visible;
            bool has=runtimeRows.Count>0;
            Show("LoadFilter",has);Show("LoadHeader",has);Show("LoadEmpty",visible.Count==0);
            Text("LoadEmpty",has?"没有匹配的组件，请调整筛选条件。":"在任务完成或报错后，保持程序运行，点击「记录当前加载」。\n已退出的进程和已卸载的组件无法补采。");
            string files=baseline==null||result==null?"文件历史未对照":"文件变化 "+result.Changes.Count+" 项（静态历史）";
            Text("LoadCounts",visible.Count+" / "+runtimeRows.Count+" 个组件名     ·     "+files);
        }
    }
}
