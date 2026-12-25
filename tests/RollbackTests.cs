using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml;

namespace Dusk
{
    internal static class RollbackTests
    {
        // Synthetic settings serialized by Store.Save from tag v1.2.0, with indentation
        // compacted. The nested preset deliberately differs from the active settings.
        const string V120 = @"<?xml version=""1.0""?>
<Preferences xmlns:xsd=""http://www.w3.org/2001/XMLSchema"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"">
  <Shape>seam</Shape><Tint>amber</Tint><Geometry>rect</Geometry><Edge>top</Edge>
  <Curve>sine</Curve><WakeMode>spot</WakeMode><Shade>71</Shade><Extra>46</Extra>
  <FadeMs>175</FadeMs><ReturnMs>450</ReturnMs><Range>140</Range><Softness>55</Softness>
  <CenterX>15</CenterX><CenterY>80</CenterY><Left>45</Left><Top>100</Top><Right>100</Right><Bottom>100</Bottom>
  <Radius>285</Radius><Feather>55</Feather><Follow>31</Follow><Wake>true</Wake>
  <MatchGame>true</MatchGame><LightMs>825</LightMs><Trigger>games</Trigger><Shortcut>F7</Shortcut>
  <StartMs>320</StartMs><TrayOnClose>false</TrayOnClose>
  <Presets><AmbiencePreset>
    <Shape>radial</Shape><Tint>blue</Tint><Geometry>rect</Geometry><Edge>bottom</Edge>
    <Curve>smooth</Curve><WakeMode>whole</WakeMode><Shade>25</Shade><Extra>18</Extra>
    <FadeMs>360</FadeMs><ReturnMs>1000</ReturnMs><Range>100</Range><Softness>80</Softness>
    <CenterX>50</CenterX><CenterY>50</CenterY><Left>100</Left><Top>100</Top><Right>100</Right><Bottom>100</Bottom>
    <Radius>180</Radius><Feather>60</Feather><Follow>75</Follow><Wake>false</Wake>
    <MatchGame>false</MatchGame><LightMs>0</LightMs><Name>夜晚 &amp; 游戏</Name>
  </AmbiencePreset></Presets>
  <Zones><BrightZone>
    <Display>LEFT</Display><Left>0.125</Left><Top>0.25</Top><Width>0.5</Width><Height>0.375</Height>
  </BrightZone></Zones>
  <Games><string>Game.exe</string><string>白昼 &amp; 月光.exe</string></Games>
  <Excluded><string>Video.exe</string></Excluded><Disabled><string>ABOVE</string></Disabled>
</Preferences>";

        static readonly RectangleF Zone = new RectangleF(.125f,.25f,.5f,.375f);
        static int checks;
        static void Check(bool passed,string reason)
        {
            ++checks;
            if(!passed)throw new InvalidOperationException("Rollback test failed: "+reason);
        }

        static void CheckFields(Preferences p,bool wake,int shade)
        {
            Check(p.Shape=="seam" && p.Tint=="amber" && p.Shade==shade && p.Extra==46 && p.MatchGame,
                "preserve active appearance, ignoring nested preset values");
            Check(p.FadeMs==175 && p.ReturnMs==450 && p.StartMs==320 && p.Wake==wake,
                "retain shared duration and wake settings");
            Check(p.Trigger=="games" && p.Shortcut=="F7" && !p.TrayOnClose, "retain controls");
            Check(p.Games.SequenceEqual(new[]{"Game.exe","白昼 & 月光.exe"}) &&
                p.Excluded.Single()=="Video.exe" && p.Disabled.Single()=="ABOVE", "retain game and display lists");
            Check(p.Zones.Count==1 && p.Zone("LEFT")==Zone, "keep zone coordinates distinct from vignette parameters");
        }

        static void CheckSession(Preferences p,bool wake)
        {
            var screens=new List<DisplayInfo>{
                new DisplayInfo{Id="MAIN",Primary=true,Bounds=new Rectangle(0,0,1920,1080)},
                new DisplayInfo{Id="LEFT",Bounds=new Rectangle(-1920,0,1920,1080)},
                new DisplayInfo{Id="ABOVE",Bounds=new Rectangle(0,-1080,1920,1080)}
            };
            var game=new FocusInfo{Id="MAIN",Valid=true,Exe="GAME.EXE"};
            var session=new Session();
            Check(session.Step(p,screens,game,Point.Empty,0).Count==0,"game start delay");
            var mask=session.Step(p,screens,game,Point.Empty,320).Single();
            Check(mask.Id=="LEFT" && mask.Keep==Zone && mask.Edge=="right",
                "honor disabled screens and restore automatic seam direction");
            Check(session.Step(p,screens,game,new Point(-100,20),325).Count==(wake?0:1) && session.Automatic,
                "spotlight becomes whole-screen wake only if enabled");
            Check(session.Step(p,screens,game,Point.Empty,774).Count==(wake?0:1),"honor return delay");
            Check(session.Step(p,screens,game,Point.Empty,775).Single().Id=="LEFT","resume dimming at deadline");
        }

        static void RoundTrip(bool wake)
        {
            string dir=Path.Combine(Path.GetTempPath(),"DuskRollback-"+Guid.NewGuid().ToString("N"));
            string file=Path.Combine(dir,"settings.xml");
            Directory.CreateDirectory(dir);
            try{
                File.WriteAllText(file,wake?V120:V120.Replace("<Wake>true</Wake>","<Wake>false</Wake>"));
                byte[] original=File.ReadAllBytes(file);
                var store=new Store(file);
                var p=store.Load();
                Check(store.Warning==null && original.SequenceEqual(File.ReadAllBytes(file)) && !File.Exists(file+".bak"),
                    "reading newer settings does not rewrite them");
                CheckFields(p,wake,71);
                CheckSession(p,wake);
                p.Shade=63;
                Check(store.Save(p),"save edit after rollback");
                Check(original.SequenceEqual(File.ReadAllBytes(file+".bak")),"first save backs up all v1.2.0 data");
                var xml=new XmlDocument{XmlResolver=null};
                xml.Load(file);
                var keys=new HashSet<string>(xml.DocumentElement.ChildNodes.OfType<XmlElement>().Select(e=>e.Name));
                Check(keys.SetEquals(new[]{"Shape","Tint","Trigger","Shortcut","Shade","Extra","FadeMs","StartMs",
                    "ReturnMs","Wake","TrayOnClose","MatchGame","Zones","Games","Excluded","Disabled"}),
                    "rewrite only the v1.1.1 schema");
                CheckFields(store.Load(),wake,63);
            }finally{
                File.Delete(file);
                File.Delete(file+".bak");
                Directory.Delete(dir,false);
            }
        }

        internal static void Run()
        {
            checks=0;
            RoundTrip(true);
            RoundTrip(false);
            Console.WriteLine("v1.2.0 settings rollback passed ({0} assertions).",checks);
        }
    }
}
