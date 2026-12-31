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
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace AdminLauncher
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool zh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
            bool checkOnly = false;
            foreach (string arg in args)
            {
                if (arg == "--check") checkOnly = true;
                else if (arg == "--zh") zh = true;
                else if (arg == "--en") zh = false;
                else return (int)Status.InvalidArgs;
            }

            try
            {
                bool first;
                using (Mutex instance = new Mutex(false, @"Local\ChatGPTAdminLauncher.1", out first))
                {
                    if (!first) return (int)Status.Busy;
                    using (WindowsIdentity user = WindowsIdentity.GetCurrent())
                    {
                        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                            return (int)Status.NeedAdmin;
                    }
                    if (checkOnly) return (int)Launcher.Execute(true).Code;

                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (StatusWindow form = new StatusWindow(zh))
                    {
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
