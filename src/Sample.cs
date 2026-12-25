using System;
using System.Linq;
using System.Text;
using System.IO;
using System.Collections.Generic;

namespace EnvScope
{
    // An in-memory, explicitly labeled example. No simulated program is ever written or launched.
    internal static class Sample
    {
        public const string Log="Traceback (most recent call last):\n  File \"app/main.py\", line 4, in <module>\n    import PIL.ImageCms\nModuleNotFoundError: No module named 'PIL'";
        public const string Root=@"C:\示例\图片工具箱";
        public static Snapshot Build(bool old,bool alternate=false) {
            var s=new Snapshot();
            s.Info.Root=Root;
            s.Info.Id=old?(alternate?"demo-b":"demo-a"):"demo-current";
            s.Info.Label=(alternate?"B":"A")+" · 批量处理图片成功";
            s.Info.At=(old?DateTime.Today.AddDays(alternate?-3:-1).AddHours(15).AddMinutes(28):DateTime.Now).ToUniversalTime().Ticks;
            s.Info.Start="run.bat";
            Add(s,"run.bat","@echo off\r\ncd /d \"%~dp0\"\r\n.\\"+(old&&!alternate?"runtime":"tools")+"\\python.exe -s app\\main.py\r\n",old);
            Add(s,"runtime/python.exe","fixture only",false);
            Add(s,"runtime/python312._pth","python312.zip\n.\n../app\nLib/site-packages",old);
            Add(s,"runtime/Lib/site-packages/PIL/__init__.py","# package\n",false);
            Add(s,"runtime/Lib/site-packages/PIL/ImageCms.py","# example\n",false);
            Add(s,"runtime/Lib/site-packages/pillow-11.3.0.dist-info/METADATA","Metadata-Version: 2.1\nName: Pillow\nVersion: 11.3.0\n",false);
            Add(s,"tools/python.exe","fixture only",false);
            Add(s,"tools/python312._pth","python312.zip\n.\n../app"+(old&&alternate?"\n../runtime/Lib/site-packages":""),old);
            Add(s,"app/main.py","# demo\n\n\nimport PIL.ImageCms",old);
            Add(s,"settings.json",old?"{}":"{\"theme\":\"light\"}",old);
            Add(s,"app/plugins/resize.py",old?"# resize 1.0":"# resize 1.1",old);
            if(!old) Add(s,"app/plugins/grid.py","# grid",false);
            s.Items.Sort((x,y)=>Util.Equal.Compare(x.Path,y.Path));
            return s;
        }
        public const string NativeLog="ImportError: DLL load failed while importing render: 找不到指定的模块。";
        public const string VersionLog="TypeError: draw() got an unexpected keyword argument 'palette'";
        static Snapshot ExampleState(bool old,string name,string label) {
            var s=new Snapshot();
            s.Info.Root=@"C:\示例\"+name;
            s.Info.Id=old?"demo-prior":"demo-current";
            s.Info.Label=label;s.Info.Start="studio.exe";
            s.Info.At=(old?DateTime.Today.AddDays(-1).AddHours(12):DateTime.Now).ToUniversalTime().Ticks;
            Add(s,"studio.exe","memory",false);Add(s,"options.ini",old?"zoom=1":"zoom=2",old);
            return s;
        }
        public static Snapshot Native(bool old) {
            var s=ExampleState(old,"插画工作室","导出海报成功");
            Add(s,"plugins/render.pyd","module",false);
            Add(s,"bin/color.dll","color",false);
            s.Get("plugins/render.pyd").Imports=new[]{"color.dll"};
            s.Get("bin/color.dll").Imports=new[]{"palette.dll"};
            if(old)Add(s,"bin/palette.dll","palette",false);
            if(!old)Add(s,"plugins/tile.py","tile",false);
            return s;
        }
        public static Snapshot Versions(bool old) {
            var s=ExampleState(old,"绘图工具箱","批量生成配色卡成功");
            Add(s,"site/brush-1.4.dist-info/METADATA","Metadata-Version: 2.2\nName: brush\nVersion: 1.4\nRequires-Dist: palette>=1.2,<2\nRequires-Dist: grid>=3.1\n",false);
            Add(s,"site/grid-3.2.dist-info/METADATA","Metadata-Version: 2.2\nName: grid\nVersion: 3.2\n",false);
            string version=old?"1.8":"2.0";
            string package="site/palette-"+version+".dist-info";
            Add(s,package+"/METADATA","Metadata-Version: 2.2\nName: palette\nVersion: "+version+"\n",false);
            Add(s,"site/palette/__init__.py","release "+version,false);
            s.Get("site/palette/__init__.py").Distribution=package;
            return s;
        }
        static void Add(Snapshot s,string key,string data,bool save) {
            string d=Util.Parent(key);
            while(d!="" && s.Get(d)==null) {
                var dir=new Entry {Dir=true,Path=d};
                s.Items.Add(dir);s.Map.Add(d,dir);
                d=Util.Parent(d);
            }
            byte[] bytes=Encoding.UTF8.GetBytes(data);
            Entry f=new Entry{Path=key,Hash=Util.Hash(bytes),Size=bytes.Length,Time=s.Info.At};
            if(Launcher.IsScript(key)|| Util.Ends(key,"._pth")) Launcher.Parse(f,bytes);
            if(PackageHeader.IsHeader(key))f.Header=PackageHeader.Parse(f,bytes,PackageHeader.MaxRules);
            if(save && Policy.CanKeep(key,f.Size)) { f.Clip=bytes;s.Info.Clips++;s.Info.ClipSize+=bytes.Length; }
            s.Map.Add(key,f);s.Items.Add(f);s.Info.Count++;s.Bytes+=bytes.Length;
        }
    }

    internal static class Share
    {
        // Do not include free-text fields or filenames, absolute paths, module names, arguments or timestamps.
        public static string Text(Snapshot current,Snapshot basis,Result result,bool demo) {
            var b=new StringBuilder();
            b.AppendLine("EnvScope "+Util.ShortVersion+" · "+(demo?"内置示例":"本地检查摘要"));
            b.AppendLine(basis==null?"没有可对比的成功记录":"已与成功记录对比");
            b.AppendLine(String.Format("检查文件 {0} 个，读取问题 {1} 项，跳过链接或占位项 {2} 个，未计算摘要 {3} 个。",current.Info.Count,current.Problems,current.Links,current.Weak));
            if(basis!=null) {
                b.AppendLine("变化 "+result.Changes.Count+" 项");
                foreach(var g in result.Changes.GroupBy(x=>x.State)) b.AppendLine("  "+g.Key+" "+g.Count());
                if(basis.Input!=null)b.AppendLine(current.Input==null?"尚未核对输入文件。":basis.Input.Matches(current.Input)?"选定的输入文件内容相同。":"选定的输入文件内容不同。");
                b.AppendLine("安装记录变化 "+result.Packages.Count+" 组。");
            }
            b.AppendLine("安装清单 "+current.Receipts+" 份，差异 "+current.Gaps.Count+" 项。");
            if(result.Versions!=null && result.Versions.Visible)
                b.AppendLine("版本要求核对 "+result.Versions.Lines.Count+" 组，不符 "+result.Versions.Conflicts+" 组，新增不符 "+result.Versions.NewConflicts+" 组。");
            b.AppendLine("报错归类  "+result.Signal.Caption);
            if(result.Current.Python!="") {
                b.AppendLine("已解析固定解释器路径"+(result.Current.Tentative?"，有未确认项。":"。"));
                if(result.Previous.Python!="") {
                    b.AppendLine(Util.Equal.Equals(result.Previous.Python,result.Current.Python)?"脚本中解释器路径相同。":"脚本中解释器路径不同。");
                    if(result.Previous.HasSearch && result.Current.HasSearch)
                        b.AppendLine(result.Previous.Roots.SequenceEqual(result.Current.Roots,Util.Equal)?"可见搜索顺序相同。":"可见搜索顺序不同。");
                }
            } else b.AppendLine("未能确认固定解释器路径。");
            b.AppendLine("仅作静态核对。未执行目标程序，未验证任务是否恢复。");
            return b.ToString().Trim();
        }
    }
}
