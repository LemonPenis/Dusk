using System;
using System.Drawing;

namespace Dusk
{
    internal static class ZoneTests
    {
        private static void Check(bool ok, string test)
        {
            if (!ok) throw new InvalidOperationException("Zone test failed: " + test);
        }

        public static void Run()
        {
            // Pure geometry only. Never open an actual picker in a test run.
            var panel = new Size(3840, 2160);
            var start = new Point(960, 540);
            var end = new Point(2879, 1619);
            var quarter = new RectangleF(.25f, .25f, .5f, .5f);
            Check(ZonePicker.Normalize(panel, start, end) == quarter, "4K");
            Check(ZonePicker.Normalize(panel, end, start) == quarter, "reverse");
            Check(ZonePicker.Normalize(panel, new Point(end.X, start.Y), new Point(start.X, end.Y)) == quarter, "diagonal");
            Check(ZonePicker.Normalize(panel, Point.Empty, new Point(3839, 2159)) ==
                new RectangleF(0, 0, 1, 1), "last pixel");
            Check(ZonePicker.Normalize(panel, new Point(-500, -100), new Point(4096, 3500)) ==
                new RectangleF(0, 0, 1, 1), "drag outside panel");
            Check(!ZonePicker.Normalize(panel, end, end).HasValue, "single click");
            Check(!ZonePicker.Normalize(panel, new Point(-100, 0), new Point(-15, 18)).HasValue, "off panel");
            Check(!ZonePicker.Normalize(Size.Empty, start, end).HasValue, "zero bounds");
            var portrait = new Rectangle(-1440, -260, 1440, 2560);
            var point = new Point(-1080, 380);
            point.Offset(-portrait.X, -portrait.Y);
            Check(ZonePicker.Normalize(portrait.Size, point, new Point(1079, 1919)) == quarter, "portrait local coordinates");
            Check(ZonePicker.Pick(null, null) == null, "no owner");
            Console.WriteLine("Zone geometry tests passed.");
        }

        private static void Main() { Run(); }
    }
}
