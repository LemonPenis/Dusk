using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace Dusk
{
    internal static class PaletteTests
    {
        static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("Palette: " + name);
        }

        static Color Solid(Color color)
        {
            using (Bitmap b = new Bitmap(12, 8))
            {
                using (Graphics g = Graphics.FromImage(b)) g.Clear(color);
                return Palette.Extract(b);
            }
        }

        // The source is a synthetic blue memory bitmap. Do not read the desktop.
        static void MemoryBlit()
        {
            using (var source = new Bitmap(240, 160, PixelFormat.Format32bppRgb))
            using (var target = new Bitmap(12, 8, PixelFormat.Format32bppRgb))
            {
                using (Graphics graphics = Graphics.FromImage(source))
                {
                    graphics.Clear(Color.Red);
                    graphics.FillRectangle(Brushes.Blue, 40, 20, 160, 120);
                }
                IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
                Check(dc != IntPtr.Zero, "memory DC");
                try
                {
                    IntPtr bitmap = source.GetHbitmap();
                    try
                    {
                        IntPtr old = SelectObject(dc, bitmap);
                        try
                        {
                            using (Graphics tiny = Graphics.FromImage(target))
                            {
                                IntPtr dest = tiny.GetHdc();
                                try { Check(Palette.Scale(dest, dc, new Rectangle(40,20,160,120)), "scale"); }
                                finally { tiny.ReleaseHdc(dest); }
                            }
                        }
                        finally { SelectObject(dc, old); }
                    }
                    finally { DeleteObject(bitmap); }
                }
                finally { DeleteDC(dc); }
                Check(Palette.Extract(target) == Solid(Color.Blue), "GDI thumbnail");
            }
        }

        internal static void Run()
        {
            Check(Solid(Color.FromArgb(11,4,1)).IsEmpty && Solid(Color.White).IsEmpty &&
                Solid(Color.FromArgb(245,226,231)).IsEmpty, "near-neutrals");
            using (Bitmap b = new Bitmap(12, 8))
            {
                b.SetPixel(1,1,Color.Red);
                Check(Palette.Extract(b).IsEmpty, "ignore tiny HUD");
                for (int y=0; y<8; y++)
                for (int x=0; x<12; x++) b.SetPixel(x,y,x<6 ? Color.Red : Color.Cyan);
                Check(Palette.Extract(b).IsEmpty,"balanced chroma");
            }
            Color warm = Solid(Color.OrangeRed), blue = Solid(Color.RoyalBlue);
            Check(warm.R > warm.G && warm.G > warm.B && warm.R < 50, "deep amber");
            Check(blue.B > blue.G && blue.G > blue.R && blue.B < 55, "deep blue");
            Color transition = Palette.Smooth(blue, warm);
            Check(blue.B > transition.B && transition.B > warm.B, "smooth change");
            Check(Palette.Smooth(warm,Color.FromArgb(warm.R-2,warm.G,warm.B)) == warm, "dead band");
            MemoryBlit();

            Rectangle bounds = new Rectangle(-1920,0,1920,1080);
            int calls = 0;
            using (var started = new ManualResetEvent(false))
            using (var finish = new ManualResetEvent(false))
            using (var palette = new Palette(delegate(Rectangle ignored)
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    started.Set();
                    finish.WaitOne(2000);
                    return blue;
                }
                return warm;
            }))
            {
                Check(palette.Sample(bounds, Color.Black) == Color.Black, "immediate fallback");
                Check(started.WaitOne(2000), "worker queued");
                palette.Reset();
                finish.Set();
                Check(SpinWait.SpinUntil(delegate
                {
                    Color c = palette.Sample(bounds, Color.Black);
                    Check(c != blue, "discard stale sample");
                    return c == warm;
                }, 2000), "fresh sample");
                for (int i=0; i<100; i++) palette.Sample(bounds,Color.Black);
                Check(calls == 2, "throttle");
                palette.Dispose();
                Check(palette.Sample(bounds, Color.Black) == Color.Black, "disposed");
            }
            Console.WriteLine("Palette: synthetic GDI, color, cancellation and throttling passed.");
        }

        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr src);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    }
}
