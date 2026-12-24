using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Reflection;
using System.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;
using Microsoft.Win32;

[assembly: AssemblyTitle("暮屏 Dusk")]
[assembly: AssemblyDescription("双屏游戏副屏调暗工具")]
[assembly: AssemblyProduct("Dusk")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace Dusk
{
    internal static class Program
    {
        public static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Dusk");
        [STAThread]
        public static void Main(string[] args)
        {
            Guid ticket;
            bool updated=Upgrade.Ticket(args,out ticket);
            Upgrade upgrade=null;
            using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Dusk.Open.90F1D6"))
            using(var mutex=new Mutex(false,@"Local\Dusk.Main.90F1D6")){
                bool owner;
                try {owner=mutex.WaitOne(0);} catch(AbandonedMutexException){owner=true;}
                if(!owner){signal.Set();return;}
                try{
                    var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                    using(var runtime=new Runtime(new Store(Path.Combine(Home,"settings.xml")))){
                        runtime.Initialize(args.Contains("--tray"));
                        if(updated)app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                            runtime.view.Notify("更新完成，当前版本 v"+Upgrade.Current);
                            Upgrade.Signal(ticket);
                        }));
                        var reg=ThreadPool.RegisterWaitForSingleObject(signal,delegate{
                            if(!app.Dispatcher.HasShutdownStarted)
                                app.Dispatcher.BeginInvoke(new Action(runtime.Restore));
                        },null,Timeout.Infinite,false);
                        try{app.Run();}finally{reg.Unregister(null);}
                        upgrade=runtime.Pending;
                    }
                }catch(Exception ex){
                    if(updated)return;
                    string detail=ex.GetBaseException().Message;
                    MessageBox.Show("暮屏无法继续运行。所有遮光窗口已关闭。\n\n"+detail,"暮屏 Dusk",MessageBoxButton.OK,MessageBoxImage.Warning);
                } finally {mutex.ReleaseMutex();}
            }
            if(upgrade!=null)upgrade.Relaunch();
        }
    }

    internal sealed partial class Runtime : IDisposable
    {
        const int HotkeyId=0x1A79;
        const string RunPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName="Dusk.MonitorDimmer";
        [DllImport("user32.dll", SetLastError=true)] static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Drawing.Rectangle r);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h,uint flags);

        readonly Store store;
        readonly Preferences prefs;
        readonly Session session=new Session();
        readonly OverlayManager engine=new OverlayManager();
        readonly Palette palette=new Palette();
        string paletteApp;
        readonly DispatcherTimer poll=new DispatcherTimer();
        readonly DispatcherTimer write=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(400)};
        readonly DispatcherTimer rescan=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(400)};
        readonly Stopwatch clock=Stopwatch.StartNew();
        List<DisplayInfo> screens=new List<DisplayInfo>();
        internal readonly Dashboard view;
        internal readonly Window window;
        IntPtr hwnd;
        HwndSource source;
        Forms.NotifyIcon tray;
        Forms.MenuItem command;
        Drawing.Icon icon;
        bool hotkey,quitting,disposed,rebuilding,paused,locked,dirty,ready,notified;
        bool cycle,picking,menuOpen,menuWantsOn;
        int hotkeySlot=HotkeyId;
        int enabled;
        string lastStatus=null;
        string StartupCommand{get{return "\""+Assembly.GetExecutingAssembly().Location+"\" --tray";}}

        public Runtime(Store config) {
            store=config;
            prefs=store.Load();
            view=new Dashboard(prefs);
            Rect work=SystemParameters.WorkArea;
            double width=Math.Max(420,Math.Min(900,work.Width-16)),height=Math.Max(360,Math.Min(690,work.Height-12));
            window=new Window {
                Title="暮屏 Dusk", Width=width, Height=height, MinWidth=Math.Min(width,780),MinHeight=Math.Min(height,465),
                Left=work.Left+Math.Max(0,(work.Width-width)/2), Top=work.Top+Math.Max(0,(work.Height-height)/2),
                WindowStartupLocation=WindowStartupLocation.Manual, WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.CanMinimize,
                FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI"), FontSize=14, Foreground=(Brush)Application.Current.FindResource("Ink"),
                Icon=view.Get<Image>("Logo").Source, Background=new SolidColorBrush(Color.FromRgb(18,19,26)),Content=view.Root
            };
            // Keep the controls visible on compact or highly scaled desktops.
            double scale=Math.Min(1,Math.Min(width/810,Math.Max(.86,height/685)));
            if(scale<1)view.Root.LayoutTransform=new ScaleTransform(scale,scale);
            var chrome=new WindowChrome{CaptionHeight=61*scale,CornerRadius=new CornerRadius(0),GlassFrameThickness=new Thickness(0),ResizeBorderThickness=new Thickness(0),UseAeroCaptionButtons=false};
            WindowChrome.SetWindowChrome(window,chrome);
            foreach(var id in new[]{"Tabs","SystemButtons","Picker"})WindowChrome.SetIsHitTestVisibleInChrome(view.Get<FrameworkElement>(id),true);
            window.Closing+=Closing;
            window.Closed+=(o,e)=>{Dispose();Application.Current.Shutdown();};
            poll.Tick+=(o,e)=>Evaluate();
            write.Tick+=(o,e)=>Flush();
            rescan.Tick+=(o,e)=>Refresh();
            view.Request+=OnRequest;
            view.ZoneRequested+=PickZone;
            view.Changed+=OnChange;
        }
        public void Initialize(bool hidden){
            hwnd=new WindowInteropHelper(window).EnsureHandle();
            source=HwndSource.FromHwnd(hwnd);
            source.AddHook(Message);
            SystemEvents.DisplaySettingsChanged+=Topology;
            SystemEvents.SessionSwitch+=SessionChanged;
            SystemEvents.PowerModeChanged+=PowerChanged;
            Application.Current.SessionEnding+=Ending;
            InitTray();
            SetKey();
            Refresh();
            view.SetStartup(StartupEnabled());
            if(store.Warning!=null)view.Notify(store.Warning);
            if(!hidden)Restore();
        }
        void InitTray(){
            using(var stream=Dashboard.Resource("Dusk.ico"))
            using(var raw=new Drawing.Icon(stream,32,32))icon=(Drawing.Icon)raw.Clone();
            command=new Forms.MenuItem("立即调暗",delegate{
                if(!menuWantsOn){session.Stop();Evaluate();}
                else if(!session.Active)Toggle();
            });
            var menu=new Forms.ContextMenu(new[]{
                new Forms.MenuItem("打开暮屏",delegate{Restore();}){DefaultItem=true},command,
                new Forms.MenuItem("-"),new Forms.MenuItem("恢复亮度并退出",delegate{Quit();})
            });
            menu.Popup+=delegate{
                menuOpen=true;
                menuWantsOn=!session.Active;
                command.Text=menuWantsOn?"立即调暗":"恢复亮度";
            };
            menu.Collapse+=delegate{menuOpen=false;};
            tray=new Forms.NotifyIcon{Icon=icon,Text="暮屏 Dusk",ContextMenu=menu,Visible=true};
            tray.MouseClick+=(o,e)=>{if(e.Button==Forms.MouseButtons.Left)Restore();};
        }
        internal void Restore(){
            if(disposed||quitting||picking)return;
            if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
            if(MonitorFromWindow(hwnd,0)==IntPtr.Zero)Center();
            if(!window.IsVisible)window.Show();
            window.Activate();
            SetForegroundWindow(hwnd);
        }
        void Center(){
            var work=SystemParameters.WorkArea;
            window.Left=work.Left+Math.Max(0,(work.Width-window.Width)/2);
            window.Top=work.Top+Math.Max(0,(work.Height-window.Height)/2);
        }
        void PickZone(DisplayInfo screen,bool clear){
            if(picking||quitting||rebuilding)return;
            if(request!=null){view.Notify("请先完成或取消软件更新");return;}
            Drawing.RectangleF? region=Drawing.RectangleF.Empty;
            if(!clear){
                picking=true;
                poll.Stop();engine.Clear();
                try{
                    var current=Desktop.Displays().FirstOrDefault(s=>s.Id==screen.Id&&!s.Primary);
                    if(current==null||current.Bounds!=screen.Bounds){
                        Reconfigure();view.Notify("屏幕布局已变化，请重新选择。");return;
                    }
                    region=ZonePicker.Pick(window,screen);
                }catch(Exception){view.Notify("无法打开框选窗口，请重新检测显示器");return;}
                finally{picking=false;Evaluate();}
            }
            if(!region.HasValue||disposed)return;
            prefs.SetZone(screen.Id,region.Value);
            view.SetScreens(screens);
            OnChange("paint");
            view.Notify(clear?"常亮区已清除":"框内内容将保持原亮度");
        }
        void Closing(object sender,CancelEventArgs e){
            if(quitting||!prefs.TrayOnClose||tray==null)return;
            e.Cancel=true;
            if(view.Picking)view.Get<Button>("Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Hide();
            if(!notified){
                notified=true;
                tray.ShowBalloonTip(1800,"暮屏仍在运行","点击托盘月亮图标重新打开，右键可恢复亮度并退出。",Forms.ToolTipIcon.None);
            }
        }
        internal void Quit(){
            if(disposed||quitting)return;
            quitting=true;
            engine.Clear();
            window.Close();
        }
        void Ending(object sender,SessionEndingCancelEventArgs e){
            quitting=true;engine.Clear();Flush();
        }
        void OnRequest(string id){
            switch(id){
                case "update":Update();break;
                case "cancelUpdate":CancelUpdate();break;
                case "Dismiss":window.Close();break;
                case "Minimize":window.WindowState=WindowState.Minimized;break;
                case "Exit":Quit();break;
                case "Refresh":Refresh();view.Notify("已重新检测显示器");break;
                case "Power":
                    if(!ready)view.Get<RadioButton>("Options").IsChecked=true;
                    else Toggle();
                    break;
                case "startupOn":case "startupOff":SetStartup(id=="startupOn");break;
            }
        }
        void OnChange(string id){
            if(disposed)return;
            if(id=="trigger"){session.Reset();engine.Clear();palette.Reset();paletteApp=null;}
            if(id=="key+"||id=="key-")StepKey(id=="key+"?1:-1);
            if(id=="displays"){engine.Clear();Availability();}
            dirty=true;
            write.Stop();write.Start();
            // Coalesce slider drags. Preview updates immediately, real masks refresh on the next tick.
            if(id!="slider")Evaluate();
        }
        void Flush(){
            write.Stop();
            if(!dirty)return;
            if(store.Save(prefs)){dirty=false;Note();}
            else view.DefaultNote(store.Warning);
        }
        void Note(){
            view.DefaultNote(store.Warning??(hotkey?view.Hotkey+"    切换调暗":prefs.Shortcut=="Off"?"设置自动保存到本机":"快捷键不可用，请在偏好设置中更改"));
        }
        bool Bind(string keyName,int slot){
            Forms.Keys key;
            return Enum.TryParse(keyName,out key) && RegisterHotKey(hwnd,slot,0x4003,(uint)key);
        }
        void StepKey(int step){
            int i=Array.IndexOf(Preferences.Keys,prefs.Shortcut);
            int slot=hotkeySlot==HotkeyId?HotkeyId+1:HotkeyId;
            int count=Preferences.Keys.Length;
            for(int n=1;n<count;n++){
                string next=Preferences.Keys[(i+step*n+count)%count];
                if(next!="Off"&&!Bind(next,slot))continue;
                if(hotkey)UnregisterHotKey(hwnd,hotkeySlot);
                hotkeySlot=slot;
                hotkey=next!="Off";
                prefs.Shortcut=next;
                view.KeyState(true);
                Note();
                if(n>1)view.Notify("已跳过被占用的快捷键");
                return;
            }
            view.Notify("没有其他可用的组合键");
        }
        void SetKey(){
            hotkey=prefs.Shortcut!="Off"&&Bind(prefs.Shortcut,hotkeySlot);
            view.KeyState(hotkey||prefs.Shortcut=="Off");
            Note();
        }
        void Toggle(){
            if(disposed||!ready||paused||locked||rebuilding||picking)return;
            session.Toggle();
            Evaluate();
        }
        bool StartupEnabled(){
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(RunPath))
                    return key!=null && String.Equals(key.GetValue(RunName) as string,StartupCommand,StringComparison.OrdinalIgnoreCase);
            }catch(Exception){return false;}
        }
        void SetStartup(bool on){
            try{
                using(var key=Registry.CurrentUser.CreateSubKey(RunPath)){
                    if(on)key.SetValue(RunName,StartupCommand,RegistryValueKind.String);
                    else if(StartupEnabled())key.DeleteValue(RunName,false);
                }
            } catch(Exception){view.Notify("无法修改当前账户的启动项");}
            bool value=StartupEnabled();
            view.SetStartup(value);
            if(value!=on)view.Notify("启动项没有更新，请检查账户权限");
        }

        IntPtr Message(IntPtr h,int message,IntPtr wParam,IntPtr lParam,ref bool handled){
            if(disposed)return IntPtr.Zero;
            if(message==0x0312 && hotkey && wParam.ToInt32()==hotkeySlot){
                handled=true;
                window.Dispatcher.BeginInvoke(new Action(Toggle));
            }
            if(message==0x007E) Reconfigure();
            return IntPtr.Zero;
        }
        void Post(Action action){
            if(!window.Dispatcher.HasShutdownStarted)
                window.Dispatcher.BeginInvoke(new Action(()=>{if(!disposed)action();}));
        }
        void Topology(object sender,EventArgs args){Post(Reconfigure);}
        void SessionChanged(object sender,SessionSwitchEventArgs args){
            Post(()=>{
                if(args.Reason==SessionSwitchReason.SessionLock||args.Reason==SessionSwitchReason.RemoteDisconnect||
                   args.Reason==SessionSwitchReason.ConsoleDisconnect)locked=true;
                if(args.Reason==SessionSwitchReason.SessionUnlock||args.Reason==SessionSwitchReason.RemoteConnect||
                   args.Reason==SessionSwitchReason.ConsoleConnect)locked=false;
                if(locked)session.Reset();
                Reconfigure();
            });
        }
        void PowerChanged(object sender,PowerModeChangedEventArgs args){
            if(args.Mode==PowerModes.StatusChange)return;
            Post(()=>{paused=args.Mode==PowerModes.Suspend;if(paused)session.Reset();Reconfigure();});
        }
        void Reconfigure(){
            if(disposed)return;
            rebuilding=true;
            palette.Reset();paletteApp=null;
            poll.Stop();rescan.Stop();engine.Clear();
            if(!paused&&!locked)rescan.Start();
        }
        void Refresh(){
            if(disposed)return;
            rescan.Stop();engine.Clear();palette.Reset();paletteApp=null;
            var next=Desktop.Displays();
            if(!SameDisplays(screens,next))session.Reset();
            screens=next;
            if(window.IsVisible && window.WindowState==WindowState.Normal && MonitorFromWindow(hwnd,0)==IntPtr.Zero)Center();
            rebuilding=false;
            view.SetScreens(screens);
            Availability();Evaluate();
        }
        internal static bool SameDisplays(List<DisplayInfo> a,List<DisplayInfo> b){
            return a.Count==b.Count && a.All(s=>b.Exists(t=>s.Id==t.Id && s.Primary==t.Primary));
        }
        void Availability(){
            enabled=screens.Count(s=>prefs.Enabled(s));
            ready=enabled>0 && screens.Count(s=>s.Primary)==1;
            if(!ready)session.Reset();
            if(command!=null)command.Enabled=ready;
        }
        void Evaluate(){
            if(cycle||disposed||quitting||rebuilding||paused||locked||picking)return;
            cycle=true;
            try{
                bool watch=ready && !session.Manual && (prefs.Trigger=="full" || prefs.Trigger=="games"&&prefs.Games.Count>0);
                FocusInfo fg=watch?Desktop.Foreground(screens):null;
                Drawing.Point cursor=prefs.Wake && (watch||session.Active)?Desktop.Cursor():Drawing.Point.Empty;
                var targets=session.Step(prefs,screens,fg,cursor,clock.ElapsedMilliseconds);
                bool editing=false;
                Drawing.Rectangle r;
                if(window.IsVisible && window.IsActive && window.WindowState==WindowState.Normal && GetWindowRect(hwnd,out r)){
                    var center=new Drawing.Point((r.X+r.Width)/2,(r.Y+r.Height)/2);
                    editing=targets.RemoveAll(s=>s.Bounds.Contains(center))>0;
                }
                if(prefs.MatchGame && session.Automatic && !prefs.NoShade && targets.Count>0 &&
                    Session.Matches(prefs,fg,screens.Find(s=>s.Primary))){
                    if(paletteApp!=fg.Exe){palette.Reset();paletteApp=fg.Exe;}
                    var tint=palette.Sample(screens.Find(s=>s.Primary).Bounds,Preferences.ColorsByName[prefs.Tint]);
                    foreach(var target in targets)target.Tint=tint;
                }else if(paletteApp!=null){palette.Reset();paletteApp=null;}
                engine.Apply(targets,prefs.FadeMs);
                // Keep manual standby completely idle. Throttle stationary masks if hover is disabled.
                int period=session.Active&&prefs.Wake?100:watch?170:450;
                if(poll.Interval.TotalMilliseconds!=period)poll.Interval=TimeSpan.FromMilliseconds(period);
                poll.IsEnabled=ready&&(watch||session.Active);
                string state=(session.Active?(session.Manual?"M":"A"):"-")+prefs.Trigger+"/"+screens.Count+"/"+enabled+
                    "/"+targets.Count+"/"+prefs.Games.Count+"/"+engine.LastError+"/"+prefs.Shortcut+"/"+prefs.NoShade+"/"+editing;
                if(lastStatus!=state){
                    lastStatus=state;
                    view.State(session.Active,session.Manual,screens.Count>1,enabled,targets.Count,engine.LastError,editing);
                    if(command!=null&&!menuOpen)command.Text=session.Active?"恢复亮度":"立即调暗";
                    if(tray!=null)tray.Text="暮屏 Dusk · "+(session.Active?"调暗已开启":ready?"待命":"等待副屏");
                }
            } finally{cycle=false;}
        }
        public void Dispose(){
            if(disposed)return;
            disposed=true;
            CancelUpdate();
            poll.Stop();write.Stop();rescan.Stop();
            engine.Dispose();
            palette.Dispose();
            if(hotkey)UnregisterHotKey(hwnd,hotkeySlot);
            if(source!=null&&!source.IsDisposed)source.RemoveHook(Message);
            SystemEvents.DisplaySettingsChanged-=Topology;
            SystemEvents.SessionSwitch-=SessionChanged;
            SystemEvents.PowerModeChanged-=PowerChanged;
            Application.Current.SessionEnding-=Ending;
            if(tray!=null){
                tray.Visible=false;
                tray.ContextMenu.Dispose();
                tray.Dispose();
            }
            if(icon!=null)icon.Dispose();
            Flush();
        }
    }
}
