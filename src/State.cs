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
    public class Preferences
    {
        public string Shape = "radial", Tint = "ink", Trigger = "manual", Shortcut = "F9";
        public int Shade = 60, Extra = 55, FadeMs = 360, StartMs = 800, ReturnMs = 1000;
        public bool Wake = true, TrayOnClose = true, MatchGame = false;
        public List<BrightZone> Zones = new List<BrightZone>();
        public List<string> Games = new List<string>();
        public List<string> Excluded = new List<string>();
        public List<string> Disabled = new List<string>();

        static int Limit(int v,int max) { return Math.Min(max,Math.Max(0,v)); }
        public void Validate()
        {
            if (!new[]{"flat","radial","seam"}.Contains(Shape)) Shape="radial";
            if (!ColorsByName.ContainsKey(Tint??"")) Tint="ink";
            if (!new[]{"manual","full","games"}.Contains(Trigger)) Trigger="manual";
            if (!Keys.Contains(Shortcut)) Shortcut="F9";
            Shade=Limit(Shade,95); Extra=Limit(Extra,100); FadeMs=Limit(FadeMs,1500);
            ReturnMs=Limit(ReturnMs,5000); StartMs=Limit(StartMs,3000);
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
        internal bool NoShade {get{return Shade==0 && (Shape=="flat"||Extra==0);}}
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
                Tint=ColorsByName[Tint], Edge=Desktop.NearestEdge(primary.Bounds,s.Bounds), Keep=Zone(s.Id) };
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
        readonly Dictionary<string,long> awakeUntil=new Dictionary<string,long>();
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
            awakeUntil.Clear();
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
            awakeUntil.Clear();
        }
        internal int NextCheck(Preferences prefs,long now,int fallback)
        {
            if(Manual)return fallback;
            if(candidateSince>=0&&!Automatic&&!suppressed)
                return (int)Math.Max(1,Math.Min(fallback,candidateSince+prefs.StartMs-now));
            if(inactiveSince>=0&&(Automatic||suppressed||candidate!=null))
                return (int)Math.Max(1,Math.Min(fallback,inactiveSince+180-now));
            return fallback;
        }
        internal long WakeDeadline(long now,long fallback){
            foreach(long value in awakeUntil.Values)if(value>now&&value<fallback)fallback=value;
            return fallback;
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
                if(candidateSince<0 || candidate!=fg.Exe) {
                    if(candidate!=null && candidate!=fg.Exe)suppressed=false;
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
            if(!Active){awakeUntil.Clear();return result;}
            if(!prefs.Wake)awakeUntil.Clear();
            foreach(var s in screens) {
                if(!prefs.Enabled(s) || s.Id==primary.Id || s.Bounds.IntersectsWith(primary.Bounds))continue;
                if(prefs.Wake) {
                    if(s.Bounds.Contains(pointer)) {
                        awakeUntil[s.Id]=now+prefs.ReturnMs;
                        continue;
                    }
                    long until;
                    if(awakeUntil.TryGetValue(s.Id,out until) && now<until)continue;
                }
                result.Add(prefs.Mask(s,primary));
            }
            return result;
        }
    }
}
