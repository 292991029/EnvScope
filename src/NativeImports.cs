using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace EnvScope
{
    // Read only the ordinary PE import directory. Do not load the image or resolve system paths.
    // Offsets refer to this same open, read-only stream. No export names, symbols or code are read.
    internal static class NativeImports
    {
        public static bool Image(string path) {
            return Util.Ends(path,".exe")||Util.Ends(path,".dll")||Util.Ends(path,".pyd");
        }
        static ushort U16(byte[] b,int i) { return BitConverter.ToUInt16(b,i); }
        static uint U32(byte[] b,int i) { return BitConverter.ToUInt32(b,i); }
        static byte[] Read(Stream stream,long offset,int size) {
            if(offset<0 || size<0 || size>16384 || offset>stream.Length-size)return null;
            stream.Position=offset;
            var block=new byte[size];
            int done=0;
            while(done<size) {
                int n=stream.Read(block,done,size-done);
                if(n<=0)return null;
                done+=n;
            }
            return block;
        }
        static byte[] Data(Stream s,byte[] sections,long rva,int limit) {
            if(rva<=0)return null;
            for(int i=0;i<sections.Length;i+=40) {
                long offset=rva-U32(sections,i+12);
                long left=U32(sections,i+16)-offset;
                if(offset>=0 && left>0)return Read(s,U32(sections,i+20)+offset,(int)Math.Min(limit,left));
            }
            return null;
        }
        public static string[] ReadNames(Stream stream) {
            try {
                byte[] dos=Read(stream,0,64);
                if(dos==null || U16(dos,0)!=0x5a4d)return null;
                long pe=U32(dos,60);
                if(pe<64 || pe>1048576)return null;
                byte[] header=Read(stream,pe,24);
                if(header==null || U32(header,0)!=0x4550)return null;
                int count=U16(header,6),size=U16(header,20);
                if(count<1||count>96||size<112||size>4096)return null;
                byte[] opt=Read(stream,pe+24,size);
                if(opt==null)return null;
                int dirs=U16(opt,0)==0x20b?112:U16(opt,0)==0x10b?96:0;
                if(dirs==0||size<dirs+16||U32(opt,dirs-4)<2)return null;
                long rva=U32(opt,dirs+8),length=U32(opt,dirs+12);
                if(rva==0 || length<20)return null;
                var sections=Read(stream,pe+24+size,count*40);
                if(sections==null)return null;
                var descriptors=Data(stream,sections,rva,(int)Math.Min(length,20*257));
                if(descriptors==null)return null;
                var names=new HashSet<string>(Util.Equal);
                for(int i=0;i+20<=descriptors.Length;i+=20) {
                    long addr=U32(descriptors,i+12);
                    if(addr==0) {
                        for(int j=0;j<20;j++)if(descriptors[i+j]!=0)return null;
                        return names.Count==0?null:names.ToArray();
                    }
                    byte[] raw=Data(stream,sections,addr,201);
                    int end=raw==null?-1:Array.IndexOf(raw,(byte)0);
                    if(end<1)return null;
                    bool ascii=true;
                    for(int j=0;j<end;j++)if(raw[j]<32||raw[j]>126)ascii=false;
                    if(!ascii)continue;
                    string leaf=Encoding.ASCII.GetString(raw,0,end);
                    if(Safe.Name(leaf) && Util.Ends(leaf,".dll") && !Util.Begins(leaf,"api-ms-") &&
                       !Util.Begins(leaf,"ext-ms-"))names.Add(leaf);
                }
                return descriptors.Length==length && length%20==0 && names.Count>0?names.ToArray():null;
            } finally {stream.Position=0;}
        }

        public const int MaxImages=1536;
    }
}
