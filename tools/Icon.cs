using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

class MakeIcon
{
    static Color C(string hex) { return ColorTranslator.FromHtml("#"+hex); }
    static byte[] Render(int s) {
        using (var b=new Bitmap(s,s,PixelFormat.Format32bppArgb))
        using (var g=Graphics.FromImage(b))
        using (var bg=new LinearGradientBrush(new Point(0,0),new Point(75,100),C("9980ff"),C("5031bc")))
        using (var path=new GraphicsPath())
        using (var moon=new GraphicsPath())
        using (var ms=new MemoryStream()){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(s/100f,s/100f);
            for(int i=0;i<4;i++)path.AddArc((i==1||i==2)?52:2,i>1?52:2,46,46,-180+i*90,90);
            path.CloseFigure();
            g.FillPath(bg,path);
            moon.AddBezier(52,18,7,19,8,80,49,82);
            moon.AddBezier(49,82,67,83,80,71,83,56);
            moon.AddBezier(83,56,58,69,34,40,52,18);
            g.FillPath(Brushes.White,moon);
            var p=new PointF[]{new PointF(69,18),new PointF(73,30),new PointF(85,34),new PointF(73,38),new PointF(69,50),new PointF(65,38),new PointF(53,34),new PointF(65,30)};
            using(var star=new SolidBrush(C("ffdf99")))g.FillPolygon(star,p);
            b.Save(ms,ImageFormat.Png);
            return ms.ToArray();
        }
    }
    static void Main(string[] args) {
        int[] dims={16,20,24,32,40,48,64,128,256};
        var frames=Array.ConvertAll(dims,Render);
        using(var writer=new BinaryWriter(File.Create(args[0]))) {
            writer.Write((short)0);writer.Write((short)1);writer.Write((short)dims.Length);
            int offset=6+dims.Length*16;
            for(int i=0;i<dims.Length;i++){
                writer.Write((byte)dims[i]);writer.Write((byte)dims[i]);writer.Write((short)0);
                writer.Write((short)1);writer.Write((short)32);writer.Write(frames[i].Length);writer.Write(offset);
                offset+=frames[i].Length;
            }
            foreach(var frame in frames)writer.Write(frame);
        }
    }
}
