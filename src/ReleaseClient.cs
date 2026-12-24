using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Dusk
{
    internal sealed class ReleaseInfo
    {
        public Version Version { get; private set; }
        public string Tag { get; private set; }
        public string Digest { get; private set; }
        public long Size { get; private set; }
        internal ReleaseInfo(Version version, string digest, long size)
        {
            Version = version;
            Tag = "v" + version.ToString(3);
            Digest = digest;
            Size = size;
        }
    }

    // Update trust anchor: the fixed public GitHub repository over HTTPS.
    // The digest published by GitHub checks this exact asset, not author identity.
    internal sealed class ReleaseClient
    {
        public const string Repository = "LemonPenis/Dusk";
        const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
        const int MaxMetadata = 1024 * 1024, MaxProgram = 64 * 1024 * 1024;
        static readonly HttpClient Client = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        });

        [DataContract]
        sealed class Release
        {
            [DataMember(Name="tag_name",IsRequired=true)] public string Tag { get; set; }
            [DataMember(Name="prerelease",IsRequired=true)] public bool Prerelease { get; set; }
            [DataMember(Name="draft",IsRequired=true)] public bool Draft { get; set; }
            [DataMember(Name="assets",IsRequired=true)] public Asset[] Assets { get; set; }
        }
        [DataContract]
        sealed class Asset
        {
            [DataMember(Name="name")] public string Name { get; set; }
            [DataMember(Name="browser_download_url")] public string Url { get; set; }
            [DataMember(Name="state")] public string State { get; set; }
            [DataMember(Name="digest")] public string Digest { get; set; }
            [DataMember(Name="size")] public long Size { get; set; }
        }

        static string AssetUrl(string tag)
        {
            return "https://github.com/" + Repository + "/releases/download/" + tag + "/Dusk.exe";
        }

        static ReleaseInfo Parse(Stream data)
        {
            Release release;
            try
            {
                release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(data);
            }
            catch (SerializationException) { throw new InvalidDataException("GitHub 返回的版本信息不完整。"); }
            Version version;
            if (release == null || release.Draft || release.Prerelease || release.Assets == null ||
                !Regex.IsMatch(release.Tag ?? "", @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
                !Version.TryParse(release.Tag.Substring(1), out version) || release.Tag != "v" + version.ToString(3) ||
                version.Major > 65534 || version.Minor > 65534 || version.Build > 65534)
                throw new InvalidDataException("无法确认正式发布的版本号。");
            Asset asset = null;
            foreach (var a in release.Assets)
            {
                if (a == null || a.Name != "Dusk.exe") continue;
                if (asset != null) throw new InvalidDataException("版本中存在重复的安装文件。");
                asset = a;
            }
            if (asset == null || asset.State != "uploaded")
                throw new InvalidDataException("新版本的 Dusk.exe 暂不可用，请稍后重试。");
            if (asset.Url != AssetUrl(release.Tag) || asset.Size < 1 || asset.Size > MaxProgram ||
                !Regex.IsMatch(asset.Digest ?? "", @"\Asha256:[a-fA-F0-9]{64}\z"))
                throw new InvalidDataException("更新文件的地址、大小或 SHA-256 信息不正确。");
            return new ReleaseInfo(version, asset.Digest.Substring(7).ToLowerInvariant(), asset.Size);
        }

        static bool AllowedDownload(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
                   uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
                   (uri.Host == "release-assets.githubusercontent.com" ||
                    uri.Host == "objects.githubusercontent.com" ||
                    uri.Host == "github-releases.githubusercontent.com");
        }

        static async Task<HttpResponseMessage> OpenAsync(HttpClient client, string tag, CancellationToken token)
        {
            Uri next = new Uri(tag == null ? Latest : AssetUrl(tag));
            for (int hop = 0; ; ++hop)
            {
                token.ThrowIfCancellationRequested();
                using (var request = new HttpRequestMessage(HttpMethod.Get, next))
                {
                    request.Headers.UserAgent.ParseAdd("Dusk-Windows/" + typeof(ReleaseClient).Assembly.GetName().Version.ToString(3));
                    request.Headers.Accept.ParseAdd(tag == null ? "application/vnd.github+json" : "application/octet-stream");
                    var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.OK && response.Content != null) return response;
                    using (response)
                    {
                        int code = (int)response.StatusCode;
                        if (code == 403 || code == 429) throw new InvalidDataException("GitHub 暂时限制访问，请稍后重试。");
                        if (code == 404) throw new InvalidDataException("GitHub 上还没有可用的正式版本或下载文件。");
                        if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)
                            throw new InvalidDataException("GitHub 请求失败（HTTP " + code + "），请稍后重试。");
                        next = response.Headers.Location;
                        if (tag == null || hop >= 3 || !AllowedDownload(next))
                            throw new InvalidDataException("更新地址发生了意外跳转，已停止下载。");
                    }
                }
            }
        }

        static async Task ReadAsync(HttpClient client, ReleaseInfo release, Stream destination,
            IProgress<int> progress, CancellationToken token)
        {
            long limit = release == null ? MaxMetadata : release.Size;
            using (var response = await OpenAsync(client, release == null ? null : release.Tag, token).ConfigureAwait(false))
            // HttpClient with ResponseHeadersRead stops enforcing its timeout after headers.
            // Closing the response also interrupts a stalled .NET Framework stream read.
            using (token.Register(response.Dispose))
            {
                var length = response.Content.Headers.ContentLength;
                if (length.HasValue && (length > limit || (release != null && length != limit)))
                    throw new InvalidDataException("服务器返回的文件大小异常。");
                using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    long total = 0;
                    byte[] buffer = new byte[32768];
                    int n, previous = -1;
                    while ((n = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                    {
                        total += n;
                        if (total > limit) throw new InvalidDataException("下载内容超出预期大小。");
                        await destination.WriteAsync(buffer, 0, n, token).ConfigureAwait(false);
                        int pct = (int)(total * 99 / limit);
                        if (progress != null && pct != previous) progress.Report(pct);
                        previous = pct;
                    }
                    if (release != null && total != limit) throw new InvalidDataException("更新文件下载不完整，请重新下载。");
                }
            }
        }

        static async Task<T> Timed<T>(Func<CancellationToken,Task<T>> action, int seconds, CancellationToken cancel)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    return await action(timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (timeout.IsCancellationRequested || ex is OperationCanceledException)
                        throw new TimeoutException("连接 GitHub 超时，请检查网络后重试。");
                    if (ex is InvalidDataException) throw;
                    if (ex is UnauthorizedAccessException) throw;
                    if (ex is IOException)
                        throw new IOException("更新读写失败，请检查网络、磁盘空间和文件占用。");
                    throw new HttpRequestException("无法获取 GitHub 更新，请检查网络后重试。");
                }
            }
        }

        public static Task<ReleaseInfo> CheckAsync(CancellationToken cancel)
        {
            return Task.Run(() => CheckAsync(Client, cancel), cancel);
        }
        internal static Task<ReleaseInfo> CheckAsync(HttpClient client, CancellationToken cancel)
        {
            return Timed(async token => {
                using (var data = new MemoryStream())
                {
                    await ReadAsync(client, null, data, null, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    data.Position = 0;
                    return Parse(data);
                }
            }, 20, cancel);
        }
        public static Task DownloadAsync(ReleaseInfo release, string output, IProgress<int> progress, CancellationToken cancel)
        {
            return Task.Run(() => DownloadAsync(Client, release, output, progress, cancel), cancel);
        }
        internal static Task DownloadAsync(HttpClient client, ReleaseInfo release, string output,
            IProgress<int> progress, CancellationToken cancel)
        {
            return Timed(async token => {
                if (release == null || release.Size < 1 || release.Size > MaxProgram)
                    throw new InvalidDataException("无效的更新文件信息。");
                bool created = false, verified = false;
                try
                {
                    using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite,
                        FileShare.None, 32768, FileOptions.Asynchronous))
                    {
                        created = true;
                        await ReadAsync(client, release, file, progress, token).ConfigureAwait(false);
                        file.Flush(true);
                        file.Position = 0;
                        using (var sha = SHA256.Create())
                        {
                            string actual = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                            if (!String.Equals(actual, release.Digest, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("更新文件未通过 SHA-256 校验，已停止更新。");
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    if (progress != null) progress.Report(100);
                    verified = true;
                    return true;
                }
                finally
                {
                    if (created && !verified)
                    {
                        try { File.Delete(output); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }, 90, cancel);
        }
    }
}
