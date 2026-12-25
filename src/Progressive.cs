using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        CancellationTokenSource reading;
        internal bool Reading {get{return reading!=null;}}
        internal void StopReading() {
            if(reading==null)return;
            var old=reading;
            reading=null;
            old.Cancel();
            if(current!=null && current.Outline) {
                Text("RefreshTitle","完整检查");
                N<Button>("Refresh").ToolTip="从头核对文件内容和安装清单";
                Text("Footnote","已停止  ·  当前只有目录和入口信息");
            }
        }
        // Longer scans run behind an interactive, clearly incomplete view. Only the latest
        // request may replace it. Changing workspace discards any late update from its predecessor.
        async void CompleteReading() {
            if(current==null||!current.Outline||Reading||demo)return;
            var outstanding=current;
            string path=outstanding.Info.Root;
            string initial=outstanding.Info.Start;
            var source=new CancellationTokenSource();
            reading=source;
            Text("RefreshTitle","停止检查");
            N<Button>("Refresh").ToolTip="停止后台读取，保留当前快速查看结果";
            Text("Footnote","正在后台核对文件，可先粘贴报错…");
            var updates=new Progress<Tick>(tick=>{
                if(reading==source)Text("Footnote",tick.Step+"  ·  "+tick.Number.ToString("N0")+" 个文件  ·  "+Util.DataSize(tick.Bytes));
            });
            try {
                var full=await Task.Run(()=>new Scanner(vault.Home).Read(path,initial,source.Token,updates));
                if(reading!=source||current!=outstanding||source.IsCancellationRequested)return;
                reading=null;
                full.Info.Start=outstanding.Info.Start;
                Display(full,baseline,error,false);
            } catch(OperationCanceledException) {
                if(reading==source)StopReading();
            } catch(Exception e) {
                if(reading!=source)return;
                StopReading();
                Text("Footnote","完整检查未完成  ·  "+Util.Friendly(e));
                if(!Modal)Failure(e);
            } finally {source.Dispose();}
        }
    }
}
