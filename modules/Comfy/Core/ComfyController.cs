using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class ComfyController
{
    public const int DefaultPort = 8188;

    private readonly OpsPaths _paths;
    private readonly ISystemOps _sys;
    private readonly IProbeClient _probe;

    public ComfyController(
        OpsPaths paths,
        ISystemOps? sys = null,
        IProbeClient? probe = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _sys = sys ?? Win32SystemOps.Instance;
        _probe = probe ?? HttpProbeClient.Instance;
    }

    public static bool IsComfyProcess(ProcessSummary? proc)
    {
        if (proc == null || ProcessSnapshot.IsExcluded(proc.Name) || !ProcessSnapshot.IsPython(proc.Name)) return false;
        string line = proc.CommandLine;
        if (!line.Contains("main.py", StringComparison.OrdinalIgnoreCase)) return false;
        string script = ScriptArgument(line);
        if (!Path.GetFileName(script).Equals("main.py", StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(Path.GetFileName(Path.GetDirectoryName(script)), "ComfyUI", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(line, @"--(?:windows-standalone-build|disable-all-custom-nodes|extra-model-paths-config)(?=[""\s=]|$)");
    }

    private static string ScriptArgument(string line)
    {
        var match = Regex.Match(line, @"^\s*(?:""[^""]+""|\S+)(?:\s+""?-[sSEIBuOX]+""?)*\s+(?:""([^""]+)""|(\S+))",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
    }

    private static int RequestedPort(string commandLine)
    {
        var match = Regex.Match(commandLine, @"(?:^|\s)""?--port""?(?:\s+|=)""?(\d{1,5})(?=[""\s]|$)");
        return int.TryParse(match.Groups[1].Value, out int port) && PortRules.IsValid(port) ? port : DefaultPort;
    }

    // The command shell can host other tasks. Never inspect or end it. Record only
    // the direct worker launched here, with its start time to reject PID reuse.
    internal sealed record Ownership(int Pid, int ParentPid, int Port, string Started);
    private string InstanceFile => Path.Combine(_paths.ComfyStateDir, "comfy-instance.json");

    internal bool MatchesWorker(ProcessSummary? proc, Ownership? record, Func<int, string, bool> sameProcess)
    {
        if (proc is not { Pid: > 4, ParentPid: > 4 } || record == null ||
            record.Pid != proc.Pid || record.ParentPid != proc.ParentPid || record.Port != DefaultPort ||
            !IsComfyProcess(proc) || RequestedPort(proc.CommandLine) != record.Port) return false;
        try
        {
            var script = Path.GetFullPath(ScriptArgument(proc.CommandLine), _paths.ComfyHome);
            return (string.Equals(script, Path.Combine(_paths.ComfyHome, "main.py"), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(script, Path.Combine(_paths.ComfyHome, "ComfyUI", "main.py"), StringComparison.OrdinalIgnoreCase))
                && sameProcess(record.Pid, record.Started);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private Ownership? ReadOwnership(ProcessSummary? worker)
    {
        if (worker is not { Pid: > 4, ParentPid: > 4 } || !ProcessSnapshot.IsPython(worker.Name)) return null;
        try
        {
            // Read legacy records in place. New installs need no Strata directory.
            string path = File.Exists(InstanceFile) ? InstanceFile : Path.Combine(_paths.StateDir, "comfy-instance.json");
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > 1024) return null;
            var record = JsonSerializer.Deserialize<Ownership>(file);
            return record?.Pid == worker.Pid && record.ParentPid == worker.ParentPid &&
                record.Port == DefaultPort && ProcessStartTimes.Matches(worker.Pid, record.Started) ? record : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private Ownership? OwnedWorker(ProcessSummary? worker)
    {
        if (string.IsNullOrEmpty(worker?.CommandLine)) return null;
        var record = ReadOwnership(worker);
        return MatchesWorker(worker, record, ProcessStartTimes.Matches) ? record : null;
    }

    private bool RememberWorker(ProcessSummary worker, int launcherPid, int port)
    {
        if (worker.ParentPid != launcherPid || launcherPid <= 4 || !IsComfyProcess(worker)) return false;
        var record = new Ownership(worker.Pid, launcherPid, port, ProcessStartTimes.Read(worker.Pid));
        if (!MatchesWorker(worker, record, ProcessStartTimes.Matches)) return false;
        string temp = InstanceFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(_paths.ComfyStateDir);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(record));
            File.Move(temp, InstanceFile, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    // Cache misses, never the process list. A new PID on an old port gets its own check.
    private readonly Dictionary<(int Pid, int Port), long> retryAfter = new();
    // Only a hint for a read-only "queue unknown" row. Never cache a count or ownership.
    private readonly HashSet<(int Pid, int Port)> confirmed = new();

    private int? ProbeUnfamiliar(int pid, int port, bool force, ref int misses)
    {
        lock (retryAfter)
        {
            if (!force && (misses >= 2 || retryAfter.ContainsKey((pid, port)))) return null;
        }
        int? count = _probe.ComfyRemaining(port);
        lock (retryAfter)
        {
            if (count.HasValue) retryAfter.Remove((pid, port));
            else
            {
                misses++;
                retryAfter[(pid, port)] = Environment.TickCount64 + 30000;
            }
        }
        return count;
    }

    public ComfyStatusInfo GetStatus(int port = DefaultPort, bool force = false)
    {
        var ports = _sys.GetListeningTcpPorts();
        int ownerPid = ports.GetValueOrDefault(port);
        bool open = ownerPid > 0 || ((force || ports.Count == 0) && _probe.IsPortOpen(port, 100));
        var fallback = new ComfyStatusInfo { Port = port, Pid = ownerPid, PortOpen = open };
        var found = new List<ComfyStatusInfo>();
        var listeners = ports.Values.ToHashSet();
        var processes = _sys is Win32SystemOps
            ? ProcessSnapshot.SnapshotProcessEntries(listeners)
            : _sys.ListProcesses();
        int misses = 0;
        long now = Environment.TickCount64;
        lock (retryAfter)
        {
            foreach (var key in retryAfter.Keys)
                if (ports.GetValueOrDefault(key.Port) != key.Pid || retryAfter[key] <= now) retryAfter.Remove(key);
            confirmed.RemoveWhere(key => ports.GetValueOrDefault(key.Port) != key.Pid);
        }

        foreach (var p in processes)
        {
            bool primary = p.Pid == ownerPid && ownerPid > 0;
            if (p.Pid <= 4 || !listeners.Contains(p.Pid) || !ProcessSnapshot.IsComfyCandidate(p.Name)) continue;
            if (!primary && port != DefaultPort) continue;
            // External listeners (including Python on 8188) need no command line.
            if (primary && port == DefaultPort && _sys is Win32SystemOps && ReadOwnership(p) != null)
                p.CommandLine = ProcessSnapshot.ReadCandidateArguments(p);
            if (primary) fallback.Listener = p;
            if (LaunchGuard.IsStrata(p)) continue;

            bool known = IsComfyProcess(p);
            int expected = known ? RequestedPort(p.CommandLine) : port;
            bool hint = known || p.CommandLine.Contains("comfy", StringComparison.OrdinalIgnoreCase)
                || p.CommandLine.Contains("main.py", StringComparison.OrdinalIgnoreCase);
            ComfyStatusInfo? hit = null;
            foreach (var (listening, pid) in ports)
            {
                if (pid != p.Pid || (listening != port && port != DefaultPort)) continue;
                // On passive refresh stop after two misses on unnamed Python listeners.
                bool seen;
                lock (retryAfter) seen = confirmed.Contains((pid, listening));
                int? remaining = listening == port || hint || seen ? _probe.ComfyRemaining(listening)
                    : ProbeUnfamiliar(pid, listening, force, ref misses);
                if (remaining == null && !seen && !(known && listening == expected)) continue;
                if (remaining.HasValue) lock (retryAfter) confirmed.Add((pid, listening));
                hit = new ComfyStatusInfo { Port = listening, Pid = pid, PortOpen = true, Listener = p, Remaining = remaining };
                if (remaining.HasValue) break;
            }

            if (hit != null) found.Add(hit);
            else if (known && (port == DefaultPort || port == expected))
                found.Add(new ComfyStatusInfo { Port = expected, Pid = p.Pid, Listener = p });
        }

        // A venv shim can repeat its child's command line. Show the real worker once.
        if (found.Count > 1)
        {
            var parents = found.Select(s => s.Listener?.ParentPid).ToHashSet();
            found.RemoveAll(s => !s.PortOpen && parents.Contains(s.Pid));
        }
        if (found.Count == 0) return fallback;
        var best = found.Count == 1 ? found[0] : found.OrderByDescending(s => s.Remaining > 0)
            .ThenByDescending(s => s.Remaining == null).ThenByDescending(s => s.Port == port).ThenBy(s => s.Port).First();
        best.Instances = new (int Pid, int Port)[found.Count];
        best.Queues = new (int Pid, int Port, int? Remaining)[found.Count];
        for (int i = 0; i < found.Count; i++)
        {
            best.Instances[i] = (found[i].Pid, found[i].Port);
            best.Queues[i] = (found[i].Pid, found[i].Port, found[i].Remaining);
        }
        best.IsManagedComfy = best.Port == DefaultPort && best.PortOpen && OwnedWorker(best.Listener) != null;
        return best;
    }

    public ActionResult Start(Action<string>? log = null, int port = DefaultPort, int timeoutMs = 120000)
    {
        using var guard = LaunchGuard.TryEnter();
        if (guard == null) return Busy();
        if (timeoutMs <= 0) return ActionResult.Fail(SwitchExitCode.BadProfile, "ComfyUI 启动等待时间无效。");
        string launcher = _paths.ComfyLauncherPath;
        string workingDir = Path.GetDirectoryName(launcher) ?? _paths.ComfyHome;
        log?.Invoke($"检查 ComfyUI 启动条件：{launcher}");
        var check = CheckLaunch(port, null, restart: false, idempotent: true, out bool alreadyRunning);
        if (!check.Ok || alreadyRunning) return check;

        int launcherPid;
        try
        {
            launcherPid = _sys.LaunchDetachedProcess(new DetachedLaunchRequest
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = $"/d /v:off /s /c \"\"{launcher}\"\"",
                WorkingDirectory = workingDir,
                // Detached cmd needs valid handles for batch redirection (2>&1).
                NullStandardHandles = true,
                EnvironmentOverrides = new() { ["COMFY_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                BreakawayFromJob = true,
                CreateNoWindow = true,
                UseShellWindow = false
            });
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(SwitchExitCode.Error, $"启动 ComfyUI 失败: {ex.Message}");
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            bool exited = launcherPid > 0 && !_sys.IsProcessAlive(launcherPid);
            if (_probe.IsPortOpen(port))
            {
                int ownerPid = _sys.GetPortOwnerPid(port);
                var worker = _sys.ListProcesses().FirstOrDefault(p => p.Pid == ownerPid &&
                    p.ParentPid == launcherPid && ProcessSnapshot.IsPython(p.Name));
                if (worker != null && _sys is Win32SystemOps)
                    worker.CommandLine = ProcessSnapshot.ReadCandidateArguments(worker);
                if (worker == null || !IsComfyProcess(worker))
                    return ActionResult.Fail(SwitchExitCode.PortForeign, $"端口 :{port} 已监听，未确认是本次启动的 ComfyUI。");
                if (_probe.ComfyRemaining(port) is >= 0 && _sys.GetPortOwnerPid(port) == ownerPid)
                {
                    bool managed = RememberWorker(worker, launcherPid, port);
                    string label = managed ? "受管" : "缺少启动凭据，当前只读";
                    return ActionResult.Success($"ComfyUI 已启动 (:{port}, PID {ownerPid}，{label})", $"用时 {sw.Elapsed.TotalSeconds:F1}s");
                }
            }

            if (exited)
            {
                return ActionResult.Fail(
                    SwitchExitCode.StartTimeout,
                    $"ComfyUI 启动脚本提前退出 (PID {launcherPid})，:{port} 未监听");
            }

            Thread.Sleep(500);
        }

        return ActionResult.Fail(
            SwitchExitCode.StartTimeout,
            $"等待 ComfyUI 监听 :{port} 超时（{timeoutMs / 1000}s）");
    }

    public ActionResult Stop(Action<string>? log = null, int port = DefaultPort, int timeoutMs = 15000,
        int? expectedPid = null, string? expectedStarted = null)
    {
        using var guard = LaunchGuard.TryEnter();
        if (guard == null) return Busy();
        if (LaunchGuard.CheckManualOperation(_paths) is { } blocked) return blocked;
        var current = GetStatus(port, force: true);
        if ((expectedPid.HasValue && current.Pid != expectedPid) ||
            (expectedStarted != null && (expectedStarted.Length == 0 || ProcessStartTimes.Read(current.Pid) != expectedStarted)))
            return ActionResult.Fail(SwitchExitCode.PortForeign, "确认后 ComfyUI 实例已变化，未停止。");
        if (current.InstanceCount > 1)
            return ActionResult.Fail(SwitchExitCode.PortForeign, $"检测到 {current.InstanceCount} 个 ComfyUI 实例，只读，未停止");
        if (current.Detected && current.ReadOnly)
            return ActionResult.Fail(SwitchExitCode.PortForeign, $"ComfyUI :{current.Port} 为只读实例，未停止");
        if (current.Port != port || (current.Pid > 0 && !current.PortOpen)
            || (current.PortOpen && current.Remaining != 0))
            return ActionResult.Fail(SwitchExitCode.PortForeign, $"ComfyUI :{current.Port} {current.Summary}，未停止");
        int ownerPid = _sys.GetPortOwnerPid(port);
        bool portOpen = ownerPid > 0 || _probe.IsPortOpen(port);
        if (!portOpen)
        {
            return ActionResult.Success($"ComfyUI 未运行 (:{port} 无监听)");
        }

        ProcessSummary? proc = current.Listener;
        var owned = OwnedWorker(proc);
        if (proc == null || proc.Pid != ownerPid || current.Pid != ownerPid || owned == null || !current.Detected)
        {
            string who = proc != null ? $"{proc.Name} (PID {proc.Pid})" : $"PID {ownerPid}";
            return ActionResult.Fail(
                SwitchExitCode.PortForeign,
                $"端口 :{port} 被外部进程占用（{who}），拒绝强杀");
        }

        log?.Invoke($"停止已确认的 ComfyUI 服务进程 PID {ownerPid}…");
        if (LaunchGuard.CheckManualOperation(_paths) is { } changed) return changed;
        if (_probe.ComfyRemaining(port) != 0 || _sys.GetPortOwnerPid(port) != ownerPid)
            return ActionResult.Fail(SwitchExitCode.PortForeign, "ComfyUI 队列或端口归属已变化，未停止");
        if (_sys is not Win32SystemOps || !Win32SystemOps.StopComfyWorker(owned.Pid, owned.Started))
            return ActionResult.Fail(SwitchExitCode.PortForeign, "工作进程身份已变化或无权限，未停止。");

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (_sys.GetPortOwnerPid(port) <= 0 && !_probe.IsPortOpen(port))
            {
                return ActionResult.Success($"ComfyUI 已停止 (:{port} 已释放)", $"PID {ownerPid}");
            }

            Thread.Sleep(250);
        }

        return ActionResult.Fail(
            SwitchExitCode.Error,
            $"停止 ComfyUI 超时：端口 :{port} 仍在监听");
    }

    public ActionResult Restart(Action<string>? log = null, int port = DefaultPort,
        int? expectedPid = null, string? expectedStarted = null)
    {
        using var guard = LaunchGuard.TryEnter();
        if (guard == null) return Busy();
        var check = CheckLaunch(port, null, restart: true, idempotent: false, out _);
        if (!check.Ok) return check;
        ActionResult stopRes = Stop(log, port, expectedPid: expectedPid, expectedStarted: expectedStarted);
        if (!stopRes.Ok)
        {
            return stopRes;
        }

        return Start(log, port);
    }
}
