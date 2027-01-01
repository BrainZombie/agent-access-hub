#if HUB_READONLY && !HUB_ELEVATED_CHECK
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
#if !HUB_READONLY || HUB_ELEVATED_CHECK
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

        internal enum Token { Unknown, Gone, Standard, Elevated, AccessDenied }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CommandLineToArgvW(string command, out int count);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr buffer);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(int pid, out int session);
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr process, out long created, out long exit,
                                                   out long kernel, out long user);
        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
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
            {
                int error = Marshal.GetLastWin32Error();
                return error == 87 ? Token.Gone : error == 5 ? Token.AccessDenied : Token.Unknown;
            }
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
                if ((state == Token.Standard || state == Token.Elevated) && Same(row.Image, package.Image))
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
                if (!OpenProcessToken(process, 8, out token)) // TOKEN_QUERY
                    return Marshal.GetLastWin32Error() == 5 ? Token.AccessDenied : Token.Unknown;
                if (!SameUser(token)) return Token.Unknown;
                int value, used;
                if (!GetTokenInformation(token, 20, out value, sizeof(int), out used))
                    return Marshal.GetLastWin32Error() == 5 ? Token.AccessDenied : Token.Unknown;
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
            if (token == Token.AccessDenied) result.AccessDenied = true;
            if (role == "desktop" && (token == Token.Unknown || token == Token.AccessDenied))
            {
                result.HiddenFields = true;
                result.HiddenCandidates.Add(row.Id);
            }
            bool? elevated = null;
            if (token == Token.Standard || token == Token.Elevated) elevated = token == Token.Elevated;
            else result.Ambiguous = true;
            int desktop = role == "desktop" ? row.Id : result.Rows[0].Pid;
            result.Rows.Add(new ProcessRow(role, row.Id, elevated, desktop, row.Parent, row.Created, row.Identity,
                role == "desktop" && Same(row.Name, "ChatGPT.exe") && Arguments(row.Command).Length == 1));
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
                    if (String.IsNullOrWhiteSpace(row.Image) ||
                        (Same(row.Image, executable) && String.IsNullOrWhiteSpace(row.Command)))
                    {
                        result.HiddenFields = true;
                        // A process without a readable command line may be a
                        // renderer. Only promote top-level candidates to the list.
                        // An opaque codex.exe might be a CLI launched by an orchestrator.
                        // Preserve the ambiguity as a launch blocker without offering a desktop PID.
                        if ((Same(row.Name, "ChatGPT.exe") || Same(Path.GetFileName(executable), "Codex.exe")) &&
                            !all.Any(parent => parent.Id == row.Parent &&
                            (Same(parent.Name, "ChatGPT.exe") || Same(parent.Name, "codex.exe"))))
                            result.HiddenCandidates.Add(row.Id);
                    }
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
                if (String.IsNullOrWhiteSpace(row.Command)) result.HiddenFields = true;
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
                if (String.IsNullOrWhiteSpace(row.Command)) result.HiddenFields = true;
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

        internal static HashSet<int> Excluded(IList<Entry> rows)
        {
            var blocked = new HashSet<int>();
            foreach (var row in rows)
            {
                string name = (row.Name ?? "").ToLowerInvariant();
                if (name == "agy.exe" || name.StartsWith("agy-") || name.StartsWith("agy_") ||
                    name.Contains("antigravity")) blocked.Add(row.Id);
            }
            bool changed;
            do
            {
                changed = false;
                foreach (var row in rows)
                    if (blocked.Contains(row.Parent) && blocked.Add(row.Id)) changed = true;
            } while (changed);
            return blocked;
        }

        internal delegate void InventoryQuery(string fields, string filter, Action<Func<string, object>> consume);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            internal uint Size, Usage, Pid;
            internal IntPtr Heap;
            internal uint Module, Threads, Parent;
            internal int Priority;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        private static extern bool Process32FirstW(IntPtr handle, ref ProcessEntry row);
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        private static extern bool Process32NextW(IntPtr handle, ref ProcessEntry row);

        internal static List<Entry> ProcessTree()
        {
            IntPtr handle = CreateToolhelp32Snapshot(2, 0);
            if (handle == new IntPtr(-1)) throw new IOException();
            try
            {
                var tree = new List<Entry>();
                var item = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                if (!Process32FirstW(handle, ref item)) throw new IOException();
                do
                    tree.Add(new Entry { Name = item.Name, Id = (int)item.Pid, Parent = (int)item.Parent });
                while (Process32NextW(handle, ref item));
                if (Marshal.GetLastWin32Error() != 18) throw new IOException();
                return tree;
            }
            finally { CloseHandle(handle); }
        }

        internal static List<Entry> ReadChain(string target, InventoryQuery query)
        {
            var tree = ProcessTree();
            var blocked = Excluded(tree);
            var safe = tree.Where(r => !blocked.Contains(r.Id)).ToDictionary(r => r.Id);
            var rows = new List<Entry>();
            query("Name,ProcessId,ParentProcessId,CreationDate",
                "Name='ChatGPT.exe' OR Name='codex.exe' OR Name='pwsh.exe' OR Name='powershell.exe'", row => {
                Entry match;
                int pid = Convert.ToInt32(row("ProcessId"));
                if (blocked.Contains(pid)) return;
                if (!safe.TryGetValue(pid, out match) ||
                    !Same(row("Name") as string, match.Name) || match.Parent != Convert.ToInt32(row("ParentProcessId")))
                {
                    if (Same(row("Name") as string, "ChatGPT.exe")) throw new IOException();
                    return;
                }
                match.Created = FileTime(row("CreationDate") as string);
                rows.Add(match);
            });
            // A lower-integrity WMI provider can omit an elevated desktop
            // entirely. Retain the local session candidate from Toolhelp.
            int currentSession;
            using (var current = Process.GetCurrentProcess()) currentSession = current.SessionId;
            foreach (var r in safe.Values)
            {
                int session;
                if (Same(r.Name, "ChatGPT.exe") && !rows.Contains(r) &&
                    ProcessIdToSessionId(r.Id, out session) && session == currentSession)
                    rows.Add(r);
            }
            var apps = rows.Where(r => Same(r.Name, "ChatGPT.exe") || Same(r.Name, "codex.exe")).ToList();
            var handles = new List<IntPtr>();
            try
            {
                // Keep the validated process objects alive across both WMI queries.
                // No SID, path or arguments escape the current inspection.
                apps = apps.Where(r => OwnProcess(r, handles)).ToList();
                ReadAppFields(target, query, apps);
            }
            finally { foreach (var handle in handles) CloseHandle(handle); }
            return rows;
        }

        private static bool OwnProcess(Entry row, List<IntPtr> handles)
        {
            if (row.Created <= 0) return false;
            IntPtr process = OpenProcess(0x1000, false, row.Id);
            if (process == IntPtr.Zero) return false;
            handles.Add(process);
            long created, exited, kernel, user;
            if (!GetProcessTimes(process, out created, out exited, out kernel, out user) ||
                exited != 0 || Math.Abs(created - row.Created) >= 10) return false;
            IntPtr token;
            if (!OpenProcessToken(process, 8, out token)) return false;
            try { return SameUser(token); }
            finally { CloseHandle(token); }
        }

        private static void ReadAppFields(string target, InventoryQuery query, List<Entry> apps)
        {
            ReadFields(apps, "ExecutablePath", query);
            var selected = new HashSet<int>(apps.Where(r => Same(r.Image, target)).Select(r => r.Id));
            // A backend may be below a utility or app-server. Never fetch shell
            // arguments, standalone CLI arguments, or any blocked subtree.
            for (int i = 0; i < 2; i++)
                selected.UnionWith(apps.Where(r => Same(r.Name, "codex.exe") &&
                    selected.Contains(r.Parent)).Select(r => r.Id).ToArray());
            ReadFields(apps.Where(r => selected.Contains(r.Id)).ToList(), "CommandLine", query);
        }

        internal static Snapshot InspectAll(string image, IList<Entry> rows, Func<Entry, Token> read)
        {
            var roots = rows.Where(r => Same(r.Image, image) && !String.IsNullOrWhiteSpace(r.Command) &&
                ChildType(r) == null && r.Created > 0).ToList();
            if (roots.Count < 2) return Inspect(image, rows, read);
            var merged = new Snapshot { Running = true, Identity = DesktopIdentity.Verified };
            foreach (var root in roots)
            {
                var chain = Inspect(image, rows.Where(r => r == root || !roots.Contains(r)).ToList(), read);
                merged.Rows.AddRange(chain.Rows);
                merged.Ambiguous |= chain.Ambiguous || !chain.Has("app-server");
                merged.HiddenFields |= chain.HiddenFields;
                merged.HiddenCandidates.UnionWith(chain.HiddenCandidates);
                merged.AccessDenied |= chain.AccessDenied;
                if (chain.Identity != DesktopIdentity.Verified)
                    merged.Identity = chain.Identity == DesktopIdentity.Mismatch || merged.Identity == DesktopIdentity.Mismatch
                        ? DesktopIdentity.Mismatch : chain.Identity;
            }
            return merged;
        }

        private static void ReadFields(List<Entry> input, string field, InventoryQuery query)
        {
            for (int i = 0; i < input.Count; i += 24)
            {
                var batch = input.Skip(i).Take(24).ToDictionary(r => r.Id);
                string filter = String.Join(" OR ", batch.Values.Select(r =>
                    "(ProcessId=" + r.Id + " AND ParentProcessId=" + r.Parent +
                    " AND Name='" + (Same(r.Name, "ChatGPT.exe") ? "ChatGPT.exe" : "codex.exe") + "')"));
                query("Name,ProcessId,CreationDate," + field, filter, row => {
                    Entry entry;
                    if (!batch.TryGetValue(Convert.ToInt32(row("ProcessId")), out entry) ||
                        !Same(entry.Name, row("Name") as string) || entry.Created <= 0 ||
                        entry.Created != FileTime(row("CreationDate") as string)) return;
                    if (field == "ExecutablePath") entry.Image = row(field) as string;
                    else entry.Command = row(field) as string;
                });
            }
        }

#if !HUB_READONLY || HUB_ELEVATED_CHECK
        private static void QueryWmi(string fields, string filter, Action<Func<string, object>> consume)
        {
            int session;
            using (Process current = Process.GetCurrentProcess()) session = current.SessionId;
            string query = "SELECT " + fields + " FROM Win32_Process WHERE SessionId=" + session +
                (filter == null ? "" : " AND (" + filter + ")");
            using (ManagementObjectSearcher search = new ManagementObjectSearcher(query))
            {
                search.Options.Timeout = TimeSpan.FromSeconds(5);
                using (ManagementObjectCollection rows = search.Get())
                foreach (ManagementObject row in rows)
                using (row) consume(name => row[name]);
            }
        }

        internal static Snapshot Capture(DesktopPackage package)
        {
            try
            {
                var all = ReadChain(package.Image, QueryWmi);
#if HUB_ELEVATED_CHECK
                return InspectAll(package.Image, all, row => ReadToken(row, package));
#else
                return Inspect(package.Image, all, row => ReadToken(row, package));
#endif
            }
            catch (Exception ex)
            {
                // An unavailable inventory is never proof that starting another instance is safe.
                return new Snapshot { Running = true, Ambiguous = true, InventoryUnavailable = true,
                    AccessDenied = ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80041003) };
            }
        }
#endif
    }
}
