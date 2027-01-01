using System.Globalization;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    /// <summary>
    /// <c>llm gpu-lease</c>: the two-sided GPU lease. Everything this command reports is either a
    /// measurement (NVML / TCP table / process start time) or an explicit "unknown"; nothing is
    /// inferred to make a grant look successful.
    /// </summary>
    private static int RunGpuLease(string[] args, OpsPaths paths)
    {
        if (args.Length == 0)
        {
            PrintGpuLeaseUsage();
            return 2;
        }

        string verb = args[0].Trim().ToLowerInvariant();
        string[] rest = args.Length > 1 ? args[1..] : Array.Empty<string>();

        if (verb is "help" or "--help" or "-h")
        {
            PrintGpuLeaseUsage();
            return 0;
        }

        if (verb is "abandon-child" or "fence-abandon-child")
        {
            return RunGpuLeaseAbandonChild(rest, paths);
        }

        // The orchestrated verbs (request/grant/run/finish/queue/budget/enqueue/cancel/sweep) live in
        // GpuLeaseOrchestrationCommands.cs: they take the same flags and add the line and the budget.
        if (verb is "request" or "admit" or "grant" or "drain" or "run" or "exec"
            or "finish" or "report" or "queue" or "list" or "enqueue" or "budget" or "cancel" or "sweep")
        {
            return RunGpuLeaseOrchestrated(verb, rest, paths);
        }

        var settings = new GpuLeaseSettings();
        bool json = false;
        bool noStart = false;
        bool forceExpired = false;
        int? targetPid = null;
        string? profile = null;
        string? uuid = null;
        var switchOpts = new SwitchOptions { ProfileId = null };
        var positionals = new List<string>();

        for (int i = 0; i < rest.Length; i++)
        {
            SplitInlineValue(rest[i], out string name, out string? inline);
            if (!name.StartsWith('-'))
            {
                positionals.Add(name);
                continue;
            }

            if (IsFlag(name, "--json", "-json"))
            {
                json = true;
            }
            else if (IsFlag(name, "--no-start", "-nostart", "--nostart"))
            {
                noStart = true;
            }
            else if (IsFlag(name, "--force-expired", "-force-expired", "--forceexpired"))
            {
                forceExpired = true;
            }
            else if (IsFlag(name, "--root", "-root"))
            {
                if (!TryReadValue(rest, ref i, name, inline, out string root, out string? rootErr))
                {
                    Console.Error.WriteLine(rootErr);
                    return 2;
                }

                paths = new OpsPaths(root);
            }
            else if (IsFlag(name, "--pid", "-pid"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 1, int.MaxValue, out int pid, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                targetPid = pid;
            }
            else if (IsFlag(name, "--profile", "-profile"))
            {
                if (!TryReadValue(rest, ref i, name, inline, out string value, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                profile = value;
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
            else if (IsFlag(name, "--grace", "-grace"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 1, 120, out int grace, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                settings.GraceSeconds = grace;
            }
            else if (IsFlag(name, "--reclaim-timeout", "-reclaim", "--reclaim"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 5, 600, out int seconds, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                settings.ReclaimTimeoutSeconds = seconds;
            }
            else if (IsFlag(name, "--vram-line", "-vramline", "--vramline"))
            {
                if (!TryReadIntValue(rest, ref i, name, inline, 1, 65536, out int mib, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }

                settings.VramFreeBelowMib = mib;
            }
            else if (!TryApplySwitchFlag(rest, ref i, name, inline, switchOpts, out string? swErr))
            {
                Console.Error.WriteLine(swErr);
                return 2;
            }
        }

        var sys = Win32SystemOps.Instance;
        var probe = HttpProbeClient.Instance;
        var arbiter = new GpuLeaseArbiter(paths, sys, probe, settings);

        switch (verb)
        {
            case "inspect" or "status":
                return RunGpuLeaseInspect(arbiter, json);

            case "acquire":
                if (positionals.Count == 0)
                {
                    Console.Error.WriteLine("用法: llm gpu-lease acquire <strata|comfyui> [<profile>] [--pid N] [--no-start]");
                    return 2;
                }

                if (profile != null)
                {
                    switchOpts.ProfileId = profile;
                }
                else if (positionals.Count > 1)
                {
                    switchOpts.ProfileId = positionals[1];
                }

                return RunGpuLeaseAcquire(arbiter, positionals[0], targetPid, switchOpts, noStart, json, paths);

            case "release":
                if (positionals.Count == 0)
                {
                    Console.Error.WriteLine("用法: llm gpu-lease release <strata|comfyui> [--uuid <lease_uuid>] [--force-expired]");
                    return 2;
                }

                return RunGpuLeaseRelease(arbiter, positionals[0], uuid, forceExpired, json, paths);

            case "verify-abandon":
                return RunGpuLeaseVerifyAbandon(arbiter, json);

            case "run":
                // Foreground form: acquire, keep the lease (and its job) alive until Ctrl+C, then release.
                return RunGpuLeaseForeground(arbiter, positionals, targetPid, switchOpts, noStart, paths);

            default:
                Console.Error.WriteLine($"未知的 gpu-lease 子命令: {verb}");
                PrintGpuLeaseUsage();
                return 2;
        }
    }

    private static void PrintGpuLeaseUsage()
    {
        Console.WriteLine("""
llm gpu-lease — Strata (:8080) 与 ComfyUI (:8188) 的双向 GPU 租约

  llm gpu-lease inspect [--json] [--root DIR] [--port N]
        只读：租约持有方、两个端口、NVML 空闲显存、可用 RAM。不改任何状态。

  llm gpu-lease acquire <strata|comfyui> [<profile>] [--pid N] [--no-start] [--json]
        取得 GPU 租约：先把另一方结束（协作取消 → 宽限 → Job 整树硬杀），
        再做交租门禁（NVML 连续两次 <512 MiB 且 RAM 头寸恢复），然后（默认）拉起本方。
        strata 的 <profile> 是配置档 id/别名；--no-start 只回收 + 门禁，不拉起。

  llm gpu-lease release <strata|comfyui> [--uuid <lease_uuid>] [--force-expired]
        交还租约。只有持有当前这条 lease_uuid 的一方能交还；迟到的交还返回 6。
        --force-expired 可在不依赖活持有者的情况下清理已过期的同侧死租约。

  llm gpu-lease run <strata|comfyui> [<profile>] [--no-start]
        前台持有：拿到租约后保持进程存活（作业对象 KILL_ON_JOB_CLOSE），Ctrl+C 结束并交还。

  llm gpu-lease verify-abandon
        自恢复演练：子进程拿租约后自杀（不交还），父进程验证 WAIT_ABANDONED 接管、
        过期记录清理与无残留。

编排层（FIFO 队列 + 切换预算；工作类型 strata | comfyui | qa | idle）：

  llm gpu-lease request <kind> [<profile>] [--label TEXT] [--size small|single|batch|long] [--force]
        只做准入判断并入队，不碰卡片。预算门禁判定「切换是否值得」，不值得时以 3 退出并打印两个数字。
        --force 覆盖预算门禁（记在队列行上）。

  llm gpu-lease grant <strata|comfyui> [--owner O]
        为当前持有方服务一次队列：`comfyui` 会先走 llm comfy 让路（打印停止前后 RAM/VRAM 对比），
        再 acquire；`strata` 直接 acquire。没票可服务时不触发切换。

  llm gpu-lease run <kind> [<profile>] [--size ...] [--force]
        admit + grant 一条命令，脚本可直接调用。

  llm gpu-lease finish <ticket>       结单并记录本次工作实测耗时（写入 gpu-switch-samples.jsonl）
  llm gpu-lease queue [-n N] [--json] 看队列与卡片现状（只读）
  llm gpu-lease budget [--json]       切换预算表：各阶段实测中位数与规模词估值
  llm gpu-lease sweep                 清理申请进程已退出的排队行
  llm gpu-lease cancel <ticket>       取消一条未执行的排队行

退出码: 0 成功 / 1 错误 / 2 参数 / 3 被占用或阻断 / 4 授予超时 / 5 故障态 / 6 不是当前持有方
""");
    }

    private static int RunGpuLeaseInspect(GpuLeaseArbiter arbiter, bool json)
    {
        var snap = arbiter.Inspect();
        var fault = arbiter.Store.ReadFault();
        if (json)
        {
            WriteJson(new
            {
                lease = new
                {
                    holder = snap.LeaseHolder,
                    lease_uuid = snap.LeaseUuid,
                    expired = snap.LeaseExpired,
                    summary = snap.LeaseSummary,
                    path = arbiter.LeasePath
                },
                ports = new
                {
                    strata = new { port = arbiter.Settings.StrataPort, listening = snap.Port8080Listening, pid = snap.Port8080Pid },
                    comfyui = new { port = arbiter.Settings.ComfyPort, listening = snap.Port8188Listening, pid = snap.Port8188Pid, reachable = snap.ComfyUiReachable }
                },
                card = new
                {
                    vram_free_mib = snap.VramFreeMib,
                    vram_used_mib = snap.VramUsedMib,
                    vram_total_mib = snap.VramTotalMib,
                    ram_available_gib = Math.Round(snap.RamAvailableGib, 2),
                    ram_total_gib = Math.Round(snap.RamTotalGib, 2),
                    nvml_available = snap.VramFreeMib != null
                },
                fault = fault == null ? null : new { fault.Side, fault.Faulted, fault.Reason, fault.LastSmoke, fault.At, fault.Failures }
            });
            return 0;
        }

        Console.WriteLine($"[租约] {snap.LeaseSummary}");
        Console.WriteLine($"[端口] :{arbiter.Settings.StrataPort}={(snap.Port8080Listening ? $"监听 pid={snap.Port8080Pid}" : "空闲")}"
            + $"  :{arbiter.Settings.ComfyPort}={(snap.Port8188Listening ? $"监听 pid={snap.Port8188Pid}" : "空闲")}"
            + $"  ComfyUI {(snap.ComfyUiReachable ? "可达" : "不可达")}");
        Console.WriteLine($"[显存] {GpuHandoffGate.DescribeVram(snap.VramFreeMib, snap.VramUsedMib, snap.VramTotalMib)}");
        Console.WriteLine($"[内存] 可用 {F1(snap.RamAvailableGib)} / {F1(snap.RamTotalGib)} GiB（交租门槛 ≥ {F1(GpuHandoffGate.DefaultMinAvailableRamGib)} GiB）");
        if (fault != null && fault.Faulted)
        {
            Console.WriteLine($"[故障] {fault.Side} 处于故障态：{fault.Reason}");
            Console.WriteLine($"       {fault.LastSmoke}");
        }
        else
        {
            Console.WriteLine("[故障] 无故障态记录");
        }

        return 0;
    }

    private static int RunGpuLeaseAcquire(
        GpuLeaseArbiter arbiter,
        string holder,
        int? targetPid,
        SwitchOptions switchOpts,
        bool noStart,
        bool json,
        OpsPaths paths)
    {
        // PERSISTENT acquisition (t24 hard finding). This CLI call is a TRANSITION, not the owner:
        // it starts a detached holder process, waits for that holder to report "ready" (gate passed,
        // engine listening, payload recorded), and then exits. The lease and the engine belong to the
        // holder; nothing here releases them. `release` stops the holder (or retires the record and
        // signals the holder to exit); `gpu-lease run` remains the "do work and leave" form that owns
        // a KILL_ON_JOB_CLOSE job for the duration of its own call.

        var existing = arbiter.Store.Read();
        if (existing != null && !GpuLeaseStore.IsExpired(existing, arbiter.Settings.LeaseMaxAgeMinutes, Win32SystemOps.Instance, out _)
            && string.IsNullOrWhiteSpace(existing.RetiredAt))
        {
            var res = GpuLeaseResult.Fail(
                GpuLeaseExitCode.LeaseHeld,
                $"已有一个有效租约：holder={existing.Holder} uuid={existing.LeaseUuid} pid={existing.Pid}"
                + (existing.Persistent ? "（持久持有者）" : ""),
                "先 `llm gpu-lease release <holder> --uuid <uuid>` 再 acquire，或 `llm gpu-lease inspect` 查看现状。");
            PrintGpuLeaseResult(res, json);
            return res.ExitCode;
        }

        string runDir = Path.Combine(paths.StateDir, "lease-holder");
        Directory.CreateDirectory(runDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string readyFile = Path.Combine(runDir, $"ready-{stamp}.txt");
        string statusFile = Path.Combine(runDir, "holder-status.json");
        foreach (string stale in Directory.GetFiles(runDir, "ready-*.txt"))
        {
            try { File.Delete(stale); } catch (IOException) { }
        }

        // Run the holder with the same host that is running us: the published single-file exe runs itself,
        // the `dotnet llm.dll` form runs the dll through the dotnet host. ProcessPath already names the
        // dotnet host in that second case, so no assembly-location probing is needed (or safe) here.
        string exe = Environment.ProcessPath ?? "llm.exe";
        int port = switchOpts.Port ?? arbiter.Settings.StrataPort;
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = paths.Root
        };
        psi.ArgumentList.Add(GpuLeaseHolder.Verb);
        psi.ArgumentList.Add("--root"); psi.ArgumentList.Add(paths.Root);
        psi.ArgumentList.Add("--holder"); psi.ArgumentList.Add(holder);
        psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--vram-line"); psi.ArgumentList.Add(arbiter.Settings.VramFreeBelowMib.ToString("0", CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--commit-line"); psi.ArgumentList.Add(arbiter.Settings.MinCommitAvailableGib.ToString("0", CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--ready-file"); psi.ArgumentList.Add(readyFile);
        psi.ArgumentList.Add("--status-file"); psi.ArgumentList.Add(statusFile);
        if (!string.IsNullOrWhiteSpace(switchOpts.ProfileId))
        {
            psi.ArgumentList.Add("--profile"); psi.ArgumentList.Add(switchOpts.ProfileId!);
        }

        if (noStart)
        {
            psi.ArgumentList.Add("--no-start");
        }

        if (targetPid is int explicitPid && explicitPid > 0)
        {
            // The holder reclaims the named process before it reads the card, exactly like the inline
            // path did; the pid is carried in the environment so the holder needs no extra plumbing.
            psi.Environment["STRATAOPS_LEASE_TARGET_PID"] = explicitPid.ToString(CultureInfo.InvariantCulture);
        }

        var holderStart = new System.Diagnostics.Stopwatch();
        holderStart.Start();
        using var holderProc = System.Diagnostics.Process.Start(psi);
        if (holderProc == null)
        {
            var failed = GpuLeaseResult.Fail(GpuLeaseExitCode.Error, "无法启动租约持有者进程");
            PrintGpuLeaseResult(failed, json);
            return failed.ExitCode;
        }

        var lines = new List<string>();
        var ready = new ManualResetEventSlim(false);
        void Pump(StreamReader reader, bool isErr)
        {
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                lock (lines)
                {
                    lines.Add((isErr ? "[err] " : "") + line);
                }

                if (line.StartsWith("holder ready:", StringComparison.Ordinal) || line.StartsWith("holder failed:", StringComparison.Ordinal))
                {
                    ready.Set();
                }
            }
        }

        var outThread = new Thread(() => Pump(holderProc.StandardOutput, false)) { IsBackground = true };
        var errThread = new Thread(() => Pump(holderProc.StandardError, true)) { IsBackground = true };
        outThread.Start();
        errThread.Start();

        bool reported = ready.Wait(TimeSpan.FromSeconds(600));
        holderStart.Stop();

        List<string> snapshot;
        lock (lines)
        {
            snapshot = new List<string>(lines);
        }

        foreach (string line in snapshot)
        {
            if (!json)
            {
                Console.WriteLine(line);
            }
        }

        string? readyLine = snapshot.FirstOrDefault(l => l.StartsWith("holder ready:", StringComparison.Ordinal));
        string? failLine = snapshot.FirstOrDefault(l => l.StartsWith("holder failed:", StringComparison.Ordinal));

        if (!reported || readyLine == null)
        {
            var failed = GpuLeaseResult.Fail(
                GpuLeaseExitCode.LeaseHeld,
                failLine ?? "租约持有者未在 600 s 内报告就绪",
                $"持有者日志：{statusFile}");
            PrintGpuLeaseResult(failed, json);
            try { holderProc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return failed.ExitCode;
        }

        var record = arbiter.Store.Read();
        var ok = new GpuLeaseResult
        {
            Ok = true,
            ExitCode = 0,
            Code = GpuLeaseExitCode.Ok,
            Message = $"{holder} 持久租约已建立，持有者仍在运行",
            Detail = readyLine,
            Record = record
        };
        PrintGpuLeaseResult(ok, json);
        if (!json)
        {
            Console.WriteLine($"[持有] 持有者 pid={holderProc.Id} 已脱离；租约与引擎由它托管，本命令退出不释放任何东西。");
            Console.WriteLine($"[交还] llm gpu-lease release {holder} --uuid {record?.LeaseUuid}");
        }

        _ = paths;
        _ = holderStart;
        return 0;
    }

    private static int RunGpuLeaseRelease(GpuLeaseArbiter arbiter, string holder, string? uuid, bool forceExpired, bool json, OpsPaths paths)
    {
        var current = arbiter.Store.Read();
        string leaseUuid = uuid ?? current?.LeaseUuid ?? "";
        if (string.IsNullOrWhiteSpace(leaseUuid) && !(forceExpired && current != null))
        {
            var none = GpuLeaseResult.Fail(GpuLeaseExitCode.NotHolder, "没有租约记录可以交还");
            PrintGpuLeaseResult(none, json);
            return none.ExitCode;
        }

        // A persistent holder owns the lease: retrying the release until the holder has actually
        // retired the record is what makes `release` a real hand-off rather than a hint.
        bool isExpired = current != null && GpuLeaseStore.IsExpired(current, arbiter.Settings.LeaseMaxAgeMinutes, Win32SystemOps.Instance, out _);
        if (current != null && current.Persistent && current.Pid > 0 && !(forceExpired && isExpired))
        {
            var gen = arbiter.Store.CheckGeneration(leaseUuid, Win32SystemOps.Instance, arbiter.Settings.LeaseMaxAgeMinutes);
            if (!gen.Matched)
            {
                var stale = GpuLeaseResult.Fail(GpuLeaseExitCode.NotHolder, $"租约已不是当前 generation：{gen.Reason}");
                PrintGpuLeaseResult(stale, json);
                return stale.ExitCode;
            }

            SignalHolder(paths, release: true);
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (DateTime.UtcNow < deadline)
            {
                var rec = arbiter.Store.Read();
                if (rec == null || !string.Equals(rec.LeaseUuid, leaseUuid, StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(rec.RetiredAt))
                {
                    var done = new GpuLeaseResult
                    {
                        Ok = true,
                        ExitCode = 0,
                        Code = GpuLeaseExitCode.Ok,
                        Message = $"{holder} 已交还持久租约 {leaseUuid}（持有者已退休记录）"
                    };
                    PrintGpuLeaseResult(done, json);
                    return 0;
                }

                Thread.Sleep(1000);
            }

            // The holder did not retire in time: retire the record ourselves (generation-checked) and
            // kill the holder, so a stuck holder can never keep the card without a lease.
            bool retired = arbiter.Store.RetireExactly(leaseUuid, out string detail);
            try
            {
                using var holderProc = System.Diagnostics.Process.GetProcessById(current.Pid);
                holderProc.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // already gone
            }

            var forced = GpuLeaseResult.Fail(
                retired ? GpuLeaseExitCode.Ok : GpuLeaseExitCode.NotHolder,
                retired
                    ? $"持有者未在 120 s 内自行退休，已由本命令强制退休记录并结束持有者（{detail}）"
                    : $"持有者未在 120 s 内退休，且记录已被别人改动（{detail}）");
            forced.Ok = retired;
            forced.ExitCode = retired ? 0 : forced.ExitCode;
            PrintGpuLeaseResult(forced, json);
            return forced.ExitCode;
        }

        var res = arbiter.Release(holder, leaseUuid, forceExpired);
        PrintGpuLeaseResult(res, json);
        return res.ExitCode;
    }

    private static void SignalHolder(OpsPaths paths, bool release)
    {
        try
        {
            string dir = Path.Combine(paths.StateDir, "lease-holder");
            Directory.CreateDirectory(dir);

            // The holder watches for a per-lease flag file. Writing it into the shared status file used to
            // mean the holder matched a substring of its own status output, which is both ambiguous and
            // racy (t27 / P0-2).
            string uuid = new GpuLeaseStore(paths.StateDir).Read()?.LeaseUuid ?? "";
            if (release && uuid.Length > 0)
            {
                File.WriteAllText(GpuLeaseHolder.StopFlagPath(paths, uuid), DateTimeOffset.Now.ToString("O"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort; the caller falls back to retiring the record itself
        }
    }

    private static int RunGpuLeaseVerifyAbandon(GpuLeaseArbiter arbiter, bool json)
    {
        var res = arbiter.VerifyAbandonRecovery();
        PrintGpuLeaseResult(res, json);
        return res.ExitCode;
    }

    private static int RunGpuLeaseForeground(
        GpuLeaseArbiter arbiter,
        List<string> positionals,
        int? targetPid,
        SwitchOptions switchOpts,
        bool noStart,
        OpsPaths paths)
    {
        if (positionals.Count == 0)
        {
            Console.Error.WriteLine("用法: llm gpu-lease run <strata|comfyui> [<profile>] [--no-start]");
            return 2;
        }

        string holder = positionals[0];
        if (positionals.Count > 1)
        {
            switchOpts.ProfileId = positionals[1];
        }

        var res = arbiter.Acquire(holder, targetPid, switchOpts, startEngine: !noStart, startComfy: !noStart);
        PrintGpuLeaseResult(res, false);
        if (!res.Ok || res.Session == null)
        {
            return res.ExitCode;
        }

        var session = res.Session;
        string uuid = session.LeaseUuid;
        int target = session.TargetPid;
        Console.WriteLine($"[租约] 持有中：{holder}，lease_uuid={uuid}，作业对象 pid={target}；Ctrl+C 交还并退出");

        var stop = new ManualResetEventSlim(false);
        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            stop.Set();
        }

        Console.CancelKeyPress += OnCancel;
        try
        {
            while (!stop.Wait(500))
            {
                int live = session.CountJobProcesses(Win32JobObjects.Instance);
                if (live == 0 && target > 0)
                {
                    Console.WriteLine("[租约] 被托管的进程已全部退出，交还租约");
                    break;
                }
            }
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
            var release = arbiter.Release(holder, uuid);
            PrintGpuLeaseResult(release, false);
            session.Dispose();
            _ = paths;
        }

        return 0;
    }
    /// <summary>
    /// The abandon drill's child (implementation in <see cref="GpuLeaseAbandonChild"/>): take the fence
    /// and a job, put a real grandchild into the job, publish the record, then kill itself without
    /// releasing anything. The orphaned grandchild is what proves KILL_ON_JOB_CLOSE did the cleanup.
    /// </summary>
    private static int RunGpuLeaseAbandonChild(string[] args, OpsPaths paths)
        => GpuLeaseAbandonChild.Run(args, paths);

    private static void PrintGpuLeaseResult(GpuLeaseResult res, bool json)
    {
        if (json)
        {
            WriteJson(new
            {
                ok = res.Ok,
                exit_code = res.ExitCode,
                code = res.Code.ToString(),
                message = res.Message,
                detail = res.Detail,
                lease_uuid = res.Record?.LeaseUuid,
                holder = res.Record?.Holder,
                steps = res.Steps.Select(s => new { name = s.Name, status = s.Status.ToString(), message = s.Message })
            });
            return;
        }

        foreach (var step in res.Steps)
        {
            string tag = step.Status switch
            {
                GpuLeaseStepStatus.Ok => "[ok]  ",
                GpuLeaseStepStatus.Fail => "[FAIL]",
                _ => "[..]  "
            };
            Console.WriteLine($"{tag} {step.Name,-8} {step.Message}");
        }

        Console.WriteLine(res.Ok ? $"[OK] {res.Message}" : $"[ERR {res.ExitCode.ToString(CultureInfo.InvariantCulture)}] {res.Message}");
        if (!string.IsNullOrWhiteSpace(res.Detail))
        {
            Console.WriteLine(res.Detail);
        }

        if (res.Record != null)
        {
            Console.WriteLine($"[租约] {res.Record.Holder} lease_uuid={res.Record.LeaseUuid} pid={res.Record.Pid} port={res.Record.Port}");
        }
    }
}
