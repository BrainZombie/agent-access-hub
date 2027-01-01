using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("ChatGPT Admin Launcher")]
[assembly: AssemblyDescription("Check and launch the Windows ChatGPT / Codex desktop app")]
[assembly: AssemblyProduct("ChatGPT Admin Launcher")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
[assembly: AssemblyInformationalVersion("2.0.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace AdminLauncher
{
    internal static class Program
    {
        internal const string MutexName = @"Local\ChatGPTAdminLauncher.1";
        [STAThread]
        private static int Main(string[] args)
        {
            bool zh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
            bool checkOnly = false, strict = false, direct = false, noCompat = false;
            bool ensureOnly = args.Length == 1 && args[0] == "--ensure-compat";
            foreach (string arg in args)
            {
                if (arg == "--check") checkOnly = true;
                else if (arg == "--check-msix") checkOnly = strict = true;
                else if (arg == "--direct") direct = true;
                else if (arg == "--no-compat") noCompat = true;
                else if (arg == "--zh") zh = true;
                else if (arg == "--en") zh = false;
                else if (!ensureOnly) return (int)Status.InvalidArgs;
            }

            if (checkOnly && (direct || noCompat)) return (int)Status.InvalidArgs;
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
                    if (checkOnly) return (int)Launcher.Execute(true, false, strict).Code;
                    if (ensureOnly) return CompatibilityMonitor.Ensure();

                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (StatusWindow form = new StatusWindow(zh))
                    {
                        form.Direct = direct;
                        form.NoCompat = noCompat;
                        form.Shown += delegate { form.Check(false); };
                        Application.Run(form);
                        return (int)form.Outcome;
                    }
                }
            }
            catch (Exception) { return (int)Status.Unknown; }
        }
    }
}
