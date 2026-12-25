using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;

namespace EnvScope
{
    // A deliberately small subset of the Python packaging specifications. Do not try to
    // resolve markers, prereleases, arbitrary equality, or URLs against this process.
    internal static class ReleaseNumber
    {
        static readonly Regex Number=new Regex(@"\A[0-9]{1,9}(?:\.[0-9]{1,9}){0,11}\z",
            RegexOptions.CultureInvariant);
        static readonly Regex Local=new Regex(@"\A[A-Za-z0-9]+(?:[-_.][A-Za-z0-9]+)*\z",
            RegexOptions.CultureInvariant);
        static readonly string[] Ops={"~=","==","!=",">=","<=",">","<"};
        static int[] Parts(string source) {
            if(!Number.IsMatch(source))return null;
            string[] list=source.Split('.');
            int[] result=new int[list.Length];
            for(int i=0;i<list.Length;i++)result[i]=Int32.Parse(list[i],CultureInfo.InvariantCulture);
            return result;
        }
        static int[] Installed(string value) {
            if(String.IsNullOrEmpty(value)||value.Length>96)return null;
            int plus=value.IndexOf('+');
            if(plus<0)return Parts(value);
            if(!Local.IsMatch(value.Substring(plus+1)))return null;
            return Parts(value.Substring(0,plus));
        }
        public static bool Supported(string value) { return Installed(value)!=null; }
        static int Compare(int[] left,int[] right,int n) {
            for(int i=0;i<n;i++) {
                int a=i<left.Length?left[i]:0;
                int b=i<right.Length?right[i]:0;
                if(a!=b)return a.CompareTo(b);
            }
            return 0;
        }
        // All clauses are validated even after a mismatch. Unsupported input is never a conflict.
        public static bool Check(string value,string spec,out bool meets) {
            meets=false;
            int[] got=Installed(value);
            if(got==null || String.IsNullOrWhiteSpace(spec) || spec.Length>256)return false;
            string[] terms=spec.Split(',');
            if(terms.Length>12)return false;
            bool ok=true;
            foreach(string term in terms) {
                string t=term.Trim(' ','\t');
                string op=Ops.FirstOrDefault(x=>t.StartsWith(x,StringComparison.Ordinal));
                if(op==null)return false;
                string rel=t.Substring(op.Length).TrimStart(' ','\t');
                bool prefix=rel.EndsWith(".*",StringComparison.Ordinal);
                if(prefix) {
                    if(op!="=="&&op!="!=")return false;
                    rel=rel.Substring(0,rel.Length-2);
                }
                int[] want=Parts(rel);
                if(want==null)return false;
                int diff=Compare(got,want,prefix?want.Length:Math.Max(got.Length,want.Length));
                switch(op) {
                    case "~=":
                        if(want.Length<2)return false;
                        ok &= diff>=0 && Compare(got,want,want.Length-1)==0;
                        break;
                    case "==":ok &= diff==0;break;
                    case "!=":ok &= diff!=0;break;
                    case ">=":ok &= diff>=0;break;
                    case "<=":ok &= diff<=0;break;
                    case ">":ok &= diff>0;break;
                    case "<":ok &= diff<0;break;
                    default:return false;
                }
            }
            meets=ok;return true;
        }
    }

    [DataContract]
    internal sealed class Requirement
    {
        [DataMember] public string Name;
        [DataMember] public string Range;
        public bool Valid() {
            bool ignored;
            return PackageHeader.GoodName(Name) && ReleaseNumber.Check("0",Range,out ignored);
        }
    }

    // Keep only recognized release identifiers and unconditional numeric requirements.
    // No direct URL, marker expression, free text, author email, or original header is saved.
    [DataContract]
    internal sealed class PackageHeader
    {
        public const int MaxFile=512*1024, MaxHeader=65536, TotalBytes=16*1024*1024;
        public const int MaxPackages=4096, MaxRules=12000, PerPackage=128;
        [DataMember] public string Name;
        [DataMember] public string Version;
        [DataMember] public Requirement[] Requires;
        [DataMember] public int Ignored;
        static readonly Regex Project=new Regex(@"\A[A-Za-z0-9](?:[A-Za-z0-9._-]{0,126}[A-Za-z0-9])?\z",RegexOptions.CultureInvariant);
        static readonly Regex KeyChars=new Regex(@"[-_.]+",RegexOptions.CultureInvariant);
        static readonly Regex SupportedFormat=new Regex(@"\A(?:1\.2|2\.[0-5])\z",RegexOptions.CultureInvariant);
        public static bool GoodName(string name) {return name!=null&&Project.IsMatch(name);}
        public static string Key(string name) {return KeyChars.Replace(name,"-").ToLowerInvariant();}
        public static bool IsHeader(string path) {return Util.Ends(path,".dist-info/METADATA");}
        public bool Valid(Entry file) {
            if(file.Dir||file.Hash==null||file.Size>MaxFile||!IsHeader(file.Path)||!GoodName(Name)||
               !ReleaseNumber.Supported(Version)||Requires==null||Requires.Length>PerPackage||Ignored<0||Ignored>MaxHeader)return false;
            var label=Receipts.Owner(Util.Parent(file.Path));
            if(label==null)return false;
            string[] fields=label.Split(' ');
            return fields.Length==2 && Key(fields[0])==Key(Name) && Util.Equal.Equals(Version,fields[1]) &&
                Requires.All(q=>q!=null&&q.Valid());
        }
        static Requirement ParseRule(string value) {
            if(value.Length>400 || value.IndexOfAny(new[]{';','@','[',']'})>=0)return null;
            int p=value.IndexOfAny(new[]{' ','\t','(','<','>','=','!','~'});
            if(p<=0)return null;
            string range=value.Substring(p).Trim(' ','\t');
            if(range.Length>=2&&range[0]=='('&&range[range.Length-1]==')')
                range=range.Substring(1,range.Length-2).Trim(' ','\t');
            var req=new Requirement{Name=value.Substring(0,p),Range=range};
            return req.Valid()?req:null;
        }
        static string HeaderText(byte[] source) {
            if(source==null||source.Length==0||source.Length>MaxFile)return null;
            int n=Math.Min(MaxHeader,source.Length),count=-1;
            for(int i=0;i<n;i++) {
                if(source[i]==0)return null;
                if(source[i]!=10)continue;
                if((i+1<n&&source[i+1]==10)||(i+2<n&&source[i+1]==13&&source[i+2]==10)) {
                    count=i+1;break;
                }
            }
            if(count<0&&source.Length>MaxHeader)return null;
            try {return Util.Strict.GetString(source,0,count<0?source.Length:count).TrimStart('\ufeff');}
            catch(DecoderFallbackException) {return null;}
        }
        public static PackageHeader Parse(Entry entry,byte[] bytes,int available) {
            var text=HeaderText(bytes);
            if(text==null || available<0)return null;
            string name=null,version=null,format=null;
            var terms=new List<Requirement>();
            int ignored=0;
            using(var reader=new StringReader(text)) {
                string line;
                while((line=reader.ReadLine())!=null) {
                    if(line.Length==0)break;
                    if(line.Length>8192 || Char.IsWhiteSpace(line[0]))return null;
                    int colon=line.IndexOf(':');
                    if(colon<=0)return null;
                    string field=line.Substring(0,colon);
                    if(field!=field.Trim())return null;
                    string value=line.Substring(colon+1).Trim(' ','\t');
                    // Folded headers such as a long license must not hide following fields.
                    while(reader.Peek()==' '||reader.Peek()=='\t') {
                        string next=reader.ReadLine().Trim(' ','\t');
                        if(next.Length+value.Length+1>8192)return null;
                        value+=" "+next;
                    }
                    if(Util.Equal.Equals(field,"Name")) {
                        if(name!=null)return null;
                        name=value;
                    } else if(Util.Equal.Equals(field,"Version")) {
                        if(version!=null)return null;
                        version=value;
                    } else if(Util.Equal.Equals(field,"Metadata-Version")) {
                        if(format!=null)return null;
                        format=value;
                    } else if(Util.Equal.Equals(field,"Requires-Dist")) {
                        if(terms.Count>=PerPackage || terms.Count>=available) {ignored++;continue;}
                        var req=ParseRule(value);
                        if(req==null)ignored++;
                        else terms.Add(req);
                    }
                }
            }
            if(format==null||!SupportedFormat.IsMatch(format))return null;
            var header=new PackageHeader{Name=name,Version=version,Requires=terms.ToArray(),Ignored=ignored};
            return header.Valid(entry)?header:null;
        }
    }
}
