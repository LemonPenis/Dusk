using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Dusk
{
    internal static class Maintenance
    {
        // Opt-in report with an explicit allowlist. Never serialize Preferences,
        // exception messages, device names/IDs, window titles or game lists here.
        internal static string Report(Preferences p,List<DisplayInfo> screens){
            var text=new StringBuilder();
            text.AppendLine("暮屏 Dusk v"+Upgrade.Current+"   Windows "+Environment.OSVersion.Version);
            text.AppendLine("进程位数 "+(IntPtr.Size*8)+"   .NET CLR "+Environment.Version);
            using(var process=Process.GetCurrentProcess())
                text.AppendFormat("工作集 {0:F1} MiB   句柄 {1}\r\n",process.WorkingSet64/1048576.0,process.HandleCount);
            text.AppendFormat("联动 {0}   遮罩 {1}   遮光 {2}%   边缘 {3}%   鼠标唤醒 {4}   主屏取色 {5}\r\n",
                p.Trigger,p.Shape,p.Shade,p.Extra,p.Wake,p.MatchGame);
            text.AppendFormat("唤醒模式 {0}   半径 {1}   羽化 {2}%   跟随 {3}%   形状 {4}   调暗 {5} ms   恢复 {6} ms   曲线 {7}\r\n",
                p.WakeMode,p.Radius,p.Feather,p.Follow,p.Geometry,p.FadeMs,p.LightMs,p.Curve);
            int index=0;
            foreach(var s in screens){
                text.AppendFormat("屏幕 {0}   {1}   {2} × {3}   坐标 ({4}, {5})   缩放 {6}   刷新 {7}   高级颜色 {8}   常亮区 {9}\r\n",
                    ++index,s.Primary?"主屏":p.Enabled(s)?"副屏开启":"副屏关闭",s.Bounds.Width,s.Bounds.Height,s.Bounds.X,s.Bounds.Y,
                    s.Scale>0?s.Scale+"%":"未知",s.Hz>0?s.Hz+" Hz":"未知",
                    s.AdvancedColor.HasValue?(s.AdvancedColor.Value?"开启":"关闭"):"未知",!p.Zone(s.Id).IsEmpty);
            }
            return text.ToString();
        }
        internal sealed class Backup {
            internal string File;
            internal Version Version;
            internal DateTime Created;
            public override string ToString(){return "v"+Version.ToString(3)+"      "+Created.ToString("yyyy-MM-dd HH:mm");}
        }
        internal static List<Backup> FindBackups(string program){
            var pattern=new Regex(@"\A"+Regex.Escape(Path.GetFileName(program))+@"\.v(\d{1,5}\.\d{1,5}\.\d{1,5})\.[a-f0-9]{12}\.bak\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            var files=new List<Backup>();
            foreach(var path in Directory.EnumerateFiles(Path.GetDirectoryName(program),"*.bak")){
                var match=pattern.Match(Path.GetFileName(path));
                if(!match.Success)continue;
                try{
                    if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)continue;
                    var name=AssemblyName.GetAssemblyName(path);
                    if(name.Name!="Dusk"||name.Version.ToString(3)!=match.Groups[1].Value)continue;
                    files.Add(new Backup{File=path,Version=name.Version,Created=File.GetLastWriteTime(path)});
                }catch(BadImageFormatException){}catch(IOException){}catch(UnauthorizedAccessException){}
            }
            return files.OrderByDescending(x=>x.Version).ThenByDescending(x=>x.Created).ToList();
        }
    }

    internal sealed partial class Runtime
    {
        void ExportReport(){
            if(request!=null){view.Notify("请先完成或取消软件更新");return;}
            try{
                var dialog=new SaveFileDialog{Title="导出本机诊断信息",Filter="文本文件 (*.txt)|*.txt",DefaultExt=".txt",
                    FileName="Dusk-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt"};
                if(dialog.ShowDialog(window)!=true)return;
                var report=Maintenance.Report(prefs,screens)+String.Format(
                    "调暗 {0}   前台事件 {1}   计时器 {2}   快捷键 {3}   紧急键 {4}   设置异常 {5}   绘制异常 {6}\r\n",
                    session.Active,Watching,Polling,hotkey,RescueAvailable,store.Warning!=null,engine.LastError!=null);
                File.WriteAllText(dialog.FileName,report,Encoding.UTF8);
                view.Notify("诊断信息已保存到本机");
            }catch(Exception){view.Notify("导出失败，请选择可写的位置");}
        }
        void ShowBackups(){
            if(request!=null){view.Notify("请先完成或取消软件更新");return;}
            try{
                var files=Maintenance.FindBackups(Upgrade.Executable);
                if(files.Count==0){view.Notify("此目录尚无更新备份，一键升级后会保留旧版");return;}
                var list=new ListBox{ItemsSource=files,SelectedIndex=0,Height=140,Margin=new Thickness(0,14,0,14)};
                var reveal=new Button{Content="在文件夹中选中",Style=(Style)window.FindResource("Action")};
                var content=new StackPanel{Margin=new Thickness(22)};
                content.Children.Add(new TextBlock{Text="程序备份  ·  "+files.Count+" 份",Style=(Style)window.FindResource("Title")});
                content.Children.Add(list);
                content.Children.Add(new TextBlock{Text="选中备份后，可在文件夹中清理旧版。建议保留最近一份。\n如需还原，请先退出暮屏，移走当前程序，再把备份复制并改为原程序名。设置单独保存。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,16),Style=(Style)window.FindResource("Hint")});
                content.Children.Add(reveal);
                var dialog=new Window{Owner=window,Content=content,Title="管理版本备份",Width=410,SizeToContent=SizeToContent.Height,
                    ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                    Background=window.Background,Foreground=window.Foreground,FontFamily=window.FontFamily,FontSize=14};
                reveal.Click+=(o,e)=>{if(list.SelectedIndex>=0)dialog.DialogResult=true;};
                list.MouseDoubleClick+=(o,e)=>{if(list.SelectedIndex>=0)dialog.DialogResult=true;};
                if(dialog.ShowDialog()==true){
                    string file=((Maintenance.Backup)list.SelectedItem).File;
                    using(Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                        "/select,\""+file+"\""){UseShellExecute=false})){}
                }
            }catch(Exception){view.Notify("无法查看备份，请检查程序所在目录");}
        }
    }
}
