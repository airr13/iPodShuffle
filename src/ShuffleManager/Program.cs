using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using ShuffleManager.UI;

namespace ShuffleManager
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--cli") return Cli.Run(args);
            if (args.Length > 0 && args[0] == "--selftest-ui") return SelfTest(args.Length > 1 ? args[1] : null);
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ShowError(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ShowError(e.ExceptionObject as Exception);
            using (var single = new Mutex(true, "ShuffleManager.SingleInstance", out bool first))
            {
                if (!first)
                {
                    MessageBox.Show("Shuffle Manager is already running.", "Shuffle Manager", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                Application.Run(new MainForm());
            }
            return 0;
        }

        /// <summary>Opens every window off-screen and reports crashes. Exit code 0 = all fine.</summary>
        private static int SelfTest(string reportPath)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            List<string> failures;
            try { failures = MainForm.RunUiSelfTest(); }
            catch (Exception ex) { failures = new List<string> { "Self-test: " + ex }; }
            var report = failures.Count == 0 ? "UI self-test passed." : "UI self-test FAILED:\r\n" + string.Join("\r\n\r\n", failures);
            try { if (reportPath != null) File.WriteAllText(reportPath, report); } catch { }
            try { Console.WriteLine(report); } catch { }
            return failures.Count == 0 ? 0 : 1;
        }

        internal static string CrashLogPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShuffleManager", "crash.log");

        internal static void ShowError(Exception ex)
        {
            if (ex == null) return;
            string logged = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath));
                File.AppendAllText(CrashLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  version " +
                    typeof(Program).Assembly.GetName().Version + "\r\n" + ex + "\r\n\r\n");
                logged = CrashLogPath;
            }
            catch { }
            MessageBox.Show("Something went wrong: " + ex.Message + (logged != null ? "\n\nDetails were saved to:\n" + logged : ""),
                "Shuffle Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
