using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace Dusk
{
    static class VerifyRelease
    {
        static string Hash(string path){
            using(var file=File.OpenRead(path))
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","").ToLowerInvariant();
        }
        static int Main(string[] args){
            string tmp=Path.Combine(Path.GetTempPath(),"Dusk-"+Guid.NewGuid().ToString("N")+".tmp");
            try{
                var cancel=CancellationToken.None;
                var release=ReleaseClient.CheckAsync(cancel).GetAwaiter().GetResult();
                Console.WriteLine("Latest public release: "+release.Tag);
                if(release.Version.ToString()!=AssemblyName.GetAssemblyName(args[0]).Version.ToString(3))
                    throw new InvalidDataException("Unexpected latest release version.");
                ReleaseClient.DownloadAsync(release,tmp,null,cancel).GetAwaiter().GetResult();
                if(Hash(tmp)!=Hash(args[0])) throw new InvalidDataException("Release differs from local program.");
                Console.WriteLine("Anonymous download verified. SHA-256 "+release.Digest);
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
}
