using System;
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

        internal static void ShowError(Exception ex)
        {
            if (ex == null) return;
            MessageBox.Show("Something went wrong: " + ex.Message, "Shuffle Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
