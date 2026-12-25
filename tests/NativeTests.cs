using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

namespace EnvScope
{
    internal static partial class Tests
    {
        // Synthetic metadata only. No DLL, EXE or extension is loaded by the diagnosis.
        static Snapshot NativeSet(bool old) {
            var s=new Snapshot();
            s.Info.Start="tool.exe";s.Info.Root=Path.Combine(top,"binary-graph");
            AddImage(s,"tool.exe","engine.dll");
            AddImage(s,"bin/draw.raster.cp310-win_amd64.pyd","system.dll","engine.dll","engine.dll");
            AddImage(s,"bin/engine.dll","print.dll","os.dll");
            AddImage(s,"bin/print.dll","ENGINE.DLL","text64.dll");
            AddImage(s,"bin/system.dll","not-in-bundle.dll");
            if(old) {
                AddImage(s,"bin/text64.dll");
                AddImage(s,"other/noise.dll");
                AddImage(s,"bin/extras.dll");
            }
            return s;
        }
        static Entry AddImage(Snapshot s,string path,params string[] imports) {
            var raw=Encoding.UTF8.GetBytes(path);
            var f=new Entry{Path=path,Time=10,Size=raw.Length,Hash=Util.Hash(raw),Imports=imports.Length>0?imports:null};
            s.Items.Add(f);s.Map.Add(path,f);s.Info.Count++;s.Bytes+=raw.Length;
            return f;
        }
        const string BinaryLog="ImportError: DLL load failed while importing raster: failed";
        static void NativeChecks() {
            var a=NativeSet(true);
            var b=NativeSet(false);
            Func<Result> check=()=>Diagnose.Review(b,a,BinaryLog);
            var r=check();
            Is(r.Lead!=null && r.Lead.Path=="bin/text64.dll","three edges through a cycle");
            Is(r.Lead.Chain=="bin/draw.raster.cp310-win_amd64.pyd → bin/engine.dll → bin/print.dll → bin/text64.dll","canonical path for each edge");
            Is(r.Facts.Any(x=>x.Label=="声明依赖链"&&x.Value==r.Lead.Chain),"chain in details");
            Is(!Share.Text(b,a,r,false).Contains("raster")&&!Share.Text(b,a,r,false).Contains("engine.dll"),"no path in shared chain");
            Is(Diagnose.Review(b,a,BinaryLog.Replace("raster","draw.raster")).Lead!=null,"dotted extension");
            Is(Diagnose.Review(b,a,"OSError: Error loading 'bin/engine.dll'").Lead.Path=="bin/text64.dll","named library root");
            Is(Diagnose.Review(b,a,"FileNotFoundError: Could not find module 'bin/engine.dll' (or one of its dependencies).").Lead.Path=="bin/text64.dll","named image in module-not-found error");
            Is(Diagnose.Review(b,a,"FileNotFoundError: Could not find module 'engine.py'").Signal.Kind=="file","ordinary module errors are not DLL errors");
            string rootMessage="OSError: Cannot find module '"+Path.Combine(b.Info.Root,"engine.dll")+"'";
            Is(Diagnose.Review(b,a,rootMessage).Lead==null,"absolute location at root never matched in subfolder");
            Is(Diagnose.Review(b,a,"").Changes[0].Score==47 && Diagnose.Review(b,a,"").Lead==null,"silent indirect evidence weak");
            foreach(string code in new[]{"Process finished with exit code -1073741515","STATUS_DLL_NOT_FOUND","0xC0000135","退出码：3221225781"}) {
                var missing=Diagnose.Review(b,a,code);
                Is(missing.Lead!=null && missing.Lead.Path=="bin/text64.dll"&&missing.Lead.Score==74,"specific status narrows unchanged executable dependencies: "+code);
            }
            foreach(string bad in new[]{"0xc0000139","0xc00001350","id: 3221225781","0xc0000005","MemoryError: out of memory\nexit code -1073741515"})
                Is(Diagnose.Review(b,a,bad).Lead==null,"unrelated or ambiguous code cannot guide search: "+bad);
            Is(Diagnose.Review(b,a,"由于找不到text64.dll，无法继续执行代码。").Lead.Path=="bin/text64.dll","localized dialog DLL name");
            Is(Diagnose.Review(b,a,"由于找不到 “engine.dll”，无法继续执行代码。").Lead.Path=="bin/text64.dll","localized dialog dependency");
            Is(Diagnose.Review(b,a,BinaryLog+"\nSTATUS_DLL_NOT_FOUND").Lead.ChainPaths[0].Contains("raster"),"exit code preserves named import");
            b.Get("tool.exe").Hash=Util.Hash(new byte[]{1});
            Is(Diagnose.Review(b,a,"0xc0000135").Lead==null,"status from changed entry insufficient");
            b=NativeSet(false);
            Is(Diagnose.Review(b,a,BinaryLog.Replace("raster","something")).Changes.All(c=>c.Score==0),"unknown import not replaced by launch dependency");
            Is(Diagnose.Review(b,a,@"Error loading 'Y:\other\engine.dll'").Changes.All(c=>c.Score==0),"external path does not cause fallback");
            foreach(string message in new[]{@"Error loading Y:\other\engine.dll", "Error loading 'bin/text64.dll' or 'bin/engine.dll'",
                "Error loading 'bin/text64.dll' or noise.dll", "Error loading 'bin/text64.dll' or 'D:/external/engine.dll'",
                "Error loading 'D:/external/engine.dll'\n"+BinaryLog})
                Is(Diagnose.Review(b,a,message).Changes.All(c=>c.Score==0),"ambiguous native name gives no file score: "+message);
            var x1=NativeSet(true);var x2=NativeSet(false);
            foreach(var snapshot in new[]{x1,x2})AddImage(snapshot,"a → b/ripple.pyd","engine.dll");
            var arrow=Diagnose.Review(x2,x1,BinaryLog.Replace("raster","ripple")).Lead;
            Is(arrow.ChainPaths.Length==4&&arrow.ChainPaths[0]=="a → b/ripple.pyd","file names are not chain delimiters");
            Is(Diagnose.Review(b,a,"MemoryError: no space").Changes.All(c=>c.Score==0),"unrelated error");
            Is(Diagnose.Review(b,null,BinaryLog).Facts.Any(f=>f.Label=="报错组件"),"without prior snapshot metadata only");
            b.Get("bin/engine.dll").Imports=new[]{"print.dll","extras.dll"};
            r=check();
            Is(r.Lead==null && r.Tied==2 && r.Changes.Take(2).All(c=>c.Chain!=null),"ambiguous changes stay tied regardless of distance");
            Is(Diagnose.Review(b,a,"0xc0000135").Lead==null,"status with two missing dependencies");
            b=NativeSet(false);
            AddImage(b,"extras/engine.dll","text64.dll");
            Is(check().Changes.All(c=>c.Score==0),"ambiguous middle DLL");
            Is(Diagnose.Review(b,a,"STATUS_DLL_NOT_FOUND").Lead==null,"status cannot select a duplicate library");
            b=NativeSet(false);b.Blocked.Add("off/engine.dll");
            Is(check().Lead==null,"blocked other DLL");
            b=NativeSet(false);b.Blocked.Add("bin/text64.dll");
            Is(check().Lead==null,"endpoint unverified");
            b=NativeSet(false);AddImage(b,"plugin/raster.pyd","text64.dll");
            Is(check().Lead==null && check().Facts.Any(f=>f.Label=="同名组件"),"ambiguous starting extension");
            b=NativeSet(false);AddImage(a,"other/text64.dll");
            Is(check().Lead==null,"duplicate in historical bundle only");
            a=NativeSet(true);b.Get("bin/engine.dll").Hash=Util.Hash(new byte[]{12});
            Is(check().Tied==2,"changed importing node and missing descendant");
            b=NativeSet(false);b.Get("bin/engine.dll").Imports=new[]{"print.dll","text64.dll"};
            Is(!check().Lead.Chain.Contains("print.dll"),"shortest path");
            b=NativeSet(false);b.SkippedImages=12;
            Is(check().Facts.Any(f=>f.Label=="依赖范围"),"import limit visible");
            b=NativeSet(false);
            var node=b.Get("bin/engine.dll");
            for(int i=0;i<NativeLinks.MaxDepth;i++) {
                string name="layer"+i+".dll";
                node.Imports=new[]{name};
                node=AddImage(b,"bin/"+name);
                AddImage(a,node.Path);
            }
            node.Imports=new[]{"text64.dll"};
            Is(check().Lead==null&&check().Facts.Any(x=>x.Label=="依赖范围"),"depth limit");
            b=NativeSet(false);
            var fan=new List<string>{"text64.dll"};
            for(int i=0;i<NativeLinks.MaxNodes;i++) {
                string name="k"+i+".dll";fan.Add(name);
                AddImage(a,name);AddImage(b,name);
            }
            b.Get("bin/engine.dll").Imports=fan.ToArray();
            Is(check().Changes.All(x=>x.Score==0),"incomplete walk does not emit partial winner");
            Is(check().Changes.All(x=>x.Chain==null),"incomplete walk does not retain paths");
            Is(NativeLinks.ModuleFile("q.cp313-win_amd64.pyd","q",true) && !NativeLinks.ModuleFile("q.cp313-win_amd64.pyd","cp313",true),"ABI is not an import");
            Is(!NativeLinks.ModuleFile("a.abi3.pyd","abi3",true),"stable ABI suffix is not a module");
            Console.WriteLine("Library dependency checks OK: "+passed+" cumulative checks");
        }
    }
}
