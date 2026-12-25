using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace Dusk
{
    static class MaintenanceTests
    {
        static void Check(bool value,string what){if(!value)throw new Exception(what);}
        internal static void Run(){
            var p=new Preferences{Trigger="full",StartMs=650,ReturnMs=330};
            p.Games.Add("SECRET.exe");
            var screen=new DisplayInfo{Id="SECRET-id",Name="SECRET-model",Device="SECRET-device",Scale=150,Hz=144,AdvancedColor=true,Bounds=new Rectangle(-2160,-120,2160,3840)};
            var primary=new DisplayInfo{Id="main",Primary=true,Bounds=new Rectangle(0,0,3840,2160)};
            var screens=new List<DisplayInfo>{screen,primary};
            var report=Maintenance.Report(p,screens);
            Check(report.Contains("150%")&&report.Contains("144 Hz")&&report.Contains("高级颜色 开启")&&!report.Contains("SECRET"),"diagnostic privacy");
            var other=new DisplayInfo{Id=screen.Id,Bounds=new Rectangle(-3840,-120,3840,2160)};
            Check(!Runtime.SameDisplays(screens,new List<DisplayInfo>{primary,other}),"rotation detected");
            var s=new Session();
            var game=new FocusInfo{Valid=true,Id="main",Exe="game.exe",Fullscreen=true};
            var cursor=new Point(20,20);
            s.Step(p,screens,game,cursor,0);
            Check(s.NextCheck(p,450,400)==200,"activation deadline");
            s.Step(p,screens,game,new Point(-100,50),650);
            Check(s.Active&&s.WakeDeadline(810,1500)==980,"return deadline");
            s.Step(p,screens,null,cursor,850);
            Check(s.NextCheck(p,899,400)==131,"alt tab deadline");
            s.Step(p,screens,game,cursor,950);
            Check(s.Active,"short alt tab debounce");
            s.Stop();
            Check(s.Step(p,screens,game,cursor,1800).Count==0&&!s.Active,"rescue suppression");
            var path=Path.GetFullPath("build/backup-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            string file=Path.Combine(path,"Dusk.exe");
            string old=file+".v1.0.0.abc123def456.bak";
            try{
                File.WriteAllText(old,"not a program");
                Check(Maintenance.FindBackups(file).Count==0,"exclude invalid backups");
            }finally{File.Delete(old);Directory.Delete(path);}
            Console.WriteLine("Diagnostics, backup filtering, rotation, activation, hover and Alt+Tab timing passed.");
        }
    }
}
