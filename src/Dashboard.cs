using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Dusk
{
    internal sealed class Dashboard
    {
        public readonly Grid Root;
        readonly Preferences prefs;
        readonly WriteableBitmap mask = new WriteableBitmap(320,180,96,96,PixelFormats.Bgra32,null);
        readonly byte[] pixels = new byte[320*180*4];
        readonly DispatcherTimer noticeTimer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(4) };
        bool syncing, original, updating;
        string standardNote="设置自动保存到本机";
        public event Action<string> Request = delegate{};
        public event Action<string> Changed = delegate{};
        public event Action<DisplayInfo,bool> ZoneRequested=delegate{};
        DisplayInfo previewTarget,previewPrimary;
        string previewEdge="left";
        public bool Picking { get{return Get<Grid>("Picker").Visibility==Visibility.Visible;} }

        public static Stream Resource(string name) {
            var stream=typeof(Dashboard).Assembly.GetManifestResourceStream(name);
            if(stream==null) throw new InvalidOperationException("资源缺失 "+name);
            return stream;
        }
        public static object Read(string name) {
            using(var input=Resource(name)) return XamlReader.Load(input);
        }
        public T Get<T>(string id) where T:FrameworkElement {
            var value=Root.FindName(id) as T;
            if(value==null)throw new InvalidOperationException("控件缺失 "+id);
            return value;
        }
        void Label(string name,string text) {
            var t=Get<TextBlock>(name); if(t.Text!=text)t.Text=text;
        }
        void Visible(string name,bool visible) {
            Get<FrameworkElement>(name).Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        }
        void Click(string id,Action handler){Get<Button>(id).Click+=(o,e)=>handler();}
        void Radio(string id,Action handler){Get<RadioButton>(id).Checked+=(o,e)=>{if(!syncing)handler();};}
        void Check(string id,Action<bool> handler) {
            var box=Get<CheckBox>(id);
            box.Click+=(o,e)=>{if(!syncing)handler(box.IsChecked==true);};
        }
        void Meter(string id,Action<int> handler) {
            var slider=Get<Slider>(id);
            slider.ValueChanged+=(o,e)=>{
                if(syncing)return;
                handler((int)Math.Round(slider.Value));
                UpdateLabels();
                if(id=="Shade"||id=="Extra") Preview();
                Changed("slider");
            };
        }
        public Dashboard(Preferences settings)
        {
            prefs=settings;
            Application.Current.Resources=(ResourceDictionary)Read("Styles.xaml");
            Root=(Grid)Read("Main.xaml");

            using(var s=Resource("Dusk.ico")){
                var image=new IconBitmapDecoder(s,BitmapCreateOptions.None,BitmapCacheOption.OnLoad)
                    .Frames.OrderByDescending(f=>f.PixelWidth).First();
                image.Freeze();
                RenderOptions.SetBitmapScalingMode(Get<Image>("Logo"),BitmapScalingMode.HighQuality);
                Get<Image>("Logo").Source=image;
            }
            foreach(string id in new[]{"Game","Guide"}){
                var art=(DrawingImage)Read(id+".xaml");
                art.Freeze();Get<Image>(id+"Art").Source=art;
            }
            Get<Image>("ShadeImage").Source=mask;
            noticeTimer.Tick+=(o,e)=>{noticeTimer.Stop();Label("Notice",standardNote);};
            foreach(string id in new[]{"Effects","Automation","Options"}) Radio(id,()=>Page(id));
            foreach(string id in new[]{"Minimize","Dismiss","Power","Refresh","Exit","Diagnostics","Backups"}) Click(id,()=>Request(id));
            var version=(System.Reflection.Assembly.GetEntryAssembly()??typeof(Dashboard).Assembly).GetName().Version;
            Label("CurrentVersion","v"+version.ToString(version.Revision>0?4:3));
            Click("UpdateButton",()=>Request(updating?"cancelUpdate":"update"));
            Click("ShowDisplays",()=>Get<RadioButton>("Options").IsChecked=true);
            Click("ShowTrigger",()=>Get<RadioButton>("Automation").IsChecked=true);
            foreach(string id in new[]{"Flat","Radial","Seam"})Radio(id,()=>{
                prefs.Shape=id.ToLowerInvariant();UpdateLabels();Preview();Changed("paint");
            });
            foreach(var key in Preferences.ColorsByName.Keys)Radio("Tint"+key,()=>{
                prefs.Tint=key;UpdateLabels();Preview();Changed("paint");
            });
            foreach(string id in new[]{"Manual","Full","Games"})Radio(id,()=>{
                prefs.Trigger=id.ToLowerInvariant();UpdateLabels();ListApps();Changed("trigger");
            });
            Meter("Shade",x=>prefs.Shade=x);
            Meter("Extra",x=>prefs.Extra=x);
            Meter("Fade",x=>prefs.FadeMs=x);
            Meter("Start",x=>prefs.StartMs=x);
            Meter("Return",x=>prefs.ReturnMs=x);
            Radio("KeepDim",()=>{prefs.Wake=false;UpdateLabels();Changed("wake");});
            Radio("Wake",()=>{prefs.Wake=true;UpdateLabels();Changed("wake");});
            Check("MatchGame",b=>{
                prefs.MatchGame=b;Changed("palette");
                Notify(b?"自动联动时跟随主屏色调，手动调暗仍用自选色":"已停止主屏取色");
            });
            Check("TrayClose",b=>{prefs.TrayOnClose=b;UpdateLabels();Changed("tray");});
            Check("Startup",b=>Request(b?"startupOn":"startupOff"));
            Click("PrevKey",()=>StepKey(-1));Click("NextKey",()=>StepKey(1));
            Click("Compare",()=>Compare(!original));
            Click("ResetEffect",()=>{
                var d=new Preferences(); prefs.Shape=d.Shape; prefs.Tint=d.Tint;
                prefs.Shade=d.Shade;prefs.Extra=d.Extra;prefs.FadeMs=d.FadeMs;Sync();
                Changed("paint"); Notify("已恢复默认遮光、氛围色和渐变时长");
            });
            Click("Running",()=>OpenPicker(Desktop.Apps()));
            Click("Browse",Browse);
            Click("Accept",Pick);
            Click("Cancel",ClosePicker);
            var appList=Get<ListBox>("AppList");
            appList.MouseDoubleClick+=(o,e)=>Pick();
            appList.SelectionChanged+=(o,e)=>Get<Button>("Accept").IsEnabled=appList.SelectedIndex>=0;
            var games=Get<ListBox>("GameList");
            games.SelectionChanged+=(o,e)=>Get<Button>("RemoveApp").IsEnabled=games.SelectedIndex>=0;
            Click("RemoveApp",()=>{
                int i=games.SelectedIndex;
                if(i>=0){Names.RemoveAt(i);ListApps();Changed("apps");}
            });
            Root.PreviewKeyDown+=(o,e)=>{
                if(e.Key==Key.Escape && Picking){ClosePicker();e.Handled=true;}
                else if(e.Key==Key.Enter && Picking && appList.IsKeyboardFocusWithin){Pick();e.Handled=true;}
            };
            Get<RadioButton>("Effects").IsChecked=true;
            Sync();SetScreens(new List<DisplayInfo>());KeyState(true);State(false,false,false,0,0,null);
        }
        void Page(string name) {
            Visible("EffectPage",name=="Effects");Visible("AutomationPage",name=="Automation");
            Visible("OptionsPage",name=="Options");Get<ScrollViewer>("Scroll").ScrollToTop();
        }
        void Sync(){
            syncing=true;
            Get<RadioButton>(Upper(prefs.Shape)).IsChecked=true;
            Get<RadioButton>("Tint"+prefs.Tint).IsChecked=true;
            Get<RadioButton>(Upper(prefs.Trigger)).IsChecked=true;
            Get<Slider>("Shade").Value=prefs.Shade;
            Get<Slider>("Extra").Value=prefs.Extra;
            Get<Slider>("Fade").Value=prefs.FadeMs;
            Get<Slider>("Start").Value=prefs.StartMs;
            Get<Slider>("Return").Value=prefs.ReturnMs;
            Get<RadioButton>(prefs.Wake?"Wake":"KeepDim").IsChecked=true;
            Get<CheckBox>("MatchGame").IsChecked=prefs.MatchGame;
            Get<CheckBox>("TrayClose").IsChecked=prefs.TrayOnClose;
            syncing=false;
            UpdateLabels();Preview();ListApps();
        }
        static string Upper(string s){return Char.ToUpperInvariant(s[0])+s.Substring(1);}
        static string Time(int ms){return ms==0?"立即":ms.ToString()+" ms";}
        void UpdateLabels(){
            Label("ShadeValue",prefs.Shade+"%");
            Label("ExtraValue",prefs.Shape=="flat"?"—":prefs.Extra+"%");
            Label("FadeValue",Time(prefs.FadeMs));Label("StartValue",Time(prefs.StartMs));Label("ReturnValue",Time(prefs.ReturnMs));
            Get<Slider>("Extra").IsEnabled=prefs.Shape!="flat";
            Get<Slider>("Return").IsEnabled=prefs.Wake;
            Label("ShapeHint", prefs.Shape=="flat"?"整块副屏均匀变暗，保留原本的明暗层次。":prefs.Shape=="radial"?
                "四周渐暗，中心保留更多细节，适合看攻略和聊天。":"靠近主屏的一侧更暗，方向随显示器排列自动调整。");
            Label("TintLabel",Get<RadioButton>("Tint"+prefs.Tint).ToolTip.ToString());
            Label("WakeHint",prefs.Wake?(prefs.ReturnMs==0?"移出副屏后立即重新调暗。":"移出副屏 "+(prefs.ReturnMs/1000.0).ToString("0.#")+" 秒后重新调暗。"):"鼠标移入副屏时仍然保持遮光。");
            Label("ReturnNote",prefs.Wake?"稍作停留，方便来回查看副屏。":"请先在「效果调节」选择「整屏恢复」。");
            Get<Button>("Dismiss").ToolTip=prefs.TrayOnClose?"收起到系统托盘":"退出暮屏并恢复亮度";
            Get<Button>("ShowTrigger").Content=prefs.Trigger=="manual"?"手动模式":prefs.Trigger=="full"?"主屏全屏联动":"指定游戏联动";
            Label("TriggerNote",prefs.Trigger=="manual"?"通过主界面的按钮、托盘菜单或快捷键切换调暗。再次切换即可恢复亮度。":
                prefs.Trigger=="full"?"主屏出现全屏或无边框全屏应用时自动调暗，切出后恢复。可将浏览器和播放器加入排除列表。":
                "列表中的游戏在主屏获得焦点时自动调暗，切出或退出后恢复。窗口化游戏同样生效。");
        }
        void Compare(bool clear){
            original=clear;
            Get<Image>("ShadeImage").Opacity=clear?0:1;
            Label("CompareText",clear?"返回调暗预览":"查看原图");
        }
        void Preview(){
            Compare(false);
            var spec=previewTarget!=null && previewPrimary!=null ? prefs.Mask(previewTarget,previewPrimary)
                : new OverlaySpec {Shape=prefs.Shape,Shade=prefs.Shade,Extra=prefs.Extra,Edge=previewEdge,Tint=Preferences.ColorsByName[prefs.Tint]};
            int k=0;
            for(int y=0;y<180;y++)for(int x=0;x<320;x++){
                pixels[k++]=spec.Tint.B;pixels[k++]=spec.Tint.G;pixels[k++]=spec.Tint.R;
                pixels[k++]=(byte)Math.Round(OverlayManager.OpacityAt(spec,x/319.0,y/179.0)*255);
            }
            mask.WritePixels(new Int32Rect(0,0,320,180),pixels,320*4,0);
        }

        List<string> Names {get{return prefs.Trigger=="full"?prefs.Excluded:prefs.Games;}}
        void ListApps(){
            bool full=prefs.Trigger=="full";
            Label("AppTitle",full?"排除列表":"游戏列表");
            Label("AppNote",full?"这些应用全屏时，不触发自动调暗。":prefs.Trigger=="manual"?
                "可以提前添加游戏，切到「指定游戏」后生效。":"只匹配文件名，建议添加实际游戏而非启动器。");
            var list=Get<ListBox>("GameList");
            list.Items.Clear();
            foreach(var name in Names)list.Items.Add(new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=name});
            Visible("NoGames",Names.Count==0);
            Label("NoGames",full?"暂无排除项":"还没有添加游戏");
            Get<Button>("RemoveApp").IsEnabled=false;
        }
        void AddApp(string name){
            if(String.IsNullOrWhiteSpace(name)|| !name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return;
            if(Names.Contains(name,StringComparer.OrdinalIgnoreCase)){Notify("该程序已在列表中");return;}
            Names.Add(name);
            ListApps();Changed("apps");
            var list=Get<ListBox>("GameList");
            list.SelectedIndex=Names.Count-1;
            list.ScrollIntoView(list.SelectedItem);
        }
        void Browse(){
            var dialog=new Microsoft.Win32.OpenFileDialog {
                Title="选择应用程序",Filter="应用程序 (*.exe)|*.exe",Multiselect=true,CheckFileExists=true
            };
            if(dialog.ShowDialog(Window.GetWindow(Root))==true)
                foreach(var name in dialog.SafeFileNames)AddApp(name);
        }
        internal void OpenPicker(List<AppInfo> apps){
            var list=Get<ListBox>("AppList");list.Items.Clear();
            foreach(var app in apps){
                var label=app.Exe+"     "+app.Title;
                list.Items.Add(new TextBlock {Tag=app.Exe,Text=label,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=label});
            }
            Visible("NoApps",apps.Count==0);
            Get<Button>("Accept").IsEnabled=false;
            Visible("Picker",true);
            Keyboard.Focus(list);
        }
        void ClosePicker(){
            Visible("Picker",false);
            Get<ListBox>("AppList").Items.Clear();
            Get<Button>("Running").Focus();
        }
        void Pick(){
            var item=Get<ListBox>("AppList").SelectedItem as TextBlock;
            if(item!=null){string name=(string)item.Tag;ClosePicker();AddApp(name);}
        }
        public void SetScreens(List<DisplayInfo> screens){
            SelectPreview(screens);
            var panel=Get<StackPanel>("DisplayList");panel.Children.Clear();
            int index=0;
            foreach(var s in screens){
                var screen=s;
                var row=new StackPanel();
                row.Children.Add(new TextBlock { Text=(++index)+"   "+screen.Name,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=screen.Name });
                row.Children.Add(new TextBlock { Text=(screen.Primary?"主屏 · 保持原亮度":"副屏")+"     "+screen.Bounds.Width+" × "+screen.Bounds.Height+screen.Details,
                    Style=(Style)Root.FindResource("Hint"),Margin=new Thickness(0,4,0,0) });
                var check=new CheckBox { Content=row, IsChecked=prefs.Enabled(screen),IsEnabled=!screen.Primary,Margin=new Thickness(0,15,0,6) };
                System.Windows.Automation.AutomationProperties.SetName(check,screen.Name);
                check.Click+=(o,e)=>{
                    prefs.Disabled.RemoveAll(id=>String.Equals(id,screen.Id,StringComparison.OrdinalIgnoreCase));
                    if(check.IsChecked!=true)prefs.Disabled.Add(screen.Id);
                    SelectPreview(screens);
                    Changed("displays");
                };
                panel.Children.Add(check);
                if(!screen.Primary){
                    bool has=!prefs.Zone(screen.Id).IsEmpty;
                    var buttons=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(-6,0,0,1)};
                    var pick=new Button {Style=(Style)Root.FindResource("Simple"),
                        Foreground=(Brush)Root.FindResource("Accent"),Content=has?"重新框选常亮区":"＋  框选常亮区",
                        ToolTip="在这块副屏上拖动，框内的聊天或地图保持原亮度。Esc 取消。"};
                    pick.Click+=(o,e)=>ZoneRequested(screen,false);
                    buttons.Children.Add(pick);
                    if(has){
                        var remove=new Button {Style=(Style)Root.FindResource("Simple"),Content="清除常亮区",Margin=new Thickness(8,0,0,0)};
                        remove.Click+=(o,e)=>ZoneRequested(screen,true);
                        buttons.Children.Add(remove);
                    }
                    panel.Children.Add(buttons);
                }
            }
            if(screens.Count<2)panel.Children.Add(new TextBlock {Text="等待连接副屏，请使用 Windows 扩展显示模式。",
                Style=(Style)Root.FindResource("Hint"),Margin=new Thickness(0,14,0,0)});
            Label("ScreenCount",screens.Count+" 台显示器");
        }
        void SelectPreview(List<DisplayInfo> screens){
            previewTarget=screens.Find(prefs.Enabled);
            previewPrimary=screens.Find(s=>s.Primary);
            previewEdge=previewPrimary==null||previewTarget==null?"left":Desktop.NearestEdge(previewPrimary.Bounds,previewTarget.Bounds);
            var scene=Get<StackPanel>("Scene");
            var game=scene.Children.OfType<StackPanel>().First(p=>p.IsAncestorOf(Get<Image>("GameArt")));
            if((scene.Children[0]==game)==(previewEdge=="right")){
                scene.Children.Remove(game);
                scene.Children.Insert(previewEdge=="right"?1:0,game);
            }
            Preview();
        }
        public void SetStartup(bool value){Get<CheckBox>("Startup").IsChecked=value;}
        public void UpdateStatus(string note,int? percent,bool busy,bool cancellable){
            updating=busy;
            var button=Get<Button>("UpdateButton");
            button.Content=!busy?"一键更新":cancellable?"取消更新":"处理中…";
            button.IsEnabled=!busy||cancellable;
            var progress=Get<ProgressBar>("UpdateProgress");
            var showProgress=busy&&percent.HasValue;
            progress.Value=showProgress?Math.Max(0,Math.Min(100,percent.Value)):0;
            Label("UpdatePercent",progress.Value+"%");
            Label("UpdateNote",note??"");
            Visible("UpdatePercent",showProgress);
            Visible("UpdateProgress",showProgress);
            Visible("UpdateInfo",showProgress||!String.IsNullOrWhiteSpace(note));
        }
        void StepKey(int step){Changed(step<0?"key-":"key+");}
        bool keyWorks;
        public string Hotkey {get{return prefs.Shortcut=="Off"?"已关闭":"Ctrl + Alt + "+prefs.Shortcut;}}
        public void KeyState(bool ok){
            keyWorks=ok;Label("KeyLabel",Hotkey);
            Label("KeyNote",!ok?"该快捷键不可用，请切换其他组合。":prefs.Shortcut=="Off"?"可使用托盘菜单切换调暗。":"随时切换副屏效果，无需切出游戏。");
            if(!ok)Notify("快捷键不可用，请在偏好设置中更改");
        }
        public void Notify(string text){
            noticeTimer.Stop();Label("Notice",text);noticeTimer.Start();
        }
        public void DefaultNote(string text){
            standardNote=text;
            if(!noticeTimer.IsEnabled)Label("Notice",text);
        }
        public void State(bool active,bool manual,bool connected,int enabled,int visible,string error,bool editing=false){
            bool ready=connected && enabled>0;
            var action=Get<Button>("Power");
            string title,detail;
            if(!connected){title="预览模式";detail="连接扩展副屏后，即可应用当前效果。";}
            else if(!ready){title="未选择副屏";detail="前往偏好设置，选择要调暗的显示器。";}
            else if(!String.IsNullOrEmpty(error)){title="遮光已中止";detail="无法显示蒙版，已恢复亮度。";}
            else if(active && prefs.NoShade){title="未设遮光";detail="效果已开启。调高遮光强度后即可看到变化。";}
            else if(active){
                title=visible==0?"副屏已唤醒":"副屏调暗中";
                detail=visible==0?(editing?"设置窗口移回主屏后恢复遮光。":"鼠标离开副屏后恢复遮光。"):(manual?"手动开启":"游戏联动")+" · 已调暗 "+visible+" 块副屏";
            }else if(prefs.Trigger=="manual"){title="准备就绪";detail="主屏保持原亮度，仅调暗副屏。";}
            else if(prefs.Trigger=="games"&&prefs.Games.Count==0){title="等待添加游戏";detail="在「游戏联动」中添加游戏后自动调暗。";}
            else {title="联动待命";detail=prefs.Trigger=="full"?"等待主屏进入全屏。":"等待指定游戏在主屏获得焦点。";}
            Label("Status",title);Label("StateNote",detail);
            var light=Get<System.Windows.Shapes.Ellipse>("Light");
            light.Fill=active&&error==null?Brushes.MediumAquamarine:(Brush)Root.FindResource("Accent");
            Label("PowerText",!ready?"显示器设置":active?"恢复亮度":"立即调暗");
            var showKey=ready&&keyWorks&&prefs.Shortcut!="Off";
            action.ToolTip=showKey?Hotkey:null;
        }
    }
}
