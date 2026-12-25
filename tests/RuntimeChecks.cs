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
        static void WakeModes(){
            // Drive the original session and native layer with synthetic coordinates.
            // The test window is outside the desktop. No clicks or focus transitions.
            var desktop=System.Windows.Forms.SystemInformation.VirtualScreen;
            var area=new Rectangle(desktop.Left-520,desktop.Top-340,480,300);
            var screens=new System.Collections.Generic.List<DisplayInfo>{
                new DisplayInfo{Id="P",Primary=true,Bounds=new Rectangle(0,0,1920,1080)},
                new DisplayInfo{Id="S",Bounds=area}
            };
            var p=new Preferences{Wake=true,ReturnMs=500,FadeMs=0};
            var session=new Session();
            session.Toggle();
            using(var layers=new OverlayManager()){
                Action<int,bool,int> step=(ms,inside,count)=>{
                    var pointer=inside?area.Location:System.Drawing.Point.Empty;
                    layers.Apply(session.Step(p,screens,null,pointer,ms),p.FadeMs);
                    Assert(layers.LastError==null&&Layers(area)==count,"unexpected window count at "+ms);
                };
                step(0,false,1);
                step(100,true,0);
                step(1600,true,0);
                step(2099,false,0);
                step(2100,false,1);
                p.Wake=false;
                step(2200,true,1);
                step(4200,true,1);
                p.Wake=true;
                step(4300,true,0);
                p.Wake=false;
                step(4400,true,1);
            }
            Assert(Layers(area)==0,"wake test window leak");
            Console.WriteLine("Both hover modes and delay passed with native windows and no clicks.");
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
                WakeModes();
                var store=new Store(path);
                Assert(store.Save(new Preferences{Wake=false,Shade=8,Extra=4,FadeMs=100,Shortcut="F9"}),"temporary settings");
                using(var r=new Runtime(store)){
                    r.Initialize(true);
                    Pump(400);
                    Assert(!r.PanelLoaded&&!r.Polling&&!r.Watching,"manual tray must sleep without a dashboard");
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
                    var displays=Desktop.Displays();
                    var target=displays.FirstOrDefault(s=>!s.Primary);
                    Console.WriteLine("Runtime initialized. Detected {0} displays. Hotkey status: {1}",displays.Count,r.view.Get<TextBlock>("KeyNote").Text);
                    var hwnd=new WindowInteropHelper(r.window).Handle;
                    Assert(!r.window.IsVisible&&hwnd!=IntPtr.Zero,"tray startup");
                    if(target!=null&&displays.Count==2&&args.Contains("--secondary")){
                        var previous=GetForegroundWindow();
                        try{
                            Click(r,"Power");
                            Pump(280);
                            Assert(Layers(target.Bounds)==1,"expected one visible secondary layer");
                            Assert(previous==GetForegroundWindow(),"focus changed");
                        }finally{
                            if(r.RescueAvailable)SendMessage(hwnd,0x312,(IntPtr)0x1A7B,IntPtr.Zero);
                            else r.Rescue();
                            Pump(250);
                        }
                        Assert(Layers(target.Bounds)==0,"mask restore");
                        Console.WriteLine("Real secondary window, size {0}x{1}{2}, nonactivation, emergency removal passed. Rescue key registered: {3}.",target.Bounds.Width,target.Bounds.Height,target.Details,r.RescueAvailable);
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
                    r.view.Get<RadioButton>("Full").IsChecked=true;
                    if(displays.Count>1)Assert(r.Polling,"auto fallback missing");
                    r.view.Get<RadioButton>("Manual").IsChecked=true;
                    Assert(!r.Polling&&!r.Watching,"idle after leaving automatic mode");
                    r.view.Get<Slider>("Shade").Value=37;
                    Click(r,"Exit");
                    Assert(store.Load().Shade==37,"exit flush");
                    Assert(Layers(Rectangle.Empty)==0,"no window leaks");
                }
                Console.WriteLine("Runtime checks passed");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally{File.Delete(path);File.Delete(path+".bak");}
        }
    }
}
