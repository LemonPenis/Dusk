using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;

namespace Dusk
{
    // No command-line paths, shell or elevated helper. The current executable
    // stays mapped until its replacement has signalled successful WPF startup.
    internal sealed class Upgrade
    {
        readonly string target;
        readonly string digest;
        readonly string backup;
        readonly Version expected;
        readonly string previous;
        internal string Backup {get{return backup;}}
        internal static Version Current {
            get { return new Version(typeof(Upgrade).Assembly.GetName().Version.ToString(3)); }
        }
        internal static string Executable {get{return typeof(Upgrade).Assembly.Location;}}

        static string Hash(string file) {
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete))
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }
        static bool Equal(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        internal static bool Newer(Version v) {return v!=null && v>Current;}

        internal static void Verify(string file,ReleaseInfo info) {
            if(!Newer(info.Version))throw new InvalidDataException("更新版本不能低于或等于当前版本。");
            if(new FileInfo(file).Length!=info.Size || !Equal(Hash(file),info.Digest))
                throw new InvalidDataException("更新文件已变化，请重试。");
            var name=AssemblyName.GetAssemblyName(file);
            if(!Equal(name.Name,"Dusk") || name.Version.Revision!=0 ||
                name.Version.ToString(3)!=info.Version.ToString(3))
                throw new InvalidDataException("程序名称或版本与发布信息不一致。");
        }

        internal Upgrade(string executable,string staged,ReleaseInfo info) {
            target=Path.GetFullPath(executable);
            if(!Equal(Path.GetDirectoryName(target),Path.GetDirectoryName(Path.GetFullPath(staged)))
                || Equal(target,staged))throw new InvalidDataException("请在程序目录内更新。");
            if(((File.GetAttributes(target)|File.GetAttributes(staged))&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("请在原始程序目录中运行更新。");
            Verify(staged,info);
            digest=info.Digest;
            expected=info.Version;
            previous=Hash(target);
            backup=target+".v"+Current.ToString(3)+"."+Guid.NewGuid().ToString("N").Substring(0,12)+".bak";
            try {
                File.Replace(staged,target,backup);
                if(!Equal(Hash(target),digest) || !Equal(Hash(backup),previous))
                    throw new InvalidDataException("更新写入校验失败。");
            } catch {
                if(File.Exists(backup))RestoreBackup();
                throw;
            }
        }
        internal void RestoreBackup(){
            if(!File.Exists(backup)||!Equal(Hash(backup),previous))throw new InvalidDataException("无法验证原程序备份。");
            // Windows still maps the backup as the running image. ReplaceFile
            // needs a writable source, so restore from an independent copy.
            var copy=backup+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.Copy(backup,copy);
            try{
                if(!Equal(Hash(copy),previous))throw new InvalidDataException("无法验证还原文件。");
                if(!File.Exists(target))File.Move(copy,target);
                else {
                    if(!Equal(Hash(target),digest))throw new InvalidDataException("安装位置已变更，请手动检查备份。");
                    File.Replace(copy,target,null);
                }
            }finally{if(File.Exists(copy))File.Delete(copy);}
        }

        static string EventName(Guid ticket){return @"Local\Dusk.Ready."+ticket.ToString("N");}
        internal static bool Ticket(string[] args,out Guid token){
            token=Guid.Empty;
            return args.Length==2 && args[0]=="--updated" && Guid.TryParseExact(args[1],"N",out token);
        }
        internal static void Signal(Guid ticket){
            try {using(var signal=EventWaitHandle.OpenExisting(EventName(ticket)))signal.Set();}
            catch(WaitHandleCannotBeOpenedException){}catch(UnauthorizedAccessException){}
        }
        Process Start(string args) {
            return Process.Start(new ProcessStartInfo(target,args){
                WorkingDirectory=Path.GetDirectoryName(target),UseShellExecute=false
            });
        }
        // Once the child owns its UI, never replace files under it on a slow PC.
        // Only roll back if the launch failed or the child exited before readiness.
        internal bool Launch(TimeSpan timeout) {
            var token=Guid.NewGuid();
            using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,EventName(token))){
                Process child;
                using(var handle=File.Open(target,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(!Equal(Hash(target),digest))throw new InvalidDataException("新版文件被改动。");
                    child=Start("--updated "+token.ToString("N"));
                }
                using(child) {
                    var timer=Stopwatch.StartNew();
                    while(!ready.WaitOne(120)){
                        if(child.HasExited)return ready.WaitOne(0);
                        if(timer.Elapsed>=timeout)throw new TimeoutException();
                    }
                    return true;
                }
            }
        }
        internal void Relaunch(){
            try {
                if(Launch(TimeSpan.FromSeconds(25)))return;
            }catch(TimeoutException){
                MessageBox.Show("新版尚未回应。旧版备份已保留在\n"+backup,"暮屏更新");
                return;
            }catch(Exception){}
            try{
                RestoreBackup();
                using(Start("")){}
                MessageBox.Show("v"+expected+" 启动失败，已恢复原版。","暮屏更新");
            }catch(Exception){
                MessageBox.Show("无法自动重启，请在程序目录检查 Dusk.exe 和旧版备份。\n"+backup,"暮屏更新");
            }
        }
    }
}
