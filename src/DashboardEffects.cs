using System;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing=System.Drawing;

namespace Dusk
{
    internal sealed partial class Dashboard
    {
        readonly string[] panels={"Basic","Advanced","Pointer","Motion"};
        string currentPanel="Basic";
        string[] builtIns;

        void BindEffects()
        {
            foreach(string section in panels)Radio(section,()=>{
                currentPanel=section;
                foreach(string id in panels)Visible(id+"Panel",id==section);
                Preview();
            });
            foreach(string mode in new[]{"Flat","Radial","Seam"}){
                var id=mode.ToLowerInvariant();
                Radio(mode,()=>SetShape(id));
                if(id!="flat")Radio("Detail"+mode,()=>SetShape(id));
            }
            foreach(string key in Preferences.ColorsByName.Keys)
                Radio("Tint"+key,()=>{prefs.Tint=key;Paint();});
            foreach(string key in new[]{"ellipse","circle","rect"})
                Radio(Upper(key),()=>{prefs.Geometry=key;Paint();});
            foreach(string key in new[]{"auto","left","top","right","bottom"})
                Radio("Edge"+Upper(key),()=>{prefs.Edge=key;Paint();});
            foreach(string key in new[]{"linear","smooth","sine"})
                Radio(Upper(key),()=>{prefs.Curve=key;Paint();});
            foreach(string key in new[]{"WakeOff","Whole","Spot"})Radio(key,()=>{
                prefs.Wake=key!="WakeOff";
                if(prefs.Wake)prefs.WakeMode=key.ToLowerInvariant();
                UpdateLabels();Preview();Changed("wake");
            });
            Meter("Shade",x=>prefs.Shade=x);
            Meter("Extra",x=>prefs.Extra=x);
            Meter("Fade",x=>prefs.FadeMs=x);
            Meter("LightMs",x=>prefs.LightMs=x);
            Meter("WakeDelay",x=>prefs.ReturnMs=x);
            Meter("Range",x=>prefs.Range=x);
            Meter("Softness",x=>prefs.Softness=x);
            Meter("CenterX",x=>prefs.CenterX=x);
            Meter("CenterY",x=>prefs.CenterY=x);
            Meter("Left",x=>prefs.Left=x);
            Meter("Top",x=>prefs.Top=x);
            Meter("Right",x=>prefs.Right=x);
            Meter("Bottom",x=>prefs.Bottom=x);
            Meter("Radius",x=>prefs.Radius=x);
            Meter("Feather",x=>prefs.Feather=x);
            Meter("Follow",x=>prefs.Follow=x);
            Click("Compare",()=>Compare(!original));
            Click("ResetEffect",()=>{
                prefs.ResetEffects();Sync();Changed("paint");
                Notify("已恢复默认效果、鼠标唤醒和渐变，保留自定义预设");
            });
            BindPresets();
            BindPreview();
            Get<RadioButton>("Basic").IsChecked=true;
        }

        void Paint(){UpdateLabels();Preview();Changed("paint");}
        void SetShape(string shape){
            prefs.Shape=shape;
            syncing=true;SyncShape();syncing=false;
            Paint();
        }
        void SyncShape(){
            Get<RadioButton>(Upper(prefs.Shape)).IsChecked=true;
            Get<RadioButton>("DetailRadial").IsChecked=prefs.Shape=="radial";
            Get<RadioButton>("DetailSeam").IsChecked=prefs.Shape=="seam";
        }
        void SyncEffects(){
            SyncShape();
            Get<RadioButton>("Tint"+prefs.Tint).IsChecked=true;
            Get<RadioButton>(Upper(prefs.Geometry)).IsChecked=true;
            Get<RadioButton>("Edge"+Upper(prefs.Edge)).IsChecked=true;
            Get<RadioButton>(Upper(prefs.Curve)).IsChecked=true;
            Get<RadioButton>(prefs.Wake?Upper(prefs.WakeMode):"WakeOff").IsChecked=true;
            Get<Slider>("Shade").Value=prefs.Shade;
            Get<Slider>("Extra").Value=prefs.Extra;
            Get<Slider>("Fade").Value=prefs.FadeMs;
            Get<Slider>("LightMs").Value=prefs.LightMs;
            Get<Slider>("WakeDelay").Value=prefs.ReturnMs;
            Get<Slider>("Range").Value=prefs.Range;
            Get<Slider>("Softness").Value=prefs.Softness;
            Get<Slider>("CenterX").Value=prefs.CenterX;
            Get<Slider>("CenterY").Value=prefs.CenterY;
            Get<Slider>("Left").Value=prefs.Left;
            Get<Slider>("Top").Value=prefs.Top;
            Get<Slider>("Right").Value=prefs.Right;
            Get<Slider>("Bottom").Value=prefs.Bottom;
            Get<Slider>("Radius").Value=prefs.Radius;
            Get<Slider>("Feather").Value=prefs.Feather;
            Get<Slider>("Follow").Value=prefs.Follow;
        }
        void EffectLabels()
        {
            bool flat=prefs.Shape=="flat", radial=prefs.Shape=="radial", seam=prefs.Shape=="seam";
            bool spot=prefs.Wake&&prefs.WakeMode=="spot";
            Label("ShadeValue",prefs.Shade+"%");
            Label("ExtraValue",flat?"—":prefs.Extra+"%");
            Get<Slider>("Extra").IsEnabled=!flat;
            Label("ShapeHint",flat?"整块副屏均匀变暗，保留原本的明暗层次。":radial?
                "四周渐暗，中心保留更多细节，适合看攻略和聊天。":prefs.Edge=="auto"?
                "靠近主屏的一侧更暗，方向随显示器排列自动调整。":"从指定边缘向内渐变，可在「高级暗角」中调整方向。");
            Label("ExtraHint",flat?"切换至暗角或单侧渐变后可用。":prefs.Extra==0?"提高边缘加深强度后可见渐变。":
                prefs.MatchGame?"游戏联动期间使用主屏色调。":"在「高级暗角」中微调范围与过渡。");
            Label("TintLabel",Get<RadioButton>("Tint"+prefs.Tint).ToolTip.ToString());
            Visible("GeometryChoices",radial);Visible("EdgeChoices",seam);
            Visible("CenterControls",radial);Visible("EdgeControls",radial);
            Visible("AdvancedValues",!flat);
            ((ColumnDefinition)Root.FindName("CentersWidth")).Width=radial?new GridLength(1,GridUnitType.Star):new GridLength(0);
            Label("GeometryNote",flat?"":seam?"加深方向":"暗角形状");
            Label("RangeTitle",seam?"渐变长度":"亮区范围");
            Label("AdvancedHint",flat?"正在使用均匀调暗。选择上方任一方式，即可调整边缘渐变。":
                prefs.Extra==0?"「基础调节」中的边缘加深为 0%，请先提高强度。":radial?"":
                prefs.Edge=="auto"?"根据每块副屏与主屏的相对位置自动选择边缘。":"所有启用的副屏都将从指定边缘开始加深。");
            Visible("AdvancedHint",!radial||prefs.Extra==0);
            Label("RangeValue",prefs.Range+"%");Label("SoftnessValue",prefs.Softness+"%");
            Label("CenterXValue",prefs.CenterX+"%");Label("CenterYValue",prefs.CenterY+"%");
            Label("LeftValue",prefs.Left+"%");Label("RightValue",prefs.Right+"%");
            Label("TopValue",prefs.Top+"%");Label("BottomValue",prefs.Bottom+"%");
            Label("WakeDelayValue",Time(prefs.ReturnMs));
            Label("RadiusValue",prefs.Radius+" px");Label("FeatherValue",prefs.Feather+"%");
            Label("FollowValue",prefs.Follow+"%");
            Get<Slider>("WakeDelay").IsEnabled=prefs.Wake;
            Get<StackPanel>("SpotControls").IsEnabled=spot;
            Get<StackPanel>("SpotControls").Opacity=spot?1:.58;
            Label("WakeHint",!prefs.Wake?"移入副屏时保持调暗，可用快捷键或托盘菜单恢复亮度。":spot?
                "只照亮指针周围。在上方副屏示例中移动鼠标，可试用聚光灯。":
                "指针所在的整块副屏恢复亮度，其他副屏保持调暗。");
            Label("FadeValue",Time(prefs.FadeMs));Label("LightMsValue",Time(prefs.LightMs));
            Label("CurveHint",prefs.Curve=="linear"?"全程以相同速度变化。":prefs.Curve=="smooth"?
                "开始和结束较慢，中段自然加速。":"两端更轻柔，中段变化更快。");
            MarkPreset();
        }

        // The preview uses the same physical display bounds and raster as the
        // desktop, backed by a smaller Pbgra32 image. The timer only runs during
        // movement or a single user-requested animation.
        const int Width=320, Height=180;
        readonly WriteableBitmap mask=new WriteableBitmap(Width,Height,96,96,PixelFormats.Pbgra32,null);
        readonly OverlayManager.Raster raster=new OverlayManager.Raster(Width,Height);
        readonly DispatcherTimer demo=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(16)};
        readonly Stopwatch demoClock=Stopwatch.StartNew();
        long demoStart,previousFrame;
        OverlaySpec sample;
        Drawing.PointF pointer;
        Image shade;
        Grid guide;
        bool SpotDemo {get{return prefs.Wake&&prefs.WakeMode=="spot"&&currentPanel=="Pointer";}}
        void BindPreview(){
            shade=Get<Image>("ShadeImage");
            guide=Get<Grid>("Guide");
            shade.Source=mask;
            Click("Play",()=>{
                Compare(false);demoStart=demoClock.ElapsedMilliseconds;
                Animate(0);demo.Start();
            });
            demo.Tick+=(o,e)=>{
                long now=demoClock.ElapsedMilliseconds;
                if(SpotDemo && !original){
                    MovePreview(pointer,now-previousFrame);
                    previousFrame=now;
                }else if(currentPanel=="Motion")Animate(now-demoStart);
                else demo.Stop();
            };
            guide.MouseMove+=(o,e)=>{
                if(original || !SpotDemo)return;
                var p=e.GetPosition(guide);
                pointer=new Drawing.PointF((float)(p.X/Math.Max(1,guide.ActualWidth)),(float)(p.Y/Math.Max(1,guide.ActualHeight)));
                if(!demo.IsEnabled){previousFrame=demoClock.ElapsedMilliseconds;demo.Start();}
            };
            guide.MouseEnter+=(o,e)=>{
                if(!original && currentPanel=="Pointer" && prefs.Wake && !SpotDemo)shade.Opacity=0;
            };
            guide.MouseLeave+=(o,e)=>{if(!original&&currentPanel=="Pointer")Preview();};
            Root.IsVisibleChanged+=(o,e)=>{if(!Root.IsVisible){demo.Stop();shade.Opacity=original?0:1;}};
        }
        internal void MovePreview(Drawing.PointF target,long elapsed){
            var next=OverlayManager.FollowPointer(sample,sample.Pointer,target,elapsed);
            if(next!=sample.Pointer){
                sample.Pointer=next;
                DrawSample(true);
            }
            if(next==target)demo.Stop();
        }
        internal void Animate(long elapsed){
            long darkTime=elapsed-prefs.LightMs-400;
            if(elapsed<prefs.LightMs)shade.Opacity=1-OverlayManager.Ease((double)elapsed/prefs.LightMs,prefs.Curve);
            else if(darkTime<0)shade.Opacity=0;
            else if(darkTime<prefs.FadeMs)shade.Opacity=OverlayManager.Ease((double)darkTime/prefs.FadeMs,prefs.Curve);
            else {shade.Opacity=1;demo.Stop();}
        }
        void Compare(bool clear){
            demo.Stop();original=clear;
            shade.Opacity=clear?0:1;
            Label("CompareText",clear?"返回调暗预览":"查看原图");
        }
        void Preview(){
            Compare(false);
            var primary=previewPrimary??new DisplayInfo {Primary=true,Id="",Bounds=new Drawing.Rectangle(0,0,1920,1080)};
            var target=previewTarget??new DisplayInfo {Id="",Bounds=new Drawing.Rectangle(primary.Bounds.Right,primary.Bounds.Top,1920,1080)};
            sample=prefs.Mask(target,primary);
            sample.Spot=SpotDemo;
            sample.Pointer=pointer=new Drawing.PointF(.55f,.42f);
            Label("PreviewNote",SpotDemo?"副屏 · 移动鼠标试用":"副屏  ·  示例");
            DrawSample(false);
        }
        void DrawSample(bool moving){
            mask.Lock();
            try{
                if(moving){
                    var r=raster.MoveSpot(sample,mask.BackBuffer,sample.Pointer,1);
                    if(r.Width>0&&r.Height>0)mask.AddDirtyRect(new Int32Rect(r.X,r.Y,r.Width,r.Height));
                }else{
                    raster.Draw(sample,mask.BackBuffer);
                    mask.AddDirtyRect(new Int32Rect(0,0,Width,Height));
                }
            }finally{mask.Unlock();}
        }

        // The application picker and preset editor share one modal surface.
        // Closing the window or pressing Escape always discards pending actions.
        ListBox presetList;
        TextBox presetName;
        string pendingAction;
        void BindPresets(){
            builtIns=prefs.PresetNames().Where(Preferences.BuiltInPreset).ToArray();
            for(int i=0;i<builtIns.Length;i++){
                string name=builtIns[i];
                Click("Preset"+i,()=>Apply(name));
            }
            Click("MyPresets",OpenPresets);
            Click("ClosePresets",ClosePicker);
            Click("UsePreset",ApplySelected);
            Click("SavePreset",SaveCurrent);
            Click("RemovePreset",RemoveSelected);
            presetName=Get<TextBox>("PresetName");
            presetName.MaxLength=Preferences.MaximumNameLength;
            presetList=Get<ListBox>("MyList");
            presetList.SelectionChanged+=(o,e)=>{
                presetName.Text=presetList.SelectedItem as string??"";
                ValidateEditor();
            };
            presetName.TextChanged+=(o,e)=>ValidateEditor();
        }
        void Apply(string name){
            prefs.UsePreset(name);
            Sync();Changed("paint");
            Notify("已应用「"+name+"」"+(prefs.MatchGame?"，联动时跟随主屏色调":""));
        }
        void ApplySelected(){
            string name=presetList.SelectedItem as string;
            if(name==null)return;
            ClosePicker();Apply(name);
        }
        void MarkPreset(){
            string active=prefs.MatchingPresetName();
            for(int i=0;i<builtIns.Length;i++)
                Get<Button>("Preset"+i).Tag=active==builtIns[i]?"active":null;
            bool custom=active!=null&&!Preferences.BuiltInPreset(active);
            Label("PresetLabel",custom?active:"我的预设");
            Get<Button>("MyPresets").ToolTip=(custom?"当前预设「"+active+"」\n":"")+"保存当前设置或管理自定义预设";
        }
        void OpenPresets(){
            Compare(false);
            Visible("AppDialog",false);Visible("PresetDialog",true);Visible("Picker",true);
            RefreshPresets();
            presetName.Focus();
        }
        void RefreshPresets(){
            presetList.ItemsSource=prefs.PresetNames().Where(n=>!Preferences.BuiltInPreset(n)).ToList();
            presetList.SelectedIndex=-1;
            presetName.Clear();
            Visible("NoPresets",presetList.Items.Count==0);
            Label("PresetTotal",presetList.Items.Count+" / "+Preferences.MaximumPresets);
            ValidateEditor();
        }
        void ValidateEditor(){
            pendingAction=null;
            string name=presetName.Text.Trim();
            bool selected=presetList.SelectedItem!=null;
            bool valid=Preferences.ValidPresetName(name);
            bool exists=valid&&prefs.HasPreset(name);
            bool full=!exists&&presetList.Items.Count>=Preferences.MaximumPresets;
            Visible("NameHint",presetName.Text.Length==0);
            Get<Button>("UsePreset").IsEnabled=selected;
            var remove=Get<Button>("RemovePreset");
            remove.Content="删除所选";remove.IsEnabled=selected;
            var save=Get<Button>("SavePreset");
            save.Content=exists?"覆盖保存":"保存当前";save.IsEnabled=valid&&!full;
            var item=prefs.Presets.Find(p=>p.Name==presetList.SelectedItem as string);
            string details=item==null?"":("遮光 "+item.Shade+"%   ·   "+
                (!item.Wake?"保持调暗":item.WakeMode=="spot"?"聚光灯":"整屏恢复")+
                (item.MatchGame?"   ·   联动时跟随主屏色调":""));
            Label("PresetNote",Preferences.BuiltInPreset(name)?"内置预设无法覆盖，请使用其他名称。":full?
                "已达上限，可选择已有的预设进行覆盖。":!valid&&presetName.Text.Length>0?
                "请输入有效的预设名称。":item!=null&&name==item.Name?details:exists?"覆盖时，将用当前效果替换同名预设。":
                "名称最多 "+Preferences.MaximumNameLength+" 个字符。");
        }
        bool Confirm(string key,string name){
            if(pendingAction==key)return true;
            ValidateEditor();
            pendingAction=key;
            bool remove=key=="RemovePreset";
            Get<Button>(key).Content=remove?"确认删除":"确认覆盖";
            Label("PresetNote",(remove?"再次点击将删除「":"再次点击将覆盖「")+name+"」，此操作无法撤销。");
            return false;
        }
        void SaveCurrent(){
            string name=presetName.Text.Trim();
            if(!Preferences.ValidPresetName(name))return;
            if(prefs.HasPreset(name)&&!Confirm("SavePreset",name))return;
            if(!prefs.SavePreset(name)){ValidateEditor();return;}
            ClosePicker();MarkPreset();Changed("presets");
            Notify("已保存预设「"+name+"」");
        }
        void RemoveSelected(){
            var name=presetList.SelectedItem as string;
            if(name==null || !Confirm("RemovePreset",name))return;
            if(!prefs.RemovePreset(name))return;
            RefreshPresets();MarkPreset();Changed("presets");
            Label("PresetNote","已删除「"+name+"」，当前效果保持不变。");
        }
    }
}
