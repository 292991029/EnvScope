// Exercise the exact production assembly. Accept only the fixture executable under ./app.
using System;
using System.IO;
using System.Collections;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Collections.Generic;
using System.Diagnostics;
using System.Web.Script.Serialization;

class Probe {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    static object Get(object x,string field) {
        var type=x.GetType();
        var f=type.GetField(field,Flags);
        return f==null?type.GetProperty(field,Flags).GetValue(x,null):f.GetValue(x);
    }
    static object Call(Type type,string name,object obj,params object[] args) {
        return type.GetMethod(name,Flags).Invoke(obj,args);
    }
    static void Emit(object obj) {Console.WriteLine(new JavaScriptSerializer().Serialize(obj));}
    static void Main(string[] args) {
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        var exe=Assembly.LoadFrom(args[0]);
        var scanner=Activator.CreateInstance(exe.GetType("EnvScope.Scanner"),new object[]{Path.GetFullPath("history")});
        var reader=exe.GetType("EnvScope.RuntimeReader");
        var line=exe.GetType("EnvScope.LoadLine");
        var token=CancellationToken.None;
        var path=Path.GetFullPath("app");
        Func<object> scan=()=>Call(scanner.GetType(),"Read",scanner,path,args[1],token,null,false);
        var doc=scan();
        Emit(new{errors=Get(doc,"Problems"),weak=Get(doc,"Weak"),start=Get(Get(doc,"Info"),"Start")});
        object baseline=null,selected=null;
        string cmd;
        while((cmd=Console.ReadLine())!=null) {
            try {
                if(cmd=="rescan") {
                    var next=scan();
                    var result=Call(exe.GetType("EnvScope.Diagnose"),"Review",null,next,doc,"");
                    Emit(new{changes=((IList)Get(result,"Changes")).Count,errors=Get(next,"Problems")});
                    continue;
                }
                var words=cmd.Split(' ');
                if(words[0]!="stale") {
                    uint id=uint.Parse(words[1]);
                    var list=(IEnumerable)Get(Call(reader,"Find",null,doc,token),"Items");
                    selected=list.Cast<object>().SingleOrDefault(t=>(uint)Get(t,"Id")==id && (string)Get(t,"Image")==args[1]);
                    if(selected==null){Emit(new{missing=true});continue;}
                    if(words[0]=="parent") {
                        Emit(new{linked=(uint)Get(selected,"Parent")==uint.Parse(words[2]) && Get(selected,"Role").ToString().Contains("子进程")});
                        continue;
                    }
                }
                Func<object> capture=()=>Call(reader,"Capture",null,doc,selected,"任务完成后",token);
                var view=capture();
                if(words[0]=="pin")baseline=view;
                var rows=((IEnumerable)Call(line,"Compare",null,view,baseline,true)).Cast<object>()
                    .Select(x=>new{name=Get(x,"Name"),before=Get(x,"Prior"),now=Get(x,"Now"),note=Get(x,"Note"),moved=Get(x,"Moved"),rank=Get(x,"Rank")}).ToArray();
                var modules=((IEnumerable)Get(view,"Files")).Cast<object>()
                    .Select(x=>new{name=Get(x,"Name"),path=Get(x,"Relative")}).ToArray();
                if(words[0]=="repeat") {
                    var self=Process.GetCurrentProcess();
                    var durations=new List<double>();
                    for(int n=0;n<5;n++)capture();
                    GC.Collect();GC.WaitForPendingFinalizers();self.Refresh();
                    int before=self.HandleCount;
                    for(int n=0;n<50;n++) {
                        var time=Stopwatch.StartNew();
                        var again=capture();
                        durations.Add(time.Elapsed.TotalMilliseconds);
                        if(!(bool)Get(again,"Complete") || ((IList)Get(again,"Files")).Count!=modules.Length)throw new Exception("incomplete");
                    }
                    self.Refresh();
                    Emit(new{modules=modules.Length,durations,before,after=self.HandleCount,peak=self.PeakWorkingSet64});
                } else {
                    var formatter=exe.GetType("EnvScope.RuntimeBrief");
                    var brief=baseline==null||formatter==null?null:Call(formatter,"Create",null,view,baseline,true);
                    Emit(new{ok=Get(view,"Complete"),warning=Get(view,"Warning"),modules,rows,brief});
                }
            } catch(TargetInvocationException e) {Emit(new{error=e.InnerException.Message});}
        }
    }
}
