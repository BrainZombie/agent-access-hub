using System.Text.Json;

namespace StrataOps.Core;

// The shared Windows mutex serializes launches and dedicated coordination.
public sealed class LaunchGuard : IDisposable
{
    public const string MutexName = @"Global\strata-ops.gpu-lease";
    public static string PairName => FenceName == MutexName ? @"Global\AgentAccessHub.ManagedPair.1" : FenceName + "-pair";
    public static bool DedicatedPairActive()
    {
        try
        {
            if (!Mutex.TryOpenExisting(PairName,out var fence)) return false;
            fence.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }
    internal static string FenceName { get; set; } = MutexName;
    private readonly Mutex mutex;
    private LaunchGuard(Mutex mutex) => this.mutex = mutex;

    public static LaunchGuard? TryEnter()
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, FenceName);
            if (mutex.WaitOne(0)) return new(mutex);
        }
        catch (AbandonedMutexException) { return new(mutex!); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
        mutex?.Dispose();
        return null;
    }

    public void Dispose()
    {
        mutex.ReleaseMutex();
        mutex.Dispose();
    }

    public static bool IsStrata(ProcessSummary process) =>
        ProcessSnapshot.IsStrataCandidate(process.Name) &&
        (!ProcessSnapshot.IsPython(process.Name) ||
         (process.CommandLine.Contains("strata.py", StringComparison.OrdinalIgnoreCase) &&
          process.CommandLine.Contains("serve", StringComparison.OrdinalIgnoreCase)));

    // Only pending launches do the additional identity checks. Passive monitoring
    // keeps its existing cache, query limits and no-command-line fast path.
    private static IEnumerable<ProcessSummary> Candidates(ISystemOps sys)
    {
        foreach (var p in sys.ListProcesses())
        {
            if (p.Pid <= 4 || !(ProcessSnapshot.IsComfyCandidate(p.Name) || ProcessSnapshot.IsStrataCandidate(p.Name)))
                continue;
            if (sys is Win32SystemOps && ProcessSnapshot.IsPython(p.Name))
                p.CommandLine = ProcessSnapshot.ReadCandidateArguments(p);
            yield return p;
        }
    }

    public static bool AdditionalService(ISystemOps sys,int strataPid,int comfyPid) =>
        Candidates(sys).Any(p=>p.Pid!=strataPid && p.Pid!=comfyPid && p.ParentPid!=strataPid &&
            (IsStrata(p) || (ProcessSnapshot.IsComfyCandidate(p.Name) && (!ProcessSnapshot.IsPython(p.Name) ||
                p.CommandLine.Contains("main.py",StringComparison.OrdinalIgnoreCase) &&
                p.CommandLine.Contains("comfy",StringComparison.OrdinalIgnoreCase)))));

    public static ActionResult? CheckManualOperation(OpsPaths paths, bool strataManagesLock = false)
    {
        if (DedicatedPairActive())
            return ActionResult.Fail(SwitchExitCode.LockHeld, "专用协作正在运行，请在资源调度页操作。");
        var reservation = strataManagesLock ? ExternalReservation.Inspect(paths.StateDir) : ExternalReservation.Inspect(paths);
        return reservation == null ? null : ActionResult.Fail(SwitchExitCode.LockHeld, reservation.Reason);
    }

    public static ActionResult? CheckStrata(OpsPaths paths, ISystemOps sys, IProbeClient probe, int? requestedPort = null)
    {
        if (CheckManualOperation(paths) is { } blocked) return blocked;
        var ports = new HashSet<int> { PortRules.Default };
        string? configured = Environment.GetEnvironmentVariable("AGENTHUB_STRATA_PORT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!int.TryParse(configured, out int configuredPort) || !PortRules.IsValid(configuredPort))
                return ActionResult.Fail(SwitchExitCode.BadProfile, "AGENTHUB_STRATA_PORT 端口无效。");
            ports.Add(configuredPort);
        }
        if (requestedPort.HasValue) ports.Add(requestedPort.Value);
        try
        {
            using var file = File.Open(paths.ActiveStatePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var doc = JsonDocument.Parse(file);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return ActionResult.Fail(SwitchExitCode.PortForeign, "Strata 运行记录格式异常，无法确认端口。");
            if (doc.RootElement.TryGetProperty("port", out var port))
            {
                if (port.ValueKind != JsonValueKind.Number || !port.TryGetInt32(out int n) || !PortRules.IsValid(n))
                    return ActionResult.Fail(SwitchExitCode.PortForeign, "Strata 运行记录端口无效。");
                ports.Add(n);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return ActionResult.Fail(SwitchExitCode.PortForeign, "Strata 运行记录不可读，无法确认端口。");
        }

        foreach (int port in ports)
        {
            if (!PortRules.IsValid(port)) return ActionResult.Fail(SwitchExitCode.BadProfile, "Strata 端口无效。");
            int pid = sys.GetPortOwnerPid(port);
            if (pid == 0 && !probe.IsPortOpen(port)) continue;
            var owner = pid > 4 ? sys.GetProcessInfo(pid) : null;
            if (owner == null || !ProcessSnapshot.IsStrataCandidate(owner.Name))
                return ActionResult.Fail(SwitchExitCode.PortForeign, $"Strata 端口 :{port} 被占用，无法确认归属。");
            var health = probe.GetHealth(port);
            var status = probe.GetStatus(port);
            string why = status?.InFlight > 0 ? $"有 {status.InFlight} 个在途请求"
                : health is { Loaded: true } && status is { Loaded: true, InFlight: 0 } &&
                  !string.IsNullOrWhiteSpace(status.Model) && health.Model == status.Model
                    ? "仍驻留，尚未确认让路" : "状态未知、正在加载或尚未让路";
            var result = ActionResult.Fail(SwitchExitCode.PortForeign, $"Strata :{port} {why}，未启动竞争任务。");
            result.WaitForStrata = status?.InFlight > 0;
            return result;
        }
        return Candidates(sys).Any(IsStrata)
            ? ActionResult.Fail(SwitchExitCode.PortForeign, "发现 Strata 进程，尚未确认让路。") : null;
    }

    public static ActionResult? CheckComfy(OpsPaths paths, ISystemOps sys, IProbeClient probe, int port = 8188)
    {
        if (CheckManualOperation(paths, strataManagesLock: true) is { } blocked) return blocked;
        var ports = sys.GetListeningTcpPorts();
        if (ports.ContainsKey(port) || sys.GetPortOwnerPid(port) != 0 || probe.IsPortOpen(port))
            return ActionResult.Fail(SwitchExitCode.PortForeign, $"ComfyUI 端口 :{port} 仍在监听或归属未知，未确认让路。");
        foreach (var p in Candidates(sys))
        {
            if (IsStrata(p) || !ProcessSnapshot.IsComfyCandidate(p.Name)) continue;
            bool known = !ProcessSnapshot.IsPython(p.Name) ||
                (p.CommandLine.Contains("main.py", StringComparison.OrdinalIgnoreCase) &&
                 (p.CommandLine.Contains("comfy", StringComparison.OrdinalIgnoreCase) ||
                  p.CommandLine.Contains("--windows-standalone-build", StringComparison.OrdinalIgnoreCase) ||
                  p.CommandLine.Contains("--disable-all-custom-nodes", StringComparison.OrdinalIgnoreCase) ||
                  p.CommandLine.Contains("--extra-model-paths-config", StringComparison.OrdinalIgnoreCase)));
            if (known)
                return ActionResult.Fail(SwitchExitCode.PortForeign, $"ComfyUI 进程 PID {p.Pid} 尚未让路或正在启动。");
            foreach (var pair in ports)
                if (pair.Value == p.Pid && probe.ComfyRemaining(pair.Key) is int count)
                    return ActionResult.Fail(SwitchExitCode.PortForeign, $"ComfyUI :{pair.Key} 未完成 {count} 项，尚未确认让路。");
        }
        return null;
    }

    public static ActionResult? CheckMemory(MemoryInfo mem, double ram, double commit)
    {
        if (!double.IsFinite(ram) || !double.IsFinite(commit) || ram < 0 || commit < 0)
            return ActionResult.Fail(SwitchExitCode.BadProfile, "内存门槛无效。");
        if (!double.IsFinite(mem.AvailableGib) || mem.AvailableGib <= 0 || mem.AvailableGib < ram)
            return ActionResult.Fail(SwitchExitCode.LowRam, $"可用 RAM 不足或未知（{mem.AvailableGib:0.##} GiB，要求 {ram:0.##} GiB）。");
        if (!double.IsFinite(mem.CommitAvailableGib) || mem.CommitAvailableGib <= 0 || mem.CommitAvailableGib < commit)
            return ActionResult.Fail(SwitchExitCode.LowRam, $"系统提交余量不足或未知（{mem.CommitAvailableGib:0.##} GiB，要求 {commit:0.##} GiB）。");
        return null;
    }

    public static bool ValidVram(VramInfo? gpu) => gpu != null && double.IsFinite(gpu.FreeMib) &&
        double.IsFinite(gpu.TotalMib) && gpu.TotalMib > 0 && gpu.FreeMib >= 0 && gpu.FreeMib <= gpu.TotalMib;
}
