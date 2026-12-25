using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;

// A corner of a folder containing a small clock. Render all sizes directly from vector primitives.
internal static class IconMaker
{
    static GraphicsPath Rounded(RectangleF r,float radius) {
        var path=new GraphicsPath();
        var d=radius*2;
        path.AddArc(r.X,r.Y,d,d,180,90);
        path.AddArc(r.Right-d,r.Y,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
        path.AddArc(r.X,r.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }
    static byte[] Draw(int n) {
        using(var image=new Bitmap(n,n,PixelFormat.Format32bppArgb))
        using(var g=Graphics.FromImage(image))
        using(var bg=new SolidBrush(Color.FromArgb(9,97,86)))
        using(var face=new SolidBrush(Color.FromArgb(175,242,208)))
        using(var pen=new Pen(Color.FromArgb(9,83,76),2.3f))
        using(var path=Rounded(new RectangleF(0.4f,0.4f,39.2f,39.2f),10)) {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(n/40f,n/40f);
            g.FillPath(bg,path);
            using(var flap=Rounded(new RectangleF(7,9,13,10),2.5f))g.FillPath(face,flap);
            using(var body=Rounded(new RectangleF(7,12,25,18),3))g.FillPath(Brushes.White,body);
            g.FillEllipse(bg,15,15,20,20);
            g.FillEllipse(face,17,17,16,16);
            pen.StartCap=LineCap.Round;
            pen.EndCap=LineCap.Round;
            pen.LineJoin=LineJoin.Round;
            g.DrawLines(pen,new[]{new PointF(25,20.6f),new PointF(25,25.1f),new PointF(28.1f,26.8f)});
            using(var ms=new MemoryStream()) {
                image.Save(ms,ImageFormat.Png);return ms.ToArray();
            }
        }
    }
    public static void Main(string[] args) {
        int[] sizes={16,20,24,32,40,48,64,128,256};
        var blocks=sizes.Select(Draw).ToArray();
        using(var w=new BinaryWriter(File.Create(args[0]))) {
            w.Write((ushort)0);w.Write((ushort)1);w.Write((ushort)sizes.Length);
            int offset=6+16*sizes.Length;
            for(int i=0;i<sizes.Length;i++) {
                w.Write((byte)sizes[i]);w.Write((byte)sizes[i]);w.Write((ushort)0);
                w.Write((ushort)1);w.Write((ushort)32);
                w.Write(blocks[i].Length);w.Write(offset);
                offset+=blocks[i].Length;
            }
            foreach(var item in blocks)w.Write(item);
        }
    }
}
