using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Dusk
{
    internal static class DesktopTests
    {
        private static void Verify(bool ok, string scenario)
        {
            if (!ok) throw new InvalidOperationException("Desktop test failed: " + scenario);
        }

        private static void CheckLayout(string type, int size)
        {
            Verify(Marshal.SizeOf(typeof(Desktop).GetNestedType(type, BindingFlags.NonPublic)) == size, type);
        }

        internal static void Run()
        {
            CheckLayout("MonitorInfo", 104);
            CheckLayout("DisplayDevice", 840);
            CheckLayout("DisplayPath", 72);
            CheckLayout("ColorInfo", 32);
            CheckLayout("DisplayMode", 64);
            CheckLayout("SourceName", 84);
            CheckLayout("TargetName", 420);
            CheckLayout("ProcessEntry", IntPtr.Size == 8 ? 568 : 556);

            var main = new Rectangle(0, 0, 1920, 1080);
            var left = new Rectangle(-1440, -520, 1440, 2560);
            var right = new Rectangle(1920, -2200, 1440, 2560);
            var above = new Rectangle(-1850, -1200, 1920, 1200);
            var below = new Rectangle(240, 1080, 3840, 2160);
            Verify(Desktop.NearestEdge(main, left) == "right", "left portrait");
            Verify(Desktop.NearestEdge(main, right) == "left", "offset right portrait");
            Verify(Desktop.NearestEdge(main, above) == "bottom", "offset above");
            Verify(Desktop.NearestEdge(main, below) == "top", "below");
            Verify(Desktop.NearestEdge(main, new Rectangle(2020, 1100, 640, 480)) == "left", "diagonal");

            var displays = new List<DisplayInfo> {
                new DisplayInfo { Id = "primary", Bounds = main, Primary = true },
                new DisplayInfo { Id = "portrait", Bounds = left }
            };
            Verify(Desktop.MonitorFor(displays, main) == displays[0], "primary");
            Verify(Desktop.MonitorFor(displays, left) == displays[1], "negative coordinates");
            Verify(Desktop.MonitorFor(displays, new Rectangle(-700, 40, 900, 600)) == displays[1], "majority overlap");
            Verify(Desktop.MonitorFor(displays, right) == null, "detached");
            Verify(Desktop.CoversDisplay(main, main, main, false, false), "borderless");
            Verify(Desktop.CoversDisplay(left, left, left, false, false), "portrait");
            Verify(Desktop.CoversDisplay(main, new Rectangle(1, 1, 1918, 1078), main, false, false), "rounding");
            Verify(!Desktop.CoversDisplay(main, main, main, true, true), "maximized auto-hide");
            Verify(!Desktop.CoversDisplay(main, new Rectangle(0, 25, 1920, 1055), main, false, true), "caption");
            Verify(!Desktop.CoversDisplay(new Rectangle(0, 0, 1920, 1040), main, main, false, false), "taskbar");
            Verify(!Desktop.CoversDisplay(left, left, main, false, false), "wrong display");
            Verify(!Desktop.CoversDisplay(Rectangle.Empty, Rectangle.Empty, Rectangle.Empty, false, false), "empty");
            Verify(!Desktop.Foreground(new List<DisplayInfo>()).Valid, "no active displays");

            // Read-only API smoke test. Do not print names, titles, IDs or coordinates.
            var active = Desktop.Displays();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int primaryCount = 0;
            foreach (var d in active)
            {
                Verify(d.Bounds.Width > 0 && d.Bounds.Height > 0, "screen geometry");
                Verify(!String.IsNullOrWhiteSpace(d.Name) && !String.IsNullOrWhiteSpace(d.Device), "screen label");
                Verify(!String.IsNullOrWhiteSpace(d.Id) && ids.Add(d.Id), "screen identity");
                if (d.Primary) primaryCount++;
            }
            Verify(active.Count == 0 || (primaryCount == 1 && active[0].Primary), "primary first");
            var focus = Desktop.Foreground(active);
            Verify(!focus.Valid || ids.Contains(focus.Id), "foreground association");
            Desktop.Cursor();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in Desktop.Apps())
            {
                Verify(!String.IsNullOrWhiteSpace(app.Title) && app.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase), "app entry");
                Verify(names.Add(app.Exe) && app.Exe.IndexOfAny(new[] { '\\', '/' }) < 0, "app identity");
            }
            Console.WriteLine("Desktop tests passed (monitor available: {0}, foreground sampled: {1}, app picker populated: {2}).",
                active.Count > 0, focus.Valid, names.Count > 0);
        }

        private static void Main() { Run(); }
    }
}
