using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

[assembly: AssemblyTitle("ChatGPT Admin Launcher")]
[assembly: AssemblyDescription("Check and launch the Windows ChatGPT / Codex desktop app")]
[assembly: AssemblyProduct("ChatGPT Admin Launcher")]
[assembly: AssemblyVersion("2.9.0.0")]
[assembly: AssemblyFileVersion("2.9.0.0")]
[assembly: AssemblyInformationalVersion("2.9.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace AdminLauncher
{
    internal static class Program
    {
        internal const string MutexName = @"Local\ChatGPTAdminLauncher.1";
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length != 1) return (int)Status.InvalidArgs;
            string mode = args[0];
            bool checkOnly = mode == "--check" || mode == "--check-msix";
            bool ensureOnly = mode == "--ensure-compat";
            if (!checkOnly && !ensureOnly && mode != "--launch-admin" && mode != "--launch-standard"
                && mode != "--direct") return (int)Status.InvalidArgs;
            try
            {
                bool first;
                using (Mutex instance = new Mutex(false, MutexName, out first))
                {
                    if (!first && !ensureOnly) return (int)Status.Busy;
                    using (WindowsIdentity user = WindowsIdentity.GetCurrent())
                    {
                        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                            return (int)Status.NeedAdmin;
                    }
                    if (ensureOnly) return CompatibilityMonitor.Ensure();
                    return (int)Launcher.Execute(checkOnly, mode == "--direct",
                        mode == "--check-msix", mode == "--launch-standard").Code;
                }
            }
            catch (Exception) { return (int)Status.Unknown; }
        }
    }
}
