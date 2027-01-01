#if HUB_READONLY
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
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

        internal static string LocalFolder(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new InvalidDataException();
            string path = value.Trim(' ', '"').Replace('/', '\\');
            if (path.Length < 4 || path[1] != ':' || path[2] != '\\' ||
                path.IndexOf(':', 2) >= 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                throw new InvalidDataException();
            DriveType drive = new DriveInfo(path.Substring(0, 3)).DriveType;
            if (drive != DriveType.Fixed && drive != DriveType.Removable && drive != DriveType.Ram)
                throw new InvalidDataException();
            path = Path.GetFullPath(path).TrimEnd('\\');
            if (path.Length < 4) throw new InvalidDataException();
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException();
            return path;
        }

        private static string Selected(string variable, Environment.SpecialFolder parent, string child)
        {
            string value = Environment.GetEnvironmentVariable(variable);
            if (!String.IsNullOrWhiteSpace(value)) return LocalFolder(value);
            return LocalFolder(Path.Combine(Environment.GetFolderPath(parent), child));
        }

        internal static string CodexHome()
        {
            return Selected("CODEX_HOME", Environment.SpecialFolder.UserProfile, ".codex");
        }

        internal static string MonitorHome()
        {
            return Selected("AGENTHUB_CUA_HOME", Environment.SpecialFolder.LocalApplicationData, "Codex-CUA-Compatibility");
        }

        internal static bool DefaultScope()
        {
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return String.Equals(MonitorHome(), Path.Combine(local, "Codex-CUA-Compatibility"), StringComparison.OrdinalIgnoreCase)
                    && String.Equals(CodexHome(), Path.Combine(profile, ".codex"), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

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

#if !HUB_READONLY
        // Only the validated AppUserModelId is sent to the same user's Explorer.
        // No executable lookup on PATH, elevated fallback or command-line override.
        internal static Status StartStandard(DesktopPackage package)
        {
            if (package == null || !ProcessInspector.SameDesktopUser()) return Status.UserMismatch;
            int code = OnDesktop(ProcessInspector.SameDesktopUser,
                @"shell:AppsFolder\" + PackageLocator.Family + "!App", "", Environment.SystemDirectory, 1);
            return code == 0 ? Status.Verified : Status.NoStandardDesktop;
        }

        private static int Request()
        {
            if (!DefaultScope()) return Unavailable;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrEmpty(profile) || String.IsNullOrEmpty(local)) return Unavailable;
            string root = Path.Combine(local, "Codex-CUA-Compatibility");
            string python = PythonWindow();
            if (!Enabled(root, python)) return Unavailable;

            string flags = "-I -B -X utf8 \"" + Path.Combine(root, "guard.py") + "\" --watch";
            return OnDesktop(() => Enabled(root, python), python, flags, root, 0);
        }

#endif
        // Never search PATH or the current directory for the interpreter. This
        // file can only be dispatched by the same user's standard desktop.
        internal static string PythonWindow()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrEmpty(local)) return null;
            string python = Path.Combine(local, @"Codex-CUA-Compatibility\.venv\Scripts\pythonw.exe");
            if (DefaultScope() && File.Exists(python)) return python;
            for (int v = 15; v >= 11; --v)
            {
                string key = @"\SOFTWARE\Python\PythonCore\3." + v + @"\InstallPath";
                foreach (string hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
                {
                    string folder = Microsoft.Win32.Registry.GetValue(hive + key, "", null) as string;
                    if (String.IsNullOrEmpty(folder) || folder.Length < 3 ||
                        folder[1] != ':' || folder[2] != '\\') continue;
                    python = Path.Combine(folder, "pythonw.exe");
                    if (File.Exists(python)) return python;
                }
            }
            return null;
        }

#if !HUB_CHATGPT_PROBE
        internal static bool OpenHealth(bool zh, Status outcome, string launcherPath)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string python = PythonWindow();
            if (String.IsNullOrEmpty(profile) || String.IsNullOrEmpty(python)) return false;
            // Explorer owns the standard user's environment. Carry the chosen
            // profile explicitly, never as shell syntax or as an executable.
            string home = CodexHome();
            if (!Directory.Exists(home)) return false;
            string encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(home));
            Version version = System.Reflection.AssemblyName.GetAssemblyName(launcherPath).Version;
            string flags = "-I -B -X utf8 \"" + launcherPath +
                (zh ? "\" --zh " : "\" --en ") + ((int)outcome).ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " " + encoded + (DefaultScope() ? " default " : " restricted ") + version.ToString();
            return OnDesktop(() => File.Exists(python), python, flags, profile, 1) == 0;
        }

        private static int OnDesktop(Func<bool> ready, string target, string flags, string root, int show)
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
                    desktop.Document.Application.ShellExecute(target, flags, root, "open", show);
                });
        }

#endif
#if !HUB_READONLY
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
#endif
    }
}
