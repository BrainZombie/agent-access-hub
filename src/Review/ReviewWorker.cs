using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using AgentPermissions;

[assembly: AssemblyTitle("Agent Access Hub - Read-only review")]
[assembly: AssemblyVersion("2.1.0.0")]

internal static class ReviewWorker
{
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr proc, int access, out IntPtr token);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    static bool SameHost(NamedPipeClientStream pipe, int expected)
    {
        int id;
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out id) || expected != id) return false;
        using (var server = Process.GetProcessById(id))
        using (var self = Process.GetCurrentProcess())
        using (var current = WindowsIdentity.GetCurrent()) {
            var host = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\AgentHub.exe"));
            if (server.SessionId != self.SessionId) return false;
            IntPtr process = OpenProcess(0x1000, false, id); // PROCESS_QUERY_LIMITED_INFORMATION
            if (process == IntPtr.Zero) return false;
            try {
                int length = 32768;
                var path = new StringBuilder(length);
                if (!QueryFullProcessImageName(process,0,path,ref length) ||
                    !String.Equals(path.ToString(), host, StringComparison.OrdinalIgnoreCase)) return false;
                IntPtr token;
                if (!OpenProcessToken(process, 8, out token)) return false;
                try {
                    using (var owner = new WindowsIdentity(token)) return owner.User == current.User;
                } finally { CloseHandle(token); }
            } finally { CloseHandle(process); }
        }
    }

    static int Main(string[] args)
    {
        Guid nonce;
        int pid;
        if (args.Length != 4 || !Guid.TryParseExact(args[0],"N",out nonce) ||
            !Int32.TryParse(args[1],out pid) || !ReviewContract.Supports(args[2]) ||
            (args[3] != "current" && args[3] != "admin")) return 64;
        try {
            using (var timeout = new Timer(_ => Environment.Exit(124),null,20000,Timeout.Infinite))
            using (var pipe = new NamedPipeClientStream(".", ReviewContract.Prefix + nonce.ToString("N"),
                PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification)) {
                pipe.Connect(4500);
                if (!SameHost(pipe,pid)) return 5;
                if (args[3] == "admin" && !AdminLauncher.ReadOnlyCheck.IsElevated()) return 6;
                var json = new JavaScriptSerializer { MaxJsonLength = ReviewContract.Limit, RecursionLimit = 16 };
                var utf8 = new UTF8Encoding(false,true);
                var input = new BinaryReader(pipe);
                int length = input.ReadInt32();
                if (length < 2 || length > 65536) return 64;
                byte[] data = input.ReadBytes(length);
                if (data.Length != length) return 64;
                string[] paths = json.Deserialize<string[]>(utf8.GetString(data));
                if (paths == null || paths.Length != ReviewContract.Keys.Length) return 64;
                for (int i = 0; i < paths.Length; i++) {
                    if (!String.IsNullOrEmpty(paths[i]) && (paths[i].Length > 4096 || paths[i].Contains("\0"))) return 64;
                    Environment.SetEnvironmentVariable(ReviewContract.Keys[i], paths[i]);
                }
                string result = args[2] == "ChatGPT" ? AdminLauncher.ReadOnlyCheck.Json() :
                    json.Serialize(Inventory.Take(args[2]));
                var bytes = utf8.GetBytes(result);
                if (bytes.Length > ReviewContract.Limit) return 65;
                var output = new BinaryWriter(pipe);
                output.Write(bytes.Length);
                output.Write(bytes);
                output.Flush();
                return 0;
            }
        } catch (Exception) { return 2; }
    }
}
