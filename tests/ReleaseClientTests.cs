using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Dusk
{
    internal static class ReleaseClientTests
    {
        const string Digest = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        const string Download = "https://github.com/" + ReleaseClient.Repository + "/releases/download/v1.2.3/Dusk.exe";
        const string Blob = "https://release-assets.githubusercontent.com/test/file?test=1";
        const string Metadata = "{\"tag_name\":\"v1.2.3\",\"prerelease\":false,\"draft\":false," +
            "\"assets\":[{\"name\":\"manual.zip\"},{\"name\":\"Dusk.exe\",\"size\":3,\"state\":\"uploaded\"," +
            "\"browser_download_url\":\"" + Download + "\",\"digest\":\"sha256:" + Digest + "\"}]}";

        // No network. Even the successful download uses a three-byte fixture.
        sealed class Server : HttpMessageHandler
        {
            public string MetadataText = Metadata, Redirect = Blob, Contents = "abc";
            public int Requests;
            public HttpStatusCode Code = HttpStatusCode.OK;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
            {
                ++Requests;
                Check(req.Headers.UserAgent.Count > 0 && req.Headers.Authorization == null, "public user agent");
                string url = req.RequestUri.AbsoluteUri;
                HttpResponseMessage res = new HttpResponseMessage(Code);
                if (url == "https://api.github.com/repos/" + ReleaseClient.Repository + "/releases/latest")
                    res.Content = new StringContent(MetadataText, Encoding.UTF8, "application/json");
                else if (url == Download && Redirect != null)
                {
                    res.StatusCode = HttpStatusCode.Redirect;
                    res.Headers.Location = new Uri(Redirect);
                }
                else
                {
                    Check(url == Blob || url == Download, "unexpected URL");
                    res.Content = new ByteArrayContent(Encoding.ASCII.GetBytes(Contents));
                }
                return Task.FromResult(res);
            }
        }
        sealed class ProgressRecorder : IProgress<int>
        {
            public int Value;
            public Action OnReport;
            public void Report(int i)
            {
                Check(i >= Value && i <= 100, "monotonic progress");
                Value = i;
                if (OnReport != null) OnReport();
            }
        }
        static void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException("Release client: " + message);
        }
        static void Fails<T>(Action call) where T : Exception
        {
            try { call(); }
            catch (T) { return; }
            throw new InvalidOperationException("Missing " + typeof(T).Name);
        }
        public static void Run()
        {
            var fake = new Server();
            using (var client = new HttpClient(fake))
            {
                var token = CancellationToken.None;
                Func<ReleaseInfo> check = () => ReleaseClient.CheckAsync(client, token).GetAwaiter().GetResult();
                var info = check();
                Check(info.Version == new Version(1,2,3) && info.Tag == "v1.2.3" && info.Digest == Digest && info.Size == 3, "metadata");
                foreach (var bad in new[]{
                    "{}", Metadata.Replace("false","true"), Metadata.Replace("v1.2.3","v01.2.3"),
                    Metadata.Replace("v1.2.3","v1.2.3-beta"), Metadata.Replace("v1.2.3","v1.65535.0"),
                    Metadata.Replace("uploaded","failed"), Metadata.Replace("manual.zip","Dusk.exe"),
                    Metadata.Replace("Dusk.exe","missing"), Metadata.Replace(Digest,"1234"), Metadata.Replace("sha256:",""),
                    Metadata.Replace("github.com","example.org"), Metadata.Replace(Download, Download+"?extra=1"),
                    Metadata.Replace(":3,",":0,"), Metadata.Replace(":3,",":99999999,") })
                {
                    fake.MetadataText = bad;
                    Fails<InvalidDataException>(()=>check());
                }
                fake.MetadataText = Metadata;
                foreach (int code in new[]{403,404,429,500})
                {
                    fake.Code=(HttpStatusCode)code;
                    Fails<InvalidDataException>(()=>check());
                }
                fake.Code=HttpStatusCode.OK;
                string path = Path.Combine(Path.GetTempPath(), "Dusk-check-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    var progress = new ProgressRecorder();
                    Action get = ()=>ReleaseClient.DownloadAsync(client,info,path,progress,token).GetAwaiter().GetResult();
                    foreach (string redirect in new[]{ "https://example.org/test", Blob.Replace("https:", "http:"),
                        Blob.Replace(".com", ".com.evil.com"), Blob.Replace(".com",".com:8080"),
                        Blob.Replace("https://","https://a@") })
                    {
                        fake.Redirect = redirect;
                        int before = fake.Requests;
                        Fails<InvalidDataException>(get);
                        Check(fake.Requests == before + 1 && !File.Exists(path), "denied redirect");
                    }
                    fake.Redirect=Blob;
                    foreach (string text in new[]{"ab","abcd","abd"})
                    {
                        fake.Contents = text;
                        Fails<InvalidDataException>(get);
                        Check(!File.Exists(path), "failed verification cleanup");
                    }
                    fake.Contents="abc";
                    using (var cts = new CancellationTokenSource())
                    {
                        token=cts.Token;
                        progress=new ProgressRecorder { OnReport=cts.Cancel };
                        Fails<OperationCanceledException>(get);
                        Check(!File.Exists(path), "cancel cleanup");
                        Fails<OperationCanceledException>(()=>check());
                    }
                    token=CancellationToken.None;
                    progress=new ProgressRecorder();
                    get();
                    Check(File.ReadAllText(path)=="abc" && progress.Value==100,"verified download");
                    Fails<IOException>(get);
                    Check(File.ReadAllText(path)=="abc","existing file preserved");
                }
                finally { if (File.Exists(path)) File.Delete(path); }
            }
            Console.WriteLine("Release metadata, redirects, SHA-256, cancellation and cleanup passed.");
        }
        static void Main() { Run(); }
    }
}
