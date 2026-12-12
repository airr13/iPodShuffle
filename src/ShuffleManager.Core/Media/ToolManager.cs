using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ShuffleManager.Core.Media
{
    /// <summary>
    /// Finds or downloads ffmpeg and yt-dlp on first use, into %LOCALAPPDATA%\ShuffleManager\tools,
    /// so the app itself stays small.
    /// </summary>
    public sealed class ToolManager
    {
        public const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        public const string FfmpegUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-lgpl.zip";

        public string ToolsDir { get; }
        private static readonly bool IsWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

        public ToolManager(string toolsDir = null)
        {
            ToolsDir = toolsDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShuffleManager", "tools");
        }

        private string Exe(string name) => IsWindows ? name + ".exe" : name;

        public string FindFfmpeg() => FindTool("ffmpeg");
        public string FindYtDlp() => FindTool("yt-dlp");

        private string FindTool(string name)
        {
            var local = Path.Combine(ToolsDir, Exe(name));
            if (File.Exists(local)) return local;
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in path.Split(Path.PathSeparator))
            {
                try
                {
                    var p = Path.Combine(dir.Trim('"'), Exe(name));
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        public async Task<string> EnsureFfmpegAsync(IProgress<(string, double)> progress, CancellationToken ct)
        {
            var found = FindFfmpeg();
            if (found != null) return found;
            await _lock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                found = FindFfmpeg();
                if (found != null) return found;
                Directory.CreateDirectory(ToolsDir);
                var zip = Path.Combine(ToolsDir, "ffmpeg-download.zip");
                await DownloadAsync(FfmpegUrl, zip, "Downloading ffmpeg (one time only)", progress, ct).ConfigureAwait(false);
                progress?.Report(("Unpacking ffmpeg", 1.0));
                using (var archive = ZipFile.OpenRead(zip))
                {
                    foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
                    {
                        var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("/bin/" + name, StringComparison.OrdinalIgnoreCase));
                        if (entry == null) continue;
                        var dest = Path.Combine(ToolsDir, name);
                        entry.ExtractToFile(dest, true);
                    }
                }
                File.Delete(zip);
                return FindFfmpeg() ?? throw new InvalidOperationException("ffmpeg was downloaded but couldn't be unpacked.");
            }
            finally { _lock.Release(); }
        }

        public async Task<string> EnsureYtDlpAsync(IProgress<(string, double)> progress, CancellationToken ct)
        {
            var found = FindYtDlp();
            if (found != null)
            {
                // YouTube changes often; refresh our own copy weekly.
                if (found.StartsWith(ToolsDir, StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(found) < DateTime.UtcNow.AddDays(-7))
                {
                    try { await DownloadAsync(YtDlpUrl, found, "Updating yt-dlp", progress, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch { /* keep the old one */ }
                }
                return found;
            }
            await _lock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(ToolsDir);
                var dest = Path.Combine(ToolsDir, Exe("yt-dlp"));
                await DownloadAsync(YtDlpUrl, dest, "Downloading yt-dlp (one time only)", progress, ct).ConfigureAwait(false);
                return dest;
            }
            finally { _lock.Release(); }
        }

        private static async Task DownloadAsync(string url, string dest, string label, IProgress<(string, double)> progress, CancellationToken ct)
        {
            var tmp = dest + ".part";
            try
            {
                using (var http = Http.Create())
                using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? -1;
                    using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                    {
                        var buf = new byte[81920];
                        long done = 0;
                        int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                            done += n;
                            progress?.Report((label, total > 0 ? (double)done / total : -1));
                        }
                    }
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
            }
            catch (HttpRequestException ex)
            {
                throw new IOException("Couldn't download " + Path.GetFileName(dest) + ". Check your internet connection. (" + ex.Message + ")", ex);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    internal static class Http
    {
        public const string UserAgent = "ShuffleManager/0.1 (personal iPod shuffle manager)";

        public static HttpClient Create()
        {
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12; } catch { }
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            return c;
        }
    }
}
