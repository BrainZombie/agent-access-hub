using System;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    private static readonly Regex ServeWordRegex = new(@"\bserve\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly OpsPaths _paths;
    private readonly ISystemOps _sys;
    private readonly IProbeClient _probe;
    private readonly PortProbe _ports;
    private readonly ProfileStore _store;

    public StrataController(OpsPaths paths, ISystemOps? sys = null, IProbeClient? probe = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _sys = sys ?? Win32SystemOps.Instance;
        _probe = probe ?? HttpProbeClient.Instance;
        _ports = new PortProbe(_sys, _probe);
        _store = new ProfileStore(_paths);
    }

    public ActionResult Switch(string idOrAlias, SwitchOptions? options = null, Action<string>? log = null)
    {
        var opt = options ?? new SwitchOptions();
        var sw = Stopwatch.StartNew();

        // 所有回显都走这一层：外部可控文本（profile id、异常消息）里的换行/控制字符在这里被抹平，
        // 无法让调用方一次收到多条物理日志行。
        Action<string>? safeLog = log == null ? null : raw => log!(LogManager.SanitizeLine(raw));

        void Emit(string stage, string msg)
        {
            safeLog?.Invoke($"[{sw.Elapsed.TotalSeconds,5:0.0}s] {stage,-10} {msg}");
        }

        // --port 是唯一的覆盖入口：在任何预检、锁或状态写入之前先校验它。
        if (opt.Port is int requestedPort && !PortRules.IsValid(requestedPort))
        {
            return ActionResult.Fail(
                SwitchExitCode.BadProfile,
                $"--port 无效: {requestedPort}（有效范围 {PortRules.Min}..{PortRules.Max}）");
        }

        // Stage 1: resolve
        ProfileRegistry reg;
        try
        {
            reg = _store.LoadRegistry();
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(SwitchExitCode.BadProfile, $"加载注册表失败: {ex.Message}");
        }

        var entry = _store.FindEntry(reg, idOrAlias);
        if (entry == null)
        {
            string available = string.Join(" / ", reg.Profiles.Select(p => p.Id));
            return ActionResult.Fail(
                SwitchExitCode.BadProfile,
                $"注册表里没有 profile '{idOrAlias}'",
                $"可选: {available}");
        }

        var resolved = _store.Resolve(entry);
        if (!resolved.Ready)
        {
            return ActionResult.Fail(
                SwitchExitCode.BadProfile,
                $"目标 profile '{entry.Id}' 未就绪: {resolved.Reason}");
        }

        int port = opt.Port ?? resolved.EffectivePort;
        if (!PortRules.IsValid(port))
        {
            return ActionResult.Fail(
                SwitchExitCode.BadProfile,
                $"端口无效: {port}（有效范围 {PortRules.Min}..{PortRules.Max}）",
                opt.Port.HasValue
                    ? "来源: --port"
                    : $"来源: profile '{entry.Id}' 的 profile_file / 注册表端口");
        }

        int timeoutSec = opt.TimeoutSec ?? entry.TimeoutSec;
        if (timeoutSec <= 0) timeoutSec = 120;
        double needRamGib = opt.MinRamGib ?? (opt.RelaxRam ? entry.RelaxRamGib : entry.MinRamGib);
        int needVramMib = opt.MinFreeVramMib ?? entry.MinFreeVramMib;
        int pollMs = opt.PollIntervalMs > 0 ? opt.PollIntervalMs : 700;
        if (!Directory.Exists(ResolveLaunchCwd(resolved)) || !double.IsFinite(needRamGib) ||
            needRamGib < 0 || needVramMib < 0 || entry.MinCommitAvailableGib is < 0)
            return ActionResult.Fail(SwitchExitCode.BadProfile, "档位工作目录或资源门槛无效，未执行启停。");

        if (!string.IsNullOrWhiteSpace(resolved.PortWarning))
        {
            Emit("port", resolved.PortWarning);
        }

        // check/dry 全程只读：不取锁、不写 active/last-failure、不启停进程。
        if (opt.CheckOnly || opt.DryRun)
        {
            return RunPreflightReport(reg, resolved, port, timeoutSec, needRamGib, needVramMib, opt, safeLog);
        }

        using var guard = LaunchGuard.TryEnter();
        if (guard == null)
            return ActionResult.Fail(SwitchExitCode.LockHeld, "另一个启动或资源调度操作正在进行，稍后重试。");
        // Stage 2: lock
        ActionResult? lockFailure;
        try
        {
            lockFailure = AcquireSwitchLock(opt, Emit);
        }
        catch
        {
            // A throwing log callback can abort lock acquisition only before ownership is recorded;
            // release defensively so no lock is left behind.
            ReleaseSwitchLock();
            throw;
        }

        if (lockFailure != null)
        {
            return lockFailure;
        }

        try
        {
            var transaction = new SwitchTransaction(
                this,
                reg,
                entry,
                resolved,
                port,
                timeoutSec,
                needRamGib,
                needVramMib,
                opt,
                pollMs,
                safeLog,
                Emit,
                sw);

            return transaction.Run();
        }
        finally
        {
            ReleaseSwitchLock();
        }
    }
}
