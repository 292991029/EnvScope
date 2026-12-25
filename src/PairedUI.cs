using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Controls;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        void PairOptions(int first,int second,bool same,bool sample) {
            var a=N<ComboBox>("AResult");
            var b=N<ComboBox>("BResult");
            a.ItemsSource=b.ItemsSource=Attempt.Choices;
            a.SelectedIndex=first;b.SelectedIndex=second;
            Text("ConditionsLabel",sample?"假设两次使用相同入口、参数、输入和成功标准，失败时也重现了原故障。":
                "我确认入口、参数、输入和成功标准相同，标记为失败的副本重现了原来的故障。");
            N<CheckBox>("SameConditions").IsChecked=same;
            N<CheckBox>("ChangedInDemo").IsChecked=false;
            Show("ChangedInDemo",sample);
            Show("PairOptions",true);
        }
        void PracticePair() {
            Practice("批量导出 6 张图片","只在 B 里把导出设置换回上次成功时的内容。",1);
        }
        void PracticePlan(Plan plan) {
            if(!demo)return;
            Practice(baseline.Info.Label,"只在 B 里应用你刚才选择的 "+plan.Chosen.Count+" 项变化。",plan.Chosen.Count);
        }
        void Practice(string task,string change,int count) {
            Dialog("试试 A/B 对照  ·  模拟","假设你用两份副本做同一个任务。试着改动结果，看看什么时候可以缩小排查范围。","查看判断",()=>{
                var trial=new PairProof{
                    Original=N<ComboBox>("AResult").SelectedIndex,Tried=N<ComboBox>("BResult").SelectedIndex,
                    SameTask=N<CheckBox>("SameConditions").IsChecked==true,
                    Integrity=N<CheckBox>("ChangedInDemo").IsChecked==true?PairProof.Different:PairProof.Intact
                };
                Dialog("模拟结果  ·  "+trial.Status,trial.Explanation(count),"完成",null,"换个结果试试",()=>Practice(task,change,count));
                Rows(Row("A  当前状态",Attempt.Choices[trial.Original]),Row("B  试验状态",Attempt.Choices[trial.Tried]),
                    Row("模拟条件",trial.SameTask?"两次任务条件相同。":"尚未确认条件相同。"),
                    Row("模拟文件",trial.Integrity==PairProof.Intact?"两份副本均保持生成时的内容。":"有一份副本的配置被改写。"));
                Note("这是模拟练习。真实对照可从「文件变化」勾选项目，再点「预览副本」和「做 A/B 对照」。");
            });
            Rows(Row("假设任务",task),Row("两份的区别",change));
            PairOptions(2,1,true,true);
            Note("这里仅演示如何判断。不会读取软件、生成副本或保存结果。");
        }
        void PreviewPair(Plan plan) {
            if(demo||baseline==null||current.Outline)return;
            var control=Plan.Control(current);
            PairProof.CheckPlan(control,plan,current,baseline);
            Dialog("预览 A/B 对照","分别用两份副本完成同一个任务。如果 A 复现原故障，B 成功，就有了进一步排查所选变化的依据。",
                "生成两份副本",()=>CreatePair(plan),"返回单份预览",Preview);
            var rows=new List<Fact> {
                Row("A  当前状态",control.Count.ToString("N0")+" 个文件，保留当前检查到的内容。"),
                Row("B  试验状态",plan.Count.ToString("N0")+" 个文件，换回 "+(plan.FromRecord+plan.FromSource.Count)+" 个，排除 "+plan.Skipped+" 个新增项。"),
                Row("共同范围","合计约 "+Util.DataSize(control.Bytes+plan.Bytes)+"。两份都按相同规则跳过 "+current.Excluded+" 个文件或目录。"),
                Row("原任务",baseline.Info.Label)
            };
            string projection=result.Versions.Preview(plan);
            if(projection!="")rows.Add(Row("B  版本推算",projection));
            if(!String.IsNullOrEmpty(current.Info.Start)) {
                rows.Add(Row("核对入口",current.Info.Start));
                if(!plan.View.HasFile(current.Info.Start))rows.Add(Row("入口有变","B 里没有这个入口。请确认两份都能执行同一任务。"));
            }
            if(current.Input!=null&&baseline.Input!=null&&!current.Input.Matches(baseline.Input))
                rows.Add(Row("输入有变","你选的输入与成功时不同。两份副本请使用相同的输入。"));
            if(plan.Chosen.Any(c=>c.Package!=null&&c.Package.Related.Any(x=>!x.Picked)))
                rows.Add(Row("版本混用风险","你只选择了部分依赖变化，B 可能混用不同版本的文件。"));
            rows.Add(Row("所选变化",String.Join("\n",plan.Chosen.Take(6).Select(x=>x.PrintedPath))+(plan.Chosen.Count>6?"\n共 "+plan.Chosen.Count+" 项，仅列前 6 项。":"")));
            rows.Add(Row("保存位置",Path.Combine(vault.Home,"Copies")));
            Rows(rows.ToArray());
            Note("两份副本均为明文，可能缺少模型或资源。EnvScope 不启动程序。手动运行时仍能访问原目录和系统，请先核对路径，只运行可信的软件。");
        }
        void CreatePair(Plan plan) {
            if(demo||baseline==null||current.Outline)return;
            Run("核对并生成两份副本",(cancel,progress)=>Replica.MakePair(vault,current,baseline,plan,cancel,progress),trial=>{
                string path=vault.CopyLocation(trial);
                string trouble="";
                try {
                    vault.RecordAttempt(baseline.Info,trial,null);
                    N<RadioButton>("AttemptsTab").IsChecked=true;
                    ListAttempts();
                } catch(Exception e) {trouble="验证记录未能保存。"+Util.Friendly(e);}
                Dialog("两份副本已生成","原文件保持不变。请先退出原软件，再分别在下方目录的 A 和 B 中测试。输出存到两份副本之外。",
                    "复制目录路径",()=>CopyText(path));
                Rows(Row("A  当前状态","检查是否重现原来的故障。"),Row("B  试验状态","换回所选内容后，检查同一任务能否完成。"));
                Plain(path);
                N<Button>("Back").Content="完成";
                Note((trouble==""?"试完后，在「副本验证」中点「查看与标记」。":trouble)+"手动运行仍可访问外部文件。");
            });
        }
        void EditPair(Attempt item,string path) {
            var pair=item.Pair;
            var a=N<ComboBox>("AResult");
            var b=N<ComboBox>("BResult");
            var matched=N<CheckBox>("SameConditions");
            Dialog("记录 A/B 对照结果","请按实际结果选择。仅打开窗口不能证明任务恢复。遇到其他错误，请选「无法比较」。","核对并保存",()=>{
                int first=a.SelectedIndex,second=b.SelectedIndex;
                bool same=matched.IsChecked==true;
                Run("重新核对两份副本的内容",(cancel,progress)=>vault.RecordPair(baseline.Info,item,first,second,same,cancel,progress),saved=>{
                    ListAttempts();
                    var proof=saved.Pair;
                    Dialog("对照结果  ·  "+proof.Status,proof.Explanation(saved.Changed),"完成");
                    Rows(Row("A  当前状态",Attempt.Choices[proof.Original]),Row("B  试验状态",Attempt.Choices[proof.Tried]),
                        Row("文件核对",proof.Files),Row("记录时间",proof.When));
                    Note("运行结果由你提供。EnvScope 无法核实外部环境、实际加载的文件或输入，也不会自动改动原软件。");
                });
            });
            var rows=new List<Fact>{Row("原任务",baseline.Info.Label)};
            if(!String.IsNullOrEmpty(pair.EntryPoint))rows.Add(Row("核对入口",pair.EntryPoint));
            if(item.Input==2)rows.Add(Row("输入有变","生成时选的输入与成功时不同。请确认 A 和 B 使用了相同的输入。"));
            rows.Add(Row("所选变化",String.Join("\n",item.Paths)+(item.Changed>item.Paths.Length?"\n仅列前 24 项。":"")));
            if(pair.Revision>0)rows.Add(Row("上次记录",pair.When+"  ·  "+pair.Status+"\n"+pair.Explanation(item.Changed)));
            Rows(rows.ToArray());
            PairOptions(pair.Original,pair.Tried,pair.SameTask,false);
            Plain(path);
            Note("保存时检查两份副本的文件。程序若新增日志、缓存或更改设置，将只保留观察结果。");
        }
    }
}
