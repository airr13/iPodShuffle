using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ShuffleManager.Core.Util;

namespace ShuffleManager.Core.Media
{
    /// <summary>Thin wrapper over ffmpeg for the conversions the app needs.</summary>
    public sealed class Ffmpeg
    {
        public string Exe { get; }
        public int AacBitrateKbps { get; set; } = 256;

        public Ffmpeg(string exe) { Exe = exe; }

        /// <summary>Converts any audio to AAC in an .m4a container the shuffle plays (44.1 kHz stereo).</summary>
        public Task ToAacAsync(string input, string output, TimeSpan duration, IProgress<double> progress, CancellationToken ct)
        {
            var args = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-vn", "-map", "0:a:0", "-map_metadata", "-1",
                "-c:a", "aac", "-b:a", AacBitrateKbps + "k", "-ar", "44100", "-ac", "2", "-movflags", "+faststart",
                "-progress", "pipe:1", "-nostats", output };
            return RunAsync(args, duration, progress, ct, output);
        }

        /// <summary>Re-wraps AAC audio (e.g. YouTube's fragmented M4A) into a plain .m4a without re-encoding.</summary>
        public Task RemuxAacAsync(string input, string output, TimeSpan duration, IProgress<double> progress, CancellationToken ct)
        {
            var args = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-vn", "-map", "0:a:0", "-map_metadata", "-1",
                "-c:a", "copy", "-movflags", "+faststart", "-progress", "pipe:1", "-nostats", output };
            return RunAsync(args, duration, progress, ct, output);
        }

        /// <summary>Converts an image (jpg/png/webp) to a centred square JPEG, for cover art.</summary>
        public Task SquareCoverAsync(string input, string output, int size, CancellationToken ct)
        {
            var args = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input,
                "-vf", "crop='min(iw,ih)':'min(iw,ih)',scale=" + size + ":" + size, "-frames:v", "1", "-q:v", "3", output };
            return RunAsync(args, TimeSpan.Zero, null, ct, output);
        }

        private async Task RunAsync(List<string> args, TimeSpan duration, IProgress<double> progress, CancellationToken ct, string output)
        {
            var lastLines = new Queue<string>();
            var res = await ProcessRunner.RunAsync(Exe, args, line =>
            {
                lock (lastLines) { lastLines.Enqueue(line); if (lastLines.Count > 15) lastLines.Dequeue(); }
                if (progress == null || duration <= TimeSpan.Zero) return;
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) || line.StartsWith("out_time_ms=", StringComparison.Ordinal))
                {
                    if (long.TryParse(line.Substring(line.IndexOf('=') + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us) && us > 0)
                        progress.Report(Math.Min(1.0, us / 1000000.0 / duration.TotalSeconds));
                }
                else if (line == "progress=end") progress.Report(1.0);
            }, ct).ConfigureAwait(false);
            if (res.ExitCode != 0 || !File.Exists(output))
            {
                string tail;
                lock (lastLines) tail = string.Join(Environment.NewLine, lastLines);
                throw new IOException("Conversion failed (ffmpeg exit code " + res.ExitCode + ")." + Environment.NewLine + tail);
            }
        }
    }
}
