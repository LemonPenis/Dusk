using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Dusk
{
    internal sealed class DisplayInfo
    {
        public string Id, Name, Device;
        public bool Primary;
        public Rectangle Bounds;
        public int Scale,Hz;
        public bool? AdvancedColor;
        public string Details {
            get {return (Scale>0?"   "+Scale+"%":"")+(Hz>0?"   "+Hz+" Hz":"")+(AdvancedColor==true?"   高级颜色":"");}
        }
    }

    internal sealed class AppInfo
    {
        public string Exe, Title;
    }

    internal sealed class FocusInfo
    {
        public string Id = "", Exe = "";
        public bool Fullscreen, Valid;
    }

    // Call from a PerMonitorV2-aware thread. All rectangles and pointer positions
    // use physical pixels on the virtual desktop, including negative coordinates.
    internal static class Desktop
    {
        private const uint QdcOnlyActivePaths = 2;
        private const int InsufficientBuffer = 122;
        private const uint EddGetDeviceInterfaceName = 1;
        private const int DwmExtendedFrameBounds = 9, DwmCloaked = 14;
        private const int GwlStyle = -16, WsCaption = 0x00C00000;
        private const uint Th32csSnapProcess = 2;
        private static readonly uint OwnPid = GetCurrentProcessId();
        private static readonly HashSet<string> ShellApps = new HashSet<string>(
            new[] { "LockApp.exe", "LogonUI.exe", "Winlogon.exe", "dwm.exe", "SearchHost.exe",
                "SearchApp.exe", "SearchUI.exe", "StartMenuExperienceHost.exe", "ShellExperienceHost.exe",
                "ShellHost.exe", "TextInputHost.exe", "ScreenClippingHost.exe", "GameBar.exe",
                "GameBarFTServer.exe", "GameBarWidgets.exe", "Widgets.exe", "TaskSwitcher.exe",
                "SystemSettingsBroker.exe", "CredentialUIBroker.exe", "consent.exe" },
            StringComparer.OrdinalIgnoreCase);

        public static List<DisplayInfo> Displays()
        {
            var result = new List<DisplayInfo>();
            var names = ActiveMonitorNames();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            MonitorProc add = delegate(IntPtr monitor, IntPtr dc, IntPtr bounds, IntPtr data)
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                if (!GetMonitorInfoW(monitor, ref info) || info.Bounds.Right <= info.Bounds.Left ||
                    info.Bounds.Bottom <= info.Bounds.Top || String.IsNullOrEmpty(info.Device)) return true;

                MonitorDetails target;
                names.TryGetValue(info.Device, out target);
                string id = target.Path, name = target.Name;
                // Remote sessions and older display drivers may not implement CCD.
                if (String.IsNullOrWhiteSpace(id) || String.IsNullOrWhiteSpace(name))
                {
                    var d = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
                    for (uint n = 0; EnumDisplayDevicesW(info.Device, n, ref d, EddGetDeviceInterfaceName); ++n)
                    {
                        if ((d.Flags & 1) == 0) continue;
                        if (String.IsNullOrWhiteSpace(id)) id = d.InterfacePath;
                        if (String.IsNullOrWhiteSpace(name)) name = d.Name;
                        break;
                    }
                }
                if (String.IsNullOrWhiteSpace(id) || !seen.Add(id))
                {
                    id = info.Device;
                    if (!seen.Add(id)) return true;
                }
                if (String.IsNullOrWhiteSpace(name)) name = info.Device.Substring(info.Device.LastIndexOf('\\') + 1);
                uint dx,dy;
                int scale=0;
                try{if(GetDpiForMonitor(monitor,0,out dx,out dy)==0)scale=(int)Math.Round(dx*100.0/96);}
                catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
                result.Add(new DisplayInfo {
                    Id = id.ToUpperInvariant(), Name = name.Trim(), Device = info.Device,
                    Scale=scale, Hz=target.Hz, AdvancedColor=target.Advanced,
                    Primary = (info.Flags & 1) != 0, Bounds = info.Bounds.Rectangle
                });
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, add, IntPtr.Zero);
            result.Sort(delegate(DisplayInfo a, DisplayInfo b)
            {
                int primary = b.Primary.CompareTo(a.Primary);
                if (primary != 0) return primary;
                int left = a.Bounds.Left.CompareTo(b.Bounds.Left);
                return left != 0 ? left : a.Bounds.Top.CompareTo(b.Bounds.Top);
            });
            return result;
        }

        // Join each active GDI source (\\.\DISPLAYn) to its monitor interface
        // path. The path survives display renumbering on the same connector.
        private struct MonitorDetails {
            public string Name,Path;
            public bool? Advanced;
            public int Hz;
        }
        private static Dictionary<string, MonitorDetails> ActiveMonitorNames()
        {
            var names = new Dictionary<string, MonitorDetails>(StringComparer.OrdinalIgnoreCase);
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                uint count, modes;
                if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out count, out modes) != 0 ||
                    count == 0 || count > 1024 || modes > 4096) break;
                var paths = new DisplayPath[count];
                var scratch = new DisplayMode[modes];
                int code = QueryDisplayConfig(QdcOnlyActivePaths, ref count, paths, ref modes, scratch, IntPtr.Zero);
                if (code == InsufficientBuffer) continue; // Topology changed mid-query.
                if (code != 0) break;
                for (int i = 0; i < count; ++i)
                {
                    DisplayPath path = paths[i];
                    var source = new SourceName { Type = 1, Size = Marshal.SizeOf(typeof(SourceName)), Key = path.Source };
                    var target = new TargetName { Type = 2, Size = Marshal.SizeOf(typeof(TargetName)), Key = path.Target };
                    if (DeviceSource(ref source) == 0 && !String.IsNullOrEmpty(source.Device) &&
                        DeviceTarget(ref target) == 0 && !names.ContainsKey(source.Device))
                    {
                        var color=new ColorInfo{Type=9,Size=Marshal.SizeOf(typeof(ColorInfo)),Key=path.Target};
                        var description=new MonitorDetails{Name=target.Name,Path=target.Path};
                        if(DeviceColor(ref color)==0)description.Advanced=(color.Flags&2)!=0;
                        if(path.RateDenominator>0)description.Hz=(int)Math.Round((double)path.RateNumerator/path.RateDenominator);
                        names.Add(source.Device, description);
                    }
                }
                break;
            }
            return names;
        }

        public static Point Cursor()
        {
            Point p;
            return GetCursorPos(out p) ? p : new Point(Int32.MinValue, Int32.MinValue);
        }

        public static string NearestEdge(Rectangle reference, Rectangle target)
        {
            // When edges overlap on one axis, an offset portrait monitor still
            // faces its neighbour along the other axis, regardless of its height.
            int gapX = Math.Max(target.Left - reference.Right, reference.Left - target.Right);
            int gapY = Math.Max(target.Top - reference.Bottom, reference.Top - target.Bottom);
            double dx = (double)target.Left + target.Width * .5 - reference.Left - reference.Width * .5;
            double dy = (double)target.Top + target.Height * .5 - reference.Top - reference.Height * .5;
            bool horizontal = gapX != gapY ? gapX > gapY : Math.Abs(dx) >= Math.Abs(dy);
            return horizontal ? (dx >= 0 ? "left" : "right") : (dy >= 0 ? "top" : "bottom");
        }

        public static FocusInfo Foreground(List<DisplayInfo> screens)
        {
            var focus = new FocusInfo();
            if (screens == null || screens.Count == 0) return focus;
            IntPtr window = GetForegroundWindow();
            uint pid = WindowProcess(window);
            if (pid == 0 || IsIconic(window)) return focus;
            string exe = Executable(pid);
            if (ShellApps.Contains(exe)) return focus;

            Rect raw, frame;
            if (!GetWindowRect(window, out raw)) return focus;
            if (DwmRectangle(window, DwmExtendedFrameBounds, out frame, 16) != 0 ||
                frame.Right <= frame.Left || frame.Bottom <= frame.Top) frame = raw;
            var monitor = MonitorFor(screens, frame.Rectangle);
            if (monitor == null) return focus;
            focus.Id = monitor.Id;
            focus.Exe = exe;
            focus.Valid = true;
            bool caption = (GetWindowLongW(window, GwlStyle) & WsCaption) == WsCaption;
            // DWM strips resize borders, so a maximized window with an auto-hidden
            // taskbar can appear to cover the whole display. Check the client too.
            Rect client;
            Point origin = new Point();
            if (GetClientRect(window, out client) && ClientToScreen(window, ref origin))
            {
                Rectangle area = new Rectangle(origin, client.Rectangle.Size);
                focus.Fullscreen = CoversDisplay(frame.Rectangle, area, monitor.Bounds, IsZoomed(window), caption);
            }
            return focus;
        }

        internal static DisplayInfo MonitorFor(List<DisplayInfo> screens, Rectangle frame)
        {
            DisplayInfo best = null;
            long largest = 0;
            foreach (var screen in screens)
            {
                Rectangle intersection = Rectangle.Intersect(screen.Bounds, frame);
                long area = (long)intersection.Width * intersection.Height;
                if (area > largest) { largest = area; best = screen; }
            }
            return best;
        }

        internal static bool CoversDisplay(Rectangle frame, Rectangle client, Rectangle display, bool zoomed, bool caption)
        {
            if (zoomed && caption) return false;
            return SameBounds(display, frame) && SameBounds(display, client);
        }

        private static bool SameBounds(Rectangle a, Rectangle b)
        {
            const int tolerance = 2;
            return a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0 &&
                Math.Abs((long)a.Top - b.Top) <= tolerance && Math.Abs((long)a.Bottom - b.Bottom) <= tolerance &&
                Math.Abs((long)a.Left - b.Left) <= tolerance && Math.Abs((long)a.Right - b.Right) <= tolerance;
        }

        public static List<AppInfo> Apps()
        {
            var result = new List<AppInfo>();
            var names = ProcessNames(0);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            EnumWindows(delegate(IntPtr window, IntPtr data)
            {
                uint pid = WindowProcess(window);
                string exe;
                if (pid == 0 || !names.TryGetValue(pid, out exe) || ShellApps.Contains(exe) || seen.Contains(exe) ||
                    !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return true;
                var caption = new StringBuilder(512);
                if (GetWindowTextW(window, caption, caption.Capacity) <= 0) return true;
                string title = caption.ToString().Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (title.Length == 0) return true;
                seen.Add(exe);
                result.Add(new AppInfo { Exe = exe, Title = title });
                return true;
            }, IntPtr.Zero);
            result.Sort(delegate(AppInfo a, AppInfo b) { return StringComparer.OrdinalIgnoreCase.Compare(a.Exe, b.Exe); });
            return result;
        }

        private static uint WindowProcess(IntPtr window)
        {
            uint pid;
            // App pickers should include a game minimized by Alt+Tab. Only the
            // foreground detection path rejects iconic windows.
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0 ||
                pid == 0 || pid == OwnPid || !IsWindowVisible(window)) return 0;
            int cloaked;
            if (DwmNumber(window, DwmCloaked, out cloaked, 4) == 0 && cloaked != 0) return 0;
            string name = WindowClass(window);
            switch (name)
            {
                case "": case "Progman": case "WorkerW": case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd": case "MultitaskingViewFrame": case "TaskSwitcherWnd":
                case "XamlExplorerHostIslandWindow": case "NotifyIconOverflowWindow":
                case "Windows.UI.Composition.DesktopWindowContentBridge": case "#32768":
                    return 0;
                case "ApplicationFrameWindow":
                    // The child CoreWindow identifies the actual UWP application.
                    uint app = 0;
                    EnumChildWindows(window, delegate(IntPtr child, IntPtr data)
                    {
                        uint owner;
                        if (GetWindowThreadProcessId(child, out owner) != 0 && owner != pid && owner != OwnPid &&
                            WindowClass(child) == "Windows.UI.Core.CoreWindow") app = owner;
                        return app == 0;
                    }, IntPtr.Zero);
                    if (app != 0) return app;
                    break;
            }
            return pid;
        }

        private static string WindowClass(IntPtr window)
        {
            var name = new StringBuilder(256);
            return GetClassNameW(window, name, name.Capacity) == 0 ? "" : name.ToString();
        }

        [ThreadStatic] private static uint lastPid;
        [ThreadStatic] private static string lastExe;
        [ThreadStatic] private static int lastLookup;

        private static string Executable(uint pid)
        {
            int age = unchecked(Environment.TickCount - lastLookup);
            if (pid != lastPid || age < 0 || age >= (String.IsNullOrEmpty(lastExe) ? 1500 : 30000))
            {
                lastPid = pid;
                lastLookup = Environment.TickCount;
                ProcessNames(pid).TryGetValue(pid, out lastExe);
            }
            return lastExe ?? "";
        }

        // A process-name snapshot avoids opening game handles. Polling an unchanged
        // foreground process only rechecks the name occasionally for PID reuse.
        private static Dictionary<uint, string> ProcessNames(uint only)
        {
            var result = new Dictionary<uint, string>();
            IntPtr snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
            if (snapshot == new IntPtr(-1) || snapshot == IntPtr.Zero) return result;
            try
            {
                var item = new ProcessEntry { Size = Marshal.SizeOf(typeof(ProcessEntry)) };
                for (bool ok = Process32FirstW(snapshot, ref item); ok; ok = Process32NextW(snapshot, ref item))
                {
                    if (only != 0 && only != item.Id) continue;
                    if (!String.IsNullOrWhiteSpace(item.Name))
                    {
                        int start = Math.Max(item.Name.LastIndexOf('\\'), item.Name.LastIndexOf('/')) + 1;
                        string name = item.Name.Substring(start);
                        if (name.Length != 0) result[item.Id] = name;
                    }
                    if (only != 0) break;
                }
            }
            finally { CloseHandle(snapshot); }
            return result;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle Rectangle { get { return System.Drawing.Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Bounds, Work;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string InterfacePath;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string RegistryKey;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceKey { public uint AdapterLow, AdapterHigh, Id; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ColorInfo {
            public int Type, Size;
            public DeviceKey Key;
            public uint Flags,Encoding,Bits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DisplayPath
        {
            public DeviceKey Source;
            public uint SourceMode, SourceFlags;
            public DeviceKey Target;
            public uint TargetMode, Technology, Rotation, Scaling, RateNumerator, RateDenominator;
            public uint ScanLineOrdering, Available, TargetFlags, Flags;
        }

        // DISPLAYCONFIG_MODE_INFO: 16-byte header and a 48-byte union. Only
        // the path list is used, but Windows also needs a full mode buffer.
        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct DisplayMode { public uint Type; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SourceName
        {
            public int Type, Size;
            public DeviceKey Key;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TargetName
        {
            public int Type, Size;
            public DeviceKey Key;
            public uint Flags, Technology, ManufacturerAndProduct, Connector;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public int Size;
            public uint Usage, Id;
            public UIntPtr DefaultHeap;
            public uint Module, Threads, ParentId, Priority, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        }

        private delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr bounds, IntPtr data);
        private delegate bool WindowProc(IntPtr window, IntPtr data);

        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc callback, IntPtr data);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern bool EnumDisplayDevicesW(string device, uint index, ref DisplayDevice dev, uint flags);
        [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint count, [Out] DisplayPath[] paths, ref uint modeCount, [Out] DisplayMode[] modes, IntPtr topology);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DeviceSource(ref SourceName source);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DeviceTarget(ref TargetName target);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DeviceColor(ref ColorInfo color);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor,int mode,out uint x,out uint y);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect area);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect area);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point origin);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetClassNameW(IntPtr window, StringBuilder name, int count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetWindowTextW(IntPtr window, StringBuilder title, int count);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowProc callback, IntPtr data);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmRectangle(IntPtr window, int attribute, out Rect value, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmNumber(IntPtr window, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry item);
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry item);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
