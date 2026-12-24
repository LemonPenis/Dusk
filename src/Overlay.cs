using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Dusk
{
    internal sealed class OverlaySpec
    {
        public string Id;
        public Rectangle Bounds;
        public string Shape;
        public string Edge;
        public int Shade, Extra;
        public Color Tint;
        public RectangleF Keep = RectangleF.Empty;

        internal OverlaySpec Snapshot()
        {
            return (OverlaySpec)MemberwiseClone();
        }

        internal bool SamePaint(OverlaySpec other)
        {
            return Shade == other.Shade && Extra == other.Extra && Shape == other.Shape &&
                   Edge == other.Edge && Tint.ToArgb() == other.Tint.ToArgb() && Keep == other.Keep;
        }
    }

    // All native windows, their backing stores and the timer belong to the UI thread.
    // Each display has its own window so the primary display is never covered by a
    // mostly-transparent virtual desktop sized surface.
    internal sealed class OverlayManager : IDisposable
    {
        readonly Dictionary<string, Layer> layers =
            new Dictionary<string, Layer>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, OverlaySpec> desired =
            new Dictionary<string, OverlaySpec>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> expired = new List<string>();
        readonly Stopwatch time = Stopwatch.StartNew();
        readonly Timer timer = new Timer { Interval = 15 };
        bool busy, clearRequested, disposed;
        long retryAfter;
        public string LastError { get; private set; }

        public OverlayManager()
        {
            timer.Tick += Tick;
        }

        public bool Owns(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            foreach (Layer layer in layers.Values)
                if (layer.Window == hwnd) return true;
            return false;
        }

        public void Apply(IEnumerable<OverlaySpec> targets, int fadeMs)
        {
            if (disposed || busy) return;
            long now = time.ElapsedMilliseconds;
            if (now < retryAfter) return;
            busy = true;
            try
            {
                fadeMs = Math.Max(0, Math.Min(10000, fadeMs));
                if (targets != null)
                {
                    foreach (OverlaySpec s in targets)
                    {
                        if (clearRequested) return;
                        if (s == null || String.IsNullOrWhiteSpace(s.Id) ||
                            s.Bounds.Width <= 0 || s.Bounds.Height <= 0) continue;
                        if (s.Shade <= 0 && (s.Extra <= 0 || (s.Shape != "radial" && s.Shape != "seam")))
                            continue;
                        desired[s.Id] = s;
                    }
                }
                expired.Clear();
                foreach (KeyValuePair<string, Layer> pair in layers)
                {
                    OverlaySpec next;
                    bool wanted = desired.TryGetValue(pair.Key, out next);
                    // A moved window (e.g. after hot-unplug) may now cover the primary
                    // display. Never leave it visible during a fade-out.
                    if ((wanted && next.Bounds != pair.Value.Spec.Bounds) || !pair.Value.InPlace())
                        expired.Add(pair.Key);
                    else if (!wanted)
                        pair.Value.SetVisible(false, fadeMs, now);
                }
                RemoveExpired();
                foreach (KeyValuePair<string, OverlaySpec> pair in desired)
                {
                    if (clearRequested) return;
                    Layer layer;
                    if (!layers.TryGetValue(pair.Key, out layer))
                    {
                        layer = new Layer(pair.Value);
                        try { layers.Add(pair.Key, layer); }
                        catch { layer.Dispose(); throw; }
                    }
                    layer.RepaintIfChanged(pair.Value);
                    layer.SetVisible(true, fadeMs, now);
                }
                LastError = null;
                Pump();
            }
            catch (Exception ex) { FailOpen(ex); }
            finally { desired.Clear(); Finish(); }
        }

        void Tick(object sender, EventArgs e)
        {
            if (disposed || busy) return;
            busy = true;
            try { Pump(); }
            catch (Exception ex) { FailOpen(ex); }
            finally { Finish(); }
        }

        void Pump()
        {
            bool pending = false;
            long now = time.ElapsedMilliseconds;
            expired.Clear();
            foreach (KeyValuePair<string, Layer> pair in layers)
            {
                if (clearRequested) return;
                if (!pair.Value.Advance(now)) expired.Add(pair.Key);
                else if (pair.Value.Pending) pending = true;
            }
            RemoveExpired();
            // No heartbeat or repaints while a static mask is showing.
            timer.Enabled = pending;
        }

        void RemoveExpired()
        {
            foreach (string key in expired)
            {
                layers[key].Dispose();
                layers.Remove(key);
            }
            expired.Clear();
        }

        void FailOpen(Exception ex)
        {
            clearRequested = true;
            LastError = ex.Message;
            retryAfter = time.ElapsedMilliseconds + 2000;
        }

        // User32 can dispatch synchronous notifications during a window operation.
        // Honour a nested Clear/Dispose before returning to the message loop, without
        // invalidating the enumeration or deleting a DIB in the middle of a blit.
        void Finish()
        {
            try
            {
                if (!clearRequested) return;
                timer.Stop();
                foreach (Layer layer in layers.Values) layer.Dispose();
                layers.Clear();
                expired.Clear();
                if (disposed) timer.Dispose();
            }
            finally { clearRequested = busy = false; }
        }

        void Stop(bool close)
        {
            if (disposed) return;
            clearRequested = true;
            disposed = close;
            retryAfter = 0;
            LastError = null;
            if (busy) return;
            busy = true;
            Finish();
        }

        public void Clear() { Stop(false); }
        public void Dispose() { Stop(true); }

        static double Unit(double n) { return Math.Max(0, Math.Min(1, n)); }

        static double RadiusX(double x) { double n = (x - .5) / .59; return n * n; }
        static double RadiusY(double y) { double n = (y - .5) / .61; return n * n; }

        static double Radial(double squaredRadius)
        {
            double t = Unit((Math.Sqrt(squaredRadius) - .2) / .8);
            double smooth = t * t * (3 - 2 * t);
            return smooth * (.5 + .5 * smooth);
        }

        static double Seam(double distance)
        {
            double t = Unit(distance / .59);
            return (1 - t) * (1 - t) * (1 + .85 * t);
        }

        static double Combined(OverlaySpec s, double edgeWeight)
        {
            double shade = Math.Min(.95, Unit(s.Shade * .01));
            return shade + (1 - shade) * Unit(s.Extra * .01) * edgeWeight;
        }

        // The base mask must remain independent of the cutout. Horizontal/vertical
        // gradients reuse the same sampled line all the way across the display.
        static double BaseOpacity(OverlaySpec spec, double x, double y)
        {
            double k = 0;
            if (spec.Shape == "radial")
                k = Radial(RadiusX(Unit(x)) + RadiusY(Unit(y)));
            else if (spec.Shape == "seam")
            {
                double d = spec.Edge == "top" ? y : spec.Edge == "bottom" ? 1 - y :
                    spec.Edge == "right" ? 1 - x : x;
                k = Seam(d);
            }
            return Combined(spec, k);
        }

        const double Feather = 8;
        static double ScreenX(OverlaySpec s) { return s.Bounds.Width > 1 ? s.Bounds.Width - 1 : 1919; }
        static double ScreenY(OverlaySpec s) { return s.Bounds.Height > 1 ? s.Bounds.Height - 1 : 1079; }

        static bool HasKeep(RectangleF r)
        {
            return r.Width > 0 && r.Height > 0 && r.Left < 1 && r.Top < 1 && r.Right > 0 && r.Bottom > 0;
        }

        // Normalized display coordinates. The protected area stays entirely clear.
        // A short smoothstep outside the rectangle keeps text edges crisp inside it.
        public static double OpacityAt(OverlaySpec spec, double x, double y)
        {
            RectangleF r = spec.Keep;
            if (!HasKeep(r)) return BaseOpacity(spec, x, y);
            double dx = Math.Max(0, Math.Max(r.Left - x, x - r.Right)) * ScreenX(spec);
            double dy = Math.Max(0, Math.Max(r.Top - y, y - r.Bottom)) * ScreenY(spec);
            double squared = dx * dx + dy * dy;
            if (squared <= 0) return 0;
            double opacity = BaseOpacity(spec, x, y);
            if (squared >= Feather * Feather) return opacity;
            double t = Math.Sqrt(squared) / Feather;
            return opacity * t * t * (3 - 2 * t);
        }

        // Rasterize directly into a top-down, premultiplied 32-bit DIB. The managed
        // side needs only a scanline and small lookup tables even at 4K. Quantize
        // alpha with a 4x4 ordered dither to soften banding in shallow gradients.
        internal sealed class Raster
        {
            const int Steps = 8192;
            static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
            static readonly double[] Weights = BuildWeights();
            readonly int[] xs, ys, row;
            readonly int[] alpha = new int[Steps * 2 + 1], colors = new int[256];

            static double[] BuildWeights()
            {
                double[] values = new double[Steps * 2 + 1];
                for (int i = 0; i < values.Length; ++i) values[i] = Radial((double)i / Steps);
                return values;
            }

            static double Coord(int n, int size) { return size == 1 ? .5 : (double)n / (size - 1); }

            public Raster(int w, int h)
            {
                // A horizontal gradient needs only four distinct scanlines.
                xs = new int[w]; ys = new int[h]; row = new int[w * 4];
                for (int x = 0; x < w; ++x) xs[x] = (int)(RadiusX(Coord(x, w)) * Steps + .5);
                for (int y = 0; y < h; ++y) ys[y] = (int)(RadiusY(Coord(y, h)) * Steps + .5);
            }

            public void Draw(OverlaySpec s, IntPtr bits)
            {
                IntPtr first = bits;
                int r = s.Tint.R, g = s.Tint.G, b = s.Tint.B;
                for (int a = 0; a < colors.Length; ++a)
                    colors[a] = (a << 24) | (((a * r + 127) / 255) << 16) |
                        (((a * g + 127) / 255) << 8) | ((a * b + 127) / 255);

                int w = xs.Length, h = ys.Length;
                bool radial = s.Shape == "radial" && s.Extra > 0;
                bool seam = s.Shape == "seam" && s.Extra > 0;
                bool vertical = seam && (s.Edge == "top" || s.Edge == "bottom");
                if (radial)
                    for (int i = 0; i < alpha.Length; ++i)
                        alpha[i] = (int)(Combined(s, Weights[i]) * 4080 + .5);
                if (!radial && !vertical)
                {
                    if (seam)
                    {
                        for (int x = 0; x < w; ++x)
                        {
                            int a = (int)(BaseOpacity(s, Coord(x, w), .5) * 4080 + .5);
                            for (int phase = 0; phase < 4; ++phase)
                                row[phase * w + x] = colors[(a + Bayer[phase * 4 + (x & 3)]) >> 4];
                        }
                    }
                    else
                    {
                        int value = colors[(int)(Combined(s, 0) * 255 + .5)];
                        for (int x = 0; x < w; ++x) row[x] = value;
                    }
                }
                for (int y = 0; y < h; ++y)
                {
                    int phase = (y & 3) << 2;
                    if (radial)
                    {
                        int offset = ys[y];
                        for (int x = 0; x < w; ++x)
                            row[x] = colors[(alpha[xs[x] + offset] + Bayer[phase + (x & 3)]) >> 4];
                    }
                    else if (vertical)
                    {
                        int a = (int)(BaseOpacity(s, .5, Coord(y, h)) * 4080 + .5);
                        for (int x = 0; x < w; ++x)
                            row[x] = colors[(a + Bayer[phase + (x & 3)]) >> 4];
                    }
                    Marshal.Copy(row, seam && !vertical ? (y & 3) * w : 0, bits, w);
                    bits = IntPtr.Add(bits, w * 4);
                }
                if (HasKeep(s.Keep)) Cutout(s, first);
            }

            // A second pass over just the rectangle. Only its narrow outer border
            // needs per-pixel evaluation; the interior is one span of transparent
            // premultiplied pixels. No extra allocations or per-pixel branches in
            // the default rendering path.
            void Cutout(OverlaySpec s, IntPtr bits)
            {
                RectangleF r = s.Keep;
                int w = xs.Length, h = ys.Length;
                double fx = Feather / ScreenX(s), fy = Feather / ScreenY(s);
                int x0 = (int)Math.Ceiling(Unit(r.Left - fx) * (w - 1));
                int x1 = (int)Math.Floor(Unit(r.Right + fx) * (w - 1)) + 1;
                int y0 = (int)Math.Ceiling(Unit(r.Top - fy) * (h - 1));
                int y1 = (int)Math.Floor(Unit(r.Bottom + fy) * (h - 1)) + 1;
                int left = (int)Math.Ceiling(Unit(r.Left) * (w - 1));
                int right = (int)Math.Floor(Unit(r.Right) * (w - 1)) + 1;
                for (int y = y0; y < y1; ++y)
                {
                    double v = Coord(y, h);
                    bool inside = w > 1 && v >= r.Top && v <= r.Bottom;
                    if (inside) Array.Clear(row, left, right - left);
                    for (int x = x0; x < (inside ? left : x1); ++x)
                        row[x] = colors[(int)(OpacityAt(s, Coord(x, w), v) * 255 + .5)];
                    if (inside)
                        for (int x = right; x < x1; ++x)
                            row[x] = colors[(int)(OpacityAt(s, Coord(x, w), v) * 255 + .5)];
                    Marshal.Copy(row, x0, IntPtr.Add(bits, (y * w + x0) * 4), x1 - x0);
                }
            }
        }

        internal sealed class Fade
        {
            long start;
            double from, duration;
            bool visible;
            public bool Visible { get { return visible; } }

            public void Set(bool on, int milliseconds, long now)
            {
                if (visible == on)
                {
                    if (milliseconds == 0) duration = 0;
                    return;
                }
                from = Level(now);
                visible = on;
                start = now;
                duration = Math.Abs((on ? 1 : 0) - from) * milliseconds;
            }

            public double Level(long now)
            {
                double to = visible ? 1 : 0;
                if (duration <= 0 || now - start >= duration) return to;
                double t = Unit((now - start) / duration);
                return from + (to - from) * t * t * (3 - 2 * t);
            }
        }

        sealed class Layer : IDisposable
        {
            public OverlaySpec Spec { get; private set; }
            public IntPtr Window { get; private set; }
            public bool Pending { get; private set; }
            readonly Fade fade = new Fade();
            readonly Raster raster;
            readonly int frameMs;
            IntPtr dc, bitmap, oldBitmap, bits;
            int shownAlpha = -1;
            long lastUpdate, nextStackCheck;
            IntPtr lastBlocker;
            bool dirty = true;

            public Layer(OverlaySpec spec)
            {
                Spec = spec.Snapshot();
                Rectangle b = spec.Bounds;
                long pixels = (long)b.Width * b.Height;
                if (pixels > Int32.MaxValue / 4 || b.Width > 65535 || b.Height > 65535)
                    throw new Win32Exception(87);
                frameMs = pixels > 4000000 ? 30 : 15;
                raster = new Raster(b.Width, b.Height);
                try
                {
                    dc = Native.CreateCompatibleDC(IntPtr.Zero);
                    if (dc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                    Native.BitmapInfo info = new Native.BitmapInfo();
                    info.headerSize = 40; info.width = b.Width; info.height = -b.Height;
                    info.planes = 1; info.bitsPerPixel = 32;
                    bitmap = Native.CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
                    if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    oldBitmap = Native.SelectObject(dc, bitmap);
                    if (oldBitmap == IntPtr.Zero || oldBitmap == new IntPtr(-1))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    Window = Native.CreateWindowEx(
                        Native.Layered | Native.Transparent | Native.NoActivate | Native.ToolWindow | Native.Topmost,
                        "STATIC", "", Native.Popup, b.X, b.Y, b.Width, b.Height,
                        IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (Window == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                catch { Dispose(); throw; }
            }

            public bool InPlace()
            {
                Native.Rect r;
                return Native.GetWindowRect(Window, out r) &&
                    Spec.Bounds == Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom);
            }

            public void RepaintIfChanged(OverlaySpec next)
            {
                if (Spec.SamePaint(next)) return;
                Spec = next.Snapshot();
                dirty = true;
            }

            public void SetVisible(bool visible, int ms, long now)
            {
                fade.Set(visible, ms, now);
            }

            // Piggyback on normal session checks. A new always-on-top player or
            // a shell taskbar can rise above the mask. Ignore menus, tooltips,
            // cloaked windows, and anything that only covers a different monitor.
            // Never touch another HWND or fight a constantly self-raising window.
            void CheckStack(long now)
            {
                if (now < nextStackCheck) return;
                nextStackCheck = now + 2000;
                IntPtr blocker = IntPtr.Zero;
                if ((Native.GetWindowLong(Window, -20) & Native.Topmost) == 0)
                    blocker = Window;
                else
                {
                    IntPtr other = Window;
                    for (int i = 0; i < 48; ++i)
                    {
                        other = Native.GetWindow(other, 3); // GW_HWNDPREV
                        if (other == IntPtr.Zero || other == Window) break;
                        Native.Rect r;
                        int cloaked;
                        if (!Native.IsWindowVisible(other) || Native.IsIconic(other) ||
                            !Native.GetWindowRect(other, out r) ||
                            !Spec.Bounds.IntersectsWith(Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom)) ||
                            (Native.DwmGetWindowAttribute(other, 14, out cloaked, 4) == 0 && cloaked != 0))
                            continue;
                        var cls = new StringBuilder(100);
                        Native.GetClassName(other, cls, cls.Capacity);
                        string name = cls.ToString();
                        if (name == "#32768" || name == "tooltips_class32" ||
                            name == "Windows.UI.Core.CoreWindow" || name == "XamlExplorerHostIslandWindow")
                            return;
                        blocker = other;
                        break;
                    }
                }
                if (blocker != IntPtr.Zero && blocker != lastBlocker)
                {
                    Native.SetWindowPos(Window, new IntPtr(-1), 0, 0, 0, 0,
                        Native.NoMove | Native.NoSize | Native.NoFocus | Native.NoOwnerZOrder);
                    nextStackCheck = now + 6000;
                }
                lastBlocker = blocker;
            }

            // Only pixel edits rebuild the DIB. Fading uses SourceConstantAlpha.
            // Return false once the window can be destroyed.
            public bool Advance(long now)
            {
                double level = fade.Level(now);
                if (!fade.Visible && level <= 0) return false;
                Pending = level != (fade.Visible ? 1.0 : 0.0);
                int a = (int)(level * 255 + .5);
                if (a == 0 && shownAlpha < 0) return fade.Visible;
                if (a == shownAlpha && !dirty)
                {
                    if (!Pending) CheckStack(now);
                    return true;
                }
                if (shownAlpha >= 0 && now - lastUpdate < frameMs && (dirty || Pending))
                {
                    Pending = true;
                    return true;
                }
                if (dirty)
                {
                    raster.Draw(Spec, bits);
                    dirty = false;
                }
                Point dst = Spec.Bounds.Location, src = Point.Empty;
                Size size = Spec.Bounds.Size;
                Native.Blend blend = new Native.Blend { constantAlpha = (byte)a, alphaFormat = 1 };
                if (!Native.UpdateLayeredWindow(Window, IntPtr.Zero, ref dst, ref size, dc, ref src,
                    0, ref blend, Native.UseAlpha))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (shownAlpha < 0)
                {
                    if (!Native.SetWindowPos(Window, new IntPtr(-1), 0, 0, 0, 0,
                        Native.NoMove | Native.NoSize | Native.NoFocus | Native.Show | Native.NoOwnerZOrder))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    nextStackCheck = now + 2000;
                }
                shownAlpha = a;
                lastUpdate = now;
                return true;
            }

            public void Dispose()
            {
                IntPtr hwnd = Window;
                Window = IntPtr.Zero;
                try
                {
                    if (hwnd != IntPtr.Zero && !Native.DestroyWindow(hwnd) &&
                        Native.GetWindowThreadProcessId(hwnd, IntPtr.Zero) == Native.GetCurrentThreadId())
                        Native.ShowWindow(hwnd, 0);
                }
                finally
                {
                    if (oldBitmap != IntPtr.Zero && oldBitmap != new IntPtr(-1)) Native.SelectObject(dc, oldBitmap);
                    if (dc != IntPtr.Zero) Native.DeleteDC(dc);
                    if (bitmap != IntPtr.Zero) Native.DeleteObject(bitmap);
                    oldBitmap = bitmap = bits = dc = IntPtr.Zero;
                }
            }
        }

        static class Native
        {
            internal const uint Popup = 0x80000000, Topmost = 8, Transparent = 0x20, ToolWindow = 0x80,
                Layered = 0x80000, NoActivate = 0x08000000;
            internal const uint NoSize = 1, NoMove = 2, NoFocus = 0x10, Show = 0x40, NoOwnerZOrder = 0x200;
            internal const uint UseAlpha = 2;

            [StructLayout(LayoutKind.Sequential)]
            internal struct Rect { public int left, top, right, bottom; }
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            internal struct Blend { public byte op, flags, constantAlpha, alphaFormat; }
            [StructLayout(LayoutKind.Sequential)]
            internal struct BitmapInfo
            {
                public int headerSize, width, height;
                public ushort planes, bitsPerPixel;
                public int compression, imageBytes, xPPM, yPPM, colors, important, firstColor;
            }
            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style,
                int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr module, IntPtr param);
            [DllImport("user32.dll")]
            internal static extern bool DestroyWindow(IntPtr hwnd);
            [DllImport("user32.dll")]
            internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr process);
            [DllImport("kernel32.dll")]
            internal static extern uint GetCurrentThreadId();
            [DllImport("user32.dll")]
            internal static extern bool ShowWindow(IntPtr hwnd, int command);
            [DllImport("user32.dll")]
            internal static extern bool IsWindowVisible(IntPtr hwnd);
            [DllImport("user32.dll")]
            internal static extern bool IsIconic(IntPtr hwnd);
            [DllImport("user32.dll")]
            internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern uint GetWindowLong(IntPtr hwnd, int index);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
            [DllImport("dwmapi.dll")]
            internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int key, out int value, int size);
            [DllImport("user32.dll")]
            internal static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);
            [DllImport("user32.dll", SetLastError = true)]
            internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y,
                int width, int height, uint flags);
            [DllImport("user32.dll", SetLastError = true)]
            internal static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr destDc, ref Point dst,
                ref Size size, IntPtr srcDc, ref Point src, uint key, ref Blend blend, uint flags);
            [DllImport("gdi32.dll", SetLastError = true)]
            internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll", SetLastError = true)]
            internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage,
                out IntPtr bits, IntPtr section, uint offset);
            [DllImport("gdi32.dll", SetLastError = true)]
            internal static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
            [DllImport("gdi32.dll")]
            internal static extern bool DeleteObject(IntPtr value);
            [DllImport("gdi32.dll")]
            internal static extern bool DeleteDC(IntPtr dc);
        }
    }
}
