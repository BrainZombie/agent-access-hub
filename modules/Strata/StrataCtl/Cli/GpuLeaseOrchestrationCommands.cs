using System.Globalization;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    /// <summary>
    /// The orchestrated surface of <c>llm gpu-lease</c>: one entry point per kind of GPU work, a FIFO
    /// line in front of the lease, and the measured budget that decides whether switching is worth it.
    /// </summary>
    /// <remarks>
    /// Every verb here either measures something (NVML, port table, process start time, wall clock) or
    /// refuses with the numbers that made it refuse. A grant is never reported as successful because the
    /// command exited zero: it needs the lease record, the port, and the VRAM reading behind it.
    /// </remarks>
    private static int RunGpuLeaseOrchestrated(string verb, string[] rest, OpsPaths paths)
    {
        bool json = false;
        bool noStart = false;
        _ = noStart;
        bool force = false;
        bool allowNested = false;
        string owner = "";
        string label = "";
        string size = "batch";
        string? uuid = null;
        string? target = null;
        string? profileId = null;
        int limit = 20;
        var leaseSettings = new GpuLeaseSettings();

        for (int i = 0; i < rest.Length; i++)
        {
            SplitInlineValue(rest[i], out string name, out string? inline);
            if (!name.StartsWith('-'))
            {
                if (target == null)
                {
                    target = name;
                }
                else if (profileId == null)
                {
                    profileId = name;
                }

                continue;
            }

            if (IsFlag(name, "--json", "-json"))
            {
                json = true;
            }
            else if (IsFlag(name, "--no-start", "-nostart", "--nostart"))
            {
                // Accepted for CLI symmetry with the raw acquire verbs. The orchestrated grant never
                // launches either side itself: the caller's own work is what needs the card, so a launch
                // here would start something the lease could not name as the requester's process.
                noStart = true;
                _ = noStart;
            }
            else if (IsFlag(name, "--start", "-start"))
            {
                noStart = false;
                _ = noStart;
            }
            else if (IsFlag(name, "--force", "-force"))
            {
                force = true;
            }
            else if (IsFlag(name, "--allow-nested", "-allownested"))
            {
                allowNested = true;
            }
            else if (IsFlag(name, "--owner", "-owner"))
            {
                if (!TryReadValue(rest, ref i, name, inline, out string value, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                owner = value;
            }
            else if (IsFlag(name, "--label", "-label", "--note", "-note"))
            {
                if (!TryReadValue(rest, ref i, name, inline, out string value, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                label = value;
            }
            else if (IsFlag(name, "--size", "-size"))
            {
                if (!TryReadValue(rest, ref i, name, inline, out string value, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                size = value;
            }
            else if (IsFlag(name, "--uuid", "-uuid", "--lease", "-lease"))
            {
                if (!TryReadValue(rest, ref i, name, inline, out string value, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                uuid = value;
            }
            else if (IsFlag(name, "--root", "-root"))
            {
                if (!TryReadValue(rest, ref i, name, inline, out string value, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                paths = new OpsPaths(value);
            }
            else if (IsFlag(name, "--port", "-port", "--strata-port"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 1, 65535, out int port, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                leaseSettings.StrataPort = port;
            }
            else if (IsFlag(name, "--comfy-port", "-comfyport"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 1, 65535, out int port, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                leaseSettings.ComfyPort = port;
            }
            else if (IsFlag(name, "--grace", "-grace"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 1, 120, out int grace, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                leaseSettings.GraceSeconds = grace;
            }
            else if (IsFlag(name, "--prefer-pid", "-preferpid"))
            {
                // The prefer-pid form belongs to the raw lease (`acquire --pid`); the orchestrated verbs
                // take the target from the line, so an explicit pid is refused rather than quietly ignored.
                if (!TryReadIntValue(rest, ref i, name, inline, 1, int.MaxValue, out _, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                Console.Error.WriteLine("orchestrated 动词不接受 --prefer-pid：要按 pid 回收请用 llm gpu-lease acquire comfyui --pid N");
                return 2;
            }
            else if (IsFlag(name, "-n", "--limit", "-limit"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 1, 500, out int n, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                limit = n;
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                return 2;
            }
        }

        var orchestrator = new GpuLeaseOrchestrator(paths, leaseSettings: leaseSettings);
        string self = string.IsNullOrWhiteSpace(owner) ? $"pid-{Environment.ProcessId}" : owner;

        return verb switch
        {
            "request" or "admit" => RunGpuLeaseRequest(orchestrator, target, profileId, label, size, self, force, allowNested, json),
            "grant" or "drain" => RunGpuLeaseGrant(orchestrator, target, self, json),
            "finish" or "report" => RunGpuLeaseFinish(orchestrator, target, json),
            "queue" or "list" => RunGpuLeaseQueue(orchestrator, json, limit),
            "enqueue" => RunGpuLeaseEnqueue(orchestrator, target, self, json),
            "budget" => RunGpuLeaseBudget(orchestrator, json),
            "run" or "exec" => RunGpuLeaseOrchestratedRun(orchestrator, target, profileId, self, size, force, allowNested, json),
            "cancel" => RunGpuLeaseCancel(orchestrator, target, json),
            "sweep" => RunGpuLeaseSweep(orchestrator, json),
            _ => 2
        };
    }

    /// <summary><c>request</c>: decide admission and join the line, without touching the card.</summary>
    private static int RunGpuLeaseRequest(
        GpuLeaseOrchestrator orchestrator,
        string? kind,
        string? profileId,
        string label,
        string size,
        string owner,
        bool force,
        bool allowNested,
        bool json)
    {
        string k = (kind ?? "").Trim().ToLowerInvariant();
        if (!GpuLeaseKind.IsKnown(k))
        {
            Console.Error.WriteLine("用法: llm gpu-lease request <strata|comfyui|qa|idle> [<profile>] [--label TEXT] [--size small|single|batch|long] [--force] [--json]");
            return 2;
        }

        var decision = orchestrator.Admit(new GpuQueueRequest
        {
            Kind = k,
            Label = label,
            Owner = owner,
            Target = k == GpuLeaseKind.Strata ? (profileId ?? "") : "",
            Size = size,
            Force = force,
            AllowNested = allowNested
        });

        PrintAdmission(decision, json);
        if (!decision.Admitted)
        {
            return decision.Code is "not-worth-switching" ? 3 : 1;
        }

        return 0;
    }

    /// <summary><c>grant</c>: serve the line for the given holder side, once.</summary>
    private static int RunGpuLeaseGrant(GpuLeaseOrchestrator orchestrator, string? holder, string owner, bool json)
    {
        string side = (holder ?? "").Trim().ToLowerInvariant();
        if (side is not (GpuLeaseArbiter.HolderStrata or GpuLeaseArbiter.HolderComfy))
        {
            Console.Error.WriteLine("用法: llm gpu-lease grant <strata|comfyui> [--owner O] [--json]");
            return 2;
        }

        orchestrator.Sweep();
        var report = orchestrator.Drain(owner, side);
        PrintDrainReport(report, json);
        return report.GrantOk || report.Served == 0 ? 0 : 1;
    }

    /// <summary><c>finish</c>: close the caller's ticket and record what the work actually took.</summary>
    private static int RunGpuLeaseFinish(GpuLeaseOrchestrator orchestrator, string? ticket, bool json)
    {
        if (string.IsNullOrWhiteSpace(ticket))
        {
            Console.Error.WriteLine("用法: llm gpu-lease finish <ticket> [--json]");
            return 2;
        }

        bool ok = orchestrator.Finish(ticket!.Trim(), GpuQueueStatus.Done, "调用方报告完成");
        if (json)
        {
            WriteJson(new { ok, ticket });
        }
        else
        {
            Console.WriteLine(ok ? $"[OK] {ticket} 已结单" : $"[ERR] 找不到票号 {ticket}");
        }

        return ok ? 0 : 2;
    }

    /// <summary><c>queue</c>: the line as it stands, without touching anything.</summary>
    private static int RunGpuLeaseQueue(GpuLeaseOrchestrator orchestrator, bool json, int limit)
    {
        var file = orchestrator.Store.Read();
        var snap = orchestrator.Arbiter.Inspect();
        if (json)
        {
            WriteJson(new
            {
                card = new
                {
                    lease_holder = snap.LeaseHolder,
                    lease_uuid = snap.LeaseUuid,
                    strata_listening = snap.Port8080Listening,
                    comfy_listening = snap.Port8188Listening,
                    vram_free_mib = snap.VramFreeMib,
                    ram_available_gib = Math.Round(snap.RamAvailableGib, 2)
                },
                last_sequence = file.LastSequence,
                last_served_sequence = file.LastServedSequence,
                items = file.Items.OrderByDescending(i => i.Sequence).Take(limit).Select(i => new
                {
                    sequence = i.Sequence,
                    ticket = i.Ticket,
                    kind = i.Kind,
                    status = i.Status.ToString(),
                    label = i.Label,
                    owner = i.Owner,
                    pid = i.Pid,
                    requested_at = i.RequestedAt,
                    started_at = i.StartedAt,
                    finished_at = i.FinishedAt,
                    lease_uuid = i.LeaseUuid,
                    duration_s = i.DurationSeconds,
                    switch_s = i.SwitchSeconds,
                    note = i.Note
                })
            });
            return 0;
        }

        Console.WriteLine($"[卡片] {(snap.LeaseHolder == null ? "无租约" : $"{snap.LeaseHolder} lease_uuid={snap.LeaseUuid}")}"
            + $"  :{orchestrator.LeaseSettings.StrataPort}={(snap.Port8080Listening ? "监听" : "空闲")}"
            + $"  :{orchestrator.LeaseSettings.ComfyPort}={(snap.Port8188Listening ? "监听" : "空闲")}"
            + $"  空闲 VRAM {F0(snap.VramFreeMib ?? 0)} MiB  可用 RAM {F1(snap.RamAvailableGib)} GiB");

        var items = file.Items.OrderByDescending(i => i.Sequence).Take(limit).ToList();
        if (items.Count == 0)
        {
            Console.WriteLine("（队列为空）");
            return 0;
        }

        Console.WriteLine("seq  票号       类型     状态        等待/耗时   发起者            标签");
        var waiting = file.Waiting.ToList();
        foreach (var item in items)
        {
            string timing = item.DurationSeconds is double d
                ? $"{d:0.0}s"
                : item.Status == GpuQueueStatus.Queued ? $"#{waiting.FindIndex(w => w.Ticket == item.Ticket) + 1}" : "-";
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-4} {1,-10} {2,-8} {3,-11} {4,-11} {5,-17} {6}",
                item.Sequence,
                item.Ticket,
                item.Kind,
                GpuQueueStatusText.Of(item.Status),
                timing,
                item.Owner,
                item.Label));
            if (!string.IsNullOrWhiteSpace(item.Note) && item.Status is GpuQueueStatus.Failed or GpuQueueStatus.Orphaned)
            {
                Console.WriteLine($"       ↳ {item.Note}");
            }
        }

        return 0;
    }

    /// <summary>
    /// <c>enqueue</c>: the one-line form a caller uses before it starts GPU work. Exit 0 = admitted,
    /// 3 = refused (with the numbers on stdout/stderr). No grant, no state but the queue row.
    /// </summary>
    private static int RunGpuLeaseEnqueue(GpuLeaseOrchestrator orchestrator, string? kind, string owner, bool json)
    {
        string k = (kind ?? "").Trim().ToLowerInvariant();
        if (!GpuLeaseKind.IsKnown(k))
        {
            Console.Error.WriteLine("用法: llm gpu-lease enqueue <strata|comfyui|qa|idle> [--label TEXT] [--size ...] [--json]");
            return 2;
        }

        var decision = orchestrator.Admit(new GpuQueueRequest { Kind = k, Owner = owner });
        PrintAdmission(decision, json);
        return decision.Admitted ? 0 : 3;
    }

    /// <summary><c>budget</c>: the switch cost table, from measured samples and nothing else.</summary>
    private static int RunGpuLeaseBudget(GpuLeaseOrchestrator orchestrator, bool json)
    {
        var samples = orchestrator.Store.ReadSamples();
        var phases = new[] { "strata-stop", "comfy-stop", "handoff", "comfy-cold", "item" };
        var rows = new List<(string Phase, int N, double Median, double Min, double Max, string Basis)>();

        foreach (string phase in phases)
        {
            var values = samples.Where(s => string.Equals(s.Phase, phase, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Seconds)
                .OrderBy(v => v)
                .ToList();
            if (values.Count == 0)
            {
                bool seeded = GpuSwitchBudget.SeedCostsSeconds.ContainsKey(phase);
                rows.Add((phase, 0, seeded ? GpuSwitchBudget.SeedCostsSeconds[phase] : 0, 0, 0, seeded ? "种子值（尚无实测）" : "无数据"));
                continue;
            }

            double median = values.Count % 2 == 1
                ? values[values.Count / 2]
                : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2.0;
            rows.Add((phase, values.Count, median, values[0], values[^1], "实测"));
        }

        if (json)
        {
            WriteJson(new
            {
                samples = samples.Count,
                rows = rows.Select(r => new
                {
                    phase = r.Phase,
                    n = r.N,
                    median_s = Math.Round(r.Median, 3),
                    min_s = Math.Round(r.Min, 3),
                    max_s = Math.Round(r.Max, 3),
                    basis = r.Basis
                })
            });
            return 0;
        }

        Console.WriteLine("阶段            样本  中位数   最小     最大     依据");
        foreach (var r in rows)
        {
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-14} {1,4}  {2,7:0.0}s {3,7:0.0}s {4,7:0.0}s  {5}",
                r.Phase,
                r.N,
                r.Median,
                r.Min,
                r.Max,
                r.Basis));
        }

        Console.WriteLine();
        Console.WriteLine("规模词 → 预计占用（秒），预算门禁用它和切换成本比：");
        string[] kinds = { GpuLeaseKind.Qa, GpuLeaseKind.Comfy, GpuLeaseKind.Strata };
        string[] sizes = GpuSwitchBudget.KnownSizes.Where(s => s != "single").ToArray();
        foreach (string kind in kinds)
        {
            var cells = sizes.Select(s => $"{s}={GpuSwitchBudget.EstimateWorkSeconds(kind, s):0}s");
            Console.WriteLine($"  {kind,-8} " + string.Join("  ", cells));
        }

        return 0;
    }

    /// <summary>
    /// <c>run</c>: admit the work and, when the card can be taken now, grant it in one step.
    /// </summary>
    /// <remarks>
    /// This is the form a caller can put in a script without knowing the queue: it either returns a lease
    /// it can work under, or it returns the reason it is not worth switching. It does not hold the lease
    /// past its own exit — <c>run</c> is for work whose GPU part the caller drives itself.
    /// </remarks>
    private static int RunGpuLeaseOrchestratedRun(
        GpuLeaseOrchestrator orchestrator,
        string? kind,
        string? profileId,
        string owner,
        string size,
        bool force,
        bool allowNested,
        bool json)
    {
        string k = (kind ?? "").Trim().ToLowerInvariant();
        if (!GpuLeaseKind.IsKnown(k))
        {
            Console.Error.WriteLine("用法: llm gpu-lease run <strata|comfyui|qa|idle> [<profile>] [--size ...] [--force] [--json]");
            return 2;
        }

        var decision = orchestrator.AdmitAndGrant(new GpuQueueRequest
        {
            Kind = k,
            Owner = owner,
            Target = k == GpuLeaseKind.Strata ? (profileId ?? "") : "",
            Size = size,
            Force = force,
            AllowNested = allowNested
        });

        PrintAdmission(decision, json);
        if (!decision.Admitted)
        {
            return decision.Code is "not-worth-switching" ? 3 : 1;
        }

        return decision.Position == -1 ? 0 : 1;
    }

    /// <summary><c>cancel</c>: drop a waiting ticket without running it.</summary>
    private static int RunGpuLeaseCancel(GpuLeaseOrchestrator orchestrator, string? ticket, bool json)
    {
        if (string.IsNullOrWhiteSpace(ticket))
        {
            Console.Error.WriteLine("用法: llm gpu-lease cancel <ticket>");
            return 2;
        }

        bool ok = orchestrator.Finish(ticket!.Trim(), GpuQueueStatus.Cancelled, "操作员取消");
        if (json)
        {
            WriteJson(new { ok, ticket });
        }
        else
        {
            Console.WriteLine(ok ? $"[OK] {ticket} 已取消" : $"[ERR] 找不到票号 {ticket}");
        }

        return ok ? 0 : 2;
    }

    /// <summary><c>sweep</c>: explain rows whose requester died.</summary>
    private static int RunGpuLeaseSweep(GpuLeaseOrchestrator orchestrator, bool json)
    {
        var messages = orchestrator.Sweep();
        if (json)
        {
            WriteJson(new { swept = messages.Count, messages });
        }
        else if (messages.Count == 0)
        {
            Console.WriteLine("[OK] 队列里没有申请者已退出的行");
        }
        else
        {
            foreach (string m in messages)
            {
                Console.WriteLine($"[扫] {m}");
            }
        }

        return 0;
    }

    private static void PrintAdmission(GpuAdmissionDecision decision, bool json)
    {
        if (json)
        {
            WriteJson(new
            {
                admitted = decision.Admitted,
                code = decision.Code,
                reason = decision.Reason,
                ticket = decision.Ticket,
                position = decision.Position,
                current_holder = decision.CurrentHolder,
                estimate_work_s = decision.EstimateWorkSeconds,
                switch_s = Math.Round(decision.EstimatedSwitchSeconds, 3),
                basis = decision.Basis,
                notes = decision.Notes
            });
            return;
        }

        if (!decision.Admitted)
        {
            Console.WriteLine($"[ERR] {decision.Reason}");
            return;
        }

        Console.WriteLine($"[入队] {decision.Ticket}  队列位置 {decision.Position + 1}  当前持有 {(string.IsNullOrEmpty(decision.CurrentHolder) ? "无" : decision.CurrentHolder)}");
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "[预算] 预计占用 {0:0}s，切换成本 {1:0.0}s（{2}）", decision.EstimateWorkSeconds, decision.EstimatedSwitchSeconds, decision.Basis));
        foreach (string note in decision.Notes)
        {
            Console.WriteLine($"[注] {note}");
        }
    }

    private static void PrintDrainReport(GpuQueueDrainReport report, bool json)
    {
        if (json)
        {
            WriteJson(new
            {
                holder = report.Holder,
                lease_uuid = report.LeaseUuid,
                grant_ok = report.GrantOk,
                switch_s = Math.Round(report.SwitchSeconds, 3),
                served = report.ServedItems.Select(i => new { ticket = i.Ticket, kind = i.Kind, sequence = i.Sequence }),
                lines = report.Lines
            });
            return;
        }

        foreach (string line in report.Lines)
        {
            Console.WriteLine(line);
        }
    }
}
