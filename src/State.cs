using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using System.Collections.Generic;
using System.Drawing;

namespace Dusk
{
    public class BrightZone
    {
        public string Display;
        public float Left,Top,Width,Height;
        internal RectangleF AsRect(){
            if(!(Left>=0 && Top>=0 && Width>0 && Height>0 && Left+Width<=1.00001 && Top+Height<=1.00001))
                return RectangleF.Empty;
            return new RectangleF(Left,Top,Math.Min(Width,1-Left),Math.Min(Height,1-Top));
        }
    }
    // Only these values travel with a preset. Game lists, monitor-specific zones
    // and startup / shortcut choices stay on the machine when looks are changed.
    public class Ambience
    {
        public string Shape = "radial", Tint = "ink", Geometry = "ellipse", Edge = "auto";
        public string Curve = "smooth", WakeMode = "whole";
        public int Shade = 60, Extra = 55, FadeMs = 360, ReturnMs = 1000;
        public int Range = 100, Softness = 80, CenterX = 50, CenterY = 50;
        public int Left = 100, Top = 100, Right = 100, Bottom = 100;
        public int Radius = 180, Feather = 60, Follow = 75;
        public bool Wake = true, MatchGame = false;

        // Configurations up to v1.1.1 stored one duration. Remember whether the
        // new element was present so an explicit zero never becomes a default.
        int lightMs = 360;
        internal bool HasLightMs { get; private set; }
        public int LightMs { get { return lightMs; } set { lightMs=value; HasLightMs=true; } }

        protected static int Limit(int v,int max) { return Math.Min(max,Math.Max(0,v)); }
        internal void ValidateAmbience()
        {
            if (!new[]{"flat","radial","seam"}.Contains(Shape)) Shape="radial";
            if (!Preferences.ColorsByName.ContainsKey(Tint??"")) Tint="ink";
            if (!new[]{"ellipse","circle","rect"}.Contains(Geometry)) Geometry="ellipse";
            if (!new[]{"auto","left","top","right","bottom"}.Contains(Edge)) Edge="auto";
            if (!new[]{"linear","smooth","sine"}.Contains(Curve)) Curve="smooth";
            if (WakeMode!="spot") WakeMode="whole";
            Shade=Limit(Shade,95); Extra=Limit(Extra,100);
            FadeMs=Limit(FadeMs,1500); LightMs=Limit(LightMs,1500); ReturnMs=Limit(ReturnMs,5000);
            Range=Math.Max(30,Limit(Range,150)); Softness=Limit(Softness,100);
            CenterX=Limit(CenterX,100); CenterY=Limit(CenterY,100);
            Left=Limit(Left,100); Top=Limit(Top,100); Right=Limit(Right,100); Bottom=Limit(Bottom,100);
            Radius=Math.Max(60,Limit(Radius,500)); Feather=Limit(Feather,100); Follow=Math.Max(1,Limit(Follow,100));
        }
        internal void CopyTo(Ambience dest,bool visualsOnly=false)
        {
            dest.Shape=Shape; dest.Tint=Tint; dest.Geometry=Geometry; dest.Edge=Edge;
            dest.Shade=Shade; dest.Extra=Extra;
            dest.Range=Range; dest.Softness=Softness; dest.CenterX=CenterX; dest.CenterY=CenterY;
            dest.Left=Left; dest.Top=Top; dest.Right=Right; dest.Bottom=Bottom;
            if(visualsOnly)return;
            dest.MatchGame=MatchGame;
            dest.FadeMs=FadeMs; dest.LightMs=LightMs; dest.Curve=Curve;
            dest.Wake=Wake; dest.WakeMode=WakeMode; dest.ReturnMs=ReturnMs;
            dest.Radius=Radius; dest.Feather=Feather; dest.Follow=Follow;
        }
        internal bool Matches(Ambience other,bool visualsOnly)
        {
            return Shape==other.Shape && Tint==other.Tint && Geometry==other.Geometry && Edge==other.Edge &&
                Shade==other.Shade && Extra==other.Extra &&
                Range==other.Range && Softness==other.Softness && CenterX==other.CenterX && CenterY==other.CenterY &&
                Left==other.Left && Top==other.Top && Right==other.Right && Bottom==other.Bottom &&
                (visualsOnly || (MatchGame==other.MatchGame && FadeMs==other.FadeMs && LightMs==other.LightMs && Curve==other.Curve &&
                Wake==other.Wake && WakeMode==other.WakeMode && ReturnMs==other.ReturnMs &&
                Radius==other.Radius && Feather==other.Feather && Follow==other.Follow));
        }
    }

    public sealed class AmbiencePreset : Ambience
    {
        public string Name;
    }

    public class Preferences : Ambience
    {
        public string Trigger = "manual", Shortcut = "F9";
        public int StartMs = 800;
        public bool TrayOnClose = true;
        public List<AmbiencePreset> Presets = new List<AmbiencePreset>();
        public List<BrightZone> Zones = new List<BrightZone>();
        public List<string> Games = new List<string>();
        public List<string> Excluded = new List<string>();
        public List<string> Disabled = new List<string>();

        internal const int MaximumPresets=32, MaximumNameLength=24;
        static readonly AmbiencePreset[] BuiltIns = {
            new AmbiencePreset { Name="日常", Shade=30, Extra=20 },
            new AmbiencePreset { Name="攻略", Shade=50, Extra=35 },
            new AmbiencePreset { Name="沉浸", Shade=65, Extra=60, Tint="blue" },
            new AmbiencePreset { Name="影院", Shade=80, Extra=75, Tint="amber" },
            new AmbiencePreset { Name="恐怖", Shade=90, Extra=90 },
            new AmbiencePreset { Name="纯黑", Shade=95, Extra=100 }
        };
        static AmbiencePreset FindPreset(IEnumerable<AmbiencePreset> source,string name)
        {
            if(String.IsNullOrWhiteSpace(name))return null;
            name=name.Trim();
            return source.FirstOrDefault(p=>String.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase));
        }
        internal static bool BuiltInPreset(string name){return FindPreset(BuiltIns,name)!=null;}
        internal bool HasPreset(string name){return BuiltInPreset(name)||FindPreset(Presets,name)!=null;}
        internal static bool ValidPresetName(string name)
        {
            if(String.IsNullOrWhiteSpace(name))return false;
            name=name.Trim();
            if(name.Length>MaximumNameLength || name.Any(Char.IsControl) || BuiltInPreset(name))return false;
            try{XmlConvert.VerifyXmlChars(name);return true;}
            catch(XmlException){return false;}
        }
        internal List<string> PresetNames(){return BuiltIns.Concat(Presets).Select(p=>p.Name).ToList();}
        internal void ResetEffects(){new Ambience().CopyTo(this);}
        internal string MatchingPresetName()
        {
            var preset=Presets.Find(p=>p.Matches(this,false))??Array.Find(BuiltIns,p=>p.Matches(this,true));
            return preset==null?null:preset.Name;
        }
        internal void UsePreset(string name)
        {
            // Built-ins are quick visual changes. Choosing a darker look should
            // not unexpectedly disable a spotlight or change transition timing.
            var preset=FindPreset(BuiltIns,name);
            if(preset!=null){preset.CopyTo(this,true);return;}
            preset=FindPreset(Presets,name);
            if(preset!=null)preset.CopyTo(this);
        }
        internal bool SavePreset(string name)
        {
            if(!ValidPresetName(name))return false;
            var preset=FindPreset(Presets,name);
            if(preset==null){
                if(Presets.Count>=MaximumPresets)return false;
                Presets.Add(preset=new AmbiencePreset{Name=name.Trim()});
            }
            CopyTo(preset);
            preset.ValidateAmbience();
            return true;
        }
        internal bool RemovePreset(string name)
        {
            var preset=FindPreset(Presets,name);
            return preset!=null && Presets.Remove(preset);
        }
        public void Validate()
        {
            ValidateAmbience();
            if (!new[]{"manual","full","games"}.Contains(Trigger)) Trigger="manual";
            if (!Keys.Contains(Shortcut)) Shortcut="F9";
            StartMs=Limit(StartMs,3000);
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Presets=(Presets??new List<AmbiencePreset>()).Where(p=>p!=null && ValidPresetName(p.Name)
                && names.Add(p.Name.Trim())).Take(MaximumPresets).ToList();
            foreach(var preset in Presets){preset.Name=preset.Name.Trim();preset.ValidateAmbience();}
            Games=Unique(Games,true);
            Excluded=Unique(Excluded,true);
            Disabled=Unique(Disabled,false);
            Zones=(Zones??new List<BrightZone>()).Where(z=>z!=null && !String.IsNullOrWhiteSpace(z.Display) && !z.AsRect().IsEmpty).Take(100).ToList();
        }
        internal RectangleF Zone(string id){
            var zone=Zones.Find(z=>String.Equals(z.Display,id,StringComparison.OrdinalIgnoreCase));
            return zone==null?RectangleF.Empty:zone.AsRect();
        }
        internal void SetZone(string id,RectangleF r){
            Zones.RemoveAll(z=>String.Equals(z.Display,id,StringComparison.OrdinalIgnoreCase));
            if(!r.IsEmpty)Zones.Add(new BrightZone{Display=id,Left=r.X,Top=r.Y,Width=r.Width,Height=r.Height});
        }
        static List<string> Unique(List<string> list,bool apps)
        {
            return (list??new List<string>()).Where(s=>!String.IsNullOrWhiteSpace(s) && (!apps ||
                (s.Length<=260 && s.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && s.IndexOfAny(Path.GetInvalidFileNameChars())<0)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(1000).ToList();
        }
        internal bool NoShade {get{return Shade==0 && (Shape=="flat" || Extra==0 ||
            (Shape=="radial" && Left==0 && Top==0 && Right==0 && Bottom==0));}}
        internal static readonly string[] Keys={"F6","F7","F8","F9","F10","F11","Off"};
        internal static readonly Dictionary<string, Color> ColorsByName=new Dictionary<string,Color>{
            {"ink",Color.Black},{"blue",Color.FromArgb(5,17,47)},{"iris",Color.FromArgb(28,11,52)},
            {"amber",Color.FromArgb(49,20,5)},{"pine",Color.FromArgb(1,33,33)}
        };
        internal bool Enabled(DisplayInfo screen) {
            return !screen.Primary && !Disabled.Contains(screen.Id,StringComparer.OrdinalIgnoreCase);
        }
        internal OverlaySpec Mask(DisplayInfo s,DisplayInfo primary)
        {
            return new OverlaySpec { Id=s.Id, Bounds=s.Bounds, Shape=Shape, Shade=Shade, Extra=Extra,
                Tint=ColorsByName[Tint], Edge=Edge=="auto"?Desktop.NearestEdge(primary.Bounds,s.Bounds):Edge, Keep=Zone(s.Id),
                Geometry=Geometry, Range=Range, Softness=Softness, CenterX=CenterX, CenterY=CenterY,
                Left=Left, Top=Top, Right=Right, Bottom=Bottom, Radius=Radius, Feather=Feather, Follow=Follow };
        }
    }

    internal sealed class Store
    {
        readonly string file;
        static readonly XmlSerializer Xml = new XmlSerializer(typeof(Preferences));
        public string Warning { get; private set; }
        public Store(string path) { file=path; }
        public Preferences Load()
        {
            if(!File.Exists(file))return new Preferences();
            try {
                var cfg=new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024};
                using(var data=File.OpenRead(file))
                using(var reader=XmlReader.Create(data,cfg)){
                    var prefs=(Preferences)Xml.Deserialize(reader);
                    if(!prefs.HasLightMs)prefs.LightMs=prefs.FadeMs;
                    prefs.Validate();
                    return prefs;
                }
            } catch(Exception) {
                Warning="上次的配置无法读取，已使用默认设置。";
                return new Preferences();
            }
        }
        public bool Save(Preferences prefs)
        {
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    Xml.Serialize(stream,prefs);
                    stream.Flush(true);
                }
                if(File.Exists(file))File.Replace(tmp,file,file+".bak",true);
                else File.Move(tmp,file);
                Warning=null;
                return true;
            } catch(Exception) {
                try{File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}
                Warning="无法写入本地设置，当前更改仅本次有效。";
                return false;
            }
        }
    }

    // All times are monotonic milliseconds. No delay timers survive a topology change.
    internal sealed class Session
    {
        struct WakePosition
        {
            internal long Seen;
            internal PointF Pointer;
        }
        readonly Dictionary<string,WakePosition> awake=new Dictionary<string,WakePosition>(StringComparer.OrdinalIgnoreCase);
        bool spotlight;
        int wakeDuration;
        internal bool TrackingSpot {get; private set;}
        long candidateSince=-1, inactiveSince=-1;
        string candidate=null;
        bool suppressed;
        public bool Manual {get; private set;}
        public bool Automatic {get; private set;}
        public bool Active {get{return Manual || Automatic;}}
        public void Reset()
        {
            Manual=Automatic=suppressed=false;
            candidateSince=inactiveSince=-1;
            candidate=null;
            ClearWake();
        }
        public void Toggle()
        {
            if(Active) {
                Stop();
            } else {
                Manual=true;
                suppressed=false;
            }
        }
        public void Stop(){
            suppressed=true;
            Manual=Automatic=false;
            candidateSince=inactiveSince=-1;
            ClearWake();
        }
        void ClearWake()
        {
            awake.Clear();
            TrackingSpot=false;
        }
        internal int NextCheck(Preferences prefs,long now,int fallback)
        {
            if(Manual)return fallback;
            long delay=fallback;
            if(!Automatic && !suppressed && candidateSince>=0)
                delay=Math.Min(delay,prefs.StartMs-(now-candidateSince));
            if((Automatic || suppressed || candidate!=null) && inactiveSince>=0)
                delay=Math.Min(delay,180-(now-inactiveSince));
            return (int)Math.Max(1,delay);
        }
        internal long WakeDeadline(long now,long fallback)
        {
            foreach(var position in awake.Values){
                long until=position.Seen+wakeDuration;
                if(until>now && until<fallback)fallback=until;
            }
            return fallback;
        }
        static PointF Normalized(DisplayInfo s,Point pointer){
            return new PointF((pointer.X-s.Bounds.Left)/(float)Math.Max(1,s.Bounds.Width-1),
                              (pointer.Y-s.Bounds.Top)/(float)Math.Max(1,s.Bounds.Height-1));
        }
        internal bool Track(DisplayInfo screen,Point cursor,long now,out PointF point){
            WakePosition position;
            point=PointF.Empty;
            if(!Active||!awake.TryGetValue(screen.Id,out position))return false;
            bool inside=screen.Bounds.Contains(cursor);
            position.Seen=now;
            if(inside&&TrackingSpot)position.Pointer=point=Normalized(screen,cursor);
            awake[screen.Id]=position;
            return inside;
        }
        public static bool Matches(Preferences prefs,FocusInfo f,DisplayInfo primary)
        {
            if(primary==null || f==null || !f.Valid || f.Id!=primary.Id) return false;
            if(prefs.Trigger=="games") return prefs.Games.Contains(f.Exe,StringComparer.OrdinalIgnoreCase);
            return prefs.Trigger=="full" && f.Fullscreen && !prefs.Excluded.Contains(f.Exe,StringComparer.OrdinalIgnoreCase);
        }
        // A manual activation lasts until toggled off. When turning off in a game,
        // stay off until focus leaves that game instead of re-arming at the next tick.
        public List<OverlaySpec> Step(Preferences prefs,List<DisplayInfo> screens,FocusInfo fg,Point pointer,long now)
        {
            var result=new List<OverlaySpec>();
            var primary=screens.Find(s=>s.Primary);
            if(primary==null || !screens.Exists(s=>prefs.Enabled(s))){
                Reset();
                return result;
            }
            if(!Manual && Matches(prefs,fg,primary)) {
                inactiveSince=-1;
                bool changed=!String.Equals(candidate,fg.Exe,StringComparison.OrdinalIgnoreCase);
                if(candidateSince<0 || changed) {
                    if(candidate!=null && changed)suppressed=false;
                    candidateSince=now;
                    candidate=fg.Exe;
                }
                if(!suppressed && now-candidateSince>=prefs.StartMs)Automatic=true;
            } else {
                if(inactiveSince<0)inactiveSince=now;
                candidateSince=-1;
                if(now-inactiveSince>=180 || prefs.Trigger=="manual"){
                    Automatic=suppressed=false;
                    candidate=null;
                }
            }
            TrackingSpot=false;
            if(!Active){awake.Clear();return result;}
            bool spot=prefs.WakeMode=="spot";
            if(!prefs.Wake || spot!=spotlight)awake.Clear();
            spotlight=spot;
            wakeDuration=prefs.ReturnMs;
            foreach(var s in screens) {
                if(String.IsNullOrEmpty(s.Id) || !prefs.Enabled(s) || String.Equals(s.Id,primary.Id,StringComparison.OrdinalIgnoreCase) ||
                    s.Bounds.IntersectsWith(primary.Bounds) || s.Bounds.Width<=0 || s.Bounds.Height<=0){
                    if(s.Id!=null)awake.Remove(s.Id);
                    continue;
                }
                bool lit=false;
                WakePosition position=new WakePosition();
                if(prefs.Wake) {
                    if(s.Bounds.Contains(pointer)) {
                        position.Seen=now;
                        if(spot){
                            TrackingSpot=true;
                            position.Pointer=Normalized(s,pointer);
                        }
                        awake[s.Id]=position;
                        lit=true;
                    } else if(awake.TryGetValue(s.Id,out position)){
                        lit=now-position.Seen<wakeDuration;
                        if(!lit)awake.Remove(s.Id);
                    }
                    if(lit && !spot)continue;
                }
                var spec=prefs.Mask(s,primary);
                if(lit){spec.Spot=true;spec.Pointer=position.Pointer;}
                result.Add(spec);
            }
            return result;
        }
    }
}
