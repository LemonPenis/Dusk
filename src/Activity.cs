using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Dusk
{
    internal sealed partial class Runtime
    {
        // Only foreground changes are observed. No keyboard or mouse hooks, input
        // capture or code in other processes. Windows dispatches to this UI thread.
        delegate void ForegroundChanged(IntPtr hook,uint kind,IntPtr window,int obj,int child,uint thread,uint ticks);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,ForegroundChanged handler,uint process,uint thread,uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        readonly DispatcherTimer paint=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(45)};
        ForegroundChanged callback;
        IntPtr listener;
        bool queued,overSecondary;
        long due;
        internal bool Watching {get{return listener!=IntPtr.Zero;}}
        internal bool Polling {get{return poll.IsEnabled;}}
        void WatchFocus(bool enable){
            if(enable==(callback!=null))return;
            if(enable){
                callback=delegate{
                    if(disposed||queued||!Watching)return;
                    queued=true;
                    Post(()=>{queued=false;if(Watching)Evaluate();});
                };
                listener=SetWinEventHook(3,3,IntPtr.Zero,callback,0,0,0); // EVENT_SYSTEM_FOREGROUND, OUTOFCONTEXT
            }else{
                if(Watching)UnhookWinEvent(listener);
                listener=IntPtr.Zero;callback=null;
            }
        }
        bool OverTarget(Point p){
            foreach(var s in screens)if(!s.Primary&&s.Bounds.Contains(p)&&prefs.Enabled(s))return true;
            return false;
        }
        void Schedule(bool watch,Point cursor){
            if(!ready||(!watch&&!session.Active)){poll.Stop();return;}
            // Keep a fallback for same-window fullscreen changes, missed events
            // and disabled accessibility APIs. Timed transitions get their own deadline.
            long now=clock.ElapsedMilliseconds;
            int period=session.NextCheck(prefs,now,watch?(Watching?400:150):900);
            due=now+period;
            overSecondary=session.Active&&prefs.Wake&&OverTarget(cursor);
            if(session.Active&&prefs.Wake)due=session.WakeDeadline(now,due);
            if(session.Active&&prefs.Wake)period=Math.Min(period,55);
            if(poll.Interval.TotalMilliseconds!=period)poll.Interval=TimeSpan.FromMilliseconds(period);
            poll.Start();
        }
        void Pulse(){
            if(clock.ElapsedMilliseconds>=due||overSecondary){Evaluate();return;}
            // Pointer motion on the game screen must not allocate masks or query DWM.
            if(session.Active&&prefs.Wake&&OverTarget(Desktop.Cursor()))Evaluate();
        }
    }
}
