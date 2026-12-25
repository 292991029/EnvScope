using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace EnvScope
{
    internal sealed partial class Shell
    {
        // A short-lived filename, only while the user is confirming this particular save.
        void UpdateInput() {
            N<Button>("SelectInput").Content=inputFile==null?"关联输入文件":"取消关联";
            Text("SelectedInput",inputFile==null?"可选，最多 64 MB。只关联大小和内容摘要。":
                 Path.GetFileName(inputFile)+"  ·  只关联大小和摘要");
        }
        void SelectInput() {
            if(inputFile!=null) inputFile=null;
            else {
                string file=FolderPicker.Choose(Window.GetWindow(Root),false,"选择这次任务用过的一个输入文件","仅关联摘要");
                if(file==null)return;
                SetInputFile(file);
            }
            UpdateInput();
        }
        internal void SetInputFile(string path) {
            string file=Safe.Local(path);
            Safe.Check(file);
            if(!File.Exists(file)||new FileInfo(file).Length>InputStamp.Limit)
                throw new InvalidOperationException("请选 64 MB 以内的单个文件。");
            inputFile=file;
            UpdateInput();
        }
        void CompareInput() {
            if(demo||baseline==null||baseline.Input==null)return;
            string file=FolderPicker.Choose(Window.GetWindow(Root),false,"选择本次任务实际使用的文件","核对内容");
            if(file!=null)CheckInput(file);
        }
        internal void CheckInput(string path) {
            if(demo||baseline==null||baseline.Input==null||Busy||Modal)return;
            Run("只核对输入文件内容",(cancel,progress)=>InputStamp.Read(path,cancel),stamp=>{
                current.Input=stamp;
                Render(false);
            });
        }
        void UpdateInputRow() {
            bool visible=baseline!=null && baseline.Input!=null;
            Show("InputRow",visible);
            if(!visible)return;
            var old=baseline.Input;
            bool same=old.Matches(current.Input);
            string message=current.Input==null?"上次记录了一个 "+Util.DataSize(old.Bytes)+" 的输入文件，本次尚未核对。":
                same?"已核对所选文件，两次内容相同。其他参数仍可能改变。":
                "两次输入的内容不同。建议先用上次的输入重试，区分输入和软件变化。";
            Text("InputStatus",message);
            N<Button>("CompareInput").Content=current.Input==null?"核对本次输入":"换一个文件核对";
        }
        void Offer(IList<Change> pool) {
            if(demo || baseline==null || current==null)return;
            var candidates=pool.Where(x=>x.CanSupply && x.Supplied==null).ToList();
            if(candidates.Count==0){Dialog("无需提供原件","没有需要补充的旧文件。","关闭");return;}
            Dialog("用本地原件补充旧内容","选择你保留的原始文件或 Python 安装包（.whl）。只使用与成功记录的大小和 SHA-256 摘要完全一致的内容。不会安装软件。","选择本地原件",()=>{
                string file=FolderPicker.Choose(Window.GetWindow(Root),false,"选择旧文件或本地 WHL 安装包","检查原件");
                if(file!=null)Supply(file,candidates);
            });
            Rows(Row("等待核对",candidates.Count==1?candidates[0].PrintedPath:candidates.Count+" 个文件"),
                 Row("范围限制","单个原件和本次核对的旧内容累计最多 32 MB。WHL 安装包本身最多 16 MB。"));
            Note("只在当前对照中使用。重新检查、切换记录、离开或退出后需要再次提供。确认生成副本前不会写入磁盘。");
        }
        internal void Supply(string file,IList<Change> pool) {
            if(demo || current==null || baseline==null || Busy||Modal)return;
            var size=supplied.Values.Sum(bytes=>bytes.LongLength);
            Run("核对原件和历史摘要",(cancel,progress)=>Originals.Read(file,pool,size,cancel),matches=>{
                foreach(var pair in matches)supplied[pair.Key]=pair.Value;
                ApplyMaterials();
                var list=N<ListBox>("Changes");
                list.Items.Refresh();
                UpdatePreview();
                var attached=result.Changes.Where(d=>matches.ContainsKey(d.Path)).ToList();
                var packs=attached.Select(d=>d.Package).Distinct().ToList();
                var group=packs.Count==1?packs.First():null;
                var items=group!=null?group.Related:attached;
                bool all=items.Count>0 && items.All(c=>c.CanTry);
                string body=group!=null?"安装记录  ·  "+group.Label+"。共关联 "+items.Count+" 项变化。":"只核对文件内容，没有安装，也没有改动软件。";
                if(all)Dialog("已核对 "+matches.Count+" 份旧内容",body,"勾选这 "+items.Count+" 项",()=>Pick(items));
                else Dialog("已核对 "+matches.Count+" 份旧内容",body,"完成");
                var rows=new List<Fact>();
                foreach(var c in items.Take(6))rows.Add(Row(c.Action,c.PrintedPath));
                if(items.Count>6)rows.Add(Row("其他项目","还有 "+(items.Count-6)+" 项可在变化列表中查看。"));
                Rows(rows.ToArray());
                Note(all?"勾选只改变接下来要预览的副本。请先核对列表，确认没有混入无关变化。":
                    "仍有 "+items.Count(c=>!c.CanTry)+" 项无法换回，不会自动勾选。缺少内容时，副本可能无法运行。");
            });
        }
        void Pick(IEnumerable<Change> changes) {
            foreach(var c in changes)if(c.CanTry)c.Picked=true;
            N<RadioButton>("ChangesTab").IsChecked=true;
            N<TextBox>("Query").Clear();
            filterTimer.Stop();Filter();
            N<ListBox>("Changes").Items.Refresh();
            UpdatePreview();
        }
        void ApplyMaterials() {
            foreach(var d in result.Changes) {
                byte[] b;
                if(d.CanSupply && supplied.TryGetValue(d.Path,out b))d.Supplied=b;
            }
        }
        void Related(PackageChange pack) {
            var all=pack.Related;
            var missing=all.Count(c=>!c.CanTry);
            string description="从安装记录和文件清单找到 "+all.Count+" 项关联变化。清单可能不完整，未核实运行时具体使用的版本。";
            if(demo)Dialog(pack.Label,description,"关闭");
            else if(missing==0)Dialog(pack.Label,description,"勾选整组",()=>Pick(all));
            else if(all.Any(c=>c.CanSupply&&c.Supplied==null))
                Dialog(pack.Label,description,"提供旧文件",()=>Offer(all));
            else Dialog(pack.Label,description,"关闭");
            Rows(all.Take(30).Select(c=>Row(c.Action,c.PrintedPath)).ToArray());
            Note((all.Count>30?"仅列出前 30 项。":"")+(missing==0?"勾选后还需要预览并确认，才会生成副本。":
                 "还有 "+missing+" 项无法还原。仅重建旧版本目录不足以恢复整套依赖。"));
        }
    }
}
