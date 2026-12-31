using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace AdminLauncher
{
    // Opt-in desktop test. Uses synthetic results without invoking the launcher.
    internal static class StatusWindowTests
    {
        public static void Run()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Snapshot state = Tests.Sample(true);
            state.Identity = DesktopIdentity.Verified;
            using (var zh = new StatusWindow(true))
            using (var en = new StatusWindow(false))
            {
                foreach (var window in new[] { zh, en })
                {
                    window.Opacity = 0;
                    window.ShowInTaskbar = false;
                    window.Show();
                    window.ShowResult(new Result(Status.Verified, state));
                }
                // Pump WinForms messages beyond the former six-second timeout.
                Stopwatch elapsed = Stopwatch.StartNew();
                while (elapsed.ElapsedMilliseconds < 7500)
                {
                    Application.DoEvents();
                    if (!zh.Visible || !en.Visible)
                        throw new Exception("A successful result closed without user input.");
                    Thread.Sleep(50);
                }
                foreach (var window in new[] { zh, en })
                {
                    Button close = (Button)window.CancelButton;
                    if (close.Text != (window == zh ? "关闭" : "Close"))
                        throw new Exception("Unexpected close label.");
                    close.PerformClick();
                    Application.DoEvents();
                    if (window.Visible || window.Outcome != Status.Verified)
                        throw new Exception("Manual close did not preserve the result.");
                }
            }
            Console.WriteLine("Both languages kept results open until manual close.");
        }
    }
}
