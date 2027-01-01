using System.ComponentModel;
using System.Runtime.InteropServices;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps : ISystemOps
{
    public static Win32SystemOps Instance { get; } = new();

    private const double BytesPerGib = 1024.0 * 1024.0 * 1024.0;

    public MemoryInfo GetMemoryInfo()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalMemoryStatusEx failed.");
        }

        ulong used = mem.ullTotalPhys >= mem.ullAvailPhys ? mem.ullTotalPhys - mem.ullAvailPhys : 0;

        // Commit charge comes from the same call: ullAvailPageFile is "how much more can still be
        // committed" (RAM + page file headroom), which is exactly what a 40 GiB-private engine needs
        // before it starts. A zero total means the field was not filled in; it is reported as -1 so the
        // gates fail closed instead of reading "0 GiB available" as a valid measurement.
        double commitLimit = mem.ullTotalPageFile / BytesPerGib;
        double commitAvailable = mem.ullAvailPageFile / BytesPerGib;
        double commitUsed = commitLimit - commitAvailable;

        return new MemoryInfo
        {
            TotalGib = mem.ullTotalPhys / BytesPerGib,
            AvailableGib = mem.ullAvailPhys / BytesPerGib,
            UsedGib = used / BytesPerGib,
            MemoryLoadPct = mem.dwMemoryLoad,
            CommitLimitGib = commitLimit > 0 ? commitLimit : -1.0,
            CommitAvailableGib = commitLimit > 0 ? commitAvailable : -1.0,
            CommitUsedGib = commitLimit > 0 ? commitUsed : -1.0
        };
    }

    public Dictionary<int, int> GetListeningTcpPorts()
    {
        return TcpPortTable.ReadAll();
    }

    public int GetPortOwnerPid(int port)
    {
        if (port <= 0)
        {
            return 0;
        }

        return GetListeningTcpPorts().TryGetValue(port, out int pid) ? pid : 0;
    }

    public ProcessSummary? GetProcessInfo(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        foreach (var raw in ProcessSnapshot.SnapshotProcessEntries())
        {
            if (raw.Pid == pid)
            {
                if (ProcessSnapshot.IsStrataCandidate(raw.Name))
                    raw.CommandLine = ProcessSnapshot.ReadCandidateArguments(raw);
                return raw;
            }
        }

        return null;
    }

    public List<ProcessSummary> ListProcesses() => ProcessSnapshot.SnapshotProcessEntries();

    public bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        nint hProc = OpenProcess(ProcessQueryLimitedInformation | Synchronize, false, (uint)pid);
        if (hProc != nint.Zero)
        {
            try
            {
                return WaitForSingleObject(hProc, 0) == WaitTimeout;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        int err = Marshal.GetLastWin32Error();
        if (err == ErrorAccessDenied)
        {
            hProc = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
            if (hProc != nint.Zero)
            {
                try
                {
                    return GetExitCodeProcess(hProc, out uint code) && code == StillActive;
                }
                finally
                {
                    CloseHandle(hProc);
                }
            }

            return Marshal.GetLastWin32Error() == ErrorAccessDenied;
        }

        return false;
    }

    public int CountProcessesByName(string processNameWithoutExe)
    {
        if (string.IsNullOrWhiteSpace(processNameWithoutExe))
        {
            return 0;
        }

        string target = ProcessSnapshot.StripExeSuffix(processNameWithoutExe.Trim());
        int count = 0;
        foreach (var p in ProcessSnapshot.SnapshotProcessEntries())
        {
            if (string.Equals(ProcessSnapshot.StripExeSuffix(p.Name), target, StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }
        return count;
    }
}
