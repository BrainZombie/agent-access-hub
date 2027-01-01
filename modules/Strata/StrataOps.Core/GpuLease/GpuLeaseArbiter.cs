using StrataOps.Core;

namespace StrataOps.Core;

/// <summary>
/// The two-sided GPU lease: the single place that decides which owner may hold the card.
/// </summary>
/// <remarks>
/// Why a lease and not just "stop the other one": both owners (the Strata engine on :8080 and
/// ComfyUI on :8188) take the card by allocating VRAM, and neither can see the other. Stopping the
/// other side is a sequence of steps — ask, wait, kill, verify — and each step can be interrupted.
/// Without a record of *who was granted the card and when*, a late step from an interrupted attempt
/// (or a second invocation racing the first) can tear down the side that was just granted, or grant
/// the card while the previous owner is still holding 14 GB of it. The lease is that record, and the
/// named mutex makes writing it and acting on it one atomic move.
/// </remarks>
public sealed partial class GpuLeaseArbiter
{
    public const string HolderStrata = "strata";
    public const string HolderComfy = "comfyui";

    private readonly OpsPaths _paths;
    private readonly ISystemOps _sys;
    private readonly IProbeClient _probe;
    private readonly GpuLeaseSettings _settings;
    private readonly GpuLeaseStore _store;
    private readonly IGpuJobObjects _jobs;

    public GpuLeaseArbiter(
        OpsPaths paths,
        ISystemOps? sys = null,
        IProbeClient? probe = null,
        GpuLeaseSettings? settings = null,
        IGpuJobObjects? jobs = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _sys = sys ?? Win32SystemOps.Instance;
        _probe = probe ?? HttpProbeClient.Instance;
        _settings = settings ?? new GpuLeaseSettings();
        _store = new GpuLeaseStore(_paths.StateDir);
        _jobs = jobs ?? Win32JobObjects.Instance;
    }

    public GpuLeaseSettings Settings => _settings;

    /// <summary>
    /// Names the criterion that actually failed, so an operator does not have to re-run the experiment to
    /// find out whether it was VRAM, RAM, commit or a resident compute process.
    /// </summary>
    private string ExplainGateFailure(GpuHandoffGate gate)
    {
        var reasons = new List<string>();
        if (gate.LastVramFreeMib is double free && free < gate.LastRequiredFreeVramMib)
        {
            reasons.Add($"空闲显存 {free:0} MiB < 要求 {gate.LastRequiredFreeVramMib:0} MiB");
        }

        if (gate.LastRamAvailableGib < GpuHandoffGate.DefaultMinAvailableRamGib)
        {
            reasons.Add($"可用 RAM {gate.LastRamAvailableGib:0.0} GiB < 要求 {GpuHandoffGate.DefaultMinAvailableRamGib:0.0} GiB");
        }

        if (gate.LastCommitAvailableGib < 0)
        {
            reasons.Add("commit 读不到（按不足处理）");
        }
        else if (gate.LastCommitAvailableGib < gate.RequiredCommitGib)
        {
            reasons.Add($"可提交 commit {gate.LastCommitAvailableGib:0.0} GiB < 要求 {gate.RequiredCommitGib:0.0} GiB");
        }

        if (gate.LastComputeApps == null)
        {
            reasons.Add("算力进程表不可读（按占用处理）");
        }
        else
        {
            var blockers = gate.LastComputeApps
                .Where(a => !GpuHandoffGate.IsAllowedComputeApp(a, _settings.AllowedComputeProcesses))
                .ToList();
            if (blockers.Count > 0)
            {
                reasons.Add("仍有算力进程占用：" + string.Join("，", blockers.Take(3).Select(a => $"pid={a.Pid} {a.ProcessName} {a.UsedMib:0} MiB")));
            }
        }

        return reasons.Count > 0 ? string.Join("；", reasons) : "连续读数未达标（原因未定）";
    }

    /// <summary>
    /// Pulls the grant thresholds out of a registry entry so the gate judges against what THIS profile
    /// will actually commit, instead of one global number. Missing keys leave the current settings alone.
    /// </summary>
    public void ApplyProfileThresholds(ProfileEntry? entry)
    {
        if (entry == null)
        {
            return;
        }

        if (entry.MinFreeVramMib > 0)
        {
            _settings.MinFreeVramMib = entry.MinFreeVramMib;
        }

        if (entry.MinCommitAvailableGib is double commit && commit > 0)
        {
            _settings.MinCommitAvailableGib = commit;
        }
    }

    /// <summary>Resolves a profile id/alias through the registry and applies its thresholds.</summary>
    public void ApplyProfileThresholds(string? idOrAlias)
    {
        if (string.IsNullOrWhiteSpace(idOrAlias))
        {
            return;
        }

        try
        {
            var registry = new ProfileStore(_paths).LoadRegistry();
            var match = registry.Profiles.FirstOrDefault(p =>
                string.Equals(p.Id, idOrAlias, StringComparison.OrdinalIgnoreCase)
                || p.Aliases.Any(a => string.Equals(a, idOrAlias, StringComparison.OrdinalIgnoreCase)));
            ApplyProfileThresholds(match);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            // A registry that cannot be read leaves the documented defaults in place; the gate still runs.
        }
    }

    public GpuLeaseStore Store => _store;

    public string LeasePath => _store.LeasePath;

    /// <summary>
    /// Reads the card and both owners without touching anything. Every field is a measurement or an
    /// explicit "unknown"; a probe that fails leaves the field null rather than guessing.
    /// </summary>
    public GpuLeaseSnapshot Inspect()
    {
        var snap = new GpuLeaseSnapshot();
        var record = _store.Read();
        if (record != null)
        {
            snap.LeaseHolder = record.Holder;
            snap.LeaseUuid = record.LeaseUuid;
            snap.LeaseExpired = GpuLeaseStore.IsExpired(record, _settings.LeaseMaxAgeMinutes, _sys, out string reason);
            snap.LeaseSummary = snap.LeaseExpired
                ? $"持有者 {record.Holder}（已过期：{reason}）"
                : $"持有者 {record.Holder}，pid={record.Pid}，自 {record.GrantedAt}";
        }
        else
        {
            snap.LeaseSummary = "无租约记录";
        }

        snap.Port8080Pid = _sys.GetPortOwnerPid(_settings.StrataPort);
        snap.Port8080Listening = snap.Port8080Pid > 0;
        snap.Port8188Pid = _sys.GetPortOwnerPid(_settings.ComfyPort);
        snap.Port8188Listening = snap.Port8188Pid > 0;
        snap.ComfyUiReachable = _probe.IsPortOpen(_settings.ComfyPort);

        var gate = new GpuHandoffGate(_sys, _probe, _settings);
        if (gate.ReadCardOnce())
        {
            snap.VramFreeMib = gate.LastVramFreeMib;
            snap.VramUsedMib = gate.LastVramUsedMib;
            snap.VramTotalMib = gate.LastVramTotalMib;
        }

        snap.RamAvailableGib = gate.LastRamAvailableGib;
        snap.RamTotalGib = _sys.GetMemoryInfo().TotalGib;
        return snap;
    }

    /// <summary>
    /// Grants the card to <paramref name="holder"/> by first making the other side let go.
    /// </summary>
    /// <param name="holder">"strata" (the engine) or "comfyui".</param>
    /// <param name="explicitTargetPid">
    /// The process the caller itself launched or is about to replace; when given it is reclaimed by
    /// pid (still through its tree), never by a name sweep.
    /// </param>
    /// <param name="switchArgs">Forwarded to the engine switch when <paramref name="startEngine"/> is set.</param>
    /// <param name="startEngine">Start the Strata engine through the switch path once the card is free.</param>
    /// <param name="startComfy">Start ComfyUI through the configured launch profile once the card is free.</param>
    /// <returns>
    /// On success the released session is still alive and owns the kill-on-close job plus the fence; the
    /// caller must dispose it (which closes the job). The returned record is already published.
    /// </returns>
    public GpuLeaseResult Acquire(
        string holder,
        int? explicitTargetPid = null,
        SwitchOptions? switchArgs = null,
        bool startEngine = true,
        bool startComfy = false)
    {
        string side = NormalizeHolder(holder);
        if (side.Length == 0)
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.BadRequest, $"未知的持有方 '{holder}'（可用: strata | comfyui）");
        }

        // Check the launch target before taking a lease or reclaiming another service.
        if ((side == HolderStrata && startEngine) || (side == HolderComfy && startComfy))
        {
            try
            {
                var store = new ProfileStore(_paths);
                var registry = store.LoadRegistry();
                if (side == HolderStrata)
                {
                    var entry = store.FindEntry(registry, switchArgs?.ProfileId ?? "");
                    if (entry == null || !store.Resolve(entry).Ready)
                        return GpuLeaseResult.Fail(GpuLeaseExitCode.BadRequest, "目标档位未就绪，未回收其他服务。");
                }
                else if (string.IsNullOrWhiteSpace(ParseKeyValue(registry.Parameters ?? "", ComfyStartKey)) &&
                         string.IsNullOrWhiteSpace(ParseKeyValue(registry.Parameters ?? "", ComfyLaunchKey)))
                {
                    return GpuLeaseResult.Fail(GpuLeaseExitCode.BadRequest, "未配置 ComfyUI 租约启动命令。如只需要租约，请使用 --no-start。");
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                return GpuLeaseResult.Fail(GpuLeaseExitCode.BadRequest, "无法读取启动配置，未回收其他服务。", ex.Message);
            }
        }
        ApplyProfileThresholds(switchArgs?.ProfileId);

        bool explicitPidValid = explicitTargetPid is int pid && pid > 0;
        var result = new GpuLeaseResult();
        var fault = _store.ReadFault(side);
        if (fault != null && fault.Faulted)
        {
            return GpuLeaseResult.Fail(
                GpuLeaseExitCode.LeaseFaulted,
                $"{side} 处于故障态，拒绝授予：{fault.Reason}",
                string.IsNullOrEmpty(fault.LastSmoke) ? null : $"最近一次 CUDA 烟测: {fault.LastSmoke}");
        }

        var session = GpuLeaseSession.TryEnter(TimeSpan.FromSeconds(120), out var mutexResult);
        if (session == null)
        {
            return GpuLeaseResult.Fail(
                GpuLeaseExitCode.Blocked,
                $"另一个 GPU 租约操作仍持有围栏（{GpuLeaseSession.MutexName}），120 秒内未释放",
                "等待其完成后重试；--inspect 只读，可随时查看当前状态。");
        }

        bool handedOff = false;
        try
        {
            result.Record = null;
            result.Session = session;
            var steps = result;
            if (mutexResult == GpuLeaseMutexResult.AcquiredAfterAbandon)
            {
                steps.Step("fence", GpuLeaseStepStatus.Info, "命名互斥 WAIT_ABANDONED：上一个租约操作中途死亡，围栏已接管");
            }
            else
            {
                steps.Step("fence", GpuLeaseStepStatus.Ok, $"取得围栏 {GpuLeaseSession.MutexName}");
            }

            // Self-recovery: a record left by a dead holder is repaired here, never trusted.
            RepairStaleRecord(steps);

            if (!session.PrepareJob(_jobs))
            {
                return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, "无法创建 kill-on-close 作业对象");
            }

            steps.Step("job", GpuLeaseStepStatus.Ok, "已创建 KILL_ON_JOB_CLOSE 作业对象");

            // The holder that stays must not be reclaimed; the other side is.
            if (explicitPidValid)
            {
                var proc = _sys.GetProcessInfo(explicitTargetPid!.Value);
                string cls = side == HolderStrata ? HolderComfy : HolderStrata;
                if (!IsClass(proc, cls, explicitTargetPid.Value))
                {
                    return GpuLeaseResult.Fail(
                        GpuLeaseExitCode.Blocked,
                        $"pid={explicitTargetPid.Value} 不是 {cls} 进程（{proc?.Name ?? "已退出"}），拒绝结束",
                        proc?.CommandLine);
                }

                result.Step("reclaim", GpuLeaseStepStatus.Info, $"pid={explicitTargetPid.Value} 校验通过（{proc?.Name}，属于 {cls}）");
            }

            var reclaim = ReclaimOtherSide(session, side, explicitTargetPid, steps);
            if (reclaim != null)
            {
                return reclaim;
            }

            // A record left by a lease operation that died AFTER the hand-off but BEFORE it published
            // says nothing about who holds the card now: its process is gone, and both ports are free
            // at this point. Granting without repairing it would leave two records fighting.
            RepairStaleRecord(steps);

            var gate = new GpuHandoffGate(_sys, _probe, _settings);
            bool quiet = gate.WaitForQuiet(2, Math.Max(1, _settings.ReclaimTimeoutSeconds) * 1000 / 2, _settings.PollMs, m => steps.Step("gate", GpuLeaseStepStatus.Info, m));
            if (!quiet)
            {
                // Commit charge is checked from the same samples: an unreadable or short commit headroom
                // is its own refusal (14), not a VRAM fault — the card may be perfectly free while the
                // page file could not absorb the engine's 40 GiB of private commit.
                if (gate.LastCommitAvailableGib >= 0 && gate.LastCommitAvailableGib < gate.RequiredCommitGib)
                {
                    string commitDetail = string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "可提交 commit {0:0.0} GiB < 要求 {1:0.0} GiB（该档引擎私有提交：{2}）",
                        gate.LastCommitAvailableGib,
                        gate.RequiredCommitGib,
                        switchArgs?.ProfileId is string p && p.Length > 0 ? $"profile {p}" : "默认门槛");
                    steps.Step("gate", GpuLeaseStepStatus.Fail, commitDetail);
                    return GpuLeaseResult.Fail(GpuLeaseExitCode.LowCommit, "提交额度不足，拒绝授予", commitDetail);
                }

                var smoke = CudaSmokeProbe.Run();
                string verdict = $"CUDA 烟测 {smoke.Verdict}：{smoke.Output}";
                string because = ExplainGateFailure(gate);
                MarkFaultedOther(side, $"交租门禁超时：{because}", verdict);
                steps.Step("gate", GpuLeaseStepStatus.Fail, verdict);
                return GpuLeaseResult.Fail(
                    GpuLeaseExitCode.ReclaimTimeout,
                    $"交租门禁超时：{because}（已写故障记录，下次同侧申请返回 12）",
                    verdict);
            }

            steps.Step("gate", GpuLeaseStepStatus.Ok, GpuHandoffGate.DescribeVram(gate.LastVramFreeMib, gate.LastVramUsedMib, gate.LastVramTotalMib));

            // The grant's own port is allowed to be listening (that is the side we just started); only the
            // side that had to let go must be silent.
            int grantPort = side == HolderStrata ? _settings.StrataPort : _settings.ComfyPort;
            if (!gate.WaitForPortsQuiet(15000, _settings.PollMs, out string portReason, grantPort))
            {
                return GpuLeaseResult.Fail(GpuLeaseExitCode.ReclaimTimeout, "对侧端口未在 15 s 内释放，未授予", portReason);
            }

            int otherPort = side == HolderStrata ? _settings.ComfyPort : _settings.StrataPort;
            steps.Step("ports", GpuLeaseStepStatus.Ok, $":{otherPort}（对侧）无监听，:{grantPort}（本方）交给本次授予");

            var record = new GpuLeaseRecord
            {
                Holder = side,
                LeaseUuid = session.LeaseUuid,
                Pid = Environment.ProcessId,
                ProcessStartTime = ProcessStartTimes.Read(Environment.ProcessId),
                Port = side == HolderStrata ? _settings.StrataPort : _settings.ComfyPort,
                GrantedAt = DateTimeOffset.Now.ToString("O"),
                Ports = new List<int> { _settings.StrataPort, _settings.ComfyPort },
                VramFreeMib = gate.LastVramFreeMib,
                RamAvailableGib = gate.LastRamAvailableGib,
                CommitAvailableGib = gate.LastCommitAvailableGib,
                NvmlAvailable = gate.LastReadOk,
                Reclaimed = explicitTargetPid is int t && t > 0 ? $"pid={t}" : "none"
            };

            // While the engine switch runs, its gates must be able to ask "am I still the holder".
            // Installing the guard exposes this session's lease uuid to SwitchGates (t24 / must-fix 2).
            string leaseUuidForGuard = session.LeaseUuid;
            SwitchLeaseGuard.Install(() =>
            {
                // The record is not published until AFTER the engine is up, so during our own pre-publish
                // window a missing record means "we have not claimed it yet", not "we lost it". Reporting
                // that as a loss aborted every engine start ("租约已失效：租约记录已不存在").
                if (_store.Read() == null)
                {
                    return "";
                }

                var gen = _store.CheckGeneration(leaseUuidForGuard, _sys, _settings.LeaseMaxAgeMinutes);
                return gen.Matched ? "" : gen.Reason;
            });

            try
            {
                if (startEngine && side == HolderStrata)
                {
                    var launch = StartEngine(session, switchArgs ?? new SwitchOptions(), steps);
                    if (launch != null)
                    {
                        return launch;
                    }
                }
                else if (startComfy && side == HolderComfy)
                {
                    var launch = StartComfyUi(session, steps);
                    if (launch != null)
                    {
                        return launch;
                    }
                }
            }
            finally
            {
                SwitchLeaseGuard.Install(null);
            }

            // Publish only after the granted side is actually in the job: a record that names a lease
            // with no job behind it would let the next releaser miss the process it is supposed to end.
            _store.Write(record);
            _store.ClearFault(side);
            handedOff = true;

            steps.Step("lease", GpuLeaseStepStatus.Ok, $"已写入 {Path.GetFileName(_store.LeasePath)}（{side}，lease_uuid={session.LeaseUuid}）");
            result.Ok = true;
            result.ExitCode = (int)GpuLeaseExitCode.Ok;
            result.Code = GpuLeaseExitCode.Ok;
            result.Message = $"{side} 已取得 GPU 租约 (lease_uuid={session.LeaseUuid})";
            result.Record = record;
            return result;
        }
        finally
        {
            if (!handedOff)
            {
                // Nothing was published: closing the job also ends anything this attempt launched.
                session.Dispose();
            }
        }
    }

    /// <summary>
    /// Hands the lease back. Only the exact lease the caller names is released; a releaser whose
    /// lease was already superseded gets <see cref="GpuLeaseExitCode.NotHolder"/> and changes nothing.
    /// </summary>
    public GpuLeaseResult Release(string holder, string leaseUuid)
        => Release(holder, leaseUuid, forceExpired: false);

    public GpuLeaseResult Release(string holder, string leaseUuid, bool forceExpired)
    {
        string side = NormalizeHolder(holder);
        if (side.Length == 0 || (!forceExpired && string.IsNullOrWhiteSpace(leaseUuid)))
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.BadRequest, "release 需要持有方 (strata|comfyui) 与 lease_uuid");
        }

        var result = new GpuLeaseResult();
        var session = GpuLeaseSession.TryEnter(TimeSpan.FromSeconds(120), out var mutexResult);
        if (session == null)
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Blocked, "另一个 GPU 租约操作仍持有围栏，120 秒内未释放");
        }

        try
        {
            if (mutexResult == GpuLeaseMutexResult.AcquiredAfterAbandon)
            {
                result.Step("fence", GpuLeaseStepStatus.Info, "命名互斥 WAIT_ABANDONED：围栏已接管");
            }

            var current = _store.Read();
            if (current == null)
            {
                return GpuLeaseResult.Fail(GpuLeaseExitCode.NotHolder, "没有租约记录可以交还");
            }

            bool expired = GpuLeaseStore.IsExpired(current, _settings.LeaseMaxAgeMinutes, _sys, out _);
            if (!string.Equals(current.Holder, side, StringComparison.OrdinalIgnoreCase))
            {
                return GpuLeaseResult.Fail(
                    GpuLeaseExitCode.NotHolder,
                    $"租约已不属于 {side}/{leaseUuid}（当前 {current.Holder}/{current.LeaseUuid}），拒绝交还",
                    "迟到的交还不能撤销别人已经拿到的租约。");
            }

            string effectiveUuid = string.IsNullOrWhiteSpace(leaseUuid) && forceExpired && expired
                ? current.LeaseUuid
                : leaseUuid;

            if (string.IsNullOrWhiteSpace(effectiveUuid)
                || !string.Equals(current.LeaseUuid, effectiveUuid, StringComparison.Ordinal))
            {
                return GpuLeaseResult.Fail(
                    GpuLeaseExitCode.NotHolder,
                    $"租约已不属于 {side}/{leaseUuid}（当前 {current.Holder}/{current.LeaseUuid}），拒绝交还",
                    "迟到的交还不能撤销别人已经拿到的租约。");
            }

            if (!_store.ReleaseExactly(effectiveUuid))
            {
                return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, "删除租约记录失败");
            }

            string suffix = expired && forceExpired ? "（已清理过期租约）" : "";
            result.Step("lease", GpuLeaseStepStatus.Ok, $"已交还 {side} 的租约 {effectiveUuid}{suffix}");
            result.Ok = true;
            result.ExitCode = (int)GpuLeaseExitCode.Ok;
            result.Code = GpuLeaseExitCode.Ok;
            result.Message = $"{side} 已交还 GPU 租约{suffix}";
            return result;
        }
        finally
        {
            session.Dispose();
        }
    }
}
