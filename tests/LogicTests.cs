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
            Check(r.Session.WakeDeadline(Epoch+1100,Epoch+2000)==Epoch+1500 &&
                r.Session.WakeDeadline(Epoch+1500,Epoch+2000)==Epoch+1600,
                "scheduler picks the earliest unexpired whole-display wake deadline");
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

        private static void Spotlight()
        {
            var r = new Rig();
            var p = r.Settings;
            r.Screens.Add(Screen("ABOVE", 0, -2160, 3840, 2160));
            r.Screens.Add(Screen("CLONE", 0, 0, 1920, 1080));
            p.WakeMode = "spot";
            p.ReturnMs = 500;
            p.Radius = 325; p.Feather = 20; p.Follow = 61;
            p.SetZone("LEFT", new RectangleF(.25f, .25f, .5f, .5f));
            r.Session.Toggle();
            Check(!r.At(0, "LEFT", "ABOVE").Any(m=>m.Spot) && !r.Session.TrackingSpot,
                "primary cursor does not activate any spotlight");
            r.Pointer = new Point(-1080, -100);
            var left = r.At(1, "LEFT", "ABOVE").Single(m=>m.Spot);
            Check(left.Id=="LEFT" && left.Pointer==PointF.Empty && r.Session.TrackingSpot,
                "portrait screen with a negative origin starts at normalized zero");
            Check(left.Radius==325 && left.Feather==20 && left.Follow==61 && left.Keep==p.Zone("LEFT"),
                "spotlight tuning and fixed bright zone coexist");
            r.Pointer = new Point(-1, 1819);
            left = r.At(2, "LEFT", "ABOVE").Single(m=>m.Spot);
            Check(left.Pointer==new PointF(1,1), "bottom right pixel is exactly one on both axes");
            r.Pointer = new Point(1920, -1080);
            var both = r.At(3, "LEFT", "ABOVE");
            var above = both.Single(m=>m.Id=="ABOVE");
            Check(above.Spot && Math.Abs(above.Pointer.X-.5)<.001 && Math.Abs(above.Pointer.Y-.5)<.001,
                "4K monitor uses its own dimensions");
            Check(both.Single(m=>m.Id=="LEFT").Pointer==left.Pointer && both.All(m=>m.Spot),
                "each display holds its last position for the configured return delay");
            Check(r.Session.WakeDeadline(Epoch+3,Epoch+400)==Epoch+400 &&
                r.Session.WakeDeadline(Epoch+3,Epoch+800)==Epoch+502 &&
                r.Session.WakeDeadline(Epoch+502,Epoch+800)==Epoch+503 &&
                r.Session.WakeDeadline(Epoch+503,Epoch+800)==Epoch+800,
                "spotlight deadlines respect the fallback and skip every expired display");
            r.Pointer = Point.Empty;
            Check(r.At(501, "LEFT", "ABOVE").All(m=>m.Spot) && !r.Session.TrackingSpot,
                "no high-speed tracking during return delay");
            Check(r.At(502, "LEFT", "ABOVE").Single(m=>m.Spot).Id=="ABOVE", "first delay elapsed");
            Check(!r.At(503, "LEFT", "ABOVE").Any(m=>m.Spot), "second delay elapsed");

            r.Pointer = new Point(-540, 0);
            r.At(600, "LEFT", "ABOVE");
            p.WakeMode = "whole";
            r.Pointer = Point.Empty;
            r.At(601, "LEFT", "ABOVE");
            r.Pointer = new Point(-540, 0);
            r.At(602, "ABOVE");
            p.WakeMode = "spot"; r.Pointer = Point.Empty;
            Check(!r.At(603, "LEFT", "ABOVE").Any(m=>m.Spot), "no stale coordinates after changing wake mode");
            r.Pointer = new Point(-540, 0); r.At(604, "LEFT", "ABOVE");
            p.Wake = false;
            Check(!r.At(605, "LEFT", "ABOVE").Any(m=>m.Spot) && !r.Session.TrackingSpot,
                "turning off wake suppresses tracking immediately");
            Check(r.Session.WakeDeadline(Epoch+605,Epoch+2000)==Epoch+2000, "disabled wake clears scheduler deadlines");
            p.Wake = true; r.Pointer = Point.Empty;
            Check(!r.At(606, "LEFT", "ABOVE").Any(m=>m.Spot), "re-enabling wake does not resurrect old positions");
            p.ReturnMs = 0; r.Pointer = new Point(-2, 0);
            Check(r.At(607, "LEFT", "ABOVE").Any(m=>m.Spot), "zero delay still wakes while hovering");
            r.Pointer = Point.Empty;
            Check(!r.At(608, "LEFT", "ABOVE").Any(m=>m.Spot), "zero delay restores immediately upon leaving");
            r.Pointer = new Point(-2, 0);
            p.Disabled.Add("left");
            Check(!r.At(609, "ABOVE").Any(m=>m.Spot) && !r.Session.TrackingSpot, "disabled displays ignore the cursor");
            p.Disabled.Clear(); p.ReturnMs = 2500;
            r.At(610, "LEFT", "ABOVE");
            r.Session.Stop();
            Check(!r.Session.TrackingSpot && !r.Session.Active, "stop ends spotlight tracking synchronously");
            r.Pointer = Point.Empty;
            r.Session.Toggle();
            Check(!r.At(611, "LEFT", "ABOVE").Any(m=>m.Spot), "stop clears all pending wake delays");
        }

        private static void AdvancedAppearance()
        {
            var r = new Rig();
            var p = r.Settings;
            p.Shape = "radial"; p.Geometry = "rect"; p.Range = 115; p.Softness = 46;
            p.CenterX = 0; p.CenterY = 100;
            p.Left = 12; p.Top = 34; p.Right = 56; p.Bottom = 78;
            r.Session.Toggle();
            var m = r.At(0, "LEFT").Single();
            Check(m.Geometry=="rect" && m.Range==115 && m.Softness==46 && m.CenterX==0 && m.CenterY==100 &&
                m.Left==12 && m.Top==34 && m.Right==56 && m.Bottom==78, "independent edge and geometry tuning");
            p.Shade = p.Left = p.Top = p.Right = p.Bottom = 0;
            Check(p.NoShade, "a vignette with zero shade and all four edges off has no effect");
            p.Shape = "seam";
            Check(!p.NoShade, "zero radial edge weights do not disable the seam");
            foreach(string edge in new[]{"top","bottom","left","right","auto"}){
                p.Edge = edge;
                m = r.At(1, "LEFT").Single();
                Check(m.Edge==(edge=="auto"?"right":edge) && m.Range==115, "seam direction and length " + edge);
            }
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

        private static void Deadlines()
        {
            var r = new Rig();
            var p = r.Settings;
            var s = r.Session;
            p.Trigger = "full"; p.StartMs = 370;
            r.At(0);
            Check(s.NextCheck(p,Epoch,50)==50 && s.NextCheck(p,Epoch,1000)==370,
                "polling is bounded by both fallback and automatic start deadline");
            r.Focus = App("a.EXE");
            r.At(300);
            Check(s.NextCheck(p,Epoch+300,1000)==70 && s.NextCheck(p,Epoch+400,1000)==1,
                "capitalization changes never restart activation and missed deadlines retry quickly");
            r.At(400,"LEFT");
            Check(s.NextCheck(p,Epoch+400,1000)==1000, "no expired activation timers while active");
            r.Focus = null;
            r.At(401,"LEFT");
            Check(s.NextCheck(p,Epoch+470,1000)==111, "loss of focus deadline");
            r.At(581);
            Check(s.NextCheck(p,Epoch+581,1000)==1000, "idle returns to regular polling");
            p.StartMs = 0; r.Focus = App("Game.exe");
            r.At(600,"LEFT");
            s.Stop();
            r.Focus = App("GAME.EXE");
            r.At(601);
            Check(s.NextCheck(p,Epoch+601,1000)==1000, "manual override never spins on an expired activation");
            r.Focus = null;
            r.At(602);
            Check(s.NextCheck(p,Epoch+602,1000)==180, "manual override clears on sustained loss of focus");
            r.At(782);
            r.Focus = App("Game.exe");
            r.At(783,"LEFT");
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
                WakeMode = null, Geometry = null, Curve = "wave", Edge = "near", LightMs = Int32.MinValue,
                Radius = 5, Feather = -3, Follow = 0, Range = -1, Softness = 111, CenterX = -9, CenterY = 101,
                Left = -2, Top = 124, Right = -7, Bottom = 104,
                Presets = new List<AmbiencePreset> {
                    new AmbiencePreset {Name=" Work ", Radius=999, Follow=101, Feather=120, Range=151, Softness=-1, LightMs=1600},
                    new AmbiencePreset {Name="work"}, new AmbiencePreset {Name=" 日常 "}, new AmbiencePreset(), null },
                Games = new List<string> { "Fine.exe", "FINE.exe", null, @"C:\old.exe", "video.txt", " " },
                Disabled = new List<string> { "M1", "m1", "M2", "" }, Excluded = null
            };
            p.Validate();
            Check(p.Trigger == "manual" && p.Shape == "radial" && p.Shortcut == "F9" && p.Tint == "ink", "unsupported preferences");
            Check(p.Shade == 95 && p.Extra == 0 && p.StartMs == 3000 && p.ReturnMs == 0 && p.FadeMs == 1500, "numeric limits");
            Check(p.Games.SequenceEqual(new[] { "Fine.exe" }) && p.Disabled.SequenceEqual(new[] { "M1", "M2" }) &&
                  p.Excluded.Count == 0, "application and monitor lists");
            Check(p.WakeMode=="whole" && p.Geometry=="ellipse" && p.Curve=="smooth" && p.Edge=="auto",
                "unsupported wake, shape, direction and easing values recover safely");
            Check(p.Radius==60 && p.Feather==0 && p.Follow==1 && p.Range==30 && p.Softness==100 && p.LightMs==0,
                "spotlight and vignette bounds");
            Check(p.CenterX==0 && p.CenterY==100 && p.Left==0 && p.Top==100 && p.Right==0 && p.Bottom==100,
                "geometry limits");
            var saved = p.Presets.Single();
            Check(saved.Name=="Work" && saved.Radius==500 && saved.Follow==100 && saved.Feather==100 &&
                saved.Range==150 && saved.Softness==0 && saved.LightMs==1500,
                "loaded presets cannot shadow built-ins, duplicate names or escape validation");
        }

        private static void Presets()
        {
            var p = new Preferences {
                Trigger="games", StartMs=234, TrayOnClose=false, Shortcut="Off", WakeMode="spot",
                MatchGame=true, FadeMs=0, LightMs=840, Curve="sine", ReturnMs=1203, Radius=225 };
            p.Games.Add("Game.exe"); p.Excluded.Add("Office.exe"); p.Disabled.Add("TV");
            p.SetZone("LEFT", new RectangleF(.1f,.2f,.3f,.4f));
            string[] names={"日常","攻略","沉浸","影院","恐怖","纯黑"};
            string[] tints={"ink","ink","blue","amber","ink","ink"};
            int[] shades={30,50,65,80,90,95}, extras={20,35,60,75,90,100};
            Check(p.PresetNames().SequenceEqual(names) && p.MatchingPresetName()==null, "stable built-in names");
            for(int i=0;i<names.Length;i++){
                p.UsePreset(names[i]);
                Check(p.Shade==shades[i] && p.Extra==extras[i] && p.Tint==tints[i] && p.MatchingPresetName()==names[i],
                    "built-in " + names[i]);
                Check(!p.SavePreset(names[i]) && !p.RemovePreset(names[i]) && p.HasPreset(names[i]),
                    "built-in preset cannot be replaced or removed");
            }
            Check(p.MatchGame && p.WakeMode=="spot" && p.Radius==225 && p.ReturnMs==1203 &&
                p.FadeMs==0 && p.LightMs==840 && p.Curve=="sine", "quick looks retain interaction settings");
            Check(p.SavePreset("  Moon 夜  ") && p.MatchingPresetName()=="Moon 夜" && p.HasPreset("MOON 夜"),
                "custom snapshots take precedence over a matching built-in");
            p.Geometry="circle"; p.Shape="seam"; p.Edge="bottom"; p.Tint="iris"; p.Shade=33; p.Extra=88;
            p.CenterX=32; p.CenterY=67; p.Left=2; p.Top=5; p.Right=7; p.Bottom=19;
            p.Range=38; p.Softness=32; p.Feather=75; p.Follow=99; p.Wake=false;
            Check(p.MatchingPresetName()==null && p.SavePreset("moon 夜") && p.PresetNames().Count==7,
                "case-insensitive overwrite preserves the original slot");
            p.ResetEffects();
            Check(p.Matches(new Ambience(),false) && !p.Presets.Single().Matches(p,false),
                "reset leaves the saved snapshot untouched");
            p.UsePreset(" MOON 夜 ");
            Check(p.MatchingPresetName()=="Moon 夜" && p.Geometry=="circle" && p.Shape=="seam" &&
                p.Edge=="bottom" && p.Tint=="iris" && p.Shade==33 && p.Extra==88 && p.MatchGame,
                "custom atmosphere restores all visual choices");
            Check(p.CenterX==32 && p.CenterY==67 && p.Left==2 && p.Top==5 && p.Right==7 && p.Bottom==19 &&
                p.Range==38 && p.Softness==32, "custom atmosphere restores vignette tuning");
            Check(!p.Wake && p.WakeMode=="spot" && p.Feather==75 && p.Follow==99 && p.Radius==225 &&
                p.FadeMs==0 && p.LightMs==840 && p.Curve=="sine" && p.ReturnMs==1203,
                "custom atmosphere restores independent fades, wake and spotlight tuning");
            p.UsePreset("missing");
            Check(p.RemovePreset("Moon 夜") && !p.RemovePreset("Moon 夜") && p.Shade==33 && p.MatchingPresetName()==null,
                "unknown or deleted presets do not mutate the active effect");
            Check(p.Trigger=="games" && p.Games.Single()=="Game.exe" && p.Excluded.Single()=="Office.exe" &&
                p.StartMs==234 && !p.TrayOnClose && p.Shortcut=="Off" && p.Disabled.Single()=="TV" &&
                p.Zone("LEFT")==new RectangleF(.1f,.2f,.3f,.4f), "presets never change automation, shortcuts or layout");
            Check(!p.SavePreset(null) && !p.SavePreset(" ") && !p.SavePreset(" 影院 ") &&
                !p.SavePreset("Line\nBreak") && !p.SavePreset("Bad\ud800") &&
                !p.SavePreset(new string('A',Preferences.MaximumNameLength+1)), "invalid names rejected");
            for(int i=0;i<Preferences.MaximumPresets;i++) Check(p.SavePreset("look "+i), "add custom preset " + i);
            Check(!p.SavePreset("one too many") && p.SavePreset("LOOK 1") && p.RemovePreset("LOOK 2") &&
                p.SavePreset("昼 <&> 夜"), "capacity respects overwrites and deletions");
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
                File.WriteAllText(path, "<Preferences><Shape>seam</Shape><Tint>blue</Tint><Trigger>games</Trigger>"+
                    "<Shortcut>Off</Shortcut><Shade>63</Shade><Extra>39</Extra><FadeMs>715</FadeMs><StartMs>82</StartMs>"+
                    "<ReturnMs>216</ReturnMs><Wake>false</Wake><TrayOnClose>false</TrayOnClose><MatchGame>true</MatchGame>"+
                    "<Zones><BrightZone><Display>M</Display><Left>0.5</Left><Top>0.1</Top><Width>0.1</Width><Height>0.3</Height>"+
                    "</BrightZone></Zones><Games><string>A.exe</string></Games></Preferences>");
                copy = store.Load();
                Check(store.Warning==null && copy.FadeMs==715 && copy.LightMs==715 && copy.Geometry=="ellipse" &&
                    copy.WakeMode=="whole" && !copy.Wake && copy.MatchGame && copy.Curve=="smooth" && copy.ReturnMs==216,
                    "v1.1.1 duration migrates to both fades while preserving old wake and tint behavior");
                Check(copy.Shape=="seam" && copy.Tint=="blue" && copy.Trigger=="games" && copy.Shortcut=="Off" &&
                    copy.Shade==63 && copy.Extra==39 && copy.StartMs==82 && !copy.TrayOnClose &&
                    !copy.Zone("M").IsEmpty && copy.Games.Single()=="A.exe", "legacy field order and collections");
                copy.LightMs=0; copy.Curve="linear"; copy.Edge="top"; copy.Wake=true; copy.WakeMode="spot";
                copy.Geometry="rect"; copy.Left=30; copy.Radius=395;
                Check(copy.SavePreset("夜 <&> 读") && store.Save(copy), "persist a Unicode preset");
                var restored = store.Load();
                Check(store.Warning==null && restored.LightMs==0 && restored.FadeMs==715 && restored.Curve=="linear" &&
                    restored.MatchingPresetName()=="夜 <&> 读", "explicit zero and asymmetric durations survive restart");
                restored.ResetEffects(); restored.UsePreset("夜 <&> 读");
                Check(restored.Matches(copy,false) && restored.WakeMode=="spot" && restored.Geometry=="rect" &&
                    restored.Left==30 && restored.Radius==395 && restored.LightMs==0, "persistent custom snapshot");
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
            Spotlight();
            AdvancedAppearance();
            TriggerRules();
            Deadlines();
            TopologyChanges();
            Sanitize();
            Presets();
            Persistence();
            AutomaticTiming();
            Console.WriteLine("Logic tests passed ({0} assertions).", checks);
        }

        private static void Main() { Run(); }
    }
}
