using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class VerifyUpgrade
{
    static string Hash(string file){
        using(var hash=SHA256.Create())using(var stream=File.OpenRead(file))
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
    }
    // The previous executable is a trusted local build. Exercise its own update
    // code on a disposable copy. Never execute the payload being verified.
    static int Main(string[] args){
        string home=Path.GetFullPath(Path.Combine("build","upgrade-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(home);
        string target=Path.Combine(home,"Dusk.exe"),stage=Path.Combine(home,"transfer.tmp");
        try{
            File.Copy(args[0],target);
            var original=Hash(target);
            var old=Assembly.Load(File.ReadAllBytes(target));
            var client=old.GetType("Dusk.ReleaseClient",true);
            var updater=old.GetType("Dusk.Upgrade",true);
            var info=old.GetType("Dusk.ReleaseInfo",true);
            var token=CancellationToken.None;
            var hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            object release;
            if(args.Length==3){
                File.Copy(args[2],stage);
                release=info.GetConstructors(hidden).Single().Invoke(new object[]{new Version(args[1]),Hash(stage),new FileInfo(stage).Length});
            }else{
                var check=(Task)client.GetMethod("CheckAsync").Invoke(null,new object[]{token});
                check.GetAwaiter().GetResult();
                release=check.GetType().GetProperty("Result").GetValue(check,null);
                var download=(Task)client.GetMethod("DownloadAsync").Invoke(null,new object[]{release,stage,null,token});
                download.GetAwaiter().GetResult();
            }
            var digest=(string)info.GetProperty("Digest").GetValue(release,null);
            if((string)info.GetProperty("Tag").GetValue(release,null)!="v"+args[1])throw new Exception("Unexpected release.");
            var swap=updater.GetConstructors(hidden).Single().Invoke(new object[]{target,stage,release});
            string backup=(string)updater.GetProperty("Backup",hidden).GetValue(swap,null);
            if(Hash(backup)!=original||Hash(target)!=digest)throw new Exception("Replacement check failed.");
            updater.GetMethod("RestoreBackup",hidden).Invoke(swap,null);
            if(Hash(target)!=original)throw new Exception("Recovery failed.");
            Console.WriteLine("PASS {0} -> {1} ({2}): verify, replace, backup, restore. SHA256 {3}",
                old.GetName().Version.ToString(3),args[1],args.Length==3?"local":"anonymous",digest);
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
        finally{foreach(string file in Directory.GetFiles(home))File.Delete(file);Directory.Delete(home);}
    }
}
