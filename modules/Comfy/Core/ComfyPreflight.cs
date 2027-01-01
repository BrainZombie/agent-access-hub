using System.Globalization;

namespace StrataOps.Core;

public sealed partial class ComfyController
{
    private static ActionResult Busy() => ActionResult.Fail(SwitchExitCode.LockHeld, "另一个启动或资源调度操作正在进行，稍后重试。");

    // Read-only, including when called by a compatibility wrapper inside Start.
    // A successful check authorizes no stop and makes no reservation.
    public ActionResult Preflight(int port = DefaultPort, int? strataPort = null) =>
        CheckLaunch(port, strataPort, restart: false, idempotent: false, out _);

    public ActionResult CheckScriptStart(int port, out bool alreadyRunning) =>
        CheckLaunch(port, null, restart: false, idempotent: true, out alreadyRunning);

    public ActionResult CheckLauncher() => CheckLauncher(out _, out _);

    public ActionResult CheckLauncher(out double? ram, out double? vram)
    {
        ram = vram = null;
        string launcher = _paths.ComfyLauncherPath;
        if (!Path.IsPathFullyQualified(launcher) || launcher.IndexOfAny(['%', '"', '\r', '\n']) >= 0 ||
            !(launcher.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || launcher.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)) ||
            !Directory.Exists(Path.GetDirectoryName(launcher)) || !File.Exists(launcher))
            return ActionResult.Fail(SwitchExitCode.Error, $"ComfyUI 启动脚本不存在或路径无效：{launcher}");
        try
        {
            using var file = File.Open(launcher, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length == 0) return ActionResult.Fail(SwitchExitCode.Error, "ComfyUI 启动脚本为空。");
            // Only impose the portable layout on a launcher that opts into it.
            Span<byte> header = stackalloc byte[1024];
            int n = file.ReadAtLeast(header, header.Length, false);
            int offset = header[..n].IndexOf("rem AgentAccessHub-Portable-v1"u8);
            if (offset >= 0)
            {
                if (!File.Exists(Path.Combine(_paths.ComfyHome, "python_embeded", "python.exe")) ||
                    !File.Exists(Path.Combine(_paths.ComfyHome, "ComfyUI", "main.py")))
                    return ActionResult.Fail(SwitchExitCode.Error, "便携版 ComfyUI 缺少 Python 或 main.py。");
                // This opt-in header declares script defaults before a restart can stop
                // an idle worker. Never interpret arbitrary batch commands or run the file.
                using var lines = new StringReader(System.Text.Encoding.UTF8.GetString(header[offset..n]));
                const string prefix = "set \"HUB_ROOT=";
                if (lines.ReadLine()?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not
                    ["rem", "AgentAccessHub-Portable-v1", var r, var v] ||
                    !int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out int gib) || gib < 1 ||
                    !int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int mib) || mib < 1 ||
                    lines.ReadLine() is not { } line || !line.StartsWith(prefix, StringComparison.Ordinal) ||
                    !line.EndsWith('"') || line.Length <= prefix.Length + 1)
                    return ActionResult.Fail(SwitchExitCode.Error, "便携启动器的预检配置无效。");
                string root = line[prefix.Length..^1];
                if (!Path.IsPathFullyQualified(root) || root.StartsWith('\\') || root.StartsWith('/') ||
                    !File.Exists(Path.Combine(root, "app", "tools", "Comfy", "ComfyCheck.exe")))
                    return ActionResult.Fail(SwitchExitCode.Error, "便携启动器缺少 ComfyCheck.exe，未执行启停。");
                ram = gib;
                vram = mib;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ActionResult.Fail(SwitchExitCode.Error, "ComfyUI 启动脚本不可读。");
        }
        return ActionResult.Success("ComfyUI 启动脚本可读。");
    }

    private ActionResult CheckLaunch(int port, int? strataPort, bool restart, bool idempotent, out bool alreadyRunning)
    {
        alreadyRunning = false;
        try
        {
            if (!PortRules.IsValid(port)) return ActionResult.Fail(SwitchExitCode.BadProfile, "ComfyUI 端口无效。");
            var current = GetStatus(port, force: true);
            if (current.Pid > 0 || current.PortOpen || _probe.IsPortOpen(port))
            {
                if (idempotent && current.Port == port && current.PortOpen && current.Detected && current.Remaining >= 0)
                {
                    alreadyRunning = true;
                    return ActionResult.Success($"ComfyUI 已在 :{current.Port} 运行，跳过启动");
                }
                if (!restart || current.Port != port || current.ReadOnly || current.Remaining != 0)
                    return ActionResult.Fail(SwitchExitCode.PortForeign, $"ComfyUI :{current.Port} {current.Summary}，未执行启停。");
            }
            var target = CheckLauncher(out var ram, out var vram);
            if (!target.Ok) return target;
            var conflict = LaunchGuard.CheckStrata(_paths, _sys, _probe, strataPort);
            if (conflict != null) return conflict;
            var budget = CheckBudget(ram, vram);
            if (!budget.Ok) return budget;
            if (!restart || !current.Detected)
            {
                var occupied = LaunchGuard.CheckComfy(_paths, _sys, _probe, port);
                if (occupied != null) return occupied;
            }
            return LaunchGuard.CheckStrata(_paths, _sys, _probe, strataPort) ?? budget;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ActionResult.Fail(SwitchExitCode.Error, $"ComfyUI 预检无法确认状态，未执行启停（{ex.GetType().Name}）。");
        }
    }

    private static double Minimum(string name, string? legacy, double fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (value == null && legacy != null) value = Environment.GetEnvironmentVariable(legacy);
        if (value == null) return fallback;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) &&
               double.IsFinite(n) && n > 0 ? n : double.NaN;
    }

    // A startup margin only. It does not predict a submitted workflow's peak.
    public ActionResult CheckBudget() => CheckBudget(null, null);

    private ActionResult CheckBudget(double? defaultRam, double? defaultVram)
    {
        var mem = _sys.GetMemoryInfo();
        double ram = Minimum("AGENTHUB_COMFY_MIN_RAM_GIB", "COMFY_MIN_FREE_RAM_GIB", defaultRam ?? mem.TotalGib * 0.1);
        double commit = Minimum("AGENTHUB_COMFY_MIN_COMMIT_GIB", null, ram);
        if (ram <= 0 || commit <= 0) return ActionResult.Fail(SwitchExitCode.LowRam, "无法确认物理内存或系统提交余量。");
        var insufficient = LaunchGuard.CheckMemory(mem, ram, commit);
        if (insufficient != null) return insufficient;
        var gpu = _probe.QueryNvidiaSmiVram();
        if (gpu == null || !LaunchGuard.ValidVram(gpu))
            return ActionResult.Fail(SwitchExitCode.LowVram, "无法确认可用显存，请检查 NVIDIA 驱动和 nvidia-smi。");
        double vram = Minimum("AGENTHUB_COMFY_MIN_VRAM_MIB", "COMFY_MIN_FREE_VRAM_MIB", defaultVram ?? gpu.TotalMib * 0.1);
        if (!double.IsFinite(vram)) return ActionResult.Fail(SwitchExitCode.BadProfile, "ComfyUI 显存门槛无效。");
        if (gpu.FreeMib < vram)
            return ActionResult.Fail(SwitchExitCode.LowVram, $"可用显存 {gpu.FreeMib:0} MiB 不足，要求 {vram:0} MiB。");
        return ActionResult.Success("ComfyUI 启动预检通过。",
            $"可用/要求：RAM {mem.AvailableGib:0.##}/{ram:0.##} GiB，提交 {mem.CommitAvailableGib:0.##}/{commit:0.##} GiB，显存 {gpu.FreeMib:0}/{vram:0} MiB。");
    }
}
