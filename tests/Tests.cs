using System;
using System.Text;
using System.Linq;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace EnvScope
{
    internal static partial class Tests
    {
        static string top;
        static int passed;
        static CancellationToken off=CancellationToken.None;
        static string New(string label) {
            string folder=Path.Combine(top,label);
            Directory.CreateDirectory(folder);
            return folder;
        }
        static void Is(bool condition,string label) {
            if(!condition) throw new Exception("FAILED: "+label);
            passed++;
        }
        static void Reject(Action f,string label) {
            bool rejected=false;
            try {f();} catch(Exception e) {
                if(!(e is InvalidOperationException || e is InvalidDataException || e is OperationCanceledException || e is IOException || e is CryptographicException)) throw;
                rejected=true;
            }
            Is(rejected,"should reject "+label);
        }
        static void Put(string root,string name,string text) {
            string abs=Safe.Under(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(abs));
            File.WriteAllText(abs,text,new UTF8Encoding(false));
        }
        static string Checksum(string data) {
            return Convert.ToBase64String(Util.Hash(Encoding.UTF8.GetBytes(data))).Replace('+','-').Replace('/','_').TrimEnd('=');
        }
        static string Batch(string env) {
            return "@echo off\r\ncd /d \"%~dp0\"\r\n\"%~dp0"+env+"\\python.exe\" -I -B -X utf8 \"app\\job.py\"\r\n";
        }
        static Dictionary<string,string> Mark(string root) {
            return Directory.GetFiles(root,"*",SearchOption.AllDirectories).ToDictionary(p=>p,
                p=>File.GetLastWriteTimeUtc(p).Ticks+"|"+Convert.ToBase64String(Util.Hash(File.ReadAllBytes(p))));
        }
        static void Same(Dictionary<string,string> before,string root) {
            var after=Mark(root);
            Is(before.Count==after.Count && before.All(p=>after[p.Key]==p.Value),"original bytes and timestamps");
        }
        static void Core() {
            var v=new Vault(Path.Combine(top,"history"));
            var scan=new Scanner(v.Home);
            string root=New("便携 目录");
            const string mod="def encode(data): return data\n";
            Put(root,"run.bat",Batch("one"));
            Put(root,"one/python.exe","not an executable");
            Put(root,"two/python.exe","not an executable");
            Put(root,"one/python312._pth","python312.zip\n.\n../app\n../site\n");
            Put(root,"two/python312._pth","python312.zip\n.\n../app\n");
            Put(root,"site/idna/__init__.py",mod);
            Put(root,"site/idna-3.10.dist-info/RECORD","idna/__init__.py,sha256="+Checksum(mod)+",30\n../bad.py,sha256="+Checksum("x")+",1\n");
            Put(root,"app/job.py","import idna\n");
            Put(root,"secrets.json","do-not-read");
            Put(root,".env","do-not-read");
            Put(root,"models/hidden.py","do-not-read");
            Put(root,"log/test.py","do-not-read");
            var original=Mark(root);
            var ok=scan.Read(root,null,off,null);
            Is(ok.Info.Start=="run.bat","find unique script");
            Is(ok.Get("run.bat").Launch.Python=="one/python.exe","script path");
            Is(Launcher.Trace(ok,ok.Info.Start).Roots.Contains("site"),"resolve path list");
            Is(ok.Receipts==1 && ok.Checked==1 && ok.Untrusted==1 && ok.Gaps.Count==0,"receipt bounded");
            Is(!ok.HasFile(".env")&&!ok.HasFile("secrets.json")&&!ok.HasFile("models/hidden.py")&&!ok.HasFile("log/test.py"),"private files excluded");
            Is(!Directory.Exists(v.Home) && v.List().Count==0,"no data on first read");
            var empty=v.Save(ok,"仅摘要",off);
            var hashOnly=v.Open(empty.Id);
            Is(hashOnly.Info.Clips==0 && hashOnly.Items.All(x=>x.Clip==null),"hash only default");
            Scanner.Keep(ok,off,null);
            var saved=v.Save(ok,"能用的版本",off);
            var reopened=new Vault(v.Home);
            var old=reopened.Open(saved.Id);
            Is(reopened.List().Count==2 && old.Info.Label=="能用的版本","persistence");
            Is(!Encoding.UTF8.GetString(File.ReadAllBytes(v.RecordPath(saved.Id))).Contains("能用的版本"),"protected");
            Is(old.Get("run.bat").Clip!=null && old.Get("site/idna/__init__.py").Clip==null,"clip boundaries");
            Same(original,root);
            Put(root,"run.bat",Batch("two"));
            Put(root,"site/idna/__init__.py",mod+"# unrelated\n");
            Put(root,"newflag.ini","on");
            Directory.CreateDirectory(Path.Combine(root,"empty"));
            var broken=scan.Read(root,"run.bat",off,null);
            var mark=Mark(root);
            var diff=Compare.Diff(old,broken);
            Is(diff.Count==4 && broken.Gaps.Count==1 && !broken.Gaps[0].Missing,"drift and empty directory");
            Is(Compare.Diff(hashOnly,broken).First(x=>x.Path=="run.bat").CanTry==false,"missing old bytes");
            Is(!diff.First(x=>x.Path=="site/idna/__init__.py").CanTry,"no unknown recovery");
            var single=Plan.Build(broken,diff.Where(x=>x.Path=="run.bat"));
            Is(single.Reason=="" && single.FromRecord==1,"select single component");
            string copy=Replica.Make(v,broken,single,off,null);
            Is(File.ReadAllText(Path.Combine(copy,"run.bat"))==Batch("one"),"launcher recovered");
            Is(File.ReadAllText(Path.Combine(copy,"site/idna/__init__.py"))==mod+"# unrelated\n","other changes kept");
            Is(!File.Exists(Path.Combine(copy,".env")) && !File.Exists(Path.Combine(copy,"secrets.json")),"replica policy");
            Same(mark,root);
            var cancel=new CancellationToken(true);
            Reject(()=>scan.Read(root,null,cancel,null),"cancel");
            Reject(()=>Replica.Make(v,broken,single,cancel,null),"cancel before copy");
            Put(root,"app/job.py","print(42)\n");
            Reject(()=>Replica.Make(v,broken,single,off,null),"stale data");
            Reject(()=>scan.Read(top,null,off,null),"data overlap");
            Reject(()=>Safe.Local(@"\\localhost\demo"),"network path");
            Reject(()=>v.Open(".."),"bad id");
            foreach(var key in new[]{"../run.bat","/job.py","NUL.txt","x/.. /z","x\\q","a:b","c//k","a.. ",".\\x","CON","foo/.","x\u202ey.py"})
                Is(!Safe.Relative(key),"unsafe path");
            v.Forget(saved);
            Is(v.List().Count==1 && File.Exists(v.RecordPath(empty.Id)),"forget only one record");
            string f=v.RecordPath(empty.Id);
            var bytes=File.ReadAllBytes(f);
            bytes[bytes.Length-10]^=2;
            File.WriteAllBytes(f,bytes);
            Reject(()=>v.Open(empty.Id),"corrupt record");
            var staleCard=v.Save(ok,"残留锁与损坏日志",off);
            string busyFile=Path.Combine(v.Home,staleCard.Id+".busy");
            File.WriteAllText(busyFile,"");
            var attemptItem=new Attempt {
                DirectoryName=DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-deadbeef",
                At=DateTime.UtcNow.Ticks,Count=1,Bytes=10,Changed=1,Replaced=1,Omitted=0,
                Paths=new[]{"run.bat"},Outcome=0,Input=0
            };
            v.RecordAttempt(staleCard,attemptItem,null);
            Is(!File.Exists(busyFile) && v.Attempts(staleCard.Id).Count==1,"stale busy file does not block locking");
            string journalFile=Path.Combine(v.Home,staleCard.Id+".esv");
            File.WriteAllBytes(journalFile,new byte[]{1,2,3,4});
            v.Forget(staleCard);
            Is(!File.Exists(v.RecordPath(staleCard.Id)) && !File.Exists(journalFile),"forget removes corrupt journal too");
            Console.WriteLine("Core OK: "+passed+" checks");
        }
        [STAThread]
        public static int Main(string[] args) {
            if(args.Length==1 && args[0]=="--load-fixture") {
                Console.WriteLine("ready");
                Console.ReadLine();
                return 0;
            }
            try {
                var parent=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"test-runs");
                Directory.CreateDirectory(parent);
                Safe.Check(parent);
                top=Path.Combine(parent,Guid.NewGuid().ToString("N"));
                Safe.NewDir(top);
                Core();
                More(args);
                Console.WriteLine("All OK: {0} checks. Lab {1}",passed,Path.GetFileName(top));
                return 0;
            } catch(Exception ex) { Console.WriteLine(ex);return 1; }
        }
        static partial void More(string[] args);
    }
}
