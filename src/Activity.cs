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
        bool queued;
        DisplayInfo hovered;
        Point lastCursor;
        long due,fastUntil;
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
        DisplayInfo OverTarget(Point p){
            foreach(var s in screens)if(!s.Primary&&s.Bounds.Contains(p)&&prefs.Enabled(s))return s;
            return null;
        }
        internal static int CursorInterval(bool spot,bool moving){
            return spot?(moving?16:42):55;
        }
        void Interval(int ms){
            if(poll.Interval.TotalMilliseconds!=ms)poll.Interval=TimeSpan.FromMilliseconds(ms);
        }
        void Schedule(bool watch,Point cursor){
            if(!ready||(!watch&&!session.Active)){hovered=null;poll.Stop();return;}
            // Keep a fallback for same-window fullscreen changes, missed events
            // and disabled accessibility APIs. Timed transitions get their own deadline.
            long now=clock.ElapsedMilliseconds;
            int period=session.NextCheck(prefs,now,watch?(Watching?400:150):900);
            due=now+period;
            hovered=session.Active&&prefs.Wake?OverTarget(cursor):null;
            if(session.Active&&prefs.Wake){
                if(session.TrackingSpot&&lastCursor!=cursor)fastUntil=now+180;
                lastCursor=cursor;
                due=session.WakeDeadline(now,due);
                period=Math.Min(period,CursorInterval(session.TrackingSpot,now<fastUntil));
            }
            Interval(period);
            poll.Start();
        }
        void Pulse(){
            long now=clock.ElapsedMilliseconds;
            if(now>=due){Evaluate();return;}
            if(!session.Active||!prefs.Wake)return;
            Point cursor=readCursor();
            if(hovered==null){
                if(OverTarget(cursor)!=null)Evaluate();
                return;
            }
            // Maintain the departure timeout on stationary hovers too. While the
            // pointer remains here, move only this layer, leaving DWM queries,
            // game detection and the status text on the slower session clock.
            PointF point;
            if(!session.Track(hovered,cursor,now,out point)){Evaluate();return;}
            if(!session.TrackingSpot)return;
            if(cursor!=lastCursor){
                fastUntil=now+180;
                lastCursor=cursor;
                engine.MoveSpot(hovered.Id,point);
            }
            Interval(CursorInterval(true,now<fastUntil));
        }
    }
}
