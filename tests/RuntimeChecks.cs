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
        [STAThread] public static int Main(string[] args){
            string path=Path.GetFullPath("build/session-"+Guid.NewGuid().ToString("N")+".xml");
            try{
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                var store=new Store(path);
                Assert(store.Save(new Preferences{Wake=false,Shade=8,Extra=4,FadeMs=100,Shortcut="F9"}),"temporary settings");
                using(var r=new Runtime(store)){
                    r.Initialize(true);
                    Pump(400);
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
                            SendMessage(hwnd,0x312,(IntPtr)0x1A79,IntPtr.Zero);
                            Pump(250);
                        }
                        Assert(Layers(target.Bounds)==0,"mask restore");
                        Console.WriteLine("Real secondary window, size {0}x{1}, nonactivation, hotkey handler and removal passed.",target.Bounds.Width,target.Bounds.Height);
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
