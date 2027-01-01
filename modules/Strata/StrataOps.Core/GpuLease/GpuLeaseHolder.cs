using System.Diagnostics;
using System.Globalization;

namespace StrataOps.Core;

/// <summary>
/// The process that owns a PERSISTENT lease on behalf of an <c>acquire</c> call.
/// </summary>
/// <remarks>
/// Why this exists (t24, hard finding): the old <c>acquire</c> path granted the lease, wrote the record
/// and then — in the same CLI call — released it and disposed the session, closing the
/// <c>KILL_ON_JOB_CLOSE</c> handle. Everything the CLI had just started died with it or, worse, kept
/// the card without a lease. Three independent observations (t20 socket timing, comfy-anime uuid
/// disappearing, the 76 GB orphaned engine) all come from that shape.
///
/// The fix is a state transition, not a longer-lived flag: <c>acquire</c> starts THIS detached process,
/// which takes the fence, runs the hand-off gate, starts the engine, records the payload as
/// (pid, ProcessStartTime, port) and only then reports "ready". The transient CLI then exits and
/// releases nothing but its own claim; the lease lives here. <c>release</c> tells this process to stop,
/// or kills it (the record is then retired by the releaser).
///
/// The job object is deliberately NOT used here. A persistent payload must outlive the fence holder:
/// tying it to a KILL_ON_JOB_CLOSE handle would make the engine die with this process — exactly the
/// failure being fixed. The job is only for <c>gpu-lease run</c>, the "do work and leave" form.
/// </remarks>
public static class GpuLeaseHolder
{
    public const string Verb = "gpu-lease-holder";

    private const string ReadyPrefix = "holder ready:";
    private const string FailedPrefix = "holder failed:";

    /// <summary>The argument used when this process was started as the holder; null otherwise.</summary>
    public static bool IsHolderInvocation(string[] args)
        => args.Length > 0 && string.Equals(args[0], Verb, StringComparison.Ordinal);

    public sealed class Options
    {
        public string Root { get; set; } = "";
        public string Holder { get; set; } = "strata";
        public string? ProfileId { get; set; }
        public bool NoStart { get; set; }
        public double VramLine { get; set; } = 512;
        public double CommitLine { get; set; } = 44;
        public int ReadyFilePort { get; set; } = 8080;
        public string ReadyFile { get; set; } = "";
        public string StatusFile { get; set; } = "";
    }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : "";
            switch (a)
            {
                case "--root": o.Root = Next(); break;
                case "--holder": o.Holder = Next(); break;
                case "--profile": o.ProfileId = Next(); break;
                case "--no-start": o.NoStart = true; break;
                case "--vram-line": double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v); o.VramLine = v; break;
                case "--commit-line": double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out double c); o.CommitLine = c; break;
                case "--ready-file": o.ReadyFile = Next(); break;
                case "--status-file": o.StatusFile = Next(); break;
                case "--port": int.TryParse(Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p); o.ReadyFilePort = p; break;
            }
        }

        return o;
    }

    /// <summary>
    /// The holder's main loop: acquire, publish readiness, keep the lease valid until told to stop.
    /// Returns 0 on a clean retirement, non-zero when the grant never happened.
    /// </summary>
    public static int Run(string[] args)
    {
        var o = Parse(args);
        var paths = new OpsPaths(string.IsNullOrWhiteSpace(o.Root) ? OpsPaths.Default.Root : o.Root);
        var sys = Win32SystemOps.Instance;
        var probe = HttpProbeClient.Instance;
        var settings = new GpuLeaseSettings
        {
            StrataPort = o.ReadyFilePort,
            VramFreeBelowMib = o.VramLine,
            MinCommitAvailableGib = o.CommitLine
        };
        var arbiter = new GpuLeaseArbiter(paths, sys, probe, settings);

        WriteStatus(o, "starting", "");

        // A live lease owned by another holder means "not ours to take".
        var existing = arbiter.Store.Read();
        if (existing != null && !IsStale(existing, sys, settings, out string staleWhy))
        {
            string msg = $"a lease is already held by {existing.Holder} (uuid={existing.LeaseUuid}, pid={existing.Pid}): {staleWhy}";
            Console.WriteLine($"{FailedPrefix} {(int)GpuLeaseExitCode.LeaseHeld} {msg}");
            WriteStatus(o, "failed", msg);
            return (int)GpuLeaseExitCode.LeaseHeld;
        }

        var sw = Stopwatch.StartNew();
        // The transient CLI may name the process it wants reclaimed (--pid). It cannot do the reclaim
        // itself — it does not own the card — so it hands the pid over in the environment.
        int? targetPid = null;
        if (int.TryParse(Environment.GetEnvironmentVariable("STRATAOPS_LEASE_TARGET_PID"), NumberStyles.Integer,
                         CultureInfo.InvariantCulture, out int envPid) && envPid > 0)
        {
            targetPid = envPid;
        }

        var res = arbiter.Acquire(
            o.Holder,
            explicitTargetPid: targetPid,
            switchArgs: new SwitchOptions { ProfileId = o.ProfileId },
            startEngine: !o.NoStart,
            startComfy: !o.NoStart);

        foreach (var step in res.Steps)
        {
            Console.WriteLine($"  [{step.Status}] {step.Name}: {step.Message}");
        }

        if (!res.Ok || res.Session == null)
        {
            string msg = $"{res.Message} (code={res.Code})";
            Console.WriteLine($"{FailedPrefix} {res.ExitCode} {msg}");
            WriteStatus(o, "failed", msg);
            return res.ExitCode == 0 ? (int)GpuLeaseExitCode.Error : res.ExitCode;
        }

        var session = res.Session;
        string uuid = session.LeaseUuid;

        // Record what this holder keeps alive, as (pid, ProcessStartTime, port). The port owner is what
        // the card is really attached to; a pid alone would let a reused id look like the same engine.
        int enginePid = o.Holder == GpuLeaseArbiter.HolderStrata
            ? sys.GetPortOwnerPid(settings.StrataPort)
            : sys.GetPortOwnerPid(settings.ComfyPort);
        var record = arbiter.Store.Read();
        if (record != null)
        {
            record.Persistent = true;
            record.Pid = Environment.ProcessId;
            record.ProcessStartTime = ProcessStartTimes.Read(Environment.ProcessId);
            record.Payload = new List<GpuLeasePayload>
            {
                new()
                {
                    Pid = enginePid,
                    ProcessStartTime = ProcessStartTimes.Read(enginePid),
                    Port = o.Holder == GpuLeaseArbiter.HolderStrata ? settings.StrataPort : settings.ComfyPort,
                    Role = o.Holder == GpuLeaseArbiter.HolderStrata ? "strata-engine" : "comfyui-server"
                }
            };
            record.Reclaimed = string.IsNullOrWhiteSpace(record.Reclaimed) ? "persistent-holder" : record.Reclaimed;
            arbiter.Store.Write(record);
        }

        object? readyPayload = null;
        try
        {
            if (o.Holder == GpuLeaseArbiter.HolderStrata && !o.NoStart)
            {
                readyPayload = WaitEngineReady(sys, settings.StrataPort, uuid, arbiter, TimeSpan.FromSeconds(60));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{FailedPrefix} {(int)GpuLeaseExitCode.GrantTimeout} {ex.Message}");
            WriteStatus(o, "failed", ex.Message);
            return (int)GpuLeaseExitCode.GrantTimeout;
        }

        Console.WriteLine(
            $"{ReadyPrefix} pid={Environment.ProcessId} lease_uuid={uuid} holder={o.Holder} engine_pid={enginePid} "
            + $"port={(o.Holder == GpuLeaseArbiter.HolderStrata ? settings.StrataPort : settings.ComfyPort)} "
            + $"start={record?.ProcessStartTime} acquire_s={sw.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}");
        if (o.Holder == GpuLeaseArbiter.HolderStrata && !o.NoStart)
        {
            Console.WriteLine($"# engine state: {readyPayload}");
        }

        WriteStatus(o, "held", "");

        // Stop is signalled by an atomically created flag file, not by matching a substring inside the
        // shared status file: the status file is written by this process (starting/held/failed/...), so
        // scanning it for "stop" both misread its own states and raced with our own writes.
        string stopFlag = StopFlagPath(paths, uuid);

        // Keep the lease. Every 5 s re-check the payload triple and the generation; if either moved,
        // stop being a holder rather than pretending to own a card someone else took.
        while (true)
        {
            Thread.Sleep(5000);
            if (File.Exists(stopFlag))
            {
                break;
            }

            var gen = arbiter.Store.CheckGeneration(uuid, sys, settings.LeaseMaxAgeMinutes);
            if (!gen.Matched)
            {
                Console.WriteLine($"holder exiting: {gen.Reason}");
                WriteStatus(o, "lost", gen.Reason);
                return (int)GpuLeaseExitCode.NotHolder;
            }

            if (enginePid > 0 && (!sys.IsProcessAlive(enginePid) || !ProcessStartTimes.Matches(enginePid, record?.Payload.FirstOrDefault()?.ProcessStartTime ?? "")))
            {
                string why = $"payload {enginePid} 已退出或 pid 被复用";
                Console.WriteLine($"holder exiting: {why}");
                WriteStatus(o, "payload-gone", why);
                return (int)GpuLeaseExitCode.Error;
            }
        }

        // Shutdown order (t27 / P0-2). The old code retired the record FIRST and stopped the workload
        // after: `release` returned 0 while the engine was still holding the card for 2.7-4.5 s, and the
        // stop call was unconditional, so a comfyui holder also stopped the strata engine.
        //   1. stop only the side this holder actually owns;
        //   2. wait until that side's port is really free;
        //   3. only then retire OUR exact generation.
        WriteStatus(o, "stopping", "");
        bool stopped = StopOwnedSide(paths, sys, probe, settings, o.Holder,
            record?.Payload.FirstOrDefault(), m => Console.WriteLine("  " + m));
        bool portFree = WaitPortFree(sys, o.Holder == GpuLeaseArbiter.HolderStrata ? settings.StrataPort : settings.ComfyPort,
                                     TimeSpan.FromSeconds(60));

        if (!stopped || !portFree)
        {
            string why = $"{o.Holder} 未能在交还前让出端口（stopped={stopped}, portFree={portFree}）";
            Console.WriteLine($"holder WARNING: {why}；记录保留，交由下一次释放/门禁处理");
            WriteStatus(o, "stop-failed", why);
            // Deliberately NOT retiring: the record must keep naming whatever still holds the card.
            return (int)GpuLeaseExitCode.ReclaimTimeout;
        }

        bool retired = arbiter.Store.RetireExactly(uuid, out string detail);
        Console.WriteLine($"holder retiring lease {uuid}: retired={retired} {detail}");
        WriteStatus(o, retired ? "released" : "retire-failed", detail);
        return retired ? (int)GpuLeaseExitCode.Ok : (int)GpuLeaseExitCode.NotHolder;
    }

    /// <summary>Stops only the service this holder owns: strata on :8080, or ComfyUI's tree on :8188.</summary>
    private static bool StopOwnedSide(
        OpsPaths paths,
        ISystemOps sys,
        IProbeClient probe,
        GpuLeaseSettings settings,
        string holder,
        GpuLeasePayload? owned,
        Action<string> log)
    {
        if (string.Equals(holder, GpuLeaseArbiter.HolderStrata, StringComparison.OrdinalIgnoreCase))
        {
            int port = settings.StrataPort;
            if (sys.GetPortOwnerPid(port) <= 0)
            {
                log($":{port} 无监听，strata 无需停止");
                return true;
            }

            var stop = new StrataController(paths, sys, probe).Stop(port, log);
            log($"strata stop: {stop.Message}");
            return stop.Ok;
        }

        // comfyui: take its own tree, never :8080.
        int comfyPort = settings.ComfyPort;
        int owner = sys.GetPortOwnerPid(comfyPort);
        if (owner <= 0)
        {
            log($":{comfyPort} 无监听，ComfyUI 无需停止");
            return true;
        }

        if (owned == null || owned.Pid != owner || owned.Port != comfyPort ||
            !ProcessStartTimes.Matches(owner, owned.ProcessStartTime) ||
            probe.ComfyRemaining(comfyPort) != 0 || sys.GetPortOwnerPid(comfyPort) != owner)
        {
            log("ComfyUI 租约归属或空闲状态未确认，未停止端口占用者。");
            return false;
        }
        log($"停止 ComfyUI 进程树 pid={owner}");
        try
        {
            var killed = sys.KillProcessTree(owner, log);
            log($"已结束 pid: {string.Join(",", killed)}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
            log($"停止 pid={owner} 失败：{ex.Message}");
            return false;
        }

        return true;
    }

    private static bool WaitPortFree(ISystemOps sys, int port, TimeSpan budget)
    {
        var deadline = DateTime.UtcNow + budget;
        while (DateTime.UtcNow < deadline)
        {
            if (sys.GetPortOwnerPid(port) <= 0)
            {
                return true;
            }

            Thread.Sleep(250);
        }

        return sys.GetPortOwnerPid(port) <= 0;
    }

    /// <summary>Path of the per-lease stop flag written by <c>release</c>.</summary>
    public static string StopFlagPath(OpsPaths paths, string leaseUuid)
        => Path.Combine(paths.StateDir, "lease-holder", $"stop-{leaseUuid}.flag");

    private static string WaitEngineReady(ISystemOps sys, int port, string uuid, GpuLeaseArbiter arbiter, TimeSpan budget)
    {
        var deadline = DateTime.UtcNow + budget;
        while (DateTime.UtcNow < deadline)
        {
            int pid = sys.GetPortOwnerPid(port);
            if (pid > 0
                && arbiter.Store.CheckGeneration(uuid, sys, arbiter.Settings.LeaseMaxAgeMinutes).Matched
                && EngineAnswersHttp(port))
            {
                return $"listening pid={pid} /v1/models 200";
            }

            Thread.Sleep(500);
        }

        throw new TimeoutException($"engine did not answer :{port}/v1/models within {budget.TotalSeconds:0}s");
    }

    /// <summary>
    /// A listening socket is not a serving engine: the launcher binds the port before the model finishes
    /// loading, and a half-up engine would report "ready" while no request can be answered. The OpenAI
    /// models endpoint is the cheapest proof that the model is actually up.
    /// </summary>
    private static bool EngineAnswersHttp(int port)
    {
        try
        {
            using var client = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false
            }) { Timeout = TimeSpan.FromSeconds(5) };
            using var resp = client.GetAsync($"http://127.0.0.1:{port}/v1/models").GetAwaiter().GetResult();
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsStale(GpuLeaseRecord record, ISystemOps sys, GpuLeaseSettings settings, out string why)
    {
        why = "";
        if (!string.IsNullOrWhiteSpace(record.RetiredAt))
        {
            why = "the recorded lease is already retired";
            return true;
        }

        bool expired = GpuLeaseStore.IsExpired(record, settings.LeaseMaxAgeMinutes, sys, out why);
        return expired;
    }

    private static void WriteStatus(Options o, string state, string detail)
    {
        if (string.IsNullOrWhiteSpace(o.StatusFile))
        {
            return;
        }

        try
        {
            string json = "{"
                + $"\"state\":{JsonStr(state)},"
                + $"\"detail\":{JsonStr(detail)},"
                + $"\"pid\":{Environment.ProcessId},"
                + $"\"at\":{JsonStr(DateTimeOffset.Now.ToString("O"))}"
                + "}";
            File.WriteAllText(o.StatusFile, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Status file is a convenience for the CLI; losing it must not abort the holder.
        }
    }

    private static string JsonStr(string s)
        => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
