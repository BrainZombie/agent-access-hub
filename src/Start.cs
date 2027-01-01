using System;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Text.RegularExpressions;
using System.Reflection;

[assembly:AssemblyTitle("Agent Access Hub")]
[assembly:AssemblyVersion("2.1.0.0")]
[assembly:AssemblyProduct("Agent Access Hub")]
internal static class Start
{
    [STAThread] static int Main(string[] args)
    {
        bool review = args.Length == 2 && (args[0] == "--recheck" || args[0] == "--access");
        bool query = review || args.Length > 0 && args[0] == "--json";
        if (args.Length > 0 && (!query || args.Length > 3 || (args.Length == 3 && args[2] != "--details") ||
            (args.Length >= 2 && !Regex.IsMatch(args[1], @"\A[A-Za-z]{1,32}\z")))) return 64;
        try
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string folder = Path.Combine(root, "app");
            var info = new ProcessStartInfo(Path.Combine(folder, "AgentHub.exe")) {
                WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = query,
                CreateNoWindow = true, Arguments = string.Join(" ",args)
            };
            var runtime = Path.Combine(root, "runtime");
            if (Directory.Exists(Path.Combine(runtime, "host", "fxr"))) {
                info.EnvironmentVariables["DOTNET_ROOT_X64"] = runtime;
                info.EnvironmentVariables["DOTNET_ROOT"] = runtime;
                info.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";
            }
            using (var child = Process.Start(info)) {
                if (!query) return 0;
                using (var output = Console.OpenStandardOutput()) child.StandardOutput.BaseStream.CopyTo(output);
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        catch (Exception ex)
        {
            if (!query) MessageBox.Show("Please extract the entire archive to a local folder.\n" + ex.Message, "Agent Access Hub");
            return 2;
        }
    }
}
