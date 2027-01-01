using System;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Text.RegularExpressions;
using System.Reflection;
using System.Security.Principal;
using System.ComponentModel;

[assembly:AssemblyTitle("Agent Access Hub")]
[assembly:AssemblyVersion("2.5.0.0")]
[assembly:AssemblyProduct("Agent Access Hub")]
internal static class Start
{
    static bool Elevated()
    {
        using (var current = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // Only the interactive dashboard needs elevation. No caller arguments or commands
    // cross this boundary. The second check prevents a prompt loop on restricted desktops.
    static int RequestDashboard()
    {
        var exe = Assembly.GetExecutingAssembly().Location;
        try
        {
            using (var run = Process.Start(new ProcessStartInfo(exe) {
                WorkingDirectory = Path.GetDirectoryName(exe), Verb = "runas",
                UseShellExecute = true, Arguments = "--verified-dashboard"
            })) return run == null ? 2 : 0;
        }
        catch (Win32Exception e)
        {
            if (e.NativeErrorCode == 1223) return 1223;
            MessageBox.Show("无法请求管理员权限。Windows 错误 " + e.NativeErrorCode, "Agent Access Hub");
            return 2;
        }
    }

    [STAThread] static int Main(string[] args)
    {
        bool prompted = args.Length == 1 && args[0] == "--verified-dashboard";
        if (prompted) args = new string[0];
        bool review = args.Length == 2 && (args[0] == "--recheck" || args[0] == "--access");
        bool reply = args.Length == 3 && args[0] == "--login-result" &&
            (args[1]=="Claude" || args[1]=="ChatGPT") && Regex.IsMatch(args[2],@"\A[a-f0-9]{32}\z");
        if (reply && Elevated()) return 5;
        bool query = review || reply || args.Length > 0 && args[0] == "--json";
        if (args.Length > 0 && (!query || args.Length > 3 || (args.Length == 3 && !reply && args[2] != "--details") ||
            (args.Length >= 2 && !Regex.IsMatch(args[1], @"\A[A-Za-z]{1,32}\z")))) return 64;
        try
        {
            if (!query && !Elevated())
            {
                if (!prompted) return RequestDashboard();
                MessageBox.Show("未获得管理员权限，面板没有启动。", "Agent Access Hub");
                return 5;
            }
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
