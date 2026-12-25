using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace Dusk
{
    // Pure state-machine tests with a simulated monotonic clock. These never
    // create overlays, move the mouse, or use the actual preferences directory.
    internal static class LogicTests
    {
        private const long Epoch = 5000000000L;
        private static int checks;

        private static void Check(bool condition, string scenario)
        {
            ++checks;
            if (!condition) throw new InvalidOperationException("Logic test failed: " + scenario);
        }

        private static DisplayInfo Screen(string id, int x, int y, int w, int h, bool primary = false)
        {
            return new DisplayInfo { Id = id, Name = id, Device = id, Primary = primary, Bounds = new Rectangle(x,y,w,h) };
        }

        private static FocusInfo App(string exe, bool fullscreen = true, string id = "MAIN")
        {
            return new FocusInfo { Id = id, Exe = exe, Fullscreen = fullscreen, Valid = true };
        }

        private sealed class Rig
        {
            internal readonly Session Session = new Session();
            internal readonly Preferences Settings = new Preferences();
            internal readonly DisplayInfo Main = Screen("MAIN", 0, 0, 1920, 1080, true);
            internal readonly List<DisplayInfo> Screens;
            internal FocusInfo Focus = App("A.exe");
            internal Point Pointer = new Point(200, 100);

            internal Rig()
            {
                Screens = new List<DisplayInfo> { Screen("LEFT", -1080, -100, 1080, 1920), Main };
            }

            internal List<OverlaySpec> At(int ms, params string[] expected)
            {
                var masks = Session.Step(Settings, Screens, Focus, Pointer, Epoch + ms);
                string label = "at " + ms + "ms (" + String.Join(", ", expected) + ")";
                Check(masks.Count == expected.Length &&
                      new HashSet<string>(masks.Select(m => m.Id)).SetEquals(expected), "targets " + label);
                Check(!masks.Exists(m => m.Id == Main.Id || m.Bounds.IntersectsWith(Main.Bounds)),
                      "primary must remain clear " + label);
                return masks;
            }
        }

        private static void ManualAndLayout()
        {
            var rig = new Rig();
            var p = rig.Settings;
            Check(p.Trigger == "manual" && p.Shape == "radial" && p.Shade == 60 && p.Extra == 55,
                "first launch is manual with the selected vignette");
            rig.At(0);
            rig.At(10000);
            rig.Screens.Add(Screen("ABOVE", 100, -1440, 2560, 1440));
            rig.Screens.Add(Screen("BELOW", 160, 1080, 1280, 720));
            rig.Screens.Add(Screen("RIGHT", 1920, 0, 1600, 900));
            rig.Screens.Add(Screen("MIRROR", 0, 0, 1920, 1080));
            rig.Screens.Add(Screen("STALE", 1919, 0, 1200, 800));
            rig.Screens.Add(Screen("MAIN", 4000, 0, 800, 600)); // Duplicate ID, wrong location.
            p.Shape = "seam";
            p.Tint = "amber";
            rig.Session.Toggle();
            Check(rig.Session.Manual && !rig.Session.Automatic, "manual starts immediately");
            var masks = rig.At(10001, "ABOVE", "LEFT", "RIGHT", "BELOW");
            var edges = masks.ToDictionary(m => m.Id, m => m.Edge);
            Check(edges["LEFT"] == "right" && edges["RIGHT"] == "left" &&
                  edges["ABOVE"] == "bottom" && edges["BELOW"] == "top", "seam points toward primary");
            Check(masks.All(m => m.Shade == 60 && m.Extra == 55 && m.Shape == "seam" &&
                  m.Tint == Preferences.ColorsByName["amber"] &&
                  m.Bounds == rig.Screens.Single(s => s.Id == m.Id).Bounds), "physical bounds and requested appearance");
            p.Disabled.Add("LeFt");
            rig.Focus = null;
            rig.At(12000, "ABOVE", "BELOW", "RIGHT");
            rig.Session.Toggle();
            rig.At(12001);
            Check(!rig.Session.Active, "manual stopped");
            rig.Session.Toggle();
            rig.Session.Reset();
            rig.At(12002);
            Check(!rig.Session.Manual && !rig.Session.Automatic, "reset clears both modes");
        }

        private static void MouseWake()
        {
            var r = new Rig();
            r.Screens.Add(Screen("ABOVE", 0, -900, 1600, 900));
            r.Settings.ReturnMs = 500;
            r.Session.Toggle();
            r.At(0, "LEFT", "ABOVE");
            r.Pointer = new Point(-1, 0);
            r.At(10, "ABOVE");
            r.At(1000, "ABOVE"); // Remaining on the display extends its deadline.
            r.Pointer = new Point(0, -1);
            r.At(1100);
            Check(r.Session.Active, "both temporarily awake without stopping manual mode");
            r.Pointer = Point.Empty;
            r.At(1499);
            r.At(1500, "LEFT");
            r.At(1600, "LEFT", "ABOVE");
            r.Pointer = new Point(-1080, -100);
            r.At(1610, "ABOVE");
            r.Settings.Wake = false;
            r.At(1620, "LEFT", "ABOVE");
            r.Session.Reset();
            r.Session.Toggle();
            r.Settings.Wake = true;
            r.Pointer = Point.Empty;
            r.At(1630, "LEFT", "ABOVE"); // No stale wake timers after reset.
            r.Settings.ReturnMs = 0;
            r.Pointer = new Point(-1, 0);
            r.At(1640, "ABOVE");
            r.Pointer = Point.Empty;
            r.At(1641, "LEFT", "ABOVE");
        }

        private static void TriggerRules()
        {
            var r = new Rig();
            var p = r.Settings;
            p.Trigger = "full";
            p.Excluded.Add("Video.EXE");
            Check(Session.Matches(p, App("game.exe"), r.Main), "fullscreen on primary");
            Check(!Session.Matches(p, App("video.exe"), r.Main), "case-insensitive exclusion");
            Check(!Session.Matches(p, App("game.exe", false), r.Main), "ordinary window");
            Check(!Session.Matches(p, App("game.exe", true, "LEFT"), r.Main), "fullscreen on secondary");
            Check(!Session.Matches(p, null, r.Main) && !Session.Matches(p, r.Focus, null) &&
                  !Session.Matches(p, new FocusInfo { Id = "MAIN", Fullscreen = true }, r.Main), "no usable focus");
            p.Trigger = "games";
            p.Games.Add("Game.EXE");
            Check(Session.Matches(p, App("game.exe", false), r.Main), "selected windowed game");
            Check(!Session.Matches(p, App("MyGame.exe"), r.Main), "exact executable matching");
            Check(!Session.Matches(p, App("game.exe", true, "LEFT"), r.Main), "selected game on secondary");
            p.Trigger = "manual";
            Check(!Session.Matches(p, App("game.exe"), r.Main), "manual never auto-starts");
        }

        private static void AutomaticTiming()
        {
            var r = new Rig();
            r.Settings.Trigger = "full";
            r.Settings.StartMs = 800;
            r.At(0);
            r.At(799);
            r.Focus = App("B.exe");
            r.At(800);
            r.At(1599);
            r.At(1600, "LEFT");
            Check(r.Session.Automatic && !r.Session.Manual, "start delay belongs to one game");
            r.Focus = App("A.exe");
            r.At(1620, "LEFT"); // Direct switches between matching games must not flash.
            r.Focus = App("B.exe");
            r.At(1660, "LEFT");
            r.Focus = null;
            r.At(1700, "LEFT");
            r.At(1879, "LEFT");
            r.Focus = App("B.exe");
            r.At(1880, "LEFT");
            r.Focus = App("Chat.exe", false);
            r.At(1900, "LEFT");
            r.At(2080);
            Check(!r.Session.Active, "sustained focus loss restores the desktop");
            r.Focus = App("B.exe");
            r.At(2200);
            r.At(2999);
            r.At(3000, "LEFT");
            r.Session.Toggle();
            r.At(3010);
            r.At(6810);
            Check(!r.Session.Active, "manual off wins while the same game keeps focus");
            r.Focus = App("A.exe");
            r.At(7000);
            r.At(7799);
            r.At(7800, "LEFT");
            r.Session.Toggle();
            r.Focus = null;
            r.At(8000);
            r.At(8400);
            r.Focus = App("A.exe");
            r.At(8600);
            r.At(9400, "LEFT");
            r.Session.Reset();
            r.At(9500);
            Check(!r.Session.Active, "reset also clears pending activation");
        }

        private static void TopologyChanges()
        {
            var r = new Rig();
            r.Settings.Trigger = "games";
            r.Settings.Games.Add("A.exe");
            r.Settings.StartMs = 0;
            r.Focus = App("a.EXE", false);
            r.At(0, "LEFT");
            r.Settings.Disabled.Add("left");
            r.At(1);
            Check(!r.Session.Active, "all targets disabled");
            r.Settings.Disabled.Clear();
            r.Settings.Trigger = "manual";
            r.Session.Toggle();
            r.At(2, "LEFT");
            r.Screens.Remove(r.Main);
            r.At(3);
            Check(!r.Session.Active, "missing primary");
            r.Screens.Clear();
            r.Screens.Add(r.Main);
            r.Session.Toggle();
            r.At(4);
            Check(!r.Session.Active, "single monitor");
            r.Screens.Add(Screen("NEW", 1920, 0, 1280, 720));
            r.At(5);
            r.Session.Toggle();
            r.At(6, "NEW");
            r.Screens.Clear();
            r.At(7);
            Check(!r.Session.Active, "all displays detached");
        }

        private static void Sanitize()
        {
            var p = new Preferences {
                Trigger = "bad", Tint = null, Shape = "", Shortcut = null,
                Shade = 110, Extra = -4, StartMs = Int32.MaxValue, ReturnMs = -1, FadeMs = 30000,
                Games = new List<string> { "Fine.exe", "FINE.exe", null, @"C:\old.exe", "video.txt", " " },
                Disabled = new List<string> { "M1", "m1", "M2", "" }, Excluded = null
            };
            p.Validate();
            Check(p.Trigger == "manual" && p.Shape == "radial" && p.Shortcut == "F9" && p.Tint == "ink", "unsupported preferences");
            Check(p.Shade == 95 && p.Extra == 0 && p.StartMs == 3000 && p.ReturnMs == 0 && p.FadeMs == 1500, "numeric limits");
            Check(p.Games.SequenceEqual(new[] { "Fine.exe" }) && p.Disabled.SequenceEqual(new[] { "M1", "M2" }) &&
                  p.Excluded.Count == 0, "application and monitor lists");
        }

        private static void Persistence()
        {
            string dir = Path.Combine(Path.GetTempPath(), "DuskChecks-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "settings.xml");
            var store = new Store(path);
            try
            {
                var p = store.Load();
                Check(store.Warning == null && p.Trigger == "manual" && !File.Exists(path), "no settings on first run");
                p.Shape = "seam"; p.Tint = "blue"; p.Shade = 71; p.Extra = 24;
                p.Games.Add("月夜 & 雾谷.exe"); p.Excluded.Add("Video.exe");
                p.Disabled.Add(@"\\?\DISPLAY#MODEL#5&0&UID100");
                p.Wake = false; p.TrayOnClose = false; p.Trigger = "games"; p.Shortcut = "Off";
                Check(store.Save(p), "first write");
                var copy = new Store(path).Load();
                Check(copy.Shape == p.Shape && copy.Tint == p.Tint && copy.Shade == p.Shade && copy.Extra == p.Extra &&
                      copy.Games.SequenceEqual(p.Games) && copy.Excluded.SequenceEqual(p.Excluded) &&
                      copy.Disabled.SequenceEqual(p.Disabled) && !copy.Wake && !copy.TrayOnClose &&
                      copy.Trigger == "games" && copy.Shortcut == "Off", "roundtrip including Unicode and XML punctuation");
                p.Shade = 45;
                Check(store.Save(p) && store.Load().Shade == 45, "replacement write");
                Check(new Store(path + ".bak").Load().Shade == 71, "backup of previous version");
                using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    p.Shade = 25;
                    Check(!store.Save(p) && !String.IsNullOrEmpty(store.Warning), "write failure is visible");
                }
                Check(store.Load().Shade == 45 && Directory.GetFiles(dir, "*.tmp").Length == 0, "failed save keeps previous file");
                Check(store.Save(p) && store.Warning == null, "write retry");
                File.WriteAllText(path, "<Preferences><Shade>250</Shade><Games/><Trigger>x</Trigger></Preferences>");
                copy = new Store(path).Load();
                Check(copy.Shade == 95 && copy.Trigger == "manual", "sanitize loaded preferences");
                File.WriteAllText(path, "<Preferences>");
                var broken = new Store(path);
                Check(broken.Load().Trigger == "manual" && !String.IsNullOrEmpty(broken.Warning), "truncated document");
                File.WriteAllText(path, "<!DOCTYPE Preferences><Preferences><Trigger>full</Trigger></Preferences>");
                var dtd = new Store(path);
                Check(dtd.Load().Trigger == "manual" && !String.IsNullOrEmpty(dtd.Warning), "disallow DTD");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
                if (Directory.Exists(dir)) Directory.Delete(dir, false);
            }
        }

        public static void Run()
        {
            checks = 0;
            ManualAndLayout();
            MouseWake();
            TriggerRules();
            TopologyChanges();
            Sanitize();
            Persistence();
            AutomaticTiming();
            Console.WriteLine("Logic tests passed ({0} assertions).", checks);
        }

        private static void Main() { Run(); }
    }
}
