#if HUB_READONLY && !HUB_ELEVATED_CHECK
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AdminLauncher
{
    internal static class PackageActivation
    {
        private const int NoPackage = 15700; // APPMODEL_ERROR_NO_PACKAGE
        private const uint AppExecLink = 0x8000001b;
        private const uint OpenReparsePoint = 0x00200000;
        private const uint CreateSuspended = 4;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackageFullName(IntPtr process, ref int size, StringBuilder value);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetApplicationUserModelId(IntPtr process, ref int size, StringBuilder value);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder path, ref int size);

        internal static DesktopIdentity Classify(int packageStatus, string name, int appStatus,
                                                 string appId, string expected)
        {
            if (packageStatus == NoPackage) return DesktopIdentity.None;
            if (packageStatus != 0) return DesktopIdentity.Unknown;
            if (!String.Equals(name, expected, StringComparison.OrdinalIgnoreCase))
                return DesktopIdentity.Mismatch;
            if (appStatus != 0) return DesktopIdentity.Unknown;
            return String.Equals(appId, PackageLocator.Family + "!App", StringComparison.OrdinalIgnoreCase)
                ? DesktopIdentity.Verified : DesktopIdentity.Mismatch;
        }

        internal static DesktopIdentity ReadIdentity(IntPtr process, string expected)
        {
            StringBuilder name = new StringBuilder(512), app = new StringBuilder(512);
            int n = name.Capacity, a = app.Capacity;
            int status = GetPackageFullName(process, ref n, name);
            int appStatus = status == 0 ? GetApplicationUserModelId(process, ref a, app) : -1;
            return Classify(status, name.ToString(), appStatus, app.ToString(), expected);
        }

#if !HUB_READONLY
        [StructLayout(LayoutKind.Sequential)]
        private struct TagInfo { public uint Attributes, Tag; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
            IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
            out TagInfo info, int count);

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, Width, Height, Cols, Rows, Fill, Flags;
            public short Show, ReservedLength;
            public IntPtr ReservedData, StdIn, StdOut, StdErr;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Child
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string image, StringBuilder command, IntPtr processSecurity,
            IntPtr threadSecurity, bool inherit, uint flags, IntPtr env, string directory,
            ref StartupInfo startup, out Child child);
        [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, int code);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr process, int ms);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        internal static Status Validate(string image, string expected, DesktopIdentity identity,
                                        ProcessInspector.Token elevation)
        {
            if (String.IsNullOrEmpty(expected) || !String.Equals(image, expected, StringComparison.OrdinalIgnoreCase))
                return Status.Untrusted;
            if (identity == DesktopIdentity.Unknown || elevation != ProcessInspector.Token.Elevated)
                return Status.AliasUnavailable;
            return identity == DesktopIdentity.Verified ? Status.Verified : Status.IdentityMismatch;
        }

        private static bool LocalDirectory(string directory)
        {
            string root = Path.GetPathRoot(directory);
            if (root == null || root.Length != 3 || root[1] != ':' || root[2] != '\\' ||
                new DriveInfo(root).DriveType != DriveType.Fixed) return false;
            string current = root;
            foreach (string segment in directory.Substring(root.Length).Split('\\'))
            {
                current = Path.Combine(current, segment);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            }
            return true;
        }

        // Use the package-specific Windows registration, never PATH or the global default alias.
        // The profile directory is writable by the user. Do not let the new process execute
        // until Windows has resolved it and its actual image, package, AppId and token agree.
        internal static Status Activate(DesktopPackage package, bool probeOnly, LaunchSession session)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!package.HasAlias || String.IsNullOrEmpty(local)) return Status.AliasUnavailable;
            string alias = Path.Combine(local, @"Microsoft\WindowsApps", PackageLocator.Family, PackageLocator.Alias);
            try { if (!LocalDirectory(Path.GetDirectoryName(alias))) return Status.AliasUnavailable; }
            catch (IOException) { return Status.AliasUnavailable; }
            catch (UnauthorizedAccessException) { return Status.AliasUnavailable; }
            using (SafeFileHandle link = CreateFileW(alias, 0x80, 1, IntPtr.Zero, 3,
                                                      OpenReparsePoint, IntPtr.Zero))
            {
                TagInfo info;
                if (link.IsInvalid || !GetFileInformationByHandleEx(link, 9, out info, Marshal.SizeOf(typeof(TagInfo)))
                    || info.Tag != AppExecLink) return Status.AliasUnavailable;

                StartupInfo startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
                Child child;
                StringBuilder args = new StringBuilder("\"" + alias + "\" " + Launcher.Flag);
                if (session.Closing) return Status.Cancelled;
                if (!CreateProcessW(alias, args, IntPtr.Zero, IntPtr.Zero, false, CreateSuspended, IntPtr.Zero,
                                    Path.GetDirectoryName(package.Image), ref startup, out child))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 1223) return Status.Cancelled;
                    if (error == 5) return Status.AccessDenied;
                    return Status.AliasUnavailable;
                }
                bool suspended = true;
                Status result = Status.LaunchFailed;
                try
                {
                    StringBuilder image = new StringBuilder(32768);
                    int size = image.Capacity;
                    if (QueryFullProcessImageNameW(child.Process, 0, image, ref size))
                        result = Validate(image.ToString(), package.Image, ReadIdentity(child.Process, package.FullName),
                                          ProcessInspector.ReadElevation(child.Process));
                    if (session.Closing) result = Status.Cancelled;
                    if (result == Status.Verified && !probeOnly)
                    {
                        uint previous = ResumeThread(child.Thread);
                        suspended = previous > 1;
                        if (previous != 1) result = Status.LaunchFailed;
                    }
                }
                finally
                {
                    // Only the just-created, never-resumed child belongs to this cleanup.
                    // No running desktop or process found through WMI is ever targeted.
                    if (suspended)
                    {
                        if (!TerminateProcess(child.Process, 1) || WaitForSingleObject(child.Process, 3000) != 0)
                            result = Status.LaunchFailed;
                    }
                    CloseHandle(child.Thread);
                    CloseHandle(child.Process);
                }
                return result;
            }
        }
#endif
    }
}
