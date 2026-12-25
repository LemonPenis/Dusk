using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Dusk
{
    internal static class OverlayTests
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
        }

        static void Near(double actual, double expected)
        {
            Check(Math.Abs(actual - expected) <= 1e-7, actual + " should equal " + expected);
        }

        static OverlaySpec Make(string shape, string edge)
        {
            return new OverlaySpec
            {
                Id = "test", Shape = shape, Edge = edge,
                Tint = Color.FromArgb(22, 35, 51), Shade = 60, Extra = 55,
                Bounds = new Rectangle(-1600, -90, 1600, 1200)
            };
        }

        static void Shapes()
        {
            OverlaySpec s = Make("radial", "left");
            Near(OverlayManager.OpacityAt(s, .5, .5), .6);
            Near(OverlayManager.OpacityAt(s, 0, 0), .82);
            Near(OverlayManager.OpacityAt(s, 1, 1), .82);
            s.Shape = "flat";
            Near(OverlayManager.OpacityAt(s, 1, 1), .60);
            s.Shape = "seam";
            foreach (string edge in new[] { "top", "bottom", "right", "left" })
            {
                s.Edge = edge;
                double x = edge == "left" ? 0 : edge == "right" ? 1 : .5;
                double y = edge == "top" ? 0 : edge == "bottom" ? 1 : .5;
                Near(OverlayManager.OpacityAt(s, x, y), .82);
                Near(OverlayManager.OpacityAt(s, 1 - x, 1 - y), .60);
            }
            s.Extra = 198;
            Near(OverlayManager.OpacityAt(s, -5, 0), 1);
            s.Shade = 158;
            Near(OverlayManager.OpacityAt(s, 1, 1), .95);
            s.Shade = -20; s.Extra = -5;
            Near(OverlayManager.OpacityAt(s, 0, 0), 0);
        }

        static void Keep()
        {
            OverlaySpec s = Make("flat", "left"), old = s.Snapshot();
            Check(old.SamePaint(s), "empty cutout");
            s.Bounds = new Rectangle(-1601, 0, 1601, 901);
            s.Keep = new RectangleF(.25f, .25f, .5f, .5f);
            Check(!old.SamePaint(s) && old.Keep.IsEmpty && s.SamePaint(s.Snapshot()), "cutout invalidation");
            Near(OverlayManager.OpacityAt(s, .25, .25), 0);
            Near(OverlayManager.OpacityAt(s, .75, .75), 0);
            Near(OverlayManager.OpacityAt(s, .5, .5), 0);
            Near(OverlayManager.OpacityAt(s, .25 - 4.0 / 1600, .5), .3);
            Near(OverlayManager.OpacityAt(s, .5, .75 + 4.0 / 900), .3);
            Near(OverlayManager.OpacityAt(s, .25 - 8.0 / 1600, .5), .6);
            Near(OverlayManager.OpacityAt(s, 1, 1), .6);
            s.Keep = new RectangleF(4, 4, .1f, .1f);
            Near(OverlayManager.OpacityAt(s, 1, 1), .6);
            s.Keep = new RectangleF(.5f, .5f, 0, .2f);
            Near(OverlayManager.OpacityAt(s, .5, .5), .6);
        }

        static void Pixels(int w, int h, params RectangleF[] regions)
        {
            var surface = new OverlayManager.Raster(w, h);
            int size = w * h * 4;
            IntPtr buffer = Marshal.AllocHGlobal(size + 8);
            try
            {
                IntPtr first = IntPtr.Add(buffer, 4);
                Marshal.WriteInt32(buffer, 0x12345678);
                Marshal.WriteInt32(buffer, size + 4, 0x76543210);
                foreach (string effect in new[] { "radial", "flat", "left", "top", "right", "bottom" })
                {
                    OverlaySpec s = Make(effect == "radial" || effect == "flat" ? effect : "seam", effect);
                    s.Bounds = new Rectangle(-w, -47, w, h);
                    foreach (RectangleF area in regions)
                    foreach (int shade in new[] { 0, 51, 95 })
                    {
                        s.Shade = shade;
                        s.Extra = shade == 95 ? 100 : 55;
                        s.Keep = area;
                        surface.Draw(s, first);
                        Check(Marshal.ReadInt32(buffer) == 0x12345678, "underrun");
                        Check(Marshal.ReadInt32(buffer, size + 4) == 0x76543210, "overrun");
                        for (int j = 0; j < h; ++j)
                        for (int i = 0; i < w; ++i)
                        {
                            int v = Marshal.ReadInt32(first, 4 * (w * j + i));
                            var pixel = Color.FromArgb(v);
                            double x = w == 1 ? .5 : i / (w - 1.0);
                            double y = h == 1 ? .5 : j / (h - 1.0);
                            double ideal = 255 * OverlayManager.OpacityAt(s, x, y);
                            if (!area.IsEmpty && x >= area.Left && x <= area.Right && y >= area.Top && y <= area.Bottom)
                                Check(v == 0, "kept pixel should be fully transparent");
                            Check(Math.Abs(pixel.A - ideal) < 1.1, "unexpected rendered opacity");
                            Check(Math.Abs(pixel.B - s.Tint.B * pixel.A / 255.0) <= .5 &&
                                Math.Abs(pixel.R - s.Tint.R * pixel.A / 255.0) <= .5 &&
                                Math.Abs(pixel.G - s.Tint.G * pixel.A / 255.0) <= .5, "premultiply");
                        }
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        static void Fades()
        {
            var f = new OverlayManager.Fade();
            Near(f.Level(0), 0);
            f.Set(true, 400, 0);
            f.Set(true, 400, 150);
            Near(f.Level(200), .5);
            f.Set(false, 400, 200);
            Near(f.Level(200), .5);
            Near(f.Level(300), .25);
            Near(f.Level(400), 0);
            f.Set(true, 0, 400);
            Near(f.Level(400), 1);
            f.Set(false, 0, 400);
            Near(f.Level(400), 0);
        }

        static void Benchmark()
        {
            const int width = 3840, height = 2160;
            OverlaySpec s = Make("radial", "left");
            s.Bounds = new Rectangle(-width, 0, width, height);
            var surface = new OverlayManager.Raster(width, height);
            IntPtr buffer = Marshal.AllocHGlobal(width * height * 4);
            try
            {
                foreach (var area in new[] { RectangleF.Empty, new RectangleF(.15f, .2f, .55f, .61f) })
                {
                    s.Keep = area;
                    surface.Draw(s, buffer);
                    Stopwatch t = Stopwatch.StartNew();
                    for (int i = 0; i < 10; ++i) { s.Shade = i + 40; surface.Draw(s, buffer); }
                    Console.WriteLine("UHD CPU raster time: {0:F2} ms/paint (10 edits, no DWM, Keep={1})",
                        t.Elapsed.TotalMilliseconds / 10, !area.IsEmpty);
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int flags);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("user32.dll")] static extern bool EnumThreadWindows(int thread, EnumCallback callback, IntPtr p);
        [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
        delegate bool EnumCallback(IntPtr hwnd, IntPtr p);

        static IntPtr FindWindow(OverlayManager m)
        {
            IntPtr found = IntPtr.Zero;
            EnumThreadWindows(GetCurrentThreadId(), delegate(IntPtr hwnd, IntPtr p)
            {
                if (m.Owns(hwnd)) found = hwnd;
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static void Pump(int ms)
        {
            Stopwatch s = Stopwatch.StartNew();
            do { Application.DoEvents(); Thread.Sleep(3); } while (s.ElapsedMilliseconds < ms);
        }

        static bool Above(IntPtr top, IntPtr bottom)
        {
            for (int i = 0; i < 64 && bottom != IntPtr.Zero; ++i)
            {
                bottom = GetWindow(bottom, 3);
                if (bottom == top) return true;
            }
            return false;
        }

        static IEnumerable<OverlaySpec> Reenter(OverlayManager m, OverlaySpec s, bool dispose)
        {
            yield return s;
            if (dispose) m.Dispose();
            else m.Clear();
            yield return s;
        }

        // Optional integration test. Only tiny windows outside the virtual desktop.
        static void Native()
        {
            var s = Make("radial", "left");
            Rectangle desktop = SystemInformation.VirtualScreen;
            s.Bounds = new Rectangle(desktop.Left - 256, desktop.Top - 320, 17, 13);
            using (var m = new OverlayManager())
            {
                IntPtr active = GetForegroundWindow();
                m.Apply(new[] { s }, 0);
                Check(m.LastError == null, m.LastError);
                IntPtr w = FindWindow(m);
                Check(w != IntPtr.Zero, "overlay creation");
                const int flags = 0x080800a8;
                Check((GetWindowLong(w, -20) & flags) == flags, "tool window, layered, no activate, click-through, topmost");
                Check(GetForegroundWindow() == active, "changed foreground");
                m.Apply(new[] { s }, 0);
                Check(FindWindow(m) == w, "same target recreated");
                using (var other = new OverlayManager())
                {
                    other.Apply(new[] { s }, 0);
                    IntPtr occluder = FindWindow(other);
                    Check(occluder != IntPtr.Zero && Above(occluder, w), "prepare topmost overlap");
                    Pump(2100);
                    IntPtr before = GetForegroundWindow();
                    m.Apply(new[] { s }, 0);
                    Check(Above(w, occluder) && FindWindow(m) == w, "restore after topmost overlap");
                    Check(GetForegroundWindow() == before, "lost focus after overlap");
                    other.Apply(new[] { s }, 0);
                    Check(Above(occluder, w), "create repeat overlap");
                    m.Apply(new[] { s }, 0);
                    Check(Above(occluder, w), "must not repeatedly force z-order");
                }
                s.Shape = "seam";
                s.Keep = new RectangleF(.25f, .25f, .5f, .5f);
                s.Tint = Color.FromArgb(10, 5, 0);
                m.Apply(new[] { s }, 100);
                Pump(50);
                m.Apply(null, 90);
                Pump(30);
                m.Apply(new[] { s }, 90);
                Pump(130);
                Check(FindWindow(m) == w, "interrupted fade did not resume");
                m.Apply(null, 50);
                Pump(140);
                Check(FindWindow(m) == IntPtr.Zero, "fade out did not remove window");
                IntPtr process = GetCurrentProcess();
                int objects = GetGuiResources(process, 0);
                for (int i = 0; i < 50; ++i)
                {
                    m.Apply(new[] { s }, 0);
                    Check(m.LastError == null && FindWindow(m) != IntPtr.Zero, "create/release");
                    m.Clear();
                }
                Check(GetGuiResources(process, 0) <= objects + 1, "GDI leak");
                Check(FindWindow(m) == IntPtr.Zero, "clear");
                m.Apply(new[] { s }, 0);
                m.Apply(Reenter(m, s, false), 0);
                Check(FindWindow(m) == IntPtr.Zero, "nested clear");
                m.Apply(new[] { s }, 0);
                var invalid = s.Snapshot();
                invalid.Id = "impossible";
                invalid.Bounds = new Rectangle(0, 0, 100000, 100000);
                m.Apply(new[] { s, invalid }, 0);
                Check(!String.IsNullOrEmpty(m.LastError) && FindWindow(m) == IntPtr.Zero, "fail open");
                m.Clear();
                m.Apply(new[] { s }, 0);
                m.Apply(Reenter(m, s, true), 0);
                m.Clear();
                m.Dispose();
                Check(FindWindow(m) == IntPtr.Zero, "nested dispose");
            }
            Console.WriteLine("Native window and GDI tests passed");
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                Shapes(); Fades(); Keep();
                var regions = new[] { RectangleF.Empty, new RectangleF(.1f, .25f, .42f, .45f),
                    new RectangleF(0, 0, 1, 1), new RectangleF(-.1f, .69f, .33f, .4f),
                    new RectangleF(.381f, .582f, .0001f, .0003f), RectangleF.Empty };
                Pixels(1, 1, regions); Pixels(17, 31, regions); Pixels(176, 95, regions);
                Pixels(640, 361, RectangleF.Empty, regions[1]);
                Console.WriteLine("Overlay shape, pixel, tint, cutout and fade tests passed");
                if (Array.IndexOf(args, "--benchmark") >= 0) Benchmark();
                if (Array.IndexOf(args, "--native") >= 0) Native();
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
