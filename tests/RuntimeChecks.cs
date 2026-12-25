using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Drawing;

namespace Dusk
{
    internal sealed partial class Runtime
    {
        internal bool IsTracking {get{return session.TrackingSpot;}}
        internal void UseTestDisplay(Rectangle area){
            session.Reset();engine.Clear();
            screens=new System.Collections.Generic.List<DisplayInfo>{
                new DisplayInfo{Id="P",Name="Primary",Bounds=new Rectangle(0,0,1920,1080),Primary=true},
                new DisplayInfo{Id="S",Name="Offscreen",Bounds=area}
            };
            view.SetScreens(screens);Availability();Evaluate();
        }
    }
    static class RuntimeChecks
    {
        delegate bool WindowProc(IntPtr h,IntPtr unused);
        [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint id,WindowProc cb,IntPtr data);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rectangle r);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetStyle(IntPtr h,int flag);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp);
        static void Assert(bool b,string issue){if(!b)throw new Exception(issue);}
        static void Pump(int ms){
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(ms)};
            timer.Tick+=(o,e)=>{timer.Stop();frame.Continue=false;};
            timer.Start();Dispatcher.PushFrame(frame);
        }
        static int Layers(Rectangle expected){
            int count=0;
            bool match=true;
            EnumThreadWindows(GetCurrentThreadId(),delegate(IntPtr h,IntPtr unused){
                if(!IsWindowVisible(h)||(GetStyle(h,-20)&0x8080020)!=0x8080020)return true;
                ++count;
                Rectangle r;
                if(!GetWindowRect(h,out r)||Rectangle.FromLTRB(r.X,r.Y,r.Width,r.Height)!=expected)match=false;
                return true;
            }, IntPtr.Zero);
            Assert(match,"Unexpected mask bounds");return count;
        }
        static void Click(Runtime r,string name){r.view.Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        static void Await(Func<bool> check,string what){
            var timer=Stopwatch.StartNew();
            while(!check()&&timer.ElapsedMilliseconds<1800)Pump(12);
            Assert(check(),what);
        }
        static void PointerTransitions(Runtime r,Action<System.Drawing.Point> move){
            // Screen and coordinates are synthetic. Real layered HWNDs, the event
            // loop, WPF bindings, polling and state transitions run end to end.
            var full=System.Windows.Forms.SystemInformation.VirtualScreen;
            var area=new Rectangle(full.Left-900,full.Top-600,800,450);
            var game=new System.Drawing.Point(15,15);
            var guide=new System.Drawing.Point(area.X+30,area.Y+30);
            move(game);
            r.UseTestDisplay(area);
            r.view.Get<RadioButton>("Spot").IsChecked=true;
            r.view.Get<Slider>("WakeDelay").Value=200;
            r.view.Get<Slider>("LightMs").Value=80;
            Click(r,"Power");
            Await(()=>Layers(area)==1,"primary focus preserves secondary mask");
            var timer=Stopwatch.StartNew();
            move(guide);
            Await(()=>r.IsTracking,"spot never acquired the cursor");
            long acquired=timer.ElapsedMilliseconds;
            for(int i=0;i<15;i++){
                move(new System.Drawing.Point(area.X+30+i*40,area.Y+160));
                Pump(18);
                Assert(Layers(area)==1&&r.IsTracking,"moving spotlight lost mask");
            }
            move(game);
            Await(()=>!r.IsTracking,"tracking after departure");
            Pump(340);
            Assert(Layers(area)==1,"local wake removed the whole layer");
            r.view.Get<RadioButton>("Whole").IsChecked=true;
            move(guide);
            Await(()=>Layers(area)==0,"full wake");
            Pump(320);
            Assert(Layers(area)==0,"stationary cursor went dark");
            move(game);
            Pump(65);
            Assert(Layers(area)==0,"wake hold skipped");
            Await(()=>Layers(area)==1,"wake timeout");
            r.Rescue();
            Assert(Layers(area)==0&&!r.Polling,"immediate restoration");
            Click(r,"Refresh");
            Console.WriteLine("End-to-end pointer transitions passed. Spotlight acquired in {0} ms (simulated cursor).",acquired);
        }
        static void Measure(string name){
            using(var process=Process.GetCurrentProcess()){
                Pump(700);
                var before=process.TotalProcessorTime;
                var clock=Stopwatch.StartNew();
                Pump(6500);
                process.Refresh();
                double cpu=(process.TotalProcessorTime-before).TotalSeconds*100/clock.Elapsed.TotalSeconds;
                Console.WriteLine("{0}, {1:F2}s: {2:F3}% of one logical CPU, {3:F1} MiB working set",name,clock.Elapsed.TotalSeconds,cpu,process.WorkingSet64/1048576.0);
            }
        }
        [STAThread] public static int Main(string[] args){
            string path=Path.GetFullPath("build/session-"+Guid.NewGuid().ToString("N")+".xml");
            try{
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                var store=new Store(path);
                Assert(store.Save(new Preferences{Wake=false,Shade=8,Extra=4,FadeMs=100,Shortcut="F9"}),"temporary settings");
                var pointer=new System.Drawing.Point(15,15);
                using(var r=new Runtime(store,()=>pointer)){
                    r.Initialize(true);
                    Pump(400);
                    Assert(!r.PanelLoaded&&r.window==null&&!r.Polling&&!r.Watching,"manual tray must sleep without a WPF window");
                    var receiver=r.MessageHandle;
                    Assert(receiver!=IntPtr.Zero&&!IsWindowVisible(receiver),"tray message receiver");
                    if(args.Contains("--measure")){
                        Measure("Tray, manual standby");
                        var area=System.Windows.Forms.SystemInformation.VirtualScreen;
                        using(var engine=new OverlayManager()){
                            engine.Apply(new[]{new OverlaySpec{Id="bench",Bounds=new Rectangle(area.Left-2048,area.Top-1300,1920,1080),
                                Shade=65,Extra=60,Shape="radial",Tint=Color.Black}},0);
                            Assert(engine.LastError==null,"benchmark window");
                            Measure("Offscreen static 1080p layer, no cursor checks");
                        }
                    }
                    SendMessage(receiver,0x007E,IntPtr.Zero,IntPtr.Zero);
                    if(r.RescueAvailable)SendMessage(receiver,0x312,(IntPtr)0x1A7B,IntPtr.Zero);
                    Pump(500);
                    Assert(!r.PanelLoaded&&r.window==null&&!r.Polling,"tray messages must not create the dashboard");
                    var displays=Desktop.Displays();
                    var target=displays.FirstOrDefault(s=>!s.Primary);
                    Console.WriteLine("Runtime initialized. Detected {0} displays. Hotkey status: {1}",displays.Count,r.view.Get<TextBlock>("KeyNote").Text);
                    var hwnd=new WindowInteropHelper(r.window).Handle;
                    Assert(!r.window.IsVisible&&hwnd!=IntPtr.Zero&&hwnd!=receiver&&r.MessageHandle==receiver,
                        "opening the dashboard keeps the hotkey receiver intact");
                    if(target!=null&&displays.Count==2&&args.Contains("--secondary")){
                        var previous=GetForegroundWindow();
                        r.view.Get<RadioButton>("Spot").IsChecked=true;
                        pointer=new System.Drawing.Point(target.Bounds.Left+target.Bounds.Width/2,target.Bounds.Top+target.Bounds.Height/2);
                        try{
                            Click(r,"Power");
                            Pump(150);
                            Assert(r.IsTracking,"physical secondary did not enter spotlight mode");
                            for(int i=0;i<6;i++){
                                pointer.X+=12;
                                Pump(22);
                            }
                            Assert(Layers(target.Bounds)==1,"expected one visible secondary layer");
                            Assert(previous==GetForegroundWindow(),"focus changed");
                        }finally{
                            if(r.RescueAvailable)SendMessage(receiver,0x312,(IntPtr)0x1A7B,IntPtr.Zero);
                            else r.Rescue();
                            Pump(250);
                        }
                        Assert(Layers(target.Bounds)==0,"mask restore");
                        Console.WriteLine("Real secondary window, size {0}x{1}{2}, simulated spotlight, nonactivation, emergency removal passed. Rescue key registered: {3}.",target.Bounds.Width,target.Bounds.Height,target.Details,r.RescueAvailable);
                    }
                    // Test the actual WPF chrome on a window positioned outside the virtual desktop.
                    if(args.Contains("--window")){
                        r.window.Left=-24000;r.window.Top=-24000;
                        r.window.ShowActivated=false;
                        r.window.ShowInTaskbar=false;
                        r.window.Show();Pump(200);
                        Assert(r.window.IsVisible&&r.view.Root.ActualHeight>0,"native show");
                        var b=r.view.Get<Button>("Dismiss");
                        var point=b.PointToScreen(new System.Windows.Point(b.ActualWidth/2,b.ActualHeight/2));
                        var ht=SendMessage(hwnd,0x84,IntPtr.Zero,(IntPtr)(((int)point.Y<<16)|((int)point.X&65535)));
                        Assert(ht.ToInt32()==1,"Chrome button cannot be clicked");
                        Click(r,"Dismiss");Pump(80);
                        Assert(!r.window.IsVisible,"close to tray");
                    }
                    PointerTransitions(r,p=>pointer=p);
                    r.view.Get<RadioButton>("Full").IsChecked=true;
                    if(displays.Count>1)Assert(r.Polling,"auto fallback missing");
                    r.view.Get<RadioButton>("Manual").IsChecked=true;
                    Assert(!r.Polling&&!r.Watching,"idle after leaving automatic mode");
                    r.view.Get<Slider>("Shade").Value=37;
                    Click(r,"Exit");
                    Assert(r.MessageHandle==IntPtr.Zero,"tray message receiver disposed");
                    Assert(store.Load().Shade==37,"exit flush");
                    Assert(Layers(Rectangle.Empty)==0,"no window leaks");
                }
                Console.WriteLine("Runtime checks passed");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally{File.Delete(path);File.Delete(path+".bak");}
        }
    }
}
