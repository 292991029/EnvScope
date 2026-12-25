using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        Change Trail() {
            if(result==null || result.Tied>1 || result.Changes.Count==0)return null;
            var row=result.Changes[0];
            return row.Score>0 && !String.IsNullOrEmpty(row.Chain)?row:null;
        }
        void ShowChain() {
            var row=Trail();
            if(row==null)return;
            var parts=row.ChainPaths;
            bool fromError=result.Signal.Kind=="native" && (result.Signal.Module!=""||result.Signal.NativeLeaf!="");
            Dialog("依赖链  ·  "+row.State,
                fromError?"从本次报错提到的组件出发，逐层核对它声明需要的运行库。":
                    result.Signal.MissingStatus&&row.Score>=70?"Windows 报告缺少组件。所选入口声明的依赖中，有一份原来存在的 DLL 找不到了。":
                    "从所选入口出发，逐层核对它声明需要的运行库。缺少直接加载证据，这条线索较弱。",
                "查看文件对照",()=>Details(row));
            var list=new List<Fact>();
            for(int i=0;i<parts.Length;i++)
                list.Add(Row(i==0?(fromError?"报错组件":"启动入口"):i==parts.Length-1?"↓  "+row.State:"↓  声明依赖",parts[i]));
            Rows(list.ToArray());
            Note("箭头表示文件声明的依赖。系统可能从其他目录加载同名文件，也可能在运行时另找依赖。请先验证，再考虑改动。");
        }

        void FilterVersions() {
            if(result==null)return;
            string q=N<TextBox>("VersionSearch").Text.Trim();
            var all=result.Versions.Lines;
            var show=q==""?all:all.Where(x=>Matches(x.Caller,q)||Matches(x.Need,q)||Matches(x.Status,q)||
                Matches(x.Installed,q)||Matches(x.Site,q)).ToList();
            var list=N<ListBox>("VersionList");
            list.ItemsSource=show;
            Show("NoVersions",show.Count==0);
            Text("NoVersions",q==""?"没有可直接比较的版本要求。\n点「核对范围」查看跳过哪些声明。":"没有符合筛选条件的依赖。");
            if(show.Count>0)list.ScrollIntoView(show[0]);
        }
        void ShowCoverage() {
            if(result==null)return;
            var v=result.Versions;
            Dialog("版本核对范围",v.Summary,"关闭");
            Rows(Row("读取元数据",v.Headers+" / "+v.Total+" 份。只接受包名、版本与安装目录标签相符的声明。"),
                 Row("跳过声明",v.Skipped+" 条。包括没有版本限制、附带条件、可选功能、下载地址、复杂版本和超出限制的声明。"),
                 Row("未能比较",v.Unmatched+" 组。没有在同一安装目录找到唯一、可读的依赖信息。另有 "+v.Duplicate+" 个包名重复。"),
                 Row("对照成功记录",baseline==null?"没有对照记录。只能查看这次的声明。":
                    v.NewConflicts+" 组从符合变为不符，"+v.Resolved+" 组从不符变为符合。旧记录缺少声明时不会推断变化。"));
            Note("无冲突只能说明已核对的声明相符。未运行解释器，也没有查询系统或其他目录。");
        }
        void VersionClick(object sender,RoutedEventArgs args) {
            var button=args.OriginalSource as Button;
            if(button==null||Modal)return;
            var item=button.DataContext as VersionLine;
            if(item!=null)Guard(()=>VersionInfo(item));
        }
        void VersionInfo(VersionLine v) {
            var first=v.DependencyChange??v.RequestChange;
            var second=v.DependencyChange!=null?v.RequestChange:null;
            string label=first==null?"关闭":v.DependencyChange!=null?"查看依赖变化":"查看调用方变化";
            Dialog("版本对照  ·  "+v.Status,v.Description,label,first==null?null:(Action)(()=>Related(first)),
                second==null?null:"查看调用方变化",second==null?null:(Action)(()=>Related(second)));
            Rows(Row("成功时",baseline==null?"没有选择成功记录。":v.Before),
                 Row("这次核对",v.Fits?"当前版本符合声明中的要求。":"当前版本超出声明中的范围。"),
                 Row("安装目录",v.Site),Row("声明来源",v.Request.Path),Row("版本来源",v.Dependency.Path));
            Note((v.LogMatch?"同一行兼容性报错中出现了这个包名和版本号。":"")+
                (v.OldConflict?"上次任务成功时就有这项差异，先核对这次是否调用了不同功能。":
                "版本声明只反映安装记录。先核对实际入口和出错模块，避免直接改动整套环境。"));
        }
    }
}
