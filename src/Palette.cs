using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace Dusk
{
    // The caller opts in while a game is active. No background timer, UI callbacks,
    // full-resolution image, disk cache, or game-process access.
    internal sealed class Palette : IDisposable
    {
        const int Columns = 12, Rows = 8, Interval = 2000;
        readonly object gate = new object();
        readonly Stopwatch elapsed = Stopwatch.StartNew();
        readonly Func<Rectangle, Color> synthetic;
        Rectangle region;
        long generation, due;
        Color current;
        bool busy, disposed, missed;

        public Palette() { }
        internal Palette(Func<Rectangle, Color> source) { synthetic = source; }

        public Color Sample(Rectangle primary, Color fallback)
        {
            lock (gate)
            {
                if (disposed) return fallback;
                if (primary != region)
                {
                    Clear();
                    region = primary;
                }
                if (primary.Width < Columns * 2 || primary.Height < Rows * 2) return fallback;
                long now = elapsed.ElapsedMilliseconds;
                if (!busy && now >= due)
                {
                    due = now + Interval;
                    long token = generation;
                    busy = true;
                    try
                    {
                        IntPtr window = synthetic == null ? GetForegroundWindow() : IntPtr.Zero;
                        busy = ThreadPool.QueueUserWorkItem(delegate { Work(primary, token, window); });
                    }
                    catch (Exception) { busy = false; }
                }
                return current.IsEmpty ? fallback : current;
            }
        }

        void Work(Rectangle bounds, long token, IntPtr window)
        {
            Color result = Color.Empty;
            try
            {
                if (Cancelled(token)) return;
                result = synthetic == null ? Read(bounds, token, window) : synthetic(bounds);
            }
            catch (Exception) { /* A lost or protected surface is a missing sample. */ }
            finally
            {
                lock (gate)
                {
                    busy = false;
                    if (token == generation && !disposed)
                    {
                        // Ignore one flash/black frame. Sustained neutral content
                        // goes back to the caller's ordinary tint.
                        if (!result.IsEmpty || missed) current = Smooth(current, result);
                        missed = result.IsEmpty;
                        due = elapsed.ElapsedMilliseconds + Interval;
                    }
                }
            }
        }

        bool Cancelled(long token)
        {
            lock (gate) return token != generation || disposed;
        }

        void Clear()
        {
            ++generation;
            current = Color.Empty;
            due = 0;
            missed = false;
            region = Rectangle.Empty;
        }

        public void Reset() { lock (gate) Clear(); }
        public void Dispose() { lock (gate) { disposed = true; Clear(); } }

        internal static Color Smooth(Color from, Color to)
        {
            if (from.IsEmpty || to.IsEmpty) return to;
            int delta = Math.Max(Math.Abs(from.R - to.R),
                Math.Max(Math.Abs(from.G - to.G), Math.Abs(from.B - to.B)));
            if (delta <= 4) return from;
            return Color.FromArgb((from.R + to.R + 1) / 2, (from.G + to.G + 1) / 2,
                (from.B + to.B + 1) / 2);
        }

        // Average chromaticity, not luminance. Neutral pixels, black letterboxing
        // and tiny saturated HUD accents should not dictate the room colour.
        internal static Color Extract(Bitmap pixels)
        {
            double r = 0, g = 0, b = 0, weights = 0;
            int w = pixels.Width, h = pixels.Height;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Color c = pixels.GetPixel(x, y);
                int hi = Math.Max(c.R, Math.Max(c.G, c.B));
                int lo = Math.Min(c.R, Math.Min(c.G, c.B));
                int chroma = hi - lo;
                if (hi < 26 || chroma < 14 || chroma < hi * .12) continue;
                double k = Math.Min(1, chroma / 80.0) * Math.Min(1, chroma * 2.5 / hi);
                weights += k;
                r += (c.R - lo) * k / chroma;
                g += (c.G - lo) * k / chroma;
                b += (c.B - lo) * k / chroma;
            }
            if (weights < w * h * .08) return Color.Empty;
            double floor = Math.Min(r, Math.Min(g, b));
            double range = Math.Max(r, Math.Max(g, b)) - floor;
            if (range < weights * .22) return Color.Empty;
            double gain = Math.Min(1.55 / weights, 1.0 / range);
            return Color.FromArgb(3 + (int)((r - floor) * gain * 45 + .5),
                4 + (int)((g - floor) * gain * 32 + .5),
                6 + (int)((b - floor) * gain * 47 + .5));
        }

        Color Read(Rectangle source, long token, IntPtr window)
        {
            if (window == IntPtr.Zero) return Color.Empty;
            source.Inflate(-source.Width / 12, -source.Height / 12);
            using (var tiny = new Bitmap(Columns, Rows, PixelFormat.Format32bppRgb))
            {
                using (var graphics = Graphics.FromImage(tiny))
                {
                    IntPtr target = graphics.GetHdc();
                    try
                    {
                        IntPtr screen = GetDC(IntPtr.Zero);
                        if (screen == IntPtr.Zero) return Color.Empty;
                        try
                        {
                            if (Cancelled(token) || GetForegroundWindow() != window ||
                                !Scale(target, screen, source))
                                return Color.Empty;
                        }
                        finally { ReleaseDC(IntPtr.Zero, screen); }
                    }
                    finally { graphics.ReleaseHdc(target); }
                }
                if (Cancelled(token) || GetForegroundWindow() != window) return Color.Empty;
                return Extract(tiny);
            }
        }

        // COLORONCOLOR discards intervening rows and columns. Only the
        // 12 x 8 sample grid is copied into the application-owned buffer.
        internal static bool Scale(IntPtr target, IntPtr sourceDC, Rectangle source)
        {
            return SetStretchBltMode(target, 3) != 0 &&
                StretchBlt(target, 0, 0, Columns, Rows, sourceDC, source.X, source.Y,
                    source.Width, source.Height, 0x00CC0020);
        }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w,
            int h, IntPtr src, int sx, int sy, int sw, int sh, int rasterOperation);
    }
}
