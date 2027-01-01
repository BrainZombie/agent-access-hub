using System.Runtime.InteropServices;
using System.Text;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

internal static class ProcessSnapshot
{
    private static string Image(string name) => StripExeSuffix(Path.GetFileName(name)).ToLowerInvariant();

    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private static ReadOnlySpan<char> Stem(ReadOnlySpan<char> part) =>
        part.EndsWith(".exe", IgnoreCase) ? part[..^4] : part;

    internal static bool IsExcluded(ReadOnlySpan<char> name)
    {
        if (name.Contains("antigravity", IgnoreCase)) return true;
        while (!name.IsEmpty)
        {
            int end = name.IndexOfAny('/', '\\');
            var part = end < 0 ? name : name[..end];
            if (Stem(part).Equals("agy", IgnoreCase) || part.StartsWith("agy-", IgnoreCase) ||
                part.StartsWith("agy_", IgnoreCase)) return true;
            if (end < 0) break;
            name = name[(end + 1)..];
        }
        return false;
    }

    private static bool Python(ReadOnlySpan<char> s) => s.Equals("python", IgnoreCase) ||
        s.Equals("python3", IgnoreCase) || s.Equals("pythonw", IgnoreCase);
    private static bool Comfy(ReadOnlySpan<char> s) => s.Equals("comfy", IgnoreCase) ||
        s.Equals("comfyui", IgnoreCase) || s.Equals("comfyui desktop", IgnoreCase);
    private static bool Strata(ReadOnlySpan<char> s) => s.Equals("strata", IgnoreCase) || s.StartsWith("strata-", IgnoreCase);
    private static bool Candidate(ReadOnlySpan<char> s) => Python(s) || Comfy(s) || Strata(s) ||
        s.Equals("node", IgnoreCase) || s.Equals("omp studio", IgnoreCase);
    internal static bool IsPython(string name) => Python(Stem(Path.GetFileName(name.AsSpan())));
    internal static bool IsComfyCandidate(string name) => !IsExcluded(name) &&
        (IsPython(name) || Comfy(Stem(Path.GetFileName(name.AsSpan()))));
    internal static bool IsStrataCandidate(string name) => !IsExcluded(name) &&
        (IsPython(name) || Strata(Stem(Path.GetFileName(name.AsSpan()))));
    internal static bool IsCandidate(string name) => !IsExcluded(name) && Candidate(Stem(Path.GetFileName(name.AsSpan())));

    // One empty scratch map per process. Concurrent scans never share a live map.
    private static Dictionary<int, int>? spareParents;

    internal static List<ProcessSummary> SnapshotProcessEntries(HashSet<int>? comfyListeners = null)
    {
        var parents = Interlocked.Exchange(ref spareParents, null) ?? new Dictionary<int, int>();
        try { return ReadEntries(parents, comfyListeners); }
        finally
        {
            if (parents.EnsureCapacity(0) <= 4096)
            {
                parents.Clear();
                Interlocked.CompareExchange(ref spareParents, parents, null);
            }
        }
    }

    // Toolhelp supplies names and parent links without opening the listed processes.
    // Filter candidate allocations only. Even non-listeners can be protected ancestors.
    private static unsafe List<ProcessSummary> ReadEntries(Dictionary<int, int> parents, HashSet<int>? comfyListeners)
    {
        var candidates = new List<ProcessSummary>();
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
                var name = end < 0 ? chars : chars[..end];
                parents[pid] = parent;
                if (IsExcluded(name)) excluded.Add(pid);
                else if (pid > 4 && (comfyListeners == null || comfyListeners.Contains(pid)) &&
                    Candidate(Stem(Path.GetFileName(name))))
                    candidates.Add(new ProcessSummary { Pid = pid, ParentPid = parent, Name = name.ToString() });
                entry.dwSize = (uint)sizeof(PROCESSENTRY32W);
            }
            while (Process32NextW(snap, ref entry));
        }
        finally { CloseHandle(snap); }

        if (excluded.Count != 0)
            candidates.RemoveAll(p => HasExcludedAncestor(p.Pid, parents, excluded));
        return candidates;
    }

    internal static bool HasExcludedAncestor(int pid, Dictionary<int, int> parents, HashSet<int> excluded)
    {
        // A chain has at most Count links, plus a possibly missing final parent.
        // PID reuse can create cycles. Bound the walk without a per-candidate set.
        for (int links = parents.Count; pid > 4 && links >= 0; links--)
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
