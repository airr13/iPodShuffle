using System;
using System.Diagnostics;
using System.Linq;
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
            using (var single = new Mutex(false, "ShuffleManager.SingleInstance"))
            {
                if (!TakeSingleInstance(single)) return 0;
                try
                {
                    Application.Run(new MainForm());
                }
                catch (Exception ex)
                {
                    // Report and exit cleanly, so a crash never leaves a hidden process holding the lock.
                    ShowError(ex);
                    return 1;
                }
                finally
                {
                    try { single.ReleaseMutex(); } catch { }
                }
            }
            return 0;
        }

        /// <summary>
        /// One copy at a time. If another copy has a window, bring it to the front. If it has
        /// none (crashed or stuck), offer to close it and carry on.
        /// </summary>
        private static bool TakeSingleInstance(Mutex single)
        {
            if (Wait(single, 0)) return true;
            var me = Process.GetCurrentProcess();
            var others = Process.GetProcessesByName(me.ProcessName).Where(p => p.Id != me.Id).ToList();
            var withWindow = others.FirstOrDefault(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } });
            if (withWindow != null)
            {
                ShowWindow(withWindow.MainWindowHandle, 9 /*SW_RESTORE*/);
                SetForegroundWindow(withWindow.MainWindowHandle);
                return false;
            }
            if (Wait(single, 3000)) return true; // it was just closing
            var answer = MessageBox.Show(
                "Another copy of Shuffle Manager is still running in the background but has no window. It probably got stuck.\n\nClose it and start again?",
                "Shuffle Manager", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return false;
            foreach (var p in others)
            {
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }
            if (Wait(single, 5000)) return true;
            MessageBox.Show("Couldn't close the other copy. Please end \"ShuffleManager\" in Task Manager and try again.",
                "Shuffle Manager", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private static bool Wait(Mutex m, int ms)
        {
            try { return m.WaitOne(ms); }
            catch (AbandonedMutexException) { return true; } // the previous owner died: the lock is ours now
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder s, int n);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder s, int n);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        /// <summary>Opens every window off-screen and reports crashes. Exit code 0 = all fine.</summary>
        private static int SelfTest(string reportPath)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Never show a dialog in the self-test: record the error and keep going.
            var stray = new List<string>();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => { lock (stray) stray.Add("Unhandled UI exception: " + e.Exception); };
            MainForm.SelfTestStep = step =>
            {
                try { if (reportPath != null) File.AppendAllText(reportPath + ".steps", DateTime.Now.ToString("HH:mm:ss.fff") + " " + step + "\r\n"); } catch { }
            };
            // Watchdog: a modal dialog or a deadlock would otherwise hang CI.
            var uiThread = Thread.CurrentThread;
            var watchdog = new Thread(() =>
            {
                Thread.Sleep(90000);
                string stack = "";
                try
                {
#pragma warning disable 618
                    uiThread.Suspend();
                    try { stack = new StackTrace(uiThread, false).ToString(); }
                    finally { uiThread.Resume(); }
#pragma warning restore 618
                }
                catch (Exception ex) { stack = "(no stack: " + ex.Message + ")"; }
                var windows = new List<string>();
                try
                {
                    uint pid = (uint)Process.GetCurrentProcess().Id;
                    EnumWindows((h, l) =>
                    {
                        GetWindowThreadProcessId(h, out uint wp);
                        if (wp == pid && IsWindowVisible(h))
                        {
                            var sb = new System.Text.StringBuilder(512);
                            GetWindowText(h, sb, sb.Capacity);
                            var cls = new System.Text.StringBuilder(256);
                            GetClassName(h, cls, cls.Capacity);
                            windows.Add("\"" + sb + "\" [" + cls + "]");
                        }
                        return true;
                    }, IntPtr.Zero);
                }
                catch (Exception ex) { windows.Add("(couldn't list windows: " + ex.Message + ")"); }
                try { if (reportPath != null) File.WriteAllText(reportPath, "UI self-test FAILED: hung for 90 s (see the .steps file for the last step reached). Visible windows: " + string.Join("; ", windows) + "\r\nUI thread stack:\r\n" + stack); } catch { }
                Environment.Exit(3);
            }) { IsBackground = true };
            watchdog.Start();
            // Run inside a real message loop, like the app does: without one, await continuations
            // resume off the UI thread (DoEvents alone drops the WinForms synchronization context).
            List<string> failures = null;
            EventHandler idle = null;
            idle = (s, e) =>
            {
                Application.Idle -= idle;
                try { failures = MainForm.RunUiSelfTest(); }
                catch (Exception ex) { failures = new List<string> { "Self-test: " + ex }; }
                Application.ExitThread();
            };
            Application.Idle += idle;
            Application.Run();
            if (failures == null) failures = new List<string> { "Self-test didn't run." };
            lock (stray) failures.AddRange(stray);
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
