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
        public string Geometry = "ellipse";
        public int Range = 100, Softness = 80, CenterX = 50, CenterY = 50;
        public int Left = 100, Top = 100, Right = 100, Bottom = 100;
        public bool Spot;
        public PointF Pointer;
        public int Radius = 180, Feather = 60, Follow = 75;

        internal OverlaySpec Snapshot()
        {
            return (OverlaySpec)MemberwiseClone();
        }

        internal bool SamePaint(OverlaySpec other)
        {
            return SameBase(other) && Spot == other.Spot && Pointer == other.Pointer &&
                Radius == other.Radius && Feather == other.Feather && Follow == other.Follow;
        }

        internal bool SameBase(OverlaySpec other)
        {
            return Shade == other.Shade && Extra == other.Extra && Shape == other.Shape &&
                   Edge == other.Edge && Tint.ToArgb() == other.Tint.ToArgb() && Keep == other.Keep &&
                   Geometry == other.Geometry && Range == other.Range && Softness == other.Softness &&
                   CenterX == other.CenterX && CenterY == other.CenterY && Left == other.Left &&
                   Right == other.Right && Top == other.Top && Bottom == other.Bottom;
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
            Apply(targets, fadeMs, fadeMs, "smooth");
        }

        public void Apply(IEnumerable<OverlaySpec> targets, int darkMs, int lightMs, string curve)
        {
            if (disposed || busy) return;
            long now = time.ElapsedMilliseconds;
            if (now < retryAfter) return;
            busy = true;
            try
            {
                darkMs = Math.Max(0, Math.Min(10000, darkMs));
                lightMs = Math.Max(0, Math.Min(10000, lightMs));
                if (targets != null)
                {
                    foreach (OverlaySpec s in targets)
                    {
                        if (clearRequested) return;
                        if (s == null || String.IsNullOrWhiteSpace(s.Id) ||
                            s.Bounds.Width <= 0 || s.Bounds.Height <= 0) continue;
                        if (s.Shade <= 0 && (s.Extra <= 0 || (s.Shape != "radial" && s.Shape != "seam")))
                            continue;
                        if (s.Shade <= 0 && s.Shape == "radial" && s.Left <= 0 &&
                            s.Right <= 0 && s.Top <= 0 && s.Bottom <= 0) continue;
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
                        pair.Value.SetVisible(false, darkMs, lightMs, curve, now);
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
                    layer.SetVisible(true, darkMs, lightMs, curve, now);
                }
                LastError = null;
                Pump();
            }
            catch (Exception ex) { FailOpen(ex); }
            finally { desired.Clear(); Finish(); }
        }

        internal void MoveSpot(string id, PointF point)
        {
            Layer layer;
            if (disposed || busy || !layers.TryGetValue(id, out layer) || !layer.Spec.Spot) return;
            busy = true;
            try
            {
                if (!layer.InPlace()) { clearRequested = true; return; }
                layer.MoveSpot(point);
                Pump();
            }
            catch (Exception ex) { FailOpen(ex); }
            finally { Finish(); }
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

        internal static double Ease(double t, string curve)
        {
            t = Unit(t);
            if (curve == "linear") return t;
            if (curve == "sine") return (1 - Math.Cos(Math.PI * t)) * .5;
            return t * t * (3 - 2 * t);
        }

        internal static PointF FollowPointer(OverlaySpec spec, PointF current, PointF target, long elapsedMs)
        {
            if (spec.Follow >= 100) return target;
            double k = 1 - Math.Pow(.92 * (1 - Unit(.01 * spec.Follow)), Math.Max(0, elapsedMs) / 16.0);
            double dx = target.X - current.X, dy = target.Y - current.Y;
            if (Math.Abs(dx) * ScreenX(spec) < .25 && Math.Abs(dy) * ScreenY(spec) < .25) return target;
            return new PointF((float)(current.X + k * dx), (float)(current.Y + k * dy));
        }

        static double Axis(OverlaySpec s, double coordinate, bool horizontal)
        {
            double delta = Unit(coordinate) - .01 * (horizontal ? s.CenterX : s.CenterY);
            double radius = horizontal ? .59 : .61;
            if (s.Geometry == "circle")
            {
                // Distances for circles and cursor light are in physical pixels,
                // even on a rotated or ultrawide monitor and in scaled previews.
                double w = ScreenX(s), h = ScreenY(s);
                radius = .6 * Math.Min(w, h) / (horizontal ? w : h);
            }
            double v = delta / (radius * .01 * Math.Max(30, s.Range));
            v *= v;
            return s.Geometry == "rect" ? v * v : v;
        }

        // L2 for ellipses and circles, L4 for a rounded rectangle. Vary the
        // transition around a fixed midpoint so hard and soft edges stay put.
        static double Radial(OverlaySpec s, double squaredRadius)
        {
            if (s.Softness <= 0) return squaredRadius >= Power(s, .6) ? 1 : 0;
            double radius = Math.Sqrt(squaredRadius);
            if (s.Geometry == "rect") radius = Math.Sqrt(radius);
            double t = Unit(.5 + (radius - .6) / (s.Softness * .01));
            double smooth = t * t * (3 - 2 * t);
            return smooth * (.5 + .5 * smooth);
        }

        static double Power(OverlaySpec s, double radius)
        {
            double n = radius * radius;
            return s.Geometry == "rect" ? n * n : n;
        }

        static double Seam(OverlaySpec s, double distance)
        {
            double d = distance / (.59 * .01 * Math.Max(30, s.Range));
            if (s.Softness <= 0) return d <= .4 ? 1 : 0;
            double span = s.Softness / 80.0;
            double t = Unit((d - Math.Max(0, .4 * (1 - span))) / span);
            return (1 - t) * (1 - t) * (1 + .85 * t);
        }

        static double Gain(OverlaySpec s, double coordinate, bool horizontal)
        {
            return horizontal ? Unit((coordinate < s.CenterX * .01 ? s.Left : s.Right) * .01) :
                Unit((coordinate < s.CenterY * .01 ? s.Top : s.Bottom) * .01);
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
            {
                double dx = Axis(spec, x, true), dy = Axis(spec, y, false);
                if (dx + dy > 0)
                    k = Radial(spec, dx + dy) *
                        ((dx * Gain(spec, x, true) + dy * Gain(spec, y, false)) / (dx + dy));
            }
            else if (spec.Shape == "seam")
            {
                double d = spec.Edge == "top" ? y : spec.Edge == "bottom" ? 1 - y :
                    spec.Edge == "right" ? 1 - x : x;
                k = Seam(spec, d);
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
            double alpha = FixedOpacity(spec, x, y);
            if (!spec.Spot || alpha <= 0) return alpha;
            double dx = (x - Unit(spec.Pointer.X)) * ScreenX(spec);
            double dy = (y - Unit(spec.Pointer.Y)) * ScreenY(spec);
            double radius = Math.Max(1, Math.Min(500, spec.Radius));
            return alpha * OutsideLight((dx * dx + dy * dy) / (radius * radius), spec.Feather);
        }

        // Avoid classifying an exact boundary differently after a round trip
        // between physical pixels and normalized display coordinates.
        const double RadiusTolerance = 1e-9;
        static double OutsideLight(double distanceSquared, int feather)
        {
            if (distanceSquared >= 1 - RadiusTolerance) return 1;
            if (feather <= 0) return 0;
            double t = Unit(1 + (Math.Sqrt(distanceSquared) - 1) / (feather * .01));
            return t * t * (3 - 2 * t);
        }

        static double FixedOpacity(OverlaySpec spec, double x, double y)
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
            readonly int[] xs, ys, row;
            readonly int[] alpha = new int[Steps * 4 + 1], colors = new int[256];
            readonly double[] dx, dy, gx, gy;
            const int LightSteps = 65536;
            int[] light, saved;
            double[] lx;
            int lastFeather;
            Rectangle patch;

            static void PrepareAxis(OverlaySpec spec, int[] indexes, double[] d, double[] weighted, bool horizontal)
            {
                for (int i = 0; i < indexes.Length; ++i)
                {
                    double frac = Coord(i, indexes.Length);
                    d[i] = Axis(spec, frac, horizontal);
                    weighted[i] = d[i] * Gain(spec, frac, horizontal);
                    indexes[i] = (int)(Math.Min(d[i], 2) * Steps + .5);
                }
            }

            static double Coord(int n, int size) { return size == 1 ? .5 : (double)n / (size - 1); }

            public Raster(int w, int h)
            {
                // A horizontal gradient needs only four distinct scanlines.
                xs = new int[w]; ys = new int[h]; row = new int[w * 4];
                dx = new double[w]; dy = new double[h]; gx = new double[w]; gy = new double[h];
            }

            public void Draw(OverlaySpec s, IntPtr bits)
            {
                DrawBase(s, bits);
                if (s.Spot) MoveSpot(s, bits, s.Pointer, 1);
            }

            internal void DrawBase(OverlaySpec s, IntPtr bits)
            {
                patch = Rectangle.Empty;
                IntPtr first = bits;
                int r = s.Tint.R, g = s.Tint.G, b = s.Tint.B;
                for (int a = 0; a < colors.Length; ++a)
                    colors[a] = (a << 24) | (((a * r + 127) / 255) << 16) |
                        (((a * g + 127) / 255) << 8) | ((a * b + 127) / 255);

                int w = xs.Length, h = ys.Length;
                bool radial = s.Shape == "radial" && s.Extra > 0;
                bool fine = radial && s.Softness < 15;
                bool weighted = s.Left != 100 || s.Top != 100 || s.Right != 100 || s.Bottom != 100;
                bool seam = s.Shape == "seam" && s.Extra > 0;
                bool vertical = seam && (s.Edge == "top" || s.Edge == "bottom");
                int floor = (int)(Combined(s, 0) * 4080 + .5);
                int peak = (int)(Combined(s, 1) * 4080 + .5);
                double inner = Power(s, .6 - .005 * s.Softness);
                double outer = Power(s, .6 + .005 * s.Softness);
                if (radial)
                {
                    PrepareAxis(s, xs, dx, gx, true);
                    PrepareAxis(s, ys, dy, gy, false);
                    if (!fine)
                        for (int i = 0; i < alpha.Length; ++i)
                            alpha[i] = (int)(Combined(s, Radial(s, (double)i / Steps)) * 4080 + .5);
                }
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
                        if (fine)
                        {
                            // At hard boundaries a lookup step can cross the edge.
                            // Classify in full precision; only the thin transition
                            // ring needs the more expensive curve evaluation.
                            double y2 = dy[y], gainY = gy[y];
                            for (int x = 0; x < w; ++x)
                            {
                                double d = dx[x] + y2;
                                int a = d < inner ? floor : d >= outer ? peak :
                                    (int)(Combined(s, Radial(s, d)) * 4080 + .5);
                                if (weighted && a != floor)
                                    a = floor + (int)((a - floor) * (gx[x] + gainY) / d + .5);
                                row[x] = colors[(a + Bayer[phase + (x & 3)]) >> 4];
                            }
                        }
                        else if (weighted)
                        {
                            double y2 = dy[y], gainY = gy[y];
                            for (int x = 0; x < w; ++x)
                            {
                                int delta = alpha[xs[x] + offset] - floor;
                                int a = floor + (delta == 0 ? 0 :
                                    (int)(delta * (gx[x] + gainY) / (dx[x] + y2) + .5));
                                row[x] = colors[(a + Bayer[phase + (x & 3)]) >> 4];
                            }
                        }
                        else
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
                        row[x] = colors[(int)(FixedOpacity(s, Coord(x, w), v) * 255 + .5)];
                    if (inside)
                        for (int x = right; x < x1; ++x)
                            row[x] = colors[(int)(FixedOpacity(s, Coord(x, w), v) * 255 + .5)];
                    Marshal.Copy(row, x0, IntPtr.Add(bits, (y * w + x0) * 4), x1 - x0);
                }
            }

            // Keep only the original pixels under the moving light. Restoring the
            // previous patch before sampling the next also preserves overlapping
            // paths, edge dithering and any fixed cutouts, without a second DIB.
            internal Rectangle MoveSpot(OverlaySpec s, IntPtr bits, PointF point, double level)
            {
                int w = xs.Length, h = ys.Length;
                Rectangle old = patch;
                for (int y = old.Top; y < old.Bottom; ++y)
                    Marshal.Copy(saved, (y - old.Top) * old.Width,
                        IntPtr.Add(bits, (y * w + old.Left) * 4), old.Width);
                patch = Rectangle.Empty;
                int strength = (int)(Unit(level) * 1024 + .5);
                if (strength == 0) return old;

                double cx = Unit(point.X), cy = Unit(point.Y);
                double radius = Math.Max(1, Math.Min(500, s.Radius));
                double rx = radius / ScreenX(s), ry = radius / ScreenY(s);
                int x0 = (int)Math.Ceiling(Unit(cx - rx) * (w - 1));
                int x1 = (int)Math.Floor(Unit(cx + rx) * (w - 1)) + 1;
                int y0 = (int)Math.Ceiling(Unit(cy - ry) * (h - 1));
                int y1 = (int)Math.Floor(Unit(cy + ry) * (h - 1)) + 1;
                if (x0 >= x1 || y0 >= y1) return old;
                int count = x1 - x0;
                if (saved == null || saved.Length < count * (y1 - y0))
                {
                    // Allocate for an unclipped light also when first entering at
                    // the edge, so walking toward the middle doesn't grow per frame.
                    int cols = Math.Min(w, (int)Math.Ceiling(2 * rx * (w - 1)) + 2);
                    int rows = Math.Min(h, (int)Math.Ceiling(2 * ry * (h - 1)) + 2);
                    int needed = cols * rows;
                    if (saved != null)
                    {
                        int maxX = Math.Min(w, (int)Math.Ceiling(1000 / ScreenX(s) * (w - 1)) + 2);
                        int maxY = Math.Min(h, (int)Math.Ceiling(1000 / ScreenY(s) * (h - 1)) + 2);
                        needed = Math.Max(needed, Math.Min(maxX * maxY, saved.Length + saved.Length / 2));
                    }
                    saved = new int[needed];
                }
                if (light == null || lastFeather != s.Feather)
                {
                    if (light == null) { light = new int[LightSteps + 1]; lx = new double[w]; }
                    for (int i = 0; i <= LightSteps; ++i)
                        light[i] = (int)((1 - OutsideLight((double)i / LightSteps, s.Feather)) * 4096 + .5);
                    lastFeather = s.Feather;
                }
                for (int x = x0; x < x1; ++x)
                {
                    double nx = (Coord(x, w) - cx) / rx;
                    lx[x] = nx * nx * LightSteps;
                }
                for (int y = y0; y < y1; ++y)
                {
                    double ny = (Coord(y, h) - cy) / ry;
                    double y2 = ny * ny * LightSteps + (s.Feather <= 0 ? RadiusTolerance * LightSteps : .5);
                    IntPtr start = IntPtr.Add(bits, (y * w + x0) * 4);
                    int first = (y - y0) * count;
                    Marshal.Copy(start, saved, first, count);
                    for (int x = x0; x < x1; ++x)
                    {
                        int pixel = saved[first + x - x0];
                        int k = (int)(lx[x] + y2);
                        if (k >= LightSteps) { row[x] = pixel; continue; }
                        int a = (int)((uint)pixel >> 24);
                        int remove = (a * light[k] * strength + (1 << 21)) >> 22;
                        row[x] = colors[a - remove];
                    }
                    Marshal.Copy(row, x0, start, count);
                }
                patch = Rectangle.FromLTRB(x0, y0, x1, y1);
                return old.IsEmpty ? patch : Rectangle.Union(old, patch);
            }
        }

        internal sealed class Fade
        {
            long start;
            double from, duration;
            bool visible;
            string curve;
            public bool Visible { get { return visible; } }

            public void Set(bool on, int milliseconds, long now)
            {
                Set(on, milliseconds, now, "smooth");
            }

            public void Set(bool on, int milliseconds, long now, string easing)
            {
                if (visible == on)
                {
                    if (milliseconds == 0) duration = 0;
                    return;
                }
                from = Level(now);
                visible = on;
                curve = easing;
                start = now;
                duration = Math.Abs((on ? 1 : 0) - from) * milliseconds;
            }

            public double Level(long now)
            {
                double to = visible ? 1 : 0;
                if (duration <= 0 || now - start >= duration) return to;
                double t = Unit((now - start) / duration);
                return from + (to - from) * Ease(t, curve);
            }
        }

        // Local wake and the whole-screen fade have opposite polarities. Each
        // owns its clock so reversing one never restarts the other animation.
        internal sealed class Light
        {
            readonly Fade fade = new Fade();
            PointF target;
            long last;
            bool initialized, snap;
            int radius, feather;
            public PointF Position { get; private set; }
            public double Level { get; private set; }
            public bool Pending { get; private set; }

            public void Move(PointF point) { target = point; }

            public void Set(OverlaySpec s, int darkMs, int lightMs, string curve, long now)
            {
                if (s.Spot)
                {
                    if (!fade.Visible && fade.Level(now) == 0) snap = true;
                    target = s.Pointer;
                }
                fade.Set(s.Spot, initialized ? (s.Spot ? lightMs : darkMs) : 0, now, curve);
                initialized = true;
            }

            public bool Advance(OverlaySpec s, long now)
            {
                double level = fade.Level(now);
                PointF point = snap || Position == target ? target :
                    FollowPointer(s, Position, target, Math.Min(48, now - last));
                snap = false;
                last = now;
                bool changed = Level != level || (level > 0 &&
                    (point != Position || radius != s.Radius || feather != s.Feather));
                Position = point;
                Level = level;
                radius = s.Radius;
                feather = s.Feather;
                Pending = level != (fade.Visible ? 1.0 : 0.0) || (level > 0 && point != target);
                return changed;
            }
        }

        sealed class Layer : IDisposable
        {
            public OverlaySpec Spec { get; private set; }
            public IntPtr Window { get; private set; }
            public bool Pending { get; private set; }
            readonly Fade fade = new Fade();
            readonly Light light = new Light();
            readonly Raster raster;
            readonly int frameMs;
            IntPtr dc, bitmap, oldBitmap, bits, updateData;
            int shownAlpha = -1;
            long lastUpdate, nextStackCheck;
            IntPtr lastBlocker;
            bool dirty = true, lightDirty, fullUpdates;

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

            public void MoveSpot(PointF point)
            {
                Spec.Pointer = point;
                light.Move(point);
            }

            public void RepaintIfChanged(OverlaySpec next)
            {
                if (!Spec.SameBase(next))
                {
                    Spec = next.Snapshot();
                    dirty = true;
                }
                else
                {
                    // The pointer can change on every tick. Retain the static
                    // surface and avoid allocating a snapshot for each move.
                    Spec.Spot = next.Spot;
                    Spec.Pointer = next.Pointer;
                    Spec.Radius = next.Radius;
                    Spec.Feather = next.Feather;
                    Spec.Follow = next.Follow;
                }
            }

            public void SetVisible(bool visible, int darkMs, int lightMs, string curve, long now)
            {
                fade.Set(visible, visible ? darkMs : lightMs, now, curve);
                if (visible) light.Set(Spec, darkMs, lightMs, curve, now);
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

            // Ask Windows to copy just the two light footprints when only the
            // cursor changed. A failed partial update falls back to a full one.
            bool UpdatePatch(Rectangle area, int alpha)
            {
                if (area.IsEmpty || fullUpdates) return false;
                // One unmanaged RECT followed by a four-byte BLENDFUNCTION. Both
                // pointers stay valid for the synchronous native call on x86/x64.
                if (updateData == IntPtr.Zero) updateData = Marshal.AllocHGlobal(20);
                Marshal.WriteInt32(updateData, 0, area.Left);
                Marshal.WriteInt32(updateData, 4, area.Top);
                Marshal.WriteInt32(updateData, 8, area.Right);
                Marshal.WriteInt32(updateData, 12, area.Bottom);
                Marshal.WriteInt32(updateData, 16, (1 << 24) | (alpha << 16));
                Native.UpdateInfo info = new Native.UpdateInfo {
                    cbSize = Native.InfoSize, srcDc = dc, blend = IntPtr.Add(updateData, 16),
                    flags = Native.UseAlpha, dirty = updateData
                };
                if (Native.UpdateLayeredWindowIndirect(Window, ref info)) return true;
                fullUpdates = true;
                return false;
            }

            // Only pixel edits rebuild the DIB. Fading uses SourceConstantAlpha.
            // Return false once the window can be destroyed.
            public bool Advance(long now)
            {
                double level = fade.Level(now);
                if (!fade.Visible && level <= 0) return false;
                if (light.Advance(Spec, now)) lightDirty = true;
                Pending = light.Pending || level != (fade.Visible ? 1.0 : 0.0);
                int a = (int)(level * 255 + .5);
                if (a == 0 && shownAlpha < 0) return fade.Visible;
                if (a == shownAlpha && !dirty && !lightDirty)
                {
                    if (!Pending) CheckStack(now);
                    return true;
                }
                bool partial = !dirty && a == shownAlpha && !fullUpdates;
                if (shownAlpha >= 0 && now - lastUpdate < (partial ? 15 : frameMs) && (dirty || Pending))
                {
                    Pending = true;
                    return true;
                }
                Rectangle patch = Rectangle.Empty;
                if (dirty)
                {
                    raster.DrawBase(Spec, bits);
                    dirty = false;
                    lightDirty = light.Level > 0;
                }
                if (lightDirty)
                {
                    patch = raster.MoveSpot(Spec, bits, light.Position, light.Level);
                    lightDirty = false;
                    if (partial && patch.IsEmpty) return true;
                }
                Point dst = Spec.Bounds.Location, src = Point.Empty;
                Size size = Spec.Bounds.Size;
                Native.Blend blend = new Native.Blend { constantAlpha = (byte)a, alphaFormat = 1 };
                if (!(partial && UpdatePatch(patch, a)) &&
                    !Native.UpdateLayeredWindow(Window, IntPtr.Zero, ref dst, ref size, dc, ref src,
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
                    if (updateData != IntPtr.Zero) Marshal.FreeHGlobal(updateData);
                    oldBitmap = bitmap = bits = dc = updateData = IntPtr.Zero;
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
            internal struct UpdateInfo
            {
                public int cbSize;
                public IntPtr dstDc, destination, size, srcDc, source;
                public int key;
                public IntPtr blend;
                public uint flags;
                public IntPtr dirty;
            }
            internal static readonly int InfoSize = Marshal.SizeOf(typeof(UpdateInfo));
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
            internal static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref UpdateInfo info);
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
