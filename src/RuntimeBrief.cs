using System;
using System.Linq;

namespace EnvScope
{
    // Closed output vocabulary: render only counts and fixed text. Never append
    // captions, UI rows, user labels, paths, hashes or exception messages.
    internal static class RuntimeBrief
    {
        internal static string Create(LoadView now,LoadView prior,bool confirmed) {
            if(now==null||now.Barrier(prior,confirmed)!="")
                throw new InvalidOperationException("请先取得两次完整观察并确认任务可比。");
            var rows=LoadLine.Compare(now,prior,true);
            Func<LoadOutcome,int> count=kind=>rows.Count(r=>r.Outcome==kind);
            int changed=count(LoadOutcome.Changed);
            int moved=rows.Count(r=>r.Outcome==LoadOutcome.Changed&&r.Moved);
            int copies=rows.Count(r=>r.Outcome==LoadOutcome.Equal&&r.Moved);
            int unknownMoved=rows.Count(r=>r.Outcome==LoadOutcome.Unknown&&r.Moved);
            int outward=count(LoadOutcome.ToExternal),inward=count(LoadOutcome.ToInternal);
            int single=count(LoadOutcome.OnlyBefore)+count(LoadOutcome.OnlyNow);
            int outsideSingle=rows.Count(r=>r.Outside&&(r.Outcome==LoadOutcome.OnlyBefore||r.Outcome==LoadOutcome.OnlyNow));
            string next=changed>0?"在本机核对优先项的来源和发行包，摘要不同不能确定版本。":
                outward+inward>0?"先核对启动方式和工作目录，查明包内外来源切换的原因。":
                count(LoadOutcome.Unknown)>0?"重新检查目录并采集，核对缺少摘要或已变化的文件。":
                count(LoadOutcome.Ambiguous)>0||single>outsideSingle?
                    "在相同操作完成后重新采集，核对工作进程与采样时机。":
                count(LoadOutcome.Equal)==0?"没有可核对摘要的包内组件。请确认实际工作进程，并核对外部依赖。":
                copies>0?"不同路径的扫描内容相同，先核对输入和报错，不要仅因路径变化替换文件。":
                outsideSingle>0?"仅包外组件出现单侧观察。复核采样时机，同时检查任务输入和报错。":
                    "未发现可确认的包内摘要差异。继续核对任务输入、操作步骤和报错。";
            return String.Join(Environment.NewLine,new[]{
                "EnvScope · 运行对照 v1（成功对照 → 本次）",
                "已人工确认任务可比。按组件名分组，共 "+rows.Count+" 组。",
                "包内扫描摘要不同 "+changed+"（路径不同 "+moved+"，同路径 "+(changed-moved)+"）",
                "包内扫描摘要相同 "+count(LoadOutcome.Equal)+"（其中路径不同 "+copies+"）",
                "包内摘要待核对 "+count(LoadOutcome.Unknown)+"（路径不同 "+unknownMoved+"），均在包外 "+count(LoadOutcome.External),
                "包内外切换 "+(outward+inward)+"（包内转包外 "+outward+"，包外转包内 "+inward+"）",
                "仅对照观察到 "+count(LoadOutcome.OnlyBefore)+"，仅本次观察到 "+count(LoadOutcome.OnlyNow)+"，其中包外 "+outsideSingle+"，同名不唯一 "+count(LoadOutcome.Ambiguous),
                "建议先做的检查："+next,
                "仅反映采样时驻留情况。单侧未观察到不能证明缺失，包外内容未知，磁盘摘要不能证明内存内容或故障原因。"
            });
        }
    }
}
