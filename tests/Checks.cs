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
        static byte PreviewAlpha(Dashboard d, double x, double y){
            var mask=(BitmapSource)d.Get<Image>("ShadeImage").Source;
            var pixel=new byte[4];
            mask.CopyPixels(new Int32Rect((int)(x*mask.PixelWidth),(int)(y*mask.PixelHeight),1,1),pixel,4,0);
            return pixel[3];
        }
        static void EffectChecks(Dashboard d,Preferences prefs,List<DisplayInfo> screens){
            Click(d,"Preset2");
            Verify(prefs.Shade==65 && prefs.Extra==60 && prefs.Tint=="blue" &&
                d.Get<Slider>("Shade").Value==65 && d.Get<RadioButton>("Tintblue").IsChecked==true,"apply built-in");
            Capture(d,"built-in");
            d.Get<RadioButton>("Advanced").IsChecked=true;
            d.Get<RadioButton>("Rect").IsChecked=true;
            d.Get<Slider>("Range").Value=81;
            d.Get<Slider>("Softness").Value=33;
            d.Get<Slider>("CenterX").Value=71;
            d.Get<Slider>("CenterY").Value=52;
            d.Get<Slider>("Left").Value=46;
            d.Get<Slider>("Right").Value=82;
            d.Get<Slider>("Top").Value=33;
            d.Get<Slider>("Bottom").Value=65;
            Verify(prefs.Geometry=="rect" && prefs.Range==81 && prefs.Softness==33 &&
                prefs.CenterX==71 && prefs.CenterY==52 && prefs.Left==46 && prefs.Right==82 &&
                prefs.Top==33 && prefs.Bottom==65 && PreviewAlpha(d,.71,.52)<PreviewAlpha(d,.95,.02),"advanced controls");
            Capture(d,"advanced");
            d.Get<RadioButton>("DetailSeam").IsChecked=true;
            d.Get<RadioButton>("EdgeTop").IsChecked=true;
            Verify(prefs.Shape=="seam" && prefs.Edge=="top" && d.Get<RadioButton>("Seam").IsChecked==true &&
                PreviewAlpha(d,.5,0)>PreviewAlpha(d,.5,.98),"edge override");
            Capture(d,"direction");
            d.Get<RadioButton>("DetailRadial").IsChecked=true;
            d.Get<RadioButton>("Pointer").IsChecked=true;
            d.Get<RadioButton>("WakeOff").IsChecked=true;
            Verify(!prefs.Wake&&!d.Get<Slider>("Return").IsEnabled&&!d.Get<Slider>("Radius").IsEnabled,"disabled wake");
            d.Get<RadioButton>("Spot").IsChecked=true;
            d.Get<Slider>("WakeDelay").Value=700;
            Verify(prefs.ReturnMs==700 && d.Get<Slider>("Return").Value==700,"sync return");
            d.Get<Slider>("Return").Value=200;
            Verify(prefs.ReturnMs==200 && d.Get<Slider>("WakeDelay").Value==200,"sync wake delay");
            d.Get<Slider>("Radius").Value=275;
            d.Get<Slider>("Feather").Value=61;
            d.Get<Slider>("Follow").Value=87;
            Verify(prefs.Wake && prefs.WakeMode=="spot" && prefs.Radius==275 && prefs.Feather==61 &&
                prefs.Follow==87 && PreviewAlpha(d,.55,.42)==0 && PreviewAlpha(d,.22,.42)>0,"spotlight preview");
            Capture(d,"spotlight");
            var point=new System.Drawing.PointF(.12f,.75f);
            d.MovePreview(point,240);
            Verify(PreviewAlpha(d,point.X,point.Y)==0 && PreviewAlpha(d,.55,.42)>0,"incremental movement restores old mask");
            d.SetScreens(new List<DisplayInfo>{screens[0],new DisplayInfo{Id="portrait",Name="Portrait",Bounds=new System.Drawing.Rectangle(-1080,0,1080,1920)}});
            Verify(d.Get<Grid>("Guide").Width<d.Get<Grid>("Guide").Height,"portrait preview");
            Capture(d,"portrait");
            d.SetScreens(screens);
            d.Get<RadioButton>("Motion").IsChecked=true;
            d.Get<Slider>("Fade").Value=1200;
            d.Get<Slider>("LightMs").Value=240;
            d.Get<RadioButton>("Sine").IsChecked=true;
            Verify(prefs.FadeMs==1200 && prefs.LightMs==240 && prefs.Curve=="sine","durations and curve");
            Click(d,"Play");
            var sample=d.Get<Image>("ShadeImage");
            d.Animate(120);Verify(Math.Abs(sample.Opacity-.5)<.001,"lightening");
            d.Animate(1240);Verify(Math.Abs(sample.Opacity-.5)<.001,"darkening");
            d.Animate(2000);Verify(sample.Opacity==1,"preview end");
            Capture(d,"motion");
            d.Get<Slider>("Fade").Value=0;
            d.Get<Slider>("LightMs").Value=0;
            Click(d,"Play");Verify(sample.Opacity==0,"instant light preview");
            d.Animate(400);Verify(sample.Opacity==1,"instant shade preview");
            d.Get<Slider>("Fade").Value=1200;
            d.Get<Slider>("LightMs").Value=240;
            Click(d,"MyPresets");
            var name=d.Get<TextBox>("PresetName");
            var list=d.Get<ListBox>("MyList");
            name.Text="影院";
            Verify(!d.Get<Button>("SavePreset").IsEnabled,"prevent built-in overwrite");
            name.Text="月夜 • 观察地图";
            Capture(d,"preset-new");
            Click(d,"SavePreset");
            Verify(!d.Picking && prefs.HasPreset(name.Text),"save preset");
            Click(d,"ResetEffect");
            Verify(prefs.WakeMode=="whole" && prefs.Geometry=="ellipse" && prefs.Left==100 &&
                prefs.LightMs==360 && d.Get<RadioButton>("Whole").IsChecked==true,"restore defaults");
            Click(d,"MyPresets");list.SelectedIndex=0;
            Capture(d,"presets");
            Click(d,"UsePreset");
            Verify(!d.Picking && prefs.WakeMode=="spot" && prefs.Geometry=="rect" &&
                prefs.Left==46 && prefs.LightMs==240 && d.Get<Slider>("LightMs").Value==240 &&
                d.Get<RadioButton>("Spot").IsChecked==true,"apply custom preset");
            Click(d,"Preset0");
            Verify(prefs.WakeMode=="spot" && prefs.LightMs==240 && prefs.Shade==30,"built-ins preserve motion and wake");
            Click(d,"MyPresets");list.SelectedIndex=0;
            Click(d,"SavePreset");
            Verify(d.Picking && prefs.Presets.Single().Shade==65,"confirm overwrite");
            name.Text="日常";
            name.Text=(string)list.SelectedItem;
            Click(d,"SavePreset");
            Verify(d.Picking,"editing name cancels confirmation");
            Click(d,"SavePreset");
            Verify(!d.Picking && prefs.Presets.Single().Shade==30,"overwrite");
            Click(d,"MyPresets");list.SelectedIndex=0;
            Click(d,"RemovePreset");
            Verify(prefs.Presets.Count==1,"confirm removal");
            Click(d,"Cancel");Click(d,"MyPresets");list.SelectedIndex=0;
            Click(d,"RemovePreset");
            Verify(prefs.Presets.Count==1,"close cancels removal");
            Click(d,"RemovePreset");
            Verify(prefs.Presets.Count==0 && list.Items.Count==0,"remove custom");
            Click(d,"ClosePresets");
            d.Get<RadioButton>("Basic").IsChecked=true;
            Click(d,"ResetEffect");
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
            EffectChecks(d,prefs,screens);
            d.Get<TextBlock>("Notice").Text="Ctrl + Alt + F9    切换调暗";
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
            screens[1].Hz=144;screens[1].Scale=150;screens[1].AdvancedColor=true;
            d.SetScreens(screens);
            Capture(d,"settings-scaled",780,595);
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
