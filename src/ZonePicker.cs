using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WindowInteropHelper = System.Windows.Interop.WindowInteropHelper;

namespace Dusk
{
    internal static class ZonePicker
    {
        static Picker current;
        internal static void CancelSelection(){
            if(current!=null&&!current.IsDisposed)current.DialogResult=DialogResult.Cancel;
        }
        public static RectangleF? Pick(System.Windows.Window owner, DisplayInfo screen)
        {
            if (owner == null || screen == null || screen.Primary || !StillAttached(screen)) return null;
            IntPtr handle = new WindowInteropHelper(owner).Handle;
            if (handle == IntPtr.Zero) return null;
            using (var picker = new Picker(screen.Bounds))
            {
                current=picker;
                try {
                    if (picker.ShowDialog(new Owner(handle)) != DialogResult.OK || !StillAttached(screen))
                        return null;
                    return picker.Selection;
                }finally{current=null;}
            }
        }

        // Never open on a stale rectangle after a disconnect or a primary swap.
        private static bool StillAttached(DisplayInfo target)
        {
            var screens = Desktop.Displays();
            var primary = screens.Find(s => s.Primary);
            return primary != null && !target.Bounds.IntersectsWith(primary.Bounds) &&
                screens.Exists(s => !s.Primary && s.Id == target.Id && s.Bounds == target.Bounds);
        }

        private sealed class Owner : IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public Owner(IntPtr handle) { Handle = handle; }
        }

        // Drag coordinates are local physical pixels. Include the pixel under
        // the pointer so dragging from corner to corner can select the full panel.
        internal static Rectangle Pixels(Size size, Point a, Point b)
        {
            if (size.Width <= 0 || size.Height <= 0) return Rectangle.Empty;
            int left = Math.Max(0, Math.Min(a.X, b.X));
            int top = Math.Max(0, Math.Min(a.Y, b.Y));
            int right = Math.Min(size.Width - 1, Math.Max(a.X, b.X));
            int bottom = Math.Min(size.Height - 1, Math.Max(a.Y, b.Y));
            if (right < left || bottom < top) return Rectangle.Empty;
            return Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }

        internal static RectangleF? Normalize(Size size, Point a, Point b)
        {
            var pixels = Pixels(size, a, b);
            if (pixels.Width < 4 || pixels.Height < 4) return null;
            float x = (float)pixels.Left / size.Width, y = (float)pixels.Top / size.Height;
            return RectangleF.FromLTRB(x, y, (float)pixels.Right / size.Width, (float)pixels.Bottom / size.Height);
        }

        private sealed class Picker : Form
        {
            [DllImport("user32.dll")]
            private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

            private readonly Rectangle panel;
            private static readonly Color KeyColor = Color.FromArgb(1, 252, 9);
            private bool armed, dragging;
            private Point start, current;
            internal RectangleF? Selection;

            internal Picker(Rectangle bounds)
            {
                panel = bounds;
                Text = "暮屏 · 框选保留亮区";
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                DoubleBuffered = true;
                Cursor = Cursors.Cross;
                BackColor = Color.FromArgb(12, 15, 34);
                // A color-keyed hole shows the actual desktop directly. The
                // process never reads, captures or caches any desktop pixels.
                TransparencyKey = KeyColor;
                Opacity = .78;
                Bounds = panel;
            }

            private bool InPlace()
            {
                return IsHandleCreated && ClientSize == panel.Size && PointToScreen(Point.Empty) == panel.Location;
            }

            protected override void OnLoad(EventArgs e)
            {
                base.OnLoad(e);
                // PerMonitorV2 is supplied by the application manifest. Position
                // after WinForms has initialized its handle and DPI bookkeeping.
                if (!SetWindowPos(Handle, new IntPtr(-1), panel.X, panel.Y, panel.Width, panel.Height, 0x0010)
                    || !InPlace()) DialogResult = DialogResult.Cancel;
            }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                if (DialogResult != DialogResult.None) return;
                if (!InPlace() || !ContainsFocus) { Cancel(); return; }
                armed = true;
            }

            private void Cancel()
            {
                armed = dragging = false;
                Selection = null;
                DialogResult = DialogResult.Cancel;
            }

            protected override void WndProc(ref Message m)
            {
                // WM_DISPLAYCHANGE / WM_DPICHANGED: let this window disappear
                // instead of accepting a rectangle in a different coordinate space.
                if (armed && (m.Msg == 0x007E || m.Msg == 0x02E0)) Cancel();
                base.WndProc(ref m);
            }

            protected override void OnDeactivate(EventArgs e)
            {
                if (armed) Cancel();
                base.OnDeactivate(e);
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keys)
            {
                if ((keys & Keys.KeyCode) == Keys.Escape) { Cancel(); return true; }
                return base.ProcessCmdKey(ref msg, keys);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Right) { Cancel(); return; }
                if (!armed || e.Button != MouseButtons.Left) return;
                start = current = e.Location;
                dragging = true;
                Capture = true;
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!dragging || current == e.Location) return;
                Rectangle dirty = Pixels(ClientSize, start, current);
                current = e.Location;
                dirty = Rectangle.Union(dirty, Pixels(ClientSize, start, current));
                dirty.Inflate(10, 10);
                Invalidate(dirty);
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if (dragging && !Capture) Cancel();
                base.OnMouseCaptureChanged(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (!dragging || e.Button != MouseButtons.Left) return;
                dragging = false;
                Capture = false;
                if (!armed || !InPlace()) { Cancel(); return; }
                Selection = Normalize(ClientSize, start, e.Location);
                if (!Selection.HasValue) { Invalidate(); return; }
                armed = false;
                DialogResult = DialogResult.OK;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                float scale = Math.Max(1, g.DpiX / 96f);
                if (!dragging)
                {
                    using (var font = new Font("Microsoft YaHei UI", 12, FontStyle.Regular))
                    {
                        string text = ClientSize.Width > 530 * scale ?
                            "拖动框选保留亮区，松开确认    ·    Esc 或右键取消" :
                            "拖动框选，松开确认\nEsc 或右键取消";
                        var box = new Rectangle(0, (int)(22 * scale), ClientSize.Width, (int)(80 * scale));
                        TextRenderer.DrawText(g, text, font, box, Color.White,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    }
                    return;
                }
                var rect = Pixels(ClientSize, start, current);
                if (rect.Width < 2 || rect.Height < 2) return;
                using (var clear = new SolidBrush(KeyColor)) g.FillRectangle(clear, rect);
                using (var border = new Pen(Color.FromArgb(188, 156, 255), 2 * scale))
                {
                    border.DashStyle = DashStyle.Dash;
                    g.DrawRectangle(border, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
                }
            }
        }
    }
}
