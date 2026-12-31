using System;
using System.IO;
using System.Threading;

namespace AdminLauncher
{
    // Optional companion installed by the current user. Never execute the
    // user's Python or guard directly in the launcher's elevated context.
    internal static class CompatibilityMonitor
    {
        internal const int Unavailable = 14, Rejected = 15, Failed = 16;

        internal static bool Enabled(string root, string python)
        {
            string marker = Path.Combine(root, "launcher-v1.enabled");
            return File.Exists(marker) && new FileInfo(marker).Length == 0 &&
                   !File.Exists(Path.Combine(root, "STOP")) &&
                   File.Exists(Path.Combine(root, "guard.py")) && File.Exists(python);
        }

        internal static int Dispatch(Func<bool> ready, Func<bool> safeDesktop, Action request)
        {
            if (!ready()) return Unavailable;
            if (!safeDesktop()) return Rejected;
            request();
            return 0;
        }

        private static int Request()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrEmpty(profile) || String.IsNullOrEmpty(local)) return Unavailable;
            string root = Path.Combine(local, "Codex-CUA-Compatibility");
            string python = Path.Combine(profile, @".venvs\codex\Scripts\pythonw.exe");
            if (!Enabled(root, python)) return Unavailable;

            string flags = "-I -B -X utf8 \"" + Path.Combine(root, "guard.py") + "\" --watch";
            return OnDesktop(() => Enabled(root, python), python, flags, root, 0);
        }

        internal static bool OpenHealth(bool zh, Status outcome)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string python = Path.Combine(profile, @".venvs\codex\Scripts\pythonw.exe");
            if (!File.Exists(python))
            {
                for (int v = 15; v >= 11 && !File.Exists(python); --v)
                {
                    string key = @"\SOFTWARE\Python\PythonCore\3." + v + @"\InstallPath";
                    foreach (string hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
                    {
                        string folder = Microsoft.Win32.Registry.GetValue(hive + key, "", null) as string;
                        if (String.IsNullOrEmpty(folder) || !Path.IsPathRooted(folder)) continue;
                        python = Path.Combine(folder, "pythonw.exe");
                        if (File.Exists(python)) break;
                    }
                }
            }
            string flags = "-I -B -X utf8 \"" + System.Windows.Forms.Application.ExecutablePath +
                (zh ? "\" --zh " : "\" --en ") + ((int)outcome).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return OnDesktop(() => File.Exists(python), python, flags, profile, 1) == 0;
        }

        private static int OnDesktop(Func<bool> ready, string python, string flags, string root, int show)
        {
            // Ask the signed-in shell for its own desktop automation object.
            // SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1.
            dynamic shellWindows = Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
            object location = 0, rootFolder = null;
            int hwnd = 0;
            dynamic desktop = shellWindows.FindWindowSW(ref location, ref rootFolder, 8, out hwnd, 1);
            if (desktop == null || hwnd == 0) return Rejected;
            return Dispatch(ready,
                () => ProcessInspector.StandardDesktop(new IntPtr(hwnd)),
                delegate {
                    desktop.Document.Application.ShellExecute(python, flags, root, "open", show);
                });
        }

        internal static int Ensure()
        {
            int result = Failed;
            try
            {
                Thread worker = new Thread(new ThreadStart(delegate {
                    try { result = Request(); }
                    catch (Exception) { result = Failed; }
                }));
                worker.IsBackground = true;
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
                return worker.Join(2000) ? result : Failed;
            }
            catch (Exception) { return Failed; }
        }
    }
}
