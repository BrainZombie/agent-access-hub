#if HUB_READONLY
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
#if !HUB_READONLY
using System.Management;
#endif
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AdminLauncher
{
    internal static partial class ProcessInspector
    {
        // Keep paths and command lines local to the inspection. Only roles,
        // process IDs and the token result are exposed to the UI.
        internal sealed class Entry
        {
            internal int Id, Parent;
            internal long Created;
            internal string Name, Image, Command;
            internal DesktopIdentity Identity;
        }

        internal enum Token { Unknown, Gone, Standard, Elevated }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CommandLineToArgvW(string command, out int count);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr buffer);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr process, out long created, out long exit,
                                                   out long kernel, out long user);
        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int used);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr buffer, int size, out int used);
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);

        private static bool SameUser(IntPtr token)
        {
            int bytes;
            GetTokenInformation(token, 1, IntPtr.Zero, 0, out bytes); // TokenUser
            if (bytes <= 0 || bytes > 4096) return false;
            IntPtr buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                if (!GetTokenInformation(token, 1, buffer, bytes, out bytes)) return false;
                SecurityIdentifier owner = new SecurityIdentifier(Marshal.ReadIntPtr(buffer));
                using (WindowsIdentity current = WindowsIdentity.GetCurrent())
                    return owner.Equals(current.User);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        // UAC can prompt for another account's credentials. Never open that
        // account's desktop app in the original user's interactive session.
        internal static bool SameDesktopUser() { return CheckDesktop(IntPtr.Zero); }

        internal static bool StandardDesktop(IntPtr window)
        {
            return window != IntPtr.Zero && CheckDesktop(window);
        }

        private static bool CheckDesktop(IntPtr expectedWindow)
        {
            int pid;
            IntPtr window = GetShellWindow();
            if (expectedWindow != IntPtr.Zero && window != expectedWindow) return false;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0) return false;
            IntPtr process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return false;
            IntPtr token = IntPtr.Zero;
            try
            {
                if (expectedWindow != IntPtr.Zero) return ReadElevation(process) == Token.Standard;
                return OpenProcessToken(process, 8, out token) && SameUser(token);
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
                CloseHandle(process);
            }
        }

        private static Token ReadToken(Entry row, DesktopPackage package)
        {
            IntPtr process = OpenProcess(0x1000, false, row.Id); // PROCESS_QUERY_LIMITED_INFORMATION
            if (process == IntPtr.Zero)
                return Marshal.GetLastWin32Error() == 87 ? Token.Gone : Token.Unknown;
            try
            {
                long created, exited, kernel, user;
                if (!GetProcessTimes(process, out created, out exited, out kernel, out user))
                    return Token.Unknown;
                uint code;
                if (!GetExitCodeProcess(process, out code)) return Token.Unknown;
                if (code != 259) return Token.Gone;
                // WMI timestamps are in microseconds; FILETIME is in 100 ns.
                // Do not attribute a reused PID's token to the old process.
                if (row.Created <= 0 || Math.Abs(created - row.Created) >= 10)
                    return Token.Unknown;
                Token state = ReadElevation(process);
                if (state != Token.Unknown && Same(row.Image, package.Image))
                    row.Identity = PackageActivation.ReadIdentity(process, package.FullName);
                return state;
            }
            finally { CloseHandle(process); }
        }

        internal static Token ReadElevation(IntPtr process)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(process, 8, out token)) return Token.Unknown; // TOKEN_QUERY
                if (!SameUser(token)) return Token.Unknown;
                int value, used;
                if (!GetTokenInformation(token, 20, out value, sizeof(int), out used))
                    return Token.Unknown;
                return value == 1 ? Token.Elevated : Token.Standard;
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        private static bool Same(string a, string b)
        {
            return String.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string[] Arguments(string command)
        {
            if (String.IsNullOrWhiteSpace(command)) return new string[0];
            int count;
            IntPtr argv = CommandLineToArgvW(command.TrimStart(), out count);
            if (argv == IntPtr.Zero) return new string[0];
            try
            {
                string[] args = new string[count];
                for (int i = 0; i < count; ++i)
                    args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return args;
            }
            finally { LocalFree(argv); }
        }

        internal static string ServerRole(string command)
        {
            string[] args = Arguments(command);
            for (int i = 1; i < args.Length; ++i)
            {
                string arg = args[i];
                if (arg == "-c" || arg == "--config") { ++i; continue; }
                if (arg.StartsWith("--config=", StringComparison.Ordinal) ||
                    arg.StartsWith("-c=", StringComparison.Ordinal)) continue;
                return arg == "app-server" || arg == "exec-server" ? arg : null;
            }
            return null;
        }

        private static string ChildType(Entry row)
        {
            string[] args = Arguments(row.Command);
            for (int i = 1; i < args.Length; ++i)
                if (args[i].StartsWith("--type=", StringComparison.Ordinal)) return args[i].Substring(7);
            return null;
        }

        private static bool DesktopImage(Entry row, string target)
        {
            if (Same(row.Name, "ChatGPT.exe")) return true;
            if (!Same(row.Name, "Codex.exe")) return false;
            if (String.IsNullOrEmpty(row.Image)) return ServerRole(row.Command) == null;
            // Older desktop releases shared a name with the independent CLI.
            return Same(row.Image, target) || Same(Path.GetFileName(Path.GetDirectoryName(row.Image)), "app");
        }

        private static void Record(Snapshot result, Entry row, string role, Token token)
        {
            bool? elevated = null;
            if (token == Token.Standard || token == Token.Elevated) elevated = token == Token.Elevated;
            else result.Ambiguous = true;
            result.Rows.Add(new ProcessRow(role, row.Id, elevated));
        }

        internal static Snapshot Inspect(string executable, IList<Entry> all, Func<Entry, Token> read)
        {
            Snapshot result = new Snapshot();
            Entry root = null;
            foreach (Entry row in all)
            {
                if (!DesktopImage(row, executable)) continue;
                result.Running = true;
                if (!Same(row.Image, executable) || row.Created <= 0 || String.IsNullOrWhiteSpace(row.Command))
                {
                    result.Ambiguous = true;
                    continue;
                }
                if (ChildType(row) != null) continue;
                if (root != null) result.Ambiguous = true;
                else root = row;
            }
            if (root == null)
            {
                result.Ambiguous = result.Running;
                return result;
            }
            Record(result, root, "desktop", read(root));
            result.Identity = root.Identity;
            Dictionary<int, long> parents = new Dictionary<int, long>();
            parents[root.Id] = root.Created;
            foreach (Entry row in all)
            {
                if (row.Parent == root.Id && row.Created >= root.Created &&
                    Same(row.Image, executable) && ChildType(row) == "utility")
                    parents[row.Id] = row.Created;
            }
            Dictionary<int, long> servers = new Dictionary<int, long>();
            Dictionary<int, long> appServers = new Dictionary<int, long>();
            foreach (Entry row in all)
            {
                long parentTime;
                if (!Same(row.Name, "codex.exe") || !parents.TryGetValue(row.Parent, out parentTime))
                    continue;
                if (Same(row.Image, executable) && ChildType(row) != null) continue;
                if (row.Created <= 0) { result.Ambiguous = true; continue; }
                if (row.Created < parentTime) continue;
                string role = ServerRole(row.Command);
                if (role == null) { result.Ambiguous = true; continue; }
                servers[row.Id] = row.Created;
                if (role == "app-server") appServers[row.Id] = row.Created;
                Record(result, row, role, read(row));
            }
            // Some versions may spawn exec-server under app-server, in any WMI order.
            foreach (Entry row in all)
            {
                long parentTime;
                if (!Same(row.Name, "codex.exe") || !appServers.TryGetValue(row.Parent, out parentTime))
                    continue;
                if (row.Created <= 0 || String.IsNullOrWhiteSpace(row.Command))
                { result.Ambiguous = true; continue; }
                if (row.Created < parentTime || ServerRole(row.Command) != "exec-server") continue;
                servers[row.Id] = row.Created;
                Record(result, row, "exec-server", read(row));
            }
            foreach (Entry row in all)
            {
                long parentTime;
                if (!(Same(row.Name, "pwsh.exe") || Same(row.Name, "powershell.exe")) ||
                    !servers.TryGetValue(row.Parent, out parentTime)) continue;
                if (row.Created <= 0) { result.Ambiguous = true; continue; }
                if (row.Created < parentTime) continue;
                Token token = read(row);
                if (token == Token.Gone) continue; // Short-lived command finished after the WMI snapshot.
                Record(result, row, Same(row.Name, "pwsh.exe") ? "pwsh" : "powershell", token);
            }
            return result;
        }

        // DMTF encodes the offset in minutes. Parsing it directly also handles
        // daylight-saving transitions without a round-trip through local time.
        internal static long FileTime(string value)
        {
            DateTime wall;
            int offset;
            if (value == null || value.Length != 25 || (value[21] != '-' && value[21] != '+') ||
                !DateTime.TryParseExact(value.Substring(0, 21), "yyyyMMddHHmmss.ffffff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out wall) ||
                !Int32.TryParse(value.Substring(21), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out offset) || Math.Abs(offset) > 840)
                return 0;
            return new DateTimeOffset(wall, TimeSpan.FromMinutes(offset)).ToFileTime();
        }

#if !HUB_READONLY
        internal static Snapshot Capture(DesktopPackage package)
        {
            try
            {
                int session;
                using (Process current = Process.GetCurrentProcess()) session = current.SessionId;
                string query = "SELECT Name, ProcessId, ParentProcessId, CreationDate, ExecutablePath, CommandLine " +
                    "FROM Win32_Process WHERE SessionId=" + session +
                    " AND (Name='ChatGPT.exe' OR Name='codex.exe' OR Name='pwsh.exe' OR Name='powershell.exe')";
                List<Entry> all = new List<Entry>();
                using (ManagementObjectSearcher search = new ManagementObjectSearcher(query))
                {
                    search.Options.Timeout = TimeSpan.FromSeconds(5);
                    using (ManagementObjectCollection rows = search.Get())
                    foreach (ManagementObject row in rows)
                    using (row)
                    {
                        string created = row["CreationDate"] as string;
                        all.Add(new Entry {
                            Id = Convert.ToInt32(row["ProcessId"]), Parent = Convert.ToInt32(row["ParentProcessId"]),
                            Created = FileTime(created),
                            Name = row["Name"] as string, Image = row["ExecutablePath"] as string,
                            Command = row["CommandLine"] as string
                        });
                    }
                }
                return Inspect(package.Image, all, row => ReadToken(row, package));
            }
            catch (Exception)
            {
                // An unavailable inventory is never proof that starting another instance is safe.
                return new Snapshot { Running = true, Ambiguous = true };
            }
        }
#endif
    }
}
