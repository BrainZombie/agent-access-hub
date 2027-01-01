using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using StrataOps.Core;

namespace AIHub.Coordination;

public static partial class ResourcePlanner
{
    private static string? Identity(Observation o, int pid, int port, string? before)
    {
        if (pid <= 4 || Win32SystemOps.Instance.GetPortOwnerPid(port) != pid)
        {
            o.Missing.Add($"端口 {port} 的监听进程发生变化或无法核实。");
            return null;
        }
        string after = ProcessStartTimes.Read(pid);
        if (after.Length > 0 && before == after) return after;
        var handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, (uint)pid);
        bool denied = handle == 0 && Marshal.GetLastWin32Error() == NativeMethods.ErrorAccessDenied;
        if (handle != 0) NativeMethods.CloseHandle(handle);
        o.Missing.Add(denied ? $"权限不足，无法读取进程 PID {pid} 的身份。"
            : $"PID {pid} 的创建时间不可读或发生变化，需重新预演。");
        return null;
    }

    private static void ObserveComfy(Observation o, ComfyController controller)
    {
        var sys = Win32SystemOps.Instance;
        var ports = sys.GetListeningTcpPorts();
        if (ports.Count == 0) o.Missing.Add("监听表为空，无法排除临时端口。");
        var starts = ProcessSnapshot.SnapshotProcessEntries(ports.Values.ToHashSet())
            .Where(p => ProcessSnapshot.IsComfyCandidate(p.Name))
            .ToDictionary(p => p.Pid, p => ProcessStartTimes.Read(p.Pid));
        var status = controller.GetStatus(force: true);
        foreach (var (pid, port, remaining) in status.Queues)
        {
            string? started = Identity(o, pid, port, starts.GetValueOrDefault(pid));
            bool managed = started != null && status.IsManagedComfy && pid == status.Pid && port == status.Port;
            o.Comfy.Add(new(pid, port, started == null ? null : remaining, managed, started));
        }
        if (o.Comfy.All(c => c.Port != ComfyController.DefaultPort) &&
            (ports.ContainsKey(ComfyController.DefaultPort) || !status.Detected && status.PortOpen))
            o.Missing.Add($"ComfyUI 默认端口 {ComfyController.DefaultPort} 已占用，未确认服务或队列。");
    }

    private static void ObserveStrata(Observation o, OpsPaths paths, ProfileRegistry? registry,
        ProfileStore store, ResolvedProfile? selected)
    {
        var sys = Win32SystemOps.Instance;
        var client = HttpProbeClient.Instance;
        var controller = new StrataController(paths);
        var active = store.ReadActiveState();
        var ports = new HashSet<int> { PortRules.Default };
        if (Exists(paths.ActiveStatePath) && (active == null || !PortRules.IsValid(active.Port)))
            o.Missing.Add("Strata 运行记录不可读或端口无效。");
        if (active != null && PortRules.IsValid(active.Port)) ports.Add(active.Port);
        if (selected != null && PortRules.IsValid(selected.EffectivePort)) ports.Add(selected.EffectivePort);
        string? configured = Environment.GetEnvironmentVariable("AGENTHUB_STRATA_PORT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (int.TryParse(configured, out int n) && PortRules.IsValid(n)) ports.Add(n);
            else o.Missing.Add("AGENTHUB_STRATA_PORT 端口无效。");
        }

        var listeners = sys.GetListeningTcpPorts();
        foreach (var port in ports)
        {
            int pid = listeners.GetValueOrDefault(port);
            if (pid == 0 && !client.IsPortOpen(port, 100)) continue;
            string before = ProcessStartTimes.Read(pid);
            var proc = sys.GetProcessInfo(pid);
            if (proc == null || !ProcessSnapshot.IsStrataCandidate(proc.Name))
            {
                o.Missing.Add($"Strata 端口 {port} 已被占用，无法确认服务归属。");
                continue;
            }
            var health = client.GetHealth(port, 900);
            var status = client.GetStatus(port, 900);
            string? started = Identity(o, pid, port, before);
            if (active?.Pid == pid && proc.CommandLine.Length == 0)
                o.Missing.Add($"Strata PID {pid} 启动参数不可见，请检查权限或进程身份。");
            bool managed = started != null && registry != null && controller.IsManagedStrataProcess(proc, registry);
            if (health == null && status == null && !managed)
            {
                o.Missing.Add($"端口 {port} 的 Strata 接口无响应或版本不兼容。");
                continue;
            }
            o.Strata.Add(CrossCheck(proc, port, started, health, status, managed ? registry : null));
        }

        // Catch launching workers and custom ports whose HTTP endpoint did not respond.
        // The platform filter only returns service-shaped arguments, never stored in the report.
        foreach (var p in sys.ListProcesses())
        {
            if (o.Strata.Any(s => s.Pid == p.Pid) || o.Comfy.Any(c => c.Pid == p.Pid)) continue;
            if (ProcessSnapshot.IsPython(p.Name)) p.CommandLine = ProcessSnapshot.ReadCandidateArguments(p);
            if (LaunchGuard.IsStrata(p) && o.Strata.All(s => s.Pid != p.ParentPid))
                o.Missing.Add($"另有 Strata 候选进程 PID {p.Pid}，未确认监听和忙闲。");
            if (ComfyController.IsComfyProcess(p) || !ProcessSnapshot.IsPython(p.Name) && ProcessSnapshot.IsComfyCandidate(p.Name))
            {
                int[] bindings = listeners.Where(pair => pair.Value == p.Pid).Select(pair => pair.Key).Take(2).ToArray();
                if (bindings.Length == 1) o.Comfy.Add(new(p.Pid, bindings[0], null, false, null));
                else o.Missing.Add($"发现 ComfyUI 候选进程 PID {p.Pid}，未核实端口或正在启动。");
            }
        }
    }

    internal static StrataSample CrossCheck(ProcessSummary proc, int port, string? started, StrataHealth? health,
        StrataStatusInfo? status, ProfileRegistry? managedRegistry)
    {
        var model = status?.Model ?? health?.Model;
        int? ctx = status?.NativeContext ?? health?.MaxContext;
        bool consistent = started != null && health != null && status != null && health.Loaded == status.Loaded &&
            !string.IsNullOrWhiteSpace(model) && health.Model == status.Model &&
            (health.MaxContext == null || status.NativeContext == null || health.MaxContext == status.NativeContext);
        // Neither a model-name match nor a path prefix proves which profile was launched.
        ProfileEntry? profile = null;
        if (managedRegistry != null && consistent && ctx > 0)
        {
            var args = Regex.Matches(proc.CommandLine, @"(?:^|\s)""?--profile""?(?:\s+|=)(?:""([^""]+)""|(\S+))(?=\s|$)",
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            if (args.Count == 1)
            {
                var arg = args[0].Groups;
                string path = (arg[1].Success ? arg[1].Value : arg[2].Value).Replace('/', '\\');
                var matches = managedRegistry.Profiles.Where(e => e.ModelName == model && e.MaxContext == ctx &&
                    path.Equals(e.ProfileFile, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches.Length == 1) profile = matches[0];
            }
        }
        return new(proc.Pid, port, status?.Loaded ?? health?.Loaded, model == null ? null : Display(model),
            ctx, started == null ? null : status?.InFlight, consistent, profile != null,
            profile == null ? null : Display(profile.Id), started);
    }
}
