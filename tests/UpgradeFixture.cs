#if FIXTURE
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
#if NEXT
[assembly:AssemblyVersion("2.0.0.0")]
#else
[assembly:AssemblyVersion("1.0.0.0")]
#endif
namespace Dusk
{
    class UpgradeFixture
    {
        static void Assert(bool ok,string problem){if(!ok)throw new Exception(problem);}
        static string Digest(string path){
            using(var file=File.OpenRead(path))
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
        }
        static void Reject(string staged,ReleaseInfo invalid){
            try{Upgrade.Verify(staged,invalid);}catch(InvalidDataException){return;}
            throw new Exception("Invalid update accepted");
        }
        [STAThread]
        static int Main(string[] args){
            try {
#if NEXT
                Guid id;
                if(!Upgrade.Ticket(args,out id))return 8;
                if(Environment.GetEnvironmentVariable("DUSK_FIXTURE_FAIL")=="1")return 9;
                Upgrade.Signal(id);
#else
                var original=Upgrade.Executable;
                var oldHash=Digest(original);
                var staged=Path.Combine(Path.GetDirectoryName(original),"transfer.tmp");
                File.Copy(args[0],staged);
                string nextHash=Digest(staged);
                long size=new FileInfo(staged).Length;
                var release=new ReleaseInfo(new Version(2,0,0),nextHash,size);
                Reject(staged,new ReleaseInfo(new Version(1,0,0),nextHash,size));
                Reject(staged,new ReleaseInfo(new Version(2,0,1),nextHash,size));
                Reject(staged,new ReleaseInfo(release.Version,oldHash,size));
                Reject(staged,new ReleaseInfo(release.Version,nextHash,size+1));
                Assert(!Upgrade.Newer(new Version(0,99,9)),"downgrade");
                var swap=new Upgrade(original,staged,release);
                Assert(Digest(swap.Backup)==oldHash && Digest(original)==nextHash,"live replacement");
                Environment.SetEnvironmentVariable("DUSK_FIXTURE_FAIL","1");
                Assert(!swap.Launch(TimeSpan.FromSeconds(6)),"child failed to start");
                swap.RestoreBackup();
                Assert(Digest(original)==oldHash,"rollback");
                Environment.SetEnvironmentVariable("DUSK_FIXTURE_FAIL",null);
                File.Copy(args[0],staged);
                swap=new Upgrade(original,staged,release);
                Assert(swap.Launch(TimeSpan.FromSeconds(6)),"ready signal");
                Assert(Digest(swap.Backup)==oldHash && Digest(original)==nextHash,"final hashes");
                Console.WriteLine("Live self-replacement, downgrade rejection, backup, early exit rollback and ready handshake passed.");
#endif
                return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
#endif
