using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dusk
{
    internal static class Checks
    {
        static void Verify(bool result,string name){if(!result)throw new Exception(name);}
        static void Click(Dashboard d,string name){d.Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        static void Capture(Dashboard d,string id,int width=900,int height=690){
            var root=d.Root;
            var size=new Size(width,height);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var scroll=d.Get<ScrollViewer>("Scroll");
            Console.WriteLine("{0} size {1}x{2}, scroll {3} / {4}", id,width,height,scroll.ScrollableWidth,scroll.ScrollableHeight);
            var img=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            img.Render(root);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(img));
            using(var output=File.Create(Path.Combine("build",id+".png")))encoder.Save(output);
        }
        static void Visuals(){
            var app=new Application();
            var prefs=new Preferences();
            var d=new Dashboard(prefs);
            d.Root.SetValue(TextElement.FontFamilyProperty,new FontFamily("Microsoft YaHei UI, Segoe UI"));
            d.Root.SetValue(TextElement.FontSizeProperty,14.0);
            d.Root.SetValue(TextElement.ForegroundProperty,app.FindResource("Ink"));
            var screens=new List<DisplayInfo> {
                new DisplayInfo{Id="p",Name="GameView 27",Primary=true,Bounds=new System.Drawing.Rectangle(0,0,2560,1440)},
                new DisplayInfo{Id="s",Name="Studio 24",Bounds=new System.Drawing.Rectangle(2560,0,1920,1080)}
            };
            d.SetScreens(screens);
            d.State(false,false,true,1,0,null);
            d.DefaultNote("Ctrl + Alt + F9    切换调暗");
            Capture(d,"effects");
            Verify(d.Root.FindName("Spot")==null&&d.Root.FindName("MyPresets")==null,"no spotlight or preset controls");
            Verify(d.Get<RadioButton>("Wake").IsChecked==true,"default whole-screen wake");
            d.Get<RadioButton>("KeepDim").IsChecked=true;
            Verify(!prefs.Wake && d.Get<RadioButton>("Wake").IsChecked==false && !d.Get<Slider>("Return").IsEnabled,"keep dim");
            d.Get<RadioButton>("Wake").IsChecked=true;
            Verify(prefs.Wake && d.Get<RadioButton>("KeepDim").IsChecked==false && d.Get<Slider>("Return").IsEnabled,"whole-screen wake");
            Click(d,"Compare");
            Verify(d.Get<Image>("ShadeImage").Opacity==0,"preview A/B");
            d.Get<RadioButton>("Seam").IsChecked=true;
            d.Get<RadioButton>("Tintamber").IsChecked=true;
            d.Get<Slider>("Shade").Value=43;
            d.Get<Slider>("Extra").Value=79;
            Verify(d.Get<Image>("ShadeImage").Opacity==1 && prefs.Shade==43 && prefs.Extra==79 && prefs.Shape=="seam" && prefs.Tint=="amber","control binding");
            d.State(true,true,true,1,1,null);
            Capture(d,"seam",780,595);
            Click(d,"ResetEffect");Verify(prefs.Shape=="radial" && prefs.Shade==60,"reset");
            d.Get<RadioButton>("Flat").IsChecked=true;
            Verify(!d.Get<Slider>("Extra").IsEnabled,"flat");
            d.Get<RadioButton>("Automation").IsChecked=true;
            d.Get<RadioButton>("Games").IsChecked=true;
            d.OpenPicker(new List<AppInfo>{new AppInfo{Exe="Night.exe",Title="夜海"}});
            d.Get<ListBox>("AppList").SelectedIndex=0;
            Capture(d,"picker");
            Click(d,"Accept");
            Verify(!d.Picking&&prefs.Games.Single()=="Night.exe"&&prefs.Trigger=="games","picker");
            Capture(d,"automation");
            Click(d,"RemoveApp");Verify(!prefs.Games.Any(),"remove");
            d.Get<RadioButton>("Options").IsChecked=true;
            Capture(d,"settings");
            var version=System.Reflection.Assembly.GetEntryAssembly().GetName().Version;
            Verify(d.Get<TextBlock>("CurrentVersion").Text=="v"+version.ToString(version.Revision>0?4:3),"update version");
            string request=null;
            d.Request+=id=>request=id;
            Click(d,"Diagnostics");Verify(request=="Diagnostics","diagnostics action");
            Click(d,"Backups");Verify(request=="Backups","backups action");
            Click(d,"UpdateButton");
            Verify(request=="update","one-click update");
            d.UpdateStatus("正在检查更新…",null,true,true);
            Verify(d.Get<ProgressBar>("UpdateProgress").Visibility==Visibility.Collapsed,"checking update");
            d.UpdateStatus("正在下载新版本…",63,true,true);
            Capture(d,"updating");
            Verify(d.Get<ProgressBar>("UpdateProgress").Value==63 && d.Get<TextBlock>("UpdatePercent").Text=="63%","download progress");
            Click(d,"UpdateButton");
            Verify(request=="cancelUpdate","cancel update");
            d.UpdateStatus("已取消更新",null,false,false);
            Verify(d.Get<ProgressBar>("UpdateProgress").Visibility==Visibility.Collapsed,"clear progress");
            d.UpdateStatus("下载失败，请重试。",null,false,false);
            Click(d,"UpdateButton");Verify(request=="update","retry update");
            d.UpdateStatus("正在安装…",null,true,false);
            Verify(!d.Get<Button>("UpdateButton").IsEnabled,"finalize update");
            d.UpdateStatus("已是最新版本",null,false,false);
            Verify(d.Get<Button>("UpdateButton").IsEnabled && d.Get<TextBlock>("UpdateNote").Text=="已是最新版本","latest version");
            var left=new DisplayInfo{Id="l",Name="Secondary",Bounds=new System.Drawing.Rectangle(-1920,2,1920,1080)};
            var swapped=new List<DisplayInfo>{screens[0],left};
            Verify(!Runtime.SameDisplays(screens,swapped) && Runtime.SameDisplays(swapped,swapped.AsEnumerable().Reverse().ToList()),"display topology");
            d.SetScreens(swapped);
            d.Get<RadioButton>("Effects").IsChecked=true;
            d.Get<RadioButton>("Radial").IsChecked=true;
            d.Get<RadioButton>("Manual").IsChecked=true;
            d.State(false,false,true,1,0,null);
            d.Get<TextBlock>("Notice").Text="Ctrl + Alt + F9    切换调暗";
            Capture(d,"left");
            prefs.SetZone(left.Id,new System.Drawing.RectangleF(.16f,.32f,.57f,.45f));
            d.SetScreens(swapped);
            d.Get<RadioButton>("Seam").IsChecked=true;
            d.State(true,true,true,1,1,null);
            Capture(d,"keep");
            Verify(!prefs.Mask(left,screens[0]).Keep.IsEmpty,"clear zone");
            var path=Path.GetFullPath("build/check-"+Guid.NewGuid().ToString("N")+".xml");
            try{
                prefs.MatchGame=true;
                var store=new Store(path);
                Verify(store.Save(prefs),"save zone");
                var copy=store.Load();
                Verify(copy.MatchGame && copy.Zone(left.Id)==prefs.Zone(left.Id),"persist opt-in and zone");
                copy.SetZone(left.Id,System.Drawing.RectangleF.Empty);
                Verify(copy.Zone(left.Id).IsEmpty,"remove zone");
            }finally{File.Delete(path);}
            d.SetScreens(screens.Take(1).ToList());
            d.State(false,false,false,0,0,null);
            d.Get<RadioButton>("Effects").IsChecked=true;
            Capture(d,"single");
            app.Shutdown();
        }
        [STAThread]
        public static int Main(){
            try{
                DesktopTests.Run();
                MaintenanceTests.Run();
                ReleaseClientTests.Run();
                LogicTests.Run();
                RollbackTests.Run();
                ZoneTests.Run();
                PaletteTests.Run();
                if(OverlayTests.Main(new[]{"--native","--benchmark"})!=0) return 1;
                Visuals();
                Console.WriteLine("All checks passed");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
