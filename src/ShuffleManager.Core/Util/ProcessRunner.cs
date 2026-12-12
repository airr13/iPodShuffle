using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShuffleManager.Core.Util
{
    public sealed class ProcessResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
    }

    /// <summary>Runs a console tool hidden, streaming its output lines, with cancellation.</summary>
    public static class ProcessRunner
    {
        public static Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, Action<string> onLine = null, CancellationToken ct = default(CancellationToken), string workingDir = null)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = BuildArgs(args),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (workingDir != null) psi.WorkingDirectory = workingDir;
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

            var tcs = new TaskCompletionSource<ProcessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var so = new StringBuilder();
            var se = new StringBuilder();
            var outDone = new ManualResetEventSlim();
            var errDone = new ManualResetEventSlim();
            p.OutputDataReceived += (s, e) => { if (e.Data == null) { outDone.Set(); return; } lock (so) so.AppendLine(e.Data); onLine?.Invoke(e.Data); };
            p.ErrorDataReceived += (s, e) => { if (e.Data == null) { errDone.Set(); return; } lock (se) se.AppendLine(e.Data); onLine?.Invoke(e.Data); };
            p.Exited += (s, e) =>
            {
                outDone.Wait(5000); errDone.Wait(5000);
                tcs.TrySetResult(new ProcessResult { ExitCode = p.ExitCode, StdOut = so.ToString(), StdErr = se.ToString() });
                p.Dispose();
            };
            try { p.Start(); }
            catch (Exception ex) { throw new InvalidOperationException("Couldn't start " + System.IO.Path.GetFileName(exe) + ": " + ex.Message, ex); }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (ct.CanBeCanceled)
            {
                ct.Register(() =>
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    tcs.TrySetCanceled();
                });
            }
            return tcs.Task;
        }

        /// <summary>Quotes arguments using the Windows CommandLineToArgvW rules.</summary>
        public static string BuildArgs(IEnumerable<string> args)
        {
            var sb = new StringBuilder();
            foreach (var a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Quote(a ?? string.Empty));
            }
            return sb.ToString();
        }

        public static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"', '\n' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (var c in a)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); backslashes = 0; continue; }
                sb.Append('\\', backslashes); backslashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
