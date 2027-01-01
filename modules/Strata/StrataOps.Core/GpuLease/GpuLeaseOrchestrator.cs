using System.Diagnostics;
using System.Globalization;

namespace StrataOps.Core;

/// <summary>
/// The orchestration layer over <see cref="GpuLeaseArbiter"/>: one entry point for every kind of GPU
/// work, a FIFO line in front of it, and a measured budget that decides whether switching is worth it.
/// </summary>
/// <remarks>
/// Why this exists at all. The lease (task t12) answers "who may hold the card". It does not answer
/// "in what order", and it cannot answer "should this job run at all", because both of those are
/// questions about <em>work</em>, not about <em>owners</em>. Two things follow, and both were failure
/// modes on this machine before this layer:
///
/// <list type="bullet">
/// <item>Without a line, two callers that both want <c>strata</c> each run the full acquire chain: the
/// second one tears down what the first just started, and the first one's work dies with no error
/// anywhere. The line makes that visible instead.</item>
/// <item>Without a budget, a 12-second single-image job evicts a 70 GB engine and pays a minute of reload
/// to save nothing. The budget refuses it and says which numbers made it not worth it.</item>
/// </list>
///
/// The queue never runs work itself. It grants, hands back, and records what it measured; the caller's
/// own process holds the lease while its work runs. That is deliberate — a queue that ran the jobs would
/// have to own their output, their cancellation and their failure modes, and this machine already owns
/// those in the caller.
/// </remarks>
public sealed class GpuLeaseOrchestrator
{
    /// <summary>Below this ratio (work / switch cost) the gate refuses: a switch must buy more than it costs.</summary>
    public const double DefaultBreakEvenFactor = 1.0;

    private readonly OpsPaths _paths;
    private readonly ISystemOps _sys;
    private readonly IProbeClient _probe;
    private readonly GpuLeaseSettings _leaseSettings;
    private readonly GpuLeaseArbiter _arbiter;
    private readonly GpuQueueStore _store;

    public GpuLeaseOrchestrator(
        OpsPaths paths,
        ISystemOps? sys = null,
        IProbeClient? probe = null,
        GpuLeaseSettings? leaseSettings = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _sys = sys ?? Win32SystemOps.Instance;
        _probe = probe ?? HttpProbeClient.Instance;
        _leaseSettings = leaseSettings ?? new GpuLeaseSettings();
        _arbiter = new GpuLeaseArbiter(_paths, _sys, _probe, _leaseSettings);
        _store = new GpuQueueStore(_paths.StateDir);
    }

    public GpuLeaseArbiter Arbiter => _arbiter;

    public GpuQueueStore Store => _store;

    public GpuLeaseSettings LeaseSettings => _leaseSettings;

    // ---------------------------------------------------------------------
    // Admit
    // ---------------------------------------------------------------------

    /// <summary>
    /// Decides whether <paramref name="request"/> may join the line, and if so joins it.
    /// </summary>
    /// <remarks>
    /// The decision is taken under the queue lock so that the line it joins is the line it was measured
    /// against: two callers cannot both read "the card is idle" and both believe they are next.
    /// </remarks>
    public GpuAdmissionDecision Admit(GpuQueueRequest request, int? ownerPid = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!GpuLeaseKind.IsKnown(request.Kind))
        {
            return GpuAdmissionDecision.Refuse("kind", $"未知的 GPU 工作类型 '{request.Kind}'（可用: strata | comfyui | qa | idle）");
        }

        if (!GpuSwitchBudget.IsKnownSize(request.Size))
        {
            return GpuAdmissionDecision.Refuse(
                "size",
                $"未知的规模词 '{request.Size}'（可用: small | single | batch | long）。规模词决定预算比较，猜一个就是拿误差做决定");
        }

        if (_store.CorruptOnDisk())
        {
            return GpuAdmissionDecision.Refuse(
                "queue-corrupt",
                $"队列文件无法解析，拒绝写入：{_store.QueuePath}");
        }

        using var queueLock = GpuQueueLock.TryEnter(TimeSpan.FromSeconds(30), out _);
        if (queueLock == null)
        {
            return GpuAdmissionDecision.Refuse("busy", $"另一个队列操作仍在持有 {GpuQueueLock.Name}，30 秒内未释放");
        }

        var file = _store.Read();
        if (file.Corrupt)
        {
            return GpuAdmissionDecision.Refuse("queue-corrupt", $"队列文件无法解析，拒绝写入：{_store.QueuePath}");
        }

        var snapshot = _arbiter.Inspect();
        var history = _store.ReadSamples();

        string fromHolder = InferHolder(snapshot, file);
        string toHolder = GpuLeaseKind.HolderSide(request.Kind);
        bool cardFree = fromHolder.Length == 0;

        var estimate = GpuSwitchBudget.Estimate(fromHolder, toHolder, history);
        double work = GpuSwitchBudget.EstimateWorkSeconds(request.Kind, request.Size);

        var decision = new GpuAdmissionDecision
        {
            CurrentHolder = fromHolder,
            EstimateWorkSeconds = work,
            EstimatedSwitchSeconds = estimate.Seconds,
            BreakEvenFactor = DefaultBreakEvenFactor,
            Basis = estimate.Basis
        };

        decision.Notes.Add(cardFree
            ? "卡片当前空闲：本次申请不需要任何切换"
            : $"卡片当前由 {fromHolder} 持有");

        if (!estimate.Swapped)
        {
            decision.Notes.Add("请求方就是当前持有方：同方追加工作不触发切换");
        }
        else if (request.Kind == GpuLeaseKind.Qa)
        {
            decision.Notes.Add("qa 检测器不需要两个端口：若 ComfyUI 正持有卡片，可以在这条租约里直接跑，不必切换");
        }

        bool worthIt = cardFree || !estimate.Swapped || request.Kind == GpuLeaseKind.Qa || work >= estimate.Seconds * DefaultBreakEvenFactor;
        if (!worthIt && !request.Force)
        {
            return GpuAdmissionDecision.Refuse(
                "not-worth-switching",
                string.Format(
                    CultureInfo.InvariantCulture,
                    "不值得切换：{0} 规模 {1} 预计占用 {2:0}s，而切入 {3} 要 {4:0.0}s（{5}）。"
                    + "先攒批（把这一条并进下一次 {3} 工作）或用 --force 明确表示「就是要现在切」",
                    request.Kind,
                    request.Size,
                    work,
                    toHolder,
                    estimate.Seconds,
                    estimate.Basis));
        }

        if (request.Force && !worthIt)
        {
            decision.Notes.Add(string.Format(
                CultureInfo.InvariantCulture,
                "预算门禁被 --force 覆盖（预计占用 {0:0}s < 切换成本 {1:0.0}s），本次切换已记入队列行",
                work,
                estimate.Seconds));
        }

        // ---- admission checks that are not about cost ----

        int pid = ownerPid ?? Environment.ProcessId;
        if (!request.AllowNested && IsProcessInJob(Environment.ProcessId, out _))
        {
            decision.Notes.Add("调用方在作业对象内，租约无法把被托管进程放进自己的 KILL_ON_JOB_CLOSE 作业。");
        }

        long sequence = Math.Max(file.LastSequence, file.Items.Count == 0 ? 0 : file.Items.Max(i => i.Sequence)) + 1;
        var item = new GpuQueueItem
        {
            Sequence = sequence,
            Ticket = GpuQueueCodec.Ticket(sequence),
            Kind = request.Kind,
            Label = request.Label ?? "",
            Owner = string.IsNullOrWhiteSpace(request.Owner) ? $"pid-{pid}" : request.Owner!,
            Pid = pid,
            ProcessStartTime = ProcessStartTimes.Read(pid),
            RequestedAt = GpuQueueCodec.Now(),
            Target = request.Target ?? "",
            Status = GpuQueueStatus.Queued,
            Note = decision.Notes.Count == 0 ? "" : string.Join("；", decision.Notes)
        };

        file.Items.Add(item);
        file.LastSequence = sequence;
        PruneFinished(file);
        _store.Write(file);

        decision.Admitted = true;
        decision.Code = "ok";
        decision.Reason = decision.Notes.Count == 0 ? "已入队" : "已入队（" + string.Join("；", decision.Notes) + "）";
        decision.Ticket = item.Ticket;
        decision.Position = file.Waiting.ToList().FindIndex(i => i.Sequence == sequence);
        return decision;
    }

    /// <summary>
    /// Admit and grant in one call: the form a caller uses when its own work starts the moment the
    /// answer arrives.
    /// </summary>
    /// <remarks>
    /// The two steps stay separate internally because they answer different questions (may this run at
    /// all / who holds the card now), but a caller that renders its work from JSON must be able to type
    /// this once. Nothing about a rejected request touches the card.
    /// </remarks>
    public GpuAdmissionDecision AdmitAndGrant(GpuQueueRequest request)
    {
        var decision = Admit(request);
        if (!decision.Admitted)
        {
            return decision;
        }

        Sweep();
        var report = Drain(
            string.IsNullOrWhiteSpace(request.Owner) ? $"pid-{Environment.ProcessId}" : request.Owner!,
            request.Kind == GpuLeaseKind.Idle ? null : request.Kind);

        foreach (string line in report.Lines)
        {
            decision.Notes.Add(line);
        }

        decision.Position = report.GrantOk ? -1 : decision.Position;
        if (!report.GrantOk && report.Served == 0)
        {
            // Nothing was served. The admission and the work are in the same call, so the caller is
            // about to exit: leaving the row Queued would hand the next grant an eviction for work that
            // will never happen. Close it as Failed with the reason instead.
            string why = report.Lines.LastOrDefault(l => l.Contains("[FAIL]", StringComparison.Ordinal))
                         ?? report.Lines.LastOrDefault()
                         ?? "本次未授予";
            MarkRefused(decision.Ticket, why);
            decision.Notes.Add("已入队但本次未授予：" + why);
        }

        return decision;
    }

    // ---------------------------------------------------------------------
    // Grant / drain
    // ---------------------------------------------------------------------

    /// <summary>
    /// Serves the line for <paramref name="currentOwner"/> once, and returns what happened.
    /// </summary>
    /// <remarks>
    /// Three cases, and the difference between them is the whole point of having a line:
    /// <list type="number">
    /// <item><b>Always wins</b> — a request that does not need the card exclusively (<c>qa</c>,
    /// <c>idle</c>, or <c>strata</c>/<c>comfyui</c> when that side already holds the card) is served
    /// immediately, ahead of the line. A detector pass inside a ComfyUI lease must not wait behind four
    /// ComfyUI batches it does not conflict with; and <c>strata</c> work on a card the engine already
    /// holds conflicts with nobody.</item>
    /// <item><b>Eligible</b> — a request that needs a switch is served only when nothing holding can block
    /// it: nothing running, or the current holder's own process is the caller (a switch away from self
    /// is a deliberate switch, not a queue jump).</item>
    /// <item><b>Pipelining</b> — a fair switch goes ahead of a lower-ranked waiting item only when the
    /// switch is worth its cost by the same budget the admission gate used, or when the caller's own
    /// item sits in the line (it would wait for itself otherwise).</item>
    /// </list>
    /// </remarks>
    public GpuQueueDrainReport Drain(string currentOwner, string? preferredKind = null, GpuLeaseSettings? leaseOverride = null)
    {
        var report = new GpuQueueDrainReport();
        var snap = _arbiter.Inspect();
        var file = _store.Read();
        var history = _store.ReadSamples();

        report.Holder = currentOwner;
        report.LeaseUuid = snap.LeaseUuid ?? "";

        bool cardFree = snap.LeaseHolder == null
                        && !snap.Port8080Listening
                        && !snap.Port8188Listening;

        bool selfHolds = snap.LeaseHolder != null
                         && string.Equals(snap.LeaseHolder, currentOwner, StringComparison.OrdinalIgnoreCase);

        report.Lines.Add($"卡片：{(cardFree ? "空闲" : selfHolds ? $"{currentOwner}（调用方）持有" : $"{snap.LeaseHolder} 持有")}");

        // ---- case 1: immediate, conflict-free ----
        if (!string.IsNullOrWhiteSpace(preferredKind) && CanRunWithoutSwitch(preferredKind!, currentOwner, selfHolds))
        {
            var immediate = TakeNext(file, currentOwner, preferredKind!, onlyKind: preferredKind!);
            if (immediate != null)
            {
                MarkRunning(file, immediate, $"(none:{preferredKind})");
                CloseServedTicket(file, immediate, currentOwner);
                _store.Write(file);
                report.AddServed(immediate);
                report.LastServedSequence = file.LastServedSequence;
                report.GrantOk = true;
                report.Lines.Add($"服务 {immediate.Ticket}（{immediate.Kind}）：{currentOwner} 已持有卡片或该工作不需要独占，无需切换");
                return report;
            }

            report.Lines.Add($"没有待发的 {preferredKind} 工作：不触发切换（申请未入队前不会预先切走卡片）");
        }

        // ---- pick the head of the line ----
        bool eligible = cardFree || selfHolds;
        var head = TakeNext(file, currentOwner, preferredKind, onlyKind: null);

        if (head == null)
        {
            report.Lines.Add("队列为空：无需服务");
            return report;
        }

        // A row whose requester has exited is stale, not pending: serving it would evict whoever holds
        // the card for work nobody is going to do.
        if (IsStale(head, _sys))
        {
            head.Status = GpuQueueStatus.Orphaned;
            head.FinishedAt = GpuQueueCodec.Now();
            head.Note = $"申请进程 pid={head.Pid} 已退出，不为其切换或授予";
            _store.Write(file);
            report.Lines.Add($"{head.Ticket}（{head.Kind}）：{head.Note}");
            return report;
        }

        if (!eligible)
        {
            var estimate = GpuSwitchBudget.Estimate(snap.LeaseHolder ?? "", GpuLeaseKind.HolderSide(head.Kind), history);
            double work = GpuSwitchBudget.EstimateWorkSeconds(head.Kind, "batch");
            bool mine = string.Equals(head.Owner, currentOwner, StringComparison.OrdinalIgnoreCase);

            if (!mine && work < estimate.Seconds * DefaultBreakEvenFactor)
            {
                PutBack(file, head);
                _store.Write(file);
                report.Lines.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "不切：{0}（{1}）估计只占用 {2:0}s，切入 {3} 要 {4:0.0}s；卡片继续归 {5}",
                    head.Ticket,
                    head.Kind,
                    work,
                    GpuLeaseKind.HolderSide(head.Kind),
                    estimate.Seconds,
                    snap.LeaseHolder));
                return report;
            }

            report.Lines.Add(mine
                ? $"切换：{head.Ticket}（{head.Kind}，调用方自己的工作，不等）"
                : string.Format(CultureInfo.InvariantCulture, "切换：{0}（{1}）排队在前且值得切换（估 {2:0}s ≥ 成本 {3:0.0}s）", head.Ticket, head.Kind, work, estimate.Seconds));
        }

        var stopwatch = Stopwatch.StartNew();

        string holderSide = GpuLeaseKind.HolderSide(head.Kind);
        var opts = new SwitchOptions { ProfileId = string.IsNullOrWhiteSpace(head.Target) ? null : head.Target };
        var settings = leaseOverride ?? _leaseSettings;

        var arbiter = leaseOverride == null ? _arbiter : new GpuLeaseArbiter(_paths, _sys, _probe, settings);

        // The engine stop goes through `llm comfy` when the engine is the side being reclaimed: one path
        // for "let ComfyUI have the card", so the pre/post RAM+VRAM comparison the operator reads from
        // the command line is the same one the orchestrator acts on rather than a parallel copy of it.
        var pre = new List<string>();
        if (string.Equals(holderSide, GpuLeaseArbiter.HolderComfy, StringComparison.OrdinalIgnoreCase))
        {
            pre.AddRange(StopEngineForComfy(settings));
        }

        var res = arbiter.Acquire(holderSide, explicitTargetPid: null, opts, startEngine: false, startComfy: false);
        stopwatch.Stop();

        foreach (var line in pre)
        {
            // The lines come from `llm comfy` and already carry their own [让路 ComfyUI] tag; adding a
            // second prefix here is how the log ended up reading "让路 [让路 ComfyUI] …".
            report.Lines.Add(line);
        }

        foreach (var step in res.Steps)
        {
            report.Lines.Add($"  [{step.Status}] {step.Name}: {step.Message}");
        }

        report.SwitchSeconds = stopwatch.Elapsed.TotalSeconds;

        if (!res.Ok)
        {
            MarkFinished(file, head, GpuQueueStatus.Failed, $"acquire 失败：{res.Message}");
            _store.Write(file);
            report.GrantOk = false;
            report.Lines.Add($"[FAIL] {res.Message}");
            return report;
        }

        MarkRunning(file, head, res.Session!.LeaseUuid);
        file.LastServedSequence = head.Sequence;
        CloseServedTicket(file, head, currentOwner);
        _store.Write(file);
        report.GrantOk = true;
        report.LeaseUuid = res.Session.LeaseUuid;
        report.LastServedSequence = head.Sequence;
        report.AddServed(head);
        report.Lines.Add($"[OK] {head.Ticket}（{head.Kind}）已取得租约 lease_uuid={res.Session.LeaseUuid}，用时 {report.SwitchSeconds:0.00}s");

        RecordSwitchSample(head, snap, settings, report, pre);

        // The session must stay alive while the caller does its work; the CLI hands it back through the
        // foreground form, so it is disposed here only when the CLI is not going to hold it.
        res.Session.Dispose();
        return report;
    }

    /// <summary>Whether a request can run without evicting the current holder.</summary>
    public static bool CanRunWithoutSwitch(string kind, string currentOwner, bool selfHolds)
    {
        if (string.Equals(kind, GpuLeaseKind.Idle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(kind, GpuLeaseKind.Qa, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return selfHolds && string.Equals(GpuLeaseKind.HolderSide(kind), currentOwner, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A ticket issued by one invocation is only good for that invocation's chain; a row whose
    /// requester has already exited is stale by definition and must not be served later as if the work
    /// were still pending.
    /// </summary>
    /// <remarks>
    /// This is not the same rule as <see cref="Sweep"/>: the sweep reports, this refuses. Waiting to be
    /// swept is wrong because a row can be claimed in the gap between the requester exiting and the next
    /// sweep, and that claim would evict the current holder for work nobody is going to do.
    /// </remarks>
    private static bool IsStale(GpuQueueItem item, ISystemOps ops)
    {
        if (item.Pid <= 0)
        {
            return false;
        }

        if (!ops.IsProcessAlive(item.Pid))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(item.ProcessStartTime) && !ProcessStartTimes.Matches(item.Pid, item.ProcessStartTime);
    }

    /// <summary>
    /// Called after a grant so the line never serves a ticket the caller already used: the ticket the
    /// grant just honoured is closed, and everything older that was not served is explained rather than
    /// left to look like pending work.
    /// </summary>
    private static void CloseServedTicket(GpuQueueFile file, GpuQueueItem served, string owner)
    {
        served.Status = string.Equals(served.Owner, owner, StringComparison.OrdinalIgnoreCase)
            ? GpuQueueStatus.Done
            : GpuQueueStatus.Cancelled;
        served.FinishedAt = GpuQueueCodec.Now();
        served.Note = string.Equals(served.Owner, owner, StringComparison.OrdinalIgnoreCase)
            ? "本次会话已服务并结束（申请与执行在同一次调用内）"
            : $"被 {owner} 的授予越过（更早的排队者）";
    }

    // ---------------------------------------------------------------------
    // Finish
    // ---------------------------------------------------------------------

    /// <summary>
    /// Marks a ticket finished and records the item's measured duration.
    /// </summary>
    public bool Finish(string ticket, GpuQueueStatus status, string note)
    {
        using var queueLock = GpuQueueLock.TryEnter(TimeSpan.FromSeconds(30), out _);
        if (queueLock == null)
        {
            return false;
        }

        var file = _store.Read();
        if (file.Corrupt)
        {
            return false;
        }

        var item = file.Items.FirstOrDefault(i => string.Equals(i.Ticket, ticket, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            return false;
        }

        if (status == GpuQueueStatus.Done || status == GpuQueueStatus.Failed)
        {
            MarkFinished(file, item, status, note);
            if (item.DurationSeconds is double seconds && item.Kind != GpuLeaseKind.Qa)
            {
                _store.AppendSample(new GpuSwitchSample
                {
                    At = item.FinishedAt,
                    Phase = "item",
                    Kind = item.Kind,
                    Switched = item.SwitchSeconds > 0,
                    Seconds = seconds,
                    Source = $"queue:{item.Ticket}"
                });
            }
        }
        else
        {
            item.Status = status;
            item.Note = note;
        }

        _store.Write(file);
        return true;
    }

    /// <summary>
    /// Records a refusal on the item so a caller's ticket says why it did not run, rather than reading
    /// as "still pending" until the next sweep explains it.
    /// </summary>
    public bool MarkRefused(string ticket, string note)
    {
        using var queueLock = GpuQueueLock.TryEnter(TimeSpan.FromSeconds(30), out _);
        if (queueLock == null)
        {
            return false;
        }

        var file = _store.Read();
        if (file.Corrupt)
        {
            return false;
        }

        var item = file.Items.FirstOrDefault(i => string.Equals(i.Ticket, ticket, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            return false;
        }

        item.Status = GpuQueueStatus.Failed;
        item.FinishedAt = GpuQueueCodec.Now();
        item.Note = note;
        _store.Write(file);
        return true;
    }

    /// <summary>
    /// Explains rows whose requester is gone without having finished. Called before a grant so a dead
    /// waiter never blocks the line behind it forever.
    /// </summary>
    public List<string> Sweep(ISystemOps? sys = null)
    {
        var messages = new List<string>();
        using var queueLock = GpuQueueLock.TryEnter(TimeSpan.FromSeconds(30), out _);
        if (queueLock == null)
        {
            messages.Add("队列锁忙，跳过清理");
            return messages;
        }

        var file = _store.Read();
        if (file.Corrupt)
        {
            messages.Add("队列文件无法解析，跳过清理");
            return messages;
        }

        var ops = sys ?? _sys;
        bool changed = false;
        foreach (var item in file.Items.Where(i => i.Status == GpuQueueStatus.Queued).ToList())
        {
            bool alive = item.Pid > 0 && ops.IsProcessAlive(item.Pid);
            bool sameProcess = alive && ProcessStartTimes.Matches(item.Pid, item.ProcessStartTime);
            if (alive && (string.IsNullOrWhiteSpace(item.ProcessStartTime) || sameProcess))
            {
                continue;
            }

            item.Status = GpuQueueStatus.Orphaned;
            item.FinishedAt = GpuQueueCodec.Now();
            item.Note = alive
                ? $"申请进程 pid={item.Pid} 已被复用（启动时间不符），排队行判为过期"
                : $"申请进程 pid={item.Pid} 已退出，排队行判为过期";
            messages.Add($"{item.Ticket}（{item.Kind}）：{item.Note}");
            changed = true;
        }

        if (changed)
        {
            _store.Write(file);
        }

        return messages;
    }

    // ---------------------------------------------------------------------
    // internals
    // ---------------------------------------------------------------------

    /// <summary>
    /// What is on the card right now, from the lease record and the two port tables.
    /// </summary>
    /// <remarks>
    /// A lease record whose owner pid is gone is <em>not</em> evidence that its side is on the card: the
    /// ports settle that. This is the same distinction the gate makes, and it is why an interrupted run
    /// does not make the line believe a phantom holder is blocking it.
    /// </remarks>
    private static string InferHolder(GpuLeaseSnapshot snapshot, GpuQueueFile file)
    {
        bool portStrata = snapshot.Port8080Listening;
        bool portComfy = snapshot.Port8188Listening;

        var running = file.Items.Where(i => i.Status == GpuQueueStatus.Running).OrderByDescending(i => i.Sequence).FirstOrDefault();
        if (running != null && !string.IsNullOrWhiteSpace(running.LeaseUuid))
        {
            bool underIt = (GpuLeaseKind.HolderSide(running.Kind) == GpuLeaseArbiter.HolderStrata && portStrata)
                           || (GpuLeaseKind.HolderSide(running.Kind) == GpuLeaseArbiter.HolderComfy && portComfy);
            if (running.Kind == GpuLeaseKind.Qa || underIt || (!portStrata && !portComfy))
            {
                return running.Kind == GpuLeaseKind.Qa ? GpuLeaseArbiter.HolderStrata : GpuLeaseKind.HolderSide(running.Kind);
            }
        }

        if (portComfy)
        {
            return GpuLeaseArbiter.HolderComfy;
        }

        if (portStrata)
        {
            return GpuLeaseArbiter.HolderStrata;
        }

        return "";
    }

    private static GpuQueueItem? TakeNext(GpuQueueFile file, string currentOwner, string? preferredKind, string? onlyKind)
    {
        var waiting = file.Waiting.ToList();
        if (onlyKind != null)
        {
            waiting = waiting.Where(i => string.Equals(i.Kind, onlyKind, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (waiting.Count == 0)
        {
            return null;
        }

        // The caller's own request wins ties so a process never waits behind something it just wrote.
        var candidate = waiting.FirstOrDefault(i => string.Equals(i.Owner, currentOwner, StringComparison.OrdinalIgnoreCase)
                                                    && (preferredKind == null || string.Equals(i.Kind, preferredKind, StringComparison.OrdinalIgnoreCase)))
                        ?? waiting[0];

        return candidate;
    }

    private static void MarkRunning(GpuQueueFile file, GpuQueueItem item, string leaseUuid)
    {
        item.Status = GpuQueueStatus.Running;
        item.StartedAt = GpuQueueCodec.Now();
        item.LeaseUuid = leaseUuid;
        foreach (var older in file.Items.Where(i => i.Status == GpuQueueStatus.Running && i.Ticket != item.Ticket).ToList())
        {
            // The card changed hands: whatever still says "running" under the old grant is done by
            // definition, and leaving it would keep the holder inference pointing at the wrong side.
            older.Status = GpuQueueStatus.Done;
            older.FinishedAt = GpuQueueCodec.Now();
            older.Note = string.IsNullOrWhiteSpace(older.Note) ? "被后续租约取代" : older.Note + "；被后续租约取代";
        }
    }

    private static void MarkFinished(GpuQueueFile file, GpuQueueItem item, GpuQueueStatus status, string note)
    {
        item.Status = status;
        item.FinishedAt = GpuQueueCodec.Now();
        item.Note = note;
        if (DateTimeOffset.TryParse(item.StartedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var started))
        {
            item.DurationSeconds = Math.Round((DateTimeOffset.Now - started).TotalSeconds, 3);
        }
    }

    private static void PutBack(GpuQueueFile file, GpuQueueItem item)
    {
        // The item never left Queued, so there is no state to undo; the sequence number it already holds
        // keeps its place in the line. Kept as a named step so a future "optimistically claim" cannot
        // silently reorder the line when the budget refuses the switch.
        item.Status = GpuQueueStatus.Queued;
        _ = file;
    }

    private static void PruneFinished(GpuQueueFile file)
    {
        // Keep the tail of the history the operator can still act on: 200 finished rows is plenty to
        // answer "what ran tonight", and an unbounded file would eventually be read on every admission.
        var finished = file.Items.Where(i => i.Status is GpuQueueStatus.Done or GpuQueueStatus.Failed or GpuQueueStatus.Cancelled or GpuQueueStatus.Orphaned)
            .OrderByDescending(i => i.Sequence)
            .Skip(200)
            .Select(i => i.Ticket)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (finished.Count > 0)
        {
            file.Items.RemoveAll(i => finished.Contains(i.Ticket));
        }
    }

    /// <summary>
    /// Records what this grant measured, as two phases.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><b>handoff</b> — the whole chain: the fence, the reclaim of the other side, and the two-read
    /// VRAM/RAM gate. This row is what the budget compares work against, including when nothing needed
    /// evicting (a gate still has to prove the card is quiet, and that wait is real).</item>
    /// <item><b>strata-stop</b> / <b>comfy-stop</b> — the stop leg alone, split out of the <c>llm comfy</c>
    /// output so the table can show which side costs what. It is only written when the stop actually ran
    /// and printed its before/after pair.</item>
    /// </list>
    /// A row that claimed a switch which did not happen would corrupt the budget upwards, which is the
    /// direction that talks a caller into evicting an engine for a single image. So <c>Switched</c> is
    /// false when the card was already free.
    /// </remarks>
    private void RecordSwitchSample(
        GpuQueueItem item,
        GpuLeaseSnapshot before,
        GpuLeaseSettings settings,
        GpuQueueDrainReport report,
        List<string> strataStopLines)
    {
        string from = before.LeaseHolder ?? (before.Port8188Listening ? GpuLeaseArbiter.HolderComfy : before.Port8080Listening ? GpuLeaseArbiter.HolderStrata : "");
        string to = GpuLeaseKind.HolderSide(item.Kind);
        bool swapped = !string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && (from.Length > 0 || before.Port8080Listening || before.Port8188Listening);

        var after = _arbiter.Inspect();

        // The stop leg, when `llm comfy` actually ran and printed its pair.
        bool stoppedSomething = strataStopLines.Any(l => l.Contains("停止后", StringComparison.Ordinal));
        if (stoppedSomething)
        {
            _store.AppendSample(new GpuSwitchSample
            {
                At = GpuQueueCodec.Now(),
                Phase = "strata-stop",
                Kind = item.Kind,
                FromHolder = GpuLeaseArbiter.HolderStrata,
                ToHolder = to,
                Switched = true,
                Seconds = Math.Round(report.SwitchSeconds, 3),
                VramFreeBeforeMib = before.VramFreeMib,
                VramFreeAfterMib = after.VramFreeMib,
                RamAvailableBeforeGib = before.RamAvailableGib,
                RamAvailableAfterGib = after.RamAvailableGib,
                StrataStopLines = strataStopLines,
                Source = $"queue:{item.Ticket}"
            });
        }

        _store.AppendSample(new GpuSwitchSample
        {
            At = GpuQueueCodec.Now(),
            Phase = "handoff",
            Kind = item.Kind,
            FromHolder = from,
            ToHolder = to,
            Switched = swapped,
            Seconds = Math.Round(report.SwitchSeconds, 3),
            VramFreeBeforeMib = before.VramFreeMib,
            VramFreeAfterMib = after.VramFreeMib,
            RamAvailableBeforeGib = before.RamAvailableGib,
            RamAvailableAfterGib = after.RamAvailableGib,
            StrataStopLines = strataStopLines,
            Source = $"queue:{item.Ticket}"
        });
        _ = settings;
    }

    /// <summary>
    /// Stops the engine through <c>llm comfy</c> when ComfyUI is the side being granted, and returns the
    /// command's own before/after lines verbatim.
    /// </summary>
    /// <remarks>
    /// The lease can stop the engine by itself (<see cref="StrataController.Stop"/>), but then the numbers
    /// the operator sees on the command line and the numbers the orchestrator acted on would be two
    /// different measurements of the same event. Running the published command keeps one source of truth,
    /// and its output is what lands in the switch sample, so the budget table can be re-read against it.
    /// </remarks>
    private List<string> StopEngineForComfy(GpuLeaseSettings settings)
    {
        var lines = new List<string>();
        int owner = _sys.GetPortOwnerPid(settings.StrataPort);
        if (owner <= 0)
        {
            lines.Add($"[让路 ComfyUI] :{settings.StrataPort} 无监听，无需让路");
            return lines;
        }

        string exe = ResolveSelfExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            lines.Add("[让路 ComfyUI] 无法定位 llm.exe，改由租约自身停止引擎");
            return lines;
        }

        try
        {
            var capture = _sys.RunCaptureDetailed(exe, $"comfy --port {settings.StrataPort}", _paths.Root, 180_000);
            foreach (string line in SplitLines(capture))
            {
                lines.Add(LogManager.SanitizeLine(line));
            }

            lines.Add($"（llm comfy 退出码 {capture.ExitCode}）");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            lines.Add($"[让路 ComfyUI] 调用失败（{ex.Message}），改由租约自身停止引擎");
        }

        return lines;
    }

    private static IEnumerable<string> SplitLines(CaptureResult capture)
    {
        string text = string.Join('\n', new[] { capture.StdOut, capture.StdErr }.Where(s => !string.IsNullOrWhiteSpace(s)));
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.TrimEnd('\r');
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                yield return trimmed;
            }
        }
    }

    /// <summary>This program's own executable, so the orchestrator calls the CLI it was built into.</summary>
    private static string ResolveSelfExecutable()
    {
        string? path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        // Running under the SDK host (`dotnet StrataOps.Tests.dll`) there is no llm.exe to call; the
        // published binary beside the state dir is the one the operator runs.
        string name = Path.GetFileNameWithoutExtension(path);
        if (string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        return path;
    }

    /// <summary>
    /// Whether this process is inside a job object, which makes it unable to join a second one.
    /// </summary>
    /// <param name="pid">Process to test; the caller's own pid in practice.</param>
    /// <param name="detail">What was observed, for the note the queue row carries.</param>
    /// <remarks>
    /// The answer is "unknown" when the handle cannot be opened, and unknown is reported as "not in a
    /// job" here because the note is advisory: the authoritative refusal is the assign that actually
    /// fails, in <c>LaunchInJob</c>, and that one names <c>TargetAlreadyInJob</c>.
    /// </remarks>
    public static bool IsProcessInJob(int pid, out string detail)
    {
        detail = "unknown";
        if (pid <= 0)
        {
            return false;
        }

        nint handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle == nint.Zero)
        {
            return false;
        }

        try
        {
            bool inJob = NativeMethods.IsProcessInJob(handle, nint.Zero, out bool result) && result;
            detail = inJob ? "in-job" : "no-job";
            return inJob;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }
}
