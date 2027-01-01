using System.Globalization;
using System.Text.RegularExpressions;

namespace StrataOps.Core;

public sealed partial class GpuLeaseArbiter
{
    private const string ComfyLaunchKey = "comfyui_launch";
    private const string ComfyStartKey = "comfyui_start_command";
    private const string ComfyEnvKey = "comfyui_env_file";

    /// <summary>
    /// Ends the side that is NOT the new holder, in two stages.
    /// </summary>
    /// <remarks>
    /// Stage 1 is a cooperative request: CTRL_BREAK to the recorded console group for ComfyUI (its
    /// python server handles it as a normal shutdown) or, for the engine, nothing at all — the engine
    /// records a conversation cache and is expected to be stopped through its own path. Stage 2 is the
    /// kill-on-close job: after the grace window, whatever is still alive inside the job is terminated
    /// as a tree. A single pid is never killed, because the process holding VRAM is the engine child
    /// under the server, not the pid a port table reports.
    /// </remarks>
    private GpuLeaseResult? ReclaimOtherSide(GpuLeaseSession session, string newHolder, int? explicitTargetPid, GpuLeaseResult result)
    {
        string other = newHolder == HolderStrata ? HolderComfy : HolderStrata;

        if (explicitTargetPid is int explicitPid && explicitPid > 0)
        {
            return ReclaimPidByJob(session, explicitPid, newHolder, result);
        }

        if (other == HolderStrata)
        {
            return ReclaimStrata(session, result);
        }

        return ReclaimComfy(session, result);
    }

    private GpuLeaseResult? ReclaimPidByJob(GpuLeaseSession session, int pid, string newHolder, GpuLeaseResult result)
    {
        string other = newHolder == HolderStrata ? HolderComfy : HolderStrata;
        if (other == HolderStrata && !new StrataController(_paths, _sys, _probe).CanStopListener(_settings.StrataPort, pid))
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Blocked, "未确认 Strata 进程归属或空闲状态，未回收。");
        if (other == HolderComfy && !CanReclaimComfy(pid))
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Blocked, "未确认 ComfyUI 为唯一受管且空闲的实例，未回收。");
        var proc = _sys.GetProcessInfo(pid);
        result.Step("reclaim", GpuLeaseStepStatus.Info, $"按 pid 结束 {other} 进程树 pid={pid}（{proc?.Name ?? "?"}）");

        if (!session.ClaimTarget(_jobs, pid))
        {
            // Still take it down, but say plainly that it is outside this lease's job.
            result.Step("reclaim", GpuLeaseStepStatus.Info, $"pid={pid} 无法加入本租约作业，退回进程树结束");
            _sys.KillProcessTree(pid, m => result.Step("reclaim", GpuLeaseStepStatus.Info, m));
        }
        else
        {
            // Cooperative first, then the job; the grace window is measured, not assumed.
            Win32SystemOps.TryRequestCooperativeStop(pid);
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, _settings.GraceSeconds));
            while (DateTime.UtcNow < deadline && _sys.IsProcessAlive(pid))
            {
                Thread.Sleep(150);
            }

            result.Step(
                "reclaim",
                GpuLeaseStepStatus.Info,
                _sys.IsProcessAlive(pid)
                    ? $"宽限 {_settings.GraceSeconds}s 内未退出，Job 整树硬杀"
                    : $"协作退出成功（宽限 {_settings.GraceSeconds}s 内）");

            session.KillJobTree(_jobs);
        }

        int comfyPort = _settings.ComfyPort;
        int strataPort = _settings.StrataPort;
        int targetPort = newHolder == HolderStrata ? comfyPort : strataPort;
        var closed = DateTime.UtcNow.AddSeconds(Math.Max(5, _settings.ReclaimTimeoutSeconds));
        while (DateTime.UtcNow < closed)
        {
            if (_sys.GetPortOwnerPid(targetPort) <= 0 && !_sys.IsProcessAlive(pid))
            {
                result.Step("reclaim", GpuLeaseStepStatus.Ok, $":{targetPort} 已释放，pid={pid} 已退出");
                return null;
            }

            Thread.Sleep(_settings.PollMs);
        }

        var smoke = CudaSmokeProbe.Run();
        string verdict = $"CUDA 烟测 {smoke.Verdict}：{smoke.Output}";
        MarkFaultedOther(newHolder, $"回收 pid={pid} 超时（{_settings.ReclaimTimeoutSeconds}s）", verdict);
        return GpuLeaseResult.Fail(
            GpuLeaseExitCode.LeaseFaulted,
            $"回收 pid={pid} 超时，{other} 未在 {_settings.ReclaimTimeoutSeconds}s 内让出 :{targetPort}；已转显式故障态，不授予",
            verdict);
    }

    /// <summary>
    /// The engine side is stopped through <see cref="StrataController.Stop"/>, which refuses foreign
    /// listeners and takes the same switch lock a manual switch takes. That is deliberate: the lease
    /// must not become a second, weaker way to kill whatever happens to sit on :8080.
    /// </summary>
    private GpuLeaseResult? ReclaimStrata(GpuLeaseSession session, GpuLeaseResult result)
    {
        int port = _settings.StrataPort;
        int owner = _sys.GetPortOwnerPid(port);
        if (owner <= 0)
        {
            result.Step("reclaim", GpuLeaseStepStatus.Ok, $":{port} 无监听，strata 无需回收");
            return null;
        }

        var controller = new StrataController(_paths, _sys, _probe);
        var stop = controller.Stop(port, m => result.Step("reclaim", GpuLeaseStepStatus.Info, m));

        if (!stop.Ok && stop.ExitCode == (int)SwitchExitCode.PortForeign)
        {
            return GpuLeaseResult.Fail(
                GpuLeaseExitCode.Blocked,
                $":{port} 被非托管进程占用（pid={owner}），租约不接管外来进程",
                stop.Message);
        }

        int after = _sys.GetPortOwnerPid(port);
        if (after <= 0)
        {
            result.Step("reclaim", GpuLeaseStepStatus.Ok, $"strata 已停止，:{port} 已释放");
            return null;
        }

        var smoke = CudaSmokeProbe.Run();
        string verdict = $"CUDA 烟测 {smoke.Verdict}：{smoke.Output}";
        MarkFaultedOther(HolderStrata, $"停止 strata 后 :{port} 仍被 pid={after} 占用", verdict);
        return GpuLeaseResult.Fail(
            GpuLeaseExitCode.LeaseFaulted,
            $"回收 strata 超时（仍被 pid={after} 占用 :{port}），已转显式故障态，不授予",
            verdict);
    }

    /// <summary>
    /// Reclaim only a single idle instance launched by the configured wrapper.
    /// </summary>
    private bool CanReclaimComfy(int pid)
    {
        var status = new ComfyController(_paths, _sys, _probe).GetStatus(_settings.ComfyPort, force: true);
        return status.Pid == pid && status.PortOpen && !status.ReadOnly && status.Remaining == 0 &&
            _sys.GetPortOwnerPid(_settings.ComfyPort) == pid && _probe.ComfyRemaining(_settings.ComfyPort) == 0;
    }

    private GpuLeaseResult? ReclaimComfy(GpuLeaseSession session, GpuLeaseResult result)
    {
        int port = _settings.ComfyPort;
        int owner = _sys.GetPortOwnerPid(port);
        if (owner <= 0)
        {
            result.Step("reclaim", GpuLeaseStepStatus.Ok, $":{port} 无监听，ComfyUI 无需回收");
            return null;
        }

        if (!CanReclaimComfy(owner))
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Blocked, "ComfyUI 端口未确认、外部实例、多实例或队列忙，未回收。");
        var proc = _sys.GetProcessInfo(owner);
        result.Step("reclaim", GpuLeaseStepStatus.Info, $"ComfyUI 监听 :{port} pid={owner}（{proc?.Name ?? "?"}）");

        if (!session.ClaimTarget(_jobs, owner))
        {
            return GpuLeaseResult.Fail(
                GpuLeaseExitCode.Error,
                $"无法把 ComfyUI pid={owner} 放进本租约的作业对象，拒绝在无作业对象保护下结束它",
                "Job 分配失败通常意味着进程已在别的作业里或权限不足。");
        }

        Win32SystemOps.TryRequestCooperativeStop(owner);
        var grace = DateTime.UtcNow.AddSeconds(Math.Max(1, _settings.GraceSeconds));
        while (DateTime.UtcNow < grace && _sys.IsProcessAlive(owner))
        {
            Thread.Sleep(150);
        }

        bool aliveAfterGrace = _sys.IsProcessAlive(owner);
        result.Step(
            "reclaim",
            GpuLeaseStepStatus.Info,
            aliveAfterGrace
                ? $"宽限 {_settings.GraceSeconds}s 内未退出（CTRL_BREAK 无效），Job 整树硬杀"
                : $"协作退出成功（宽限 {_settings.GraceSeconds}s 内）");

        if (aliveAfterGrace)
        {
            session.KillJobTree(_jobs);
        }

        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(5, _settings.ReclaimTimeoutSeconds));
        while (DateTime.UtcNow < deadline)
        {
            if (_sys.GetPortOwnerPid(port) <= 0)
            {
                result.Step("reclaim", GpuLeaseStepStatus.Ok, $":{port} 已释放（ComfyUI 停止）");
                return null;
            }

            Thread.Sleep(_settings.PollMs);
        }

        var smoke = CudaSmokeProbe.Run();
        string verdict = $"CUDA 烟测 {smoke.Verdict}：{smoke.Output}";
        MarkFaultedOther(HolderStrata, $"ComfyUI 回收超时（仍占用 :{port}）", verdict);
        return GpuLeaseResult.Fail(
            GpuLeaseExitCode.ComfyFreeFailed,
            $"ComfyUI 未在 {_settings.ReclaimTimeoutSeconds}s 内让出 :{port}；回收失败（15），并已写故障记录",
            verdict);
    }

    /// <summary>
    /// <summary>
    /// Maps an engine-switch exit code onto the lease contract without swallowing the new codes.
    /// The old <c>Math.Clamp(code, 1, 9)</c> silently reported everything above 9 as 9, which made a
    /// lease-gate timeout indistinguishable from a generic error; 10-15 must survive unchanged.
    /// </summary>
    private static GpuLeaseExitCode MapSwitchExitCode(int code)
    {
        if (Enum.IsDefined(typeof(GpuLeaseExitCode), code))
        {
            return (GpuLeaseExitCode)code;
        }

        return code switch
        {
            <= 0 => GpuLeaseExitCode.Error,
            _ => (GpuLeaseExitCode)Math.Clamp(code, 1, 9)
        };
    }

    /// <summary>
    /// A record whose owner died is repaired, not trusted: the stale file is deleted only when the
    /// recorded pid is gone (or has been reused by another process), and the fact is reported.
    /// </summary>
    private void RepairStaleRecord(GpuLeaseResult result)
    {
        var record = _store.Read();
        if (record == null)
        {
            result.Step("lease", GpuLeaseStepStatus.Info, "无遗留租约记录");
            return;
        }

        if (!GpuLeaseStore.IsExpired(record, _settings.LeaseMaxAgeMinutes, _sys, out string reason))
        {
            result.Step("lease", GpuLeaseStepStatus.Info, $"现存有效租约：{record.Holder} pid={record.Pid}（由新持有方接管）");
            return;
        }

        bool deleted = _store.ReleaseExactly(record.LeaseUuid);
        result.Step(
            "lease",
            deleted ? GpuLeaseStepStatus.Ok : GpuLeaseStepStatus.Fail,
            $"清理过期租约 {record.Holder}/{record.LeaseUuid}：{reason}");
    }

    private void MarkFaultedOther(string newHolder, string reason, string smokeVerdict)
    {
        string other = newHolder == HolderStrata ? HolderComfy : HolderStrata;
        var previous = _store.ReadFault(other);
        _store.WriteFault(new GpuFaultRecord
        {
            Side = other,
            Faulted = true,
            Reason = reason,
            LastSmoke = smokeVerdict,
            At = DateTimeOffset.Now.ToString("O"),
            Failures = (previous?.Failures ?? 0) + 1
        });
    }

    /// <summary>
    /// Engine start through the normal switch path. The engine is the granted side, so it is launched
    /// into the lease's job: a lease that cannot name the process it protects is not a lease.
    /// </summary>
    private GpuLeaseResult? StartEngine(GpuLeaseSession session, SwitchOptions opts, GpuLeaseResult result)
    {
        if (string.IsNullOrWhiteSpace(opts.ProfileId))
        {
            return GpuLeaseResult.Fail(
                GpuLeaseExitCode.BadRequest,
                "acquire strata 需要目标配置档（llm gpu-lease acquire strata <profile-id 或别名>）");
        }

        var controller = new StrataController(_paths, _sys, _probe);
        var line = new List<string>();
        string profileId = opts.ProfileId!;
        var action = controller.Switch(profileId, opts, s =>
        {
            line.Add(s);
            result.Step("switch", GpuLeaseStepStatus.Info, LogManager.SanitizeLine(s));
        });

        if (!action.Ok)
        {
            result.Step("switch", GpuLeaseStepStatus.Fail, action.Message);
            return GpuLeaseResult.Fail(
                MapSwitchExitCode(action.ExitCode),
                $"引擎切换失败，未授予租约：{action.Message}",
                action.Detail);
        }

        result.Step("switch", GpuLeaseStepStatus.Ok, action.Message);

        if (session.TargetPid <= 0)
        {
            // The engine was already running (or the switch reused it); adopt it into this job so the
            // lease still owns a tree.
            int owner = _sys.GetPortOwnerPid(_settings.StrataPort);
            if (owner > 0 && !session.ClaimTarget(_jobs, owner))
            {
                return GpuLeaseResult.Fail(
                    GpuLeaseExitCode.Error,
                    $"引擎已就绪，但无法把它 (pid={owner}) 纳入租约作业对象",
                    "结束引擎后重试，或用 --no-start 只做回收与门禁。");
            }

            result.Step("job", GpuLeaseStepStatus.Info, $"引擎 pid={owner} 已纳入租约作业");
        }
        else
        {
            result.Step("job", GpuLeaseStepStatus.Ok, $"引擎 pid={session.TargetPid} 由租约作业托管");
        }

        if (!session.ClaimTarget(_jobs, session.TargetPid) && session.TargetPid > 0)
        {
            result.Step("job", GpuLeaseStepStatus.Fail, "引擎进程加入租约作业失败");
        }

        return null;
    }

    /// <summary>
    /// ComfyUI starts from the configured command. It is started suspended and assigned to
    /// the job before it runs, exactly like the engine.
    /// </summary>
    private GpuLeaseResult? StartComfyUi(GpuLeaseSession session, GpuLeaseResult result)
    {
        string parameters = "";
        try
        {
            var reg = new ProfileStore(_paths).LoadRegistry();
            parameters = reg.Parameters ?? "";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException)
        {
            result.Step("launch", GpuLeaseStepStatus.Info, $"注册表不可读，没有 ComfyUI 启动参数：{ex.Message}");
        }

        string command = ParseKeyValue(parameters, ComfyStartKey);
        if (string.IsNullOrWhiteSpace(command))
        {
            string python = ParseKeyValue(parameters, ComfyLaunchKey);
            if (string.IsNullOrWhiteSpace(python))
            {
                return GpuLeaseResult.Fail(GpuLeaseExitCode.BadRequest, "ComfyUI 租约启动配置缺失。");
            }

            var main = Path.Combine(_paths.ComfyHome, "ComfyUI", "main.py");
            if (!File.Exists(main)) main = Path.Combine(_paths.ComfyHome, "main.py");
            if (!File.Exists(main))
                return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, "未找到 ComfyUI main.py，请配置 AGENTHUB_COMFY_HOME。");
            command = Win32SystemOps.QuoteArgument(python.Trim('"')) + " -s " + Win32SystemOps.QuoteArgument(main)
                + " --windows-standalone-build --disable-auto-launch";
        }

        string cwd = ParseKeyValue(parameters, ComfyEnvKey);
        var psi = SplitCommandLine(command);
        if (psi.Count == 0)
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, $"comfyui_start_command 无法解析: {command}");
        }

        var request = new JobLaunchRequest
        {
            FileName = psi[0],
            Arguments = string.Join(' ', psi.Skip(1).Select(Win32SystemOps.QuoteArgument)),
            WorkingDirectory = string.IsNullOrWhiteSpace(cwd) ? (Path.GetDirectoryName(psi[0]) ?? Environment.CurrentDirectory) : cwd,
            StdoutPath = Path.Combine(_paths.LogDir, "comfyui-lease.out"),
            StderrPath = Path.Combine(_paths.LogDir, "comfyui-lease.err")
        };

        JobLaunchResult launch;
        try
        {
            launch = Win32SystemOps.LaunchInJob(request, session.JobHandle);
        }
        catch (Exception ex) when (ex is JobObjectException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, $"拉起 ComfyUI 失败: {ex.Message}", command);
        }

        session.ClaimTarget(_jobs, launch.Pid);
        NativeMethods.CloseHandle(launch.hProcess);
        NativeMethods.CloseHandle(launch.hThread);

        result.Step("launch", GpuLeaseStepStatus.Ok, $"ComfyUI 已启动 pid={launch.Pid}（已加入租约作业）");

        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(30, _settings.ReclaimTimeoutSeconds));
        while (DateTime.UtcNow < deadline)
        {
            if (_probe.IsPortOpen(_settings.ComfyPort))
            {
                result.Step("ready", GpuLeaseStepStatus.Ok, $"ComfyUI 已监听 :{_settings.ComfyPort}");
                return null;
            }

            Thread.Sleep(_settings.PollMs);
        }

        return GpuLeaseResult.Fail(
            GpuLeaseExitCode.GrantTimeout,
            $"ComfyUI 未在 {_settings.ReclaimTimeoutSeconds}s 内监听 :{_settings.ComfyPort}",
            $"查看 {request.StdoutPath} / {request.StderrPath}");
    }

    private static string ParseKeyValue(string parameters, string key)
    {
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return "";
        }

        var match = Regex.Match(parameters, $@"(?im)^\s*{Regex.Escape(key)}\s*[=:]\s*(.+?)\s*$");
        return match.Success ? match.Groups[1].Value.Trim() : "";
    }

    private static List<string> SplitCommandLine(string command)
    {
        var parts = new List<string>();
        string current = "";
        bool quoted = false;
        foreach (char c in command)
        {
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    parts.Add(current);
                    current = "";
                }

                continue;
            }

            current += c;
        }

        if (current.Length > 0)
        {
            parts.Add(current);
        }

        return parts;
    }
}
