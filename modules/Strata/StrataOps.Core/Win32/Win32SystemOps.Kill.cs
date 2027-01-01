using System.ComponentModel;
using System.Diagnostics;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps
{
    internal static bool StopComfyWorker(ComfyController.Ownership owned)
    {
        try
        {
            if (owned.Pid <= 4 || owned.Pid == Environment.ProcessId) return false;
            using var process = Process.GetProcessById(owned.Pid);
            // Pin the original process object while rechecking its creation time.
            _ = process.SafeHandle;
            if (!ProcessSnapshot.IsPython(process.ProcessName) ||
                process.StartTime.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture) != owned.Started)
                return false;
            process.Kill(entireProcessTree: false);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public List<int> KillProcessTree(int rootPid, Action<string>? log = null)
    {
        var killed = new List<int>();
        if (rootPid <= 0)
        {
            return killed;
        }

        var entries = ProcessSnapshot.SnapshotProcessEntries();
        if (!entries.Any(e => e.Pid == rootPid)) return killed;
        var childrenByParent = new Dictionary<int, List<int>>();
        foreach (var e in entries)
        {
            if (!childrenByParent.TryGetValue(e.ParentPid, out var list))
            {
                list = new List<int>();
                childrenByParent[e.ParentPid] = list;
            }
            list.Add(e.Pid);
        }

        var order = new List<int>();
        var visited = new HashSet<int> { rootPid };
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);

        while (queue.Count > 0)
        {
            int current = queue.Dequeue();
            order.Add(current);
            if (childrenByParent.TryGetValue(current, out var children))
            {
                foreach (int child in children)
                {
                    if (child > 0 && visited.Add(child))
                    {
                        queue.Enqueue(child);
                    }
                }
            }
        }

        // Post-order: deepest descendants first, then rootPid
        for (int i = order.Count - 1; i >= 0; i--)
        {
            int pid = order[i];
            if (pid == Environment.ProcessId)
            {
                continue;
            }

            if (TryKillPid(pid, log, entries.First(e => e.Pid == pid).Name))
            {
                killed.Add(pid);
            }
        }

        return killed;
    }

    // Legacy API surface only. A name or a pattern is never ownership evidence.
    public List<int> KillProcessesByName(string processNameWithoutExe, Action<string>? log = null)
        => throw new NotSupportedException("按名称批量停止已禁用。");

    public List<int> KillProcessesByCommandLine(string regexPattern, Action<string>? log = null)
        => throw new NotSupportedException("按命令行批量停止已禁用。");

    private static bool TryKillPid(int pid, Action<string>? log, string name)
    {
        try
        {
            if (!ProcessSnapshot.IsCandidate(name)) return false;
            using var proc = Process.GetProcessById(pid);
            if (!string.Equals(proc.ProcessName, ProcessSnapshot.StripExeSuffix(name), StringComparison.OrdinalIgnoreCase))
                return false;
            proc.Kill();
            log?.Invoke(string.IsNullOrEmpty(name) ? $"  已结束 pid {pid}" : $"  已结束 {name} pid {pid}");
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception ex)
        {
            log?.Invoke($"  结束 pid {pid} 失败: {ex.Message}");
            return false;
        }
    }
}
