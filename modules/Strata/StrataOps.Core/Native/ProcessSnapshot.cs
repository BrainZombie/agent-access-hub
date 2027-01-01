using System.Runtime.InteropServices;
using System.Text;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

internal static class ProcessSnapshot
{
    private static string Image(string name) => StripExeSuffix(Path.GetFileName(name)).ToLowerInvariant();

    internal static bool IsExcluded(string name)
    {
        var normalized = name.Replace('/', '\\').ToLowerInvariant();
        return normalized.Contains("antigravity", StringComparison.Ordinal) ||
            normalized.Split('\\').Any(part => StripExeSuffix(part) is "agy" ||
                part.StartsWith("agy-", StringComparison.Ordinal) || part.StartsWith("agy_", StringComparison.Ordinal));
    }

    internal static bool IsPython(string name) => Image(name) is "python" or "python3" or "pythonw";
    internal static bool IsComfyCandidate(string name) => !IsExcluded(name) &&
        (IsPython(name) || Image(name) is "comfy" or "comfyui" or "comfyui desktop");
    internal static bool IsStrataCandidate(string name) => !IsExcluded(name) &&
        (IsPython(name) || Image(name) == "strata" || Image(name).StartsWith("strata-", StringComparison.Ordinal));
    internal static bool IsCandidate(string name) => !IsExcluded(name) &&
        (IsComfyCandidate(name) || IsStrataCandidate(name) || Image(name) is "node" or "omp studio");

    // Toolhelp supplies names and parent links without opening the listed processes.
    // Keep only candidate rows. Parent links are used to exclude protected subtrees.
    internal static unsafe List<ProcessSummary> SnapshotProcessEntries()
    {
        var candidates = new List<ProcessSummary>();
        var parents = new Dictionary<int, int>();
        var excluded = new HashSet<int>();
        nint snap = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (snap == InvalidHandleValue || snap == nint.Zero) return candidates;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
            if (!Process32FirstW(snap, ref entry)) return candidates;
            do
            {
                int pid = unchecked((int)entry.th32ProcessID);
                int parent = unchecked((int)entry.th32ParentProcessID);
                var chars = new ReadOnlySpan<char>(entry.szExeFile, 260);
                int end = chars.IndexOf('\0');
                string name = new(end < 0 ? chars : chars[..end]);
                parents[pid] = parent;
                if (IsExcluded(name)) excluded.Add(pid);
                else if (pid > 4 && IsCandidate(name))
                    candidates.Add(new ProcessSummary { Pid = pid, ParentPid = parent, Name = name });
                entry.dwSize = (uint)sizeof(PROCESSENTRY32W);
            }
            while (Process32NextW(snap, ref entry));
        }
        finally { CloseHandle(snap); }

        candidates.RemoveAll(p => HasExcludedAncestor(p.Pid, parents, excluded));
        return candidates;
    }

    internal static bool HasExcludedAncestor(int pid, Dictionary<int, int> parents, HashSet<int> excluded)
    {
        var visited = new HashSet<int>();
        while (pid > 4 && visited.Add(pid))
        {
            if (excluded.Contains(pid)) return true;
            if (!parents.TryGetValue(pid, out pid)) break;
        }
        return false;
    }

    // Only request the OS-provided command line for a specific service candidate.
    // Validate the image on the same handle first, including after PID reuse.
    internal static string ReadCandidateArguments(ProcessSummary candidate)
    {
        if (candidate.Pid <= 4 || !IsStrataCandidate(candidate.Name)) return "";
        nint process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)candidate.Pid);
        if (process == nint.Zero) return "";
        try
        {
            uint capacity = 32768;
            var path = new StringBuilder((int)capacity);
            if (!QueryFullProcessImageNameW(process, 0, path, ref capacity) ||
                IsExcluded(path.ToString()) || Image(path.ToString()) != Image(candidate.Name)) return "";

            const int processCommandLineInformation = 60;
            NtQueryInformationProcess(process, processCommandLineInformation, 0, 0, out int needed);
            int header = Marshal.SizeOf<UNICODE_STRING>();
            if (needed <= header || needed > 65536 + header) return "";
            nint buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (NtQueryInformationProcess(process, processCommandLineInformation, buffer, needed, out int written) != 0 ||
                    written < header || written > needed) return "";
                var line = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
                long offset = line.Buffer - buffer;
                if (line.Length == 0 || (line.Length & 1) != 0 || offset < header || offset > written - line.Length)
                    return "";
                string args = Marshal.PtrToStringUni(line.Buffer, line.Length / 2) ?? "";
                return args.Contains("strata.py", StringComparison.OrdinalIgnoreCase) ||
                       args.Contains("main.py", StringComparison.OrdinalIgnoreCase) ||
                       Image(candidate.Name).StartsWith("strata", StringComparison.Ordinal)
                    ? args : "";
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { CloseHandle(process); }
    }

    internal static string StripExeSuffix(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
