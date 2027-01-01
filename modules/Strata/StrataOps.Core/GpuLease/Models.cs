using System.ComponentModel;

namespace StrataOps.Core;

public enum GpuLeaseExitCode
{
    Ok = 0,
    Error = 1,
    BadRequest = 2,
    Blocked = 3,
    GrantTimeout = 4,
    /// <summary>Kept for callers written against 0.1.x; the fault state is <see cref="LeaseFaulted"/>.</summary>
    Faulted = 5,
    /// <summary>Superseded by <see cref="NotHolder"/> (13); kept so old callers still compile.</summary>
    NotHolderLegacy = 6,

    // Reviewer-required codes (t24). 10..15 are the contract the soak and the CLI docs use.
    /// <summary>Another lease operation holds the fence (or a live lease already owns the card).</summary>
    LeaseHeld = 10,
    /// <summary>A gate wait ran out while the lease was still valid and the engine was not launched.</summary>
    ReclaimTimeout = 11,
    /// <summary>The side is in an explicit fault state (failed reclaim / failed CUDA smoke).</summary>
    LeaseFaulted = 12,
    /// <summary>The caller is not the holder of the current lease_uuid, or its generation moved.</summary>
    NotHolder = 13,
    /// <summary>Commit charge headroom is insufficient for the engine (ullAvailPageFile).</summary>
    LowCommit = 14,
    /// <summary>ComfyUI did not let go of :8188 / its VRAM within the reclaim budget.</summary>
    ComfyFreeFailed = 15
}

/// <summary>
/// One GPU lease: which side holds the card, who wrote the record and the exact evidence the
/// releaser saw before the record was replaced.
/// </summary>
public sealed class GpuLeaseRecord
{
    public string Schema { get; set; } = "strata-ops/gpu-lease/1";

    /// <summary>Who holds the card now: <c>strata</c> (the LLM engine) or <c>comfyui</c>.</summary>
    public string Holder { get; set; } = "";

    /// <summary>
    /// Unique per grant; the only value a releaser may hand back. It IS the lease generation: every
    /// new grant writes a new uuid, so "the uuid I was granted is still the uuid on disk" answers both
    /// "am I still the holder" and "has the generation moved".
    /// </summary>
    public string LeaseUuid { get; set; } = "";

    /// <summary>
    /// Pid of the process that OWNS the lease. For a persistent acquisition this is the detached
    /// holder, not the transient CLI that asked for it; the engine it protects is in
    /// <see cref="PayloadPids"/>.
    /// </summary>
    public int Pid { get; set; }

    /// <summary>Start time of that process, so a reused pid is never mistaken for the same owner.</summary>
    public string ProcessStartTime { get; set; } = "";

    public int Port { get; set; }

    public string GrantedAt { get; set; } = "";

    public string ReleasedAt { get; set; } = "";

    /// <summary>Ports the granted side must not see listening/answering before the grant is legal.</summary>
    public List<int> Ports { get; set; } = new();

    /// <summary>Free VRAM (MiB) the releaser measured twice before the record was replaced.</summary>
    public double? VramFreeMib { get; set; }

    /// <summary>Available physical RAM (GiB) measured with the VRAM sample.</summary>
    public double? RamAvailableGib { get; set; }

    /// <summary>Commit-charge headroom (GiB) measured with the VRAM sample.</summary>
    public double? CommitAvailableGib { get; set; }

    /// <summary>How the other side was stopped: explicit pid, control plane, or nothing running.</summary>
    public string Reclaimed { get; set; } = "";

    /// <summary>
    /// What the holder is keeping alive: pid + start time + port of each managed process. This is the
    /// (pid, ProcessStartTime, port) triple the task asks for — a reused pid or a dead owner shows up
    /// here as evidence instead of being inferred from the port.
    /// </summary>
    public List<GpuLeasePayload> Payload { get; set; } = new();

    /// <summary>True while the grant is owned by a detached holder process rather than a live CLI call.</summary>
    public bool Persistent { get; set; }

    /// <summary>When a retired generation was superseded (empty while the lease is current).</summary>
    public string RetiredAt { get; set; } = "";

    public bool NvmlAvailable { get; set; }
}

public enum GpuLeaseStepStatus
{
    Ok,
    Info,
    Fail
}

/// <summary>
/// Answer to "is the lease I was granted still the current one": uuid (generation), retirement and
/// holder liveness in one value, so every waiter checks the same thing the same way.
/// </summary>
public sealed class GpuLeaseGeneration
{
    public string LeaseUuid { get; set; } = "";

    public string CurrentUuid { get; set; } = "";

    public string Holder { get; set; } = "";

    public int OwnerPid { get; set; }

    public bool Matched { get; set; }

    public string Reason { get; set; } = "";
}

/// <summary>One process the holder keeps alive, identified the way a reused pid cannot fake.</summary>
public sealed class GpuLeasePayload
{
    public int Pid { get; set; }

    public string ProcessStartTime { get; set; } = "";

    public int Port { get; set; }

    public string Role { get; set; } = "";
}

public sealed class GpuLeaseStep
{
    public GpuLeaseStep(string name, GpuLeaseStepStatus status, string message)
    {
        Name = name;
        Status = status;
        Message = message;
    }

    public string Name { get; }

    public GpuLeaseStepStatus Status { get; }

    public string Message { get; }
}

/// <summary>Inspectable state of the card and the two owners, in the order the gate reads it.</summary>
public sealed class GpuLeaseSnapshot
{
    public string? LeaseHolder { get; set; }

    public string? LeaseUuid { get; set; }

    public bool LeaseExpired { get; set; }

    public string LeaseSummary { get; set; } = "";

    public bool Port8080Listening { get; set; }

    public int Port8080Pid { get; set; }

    public bool Port8188Listening { get; set; }

    public int Port8188Pid { get; set; }

    public bool ComfyUiReachable { get; set; }

    /// <summary>Free VRAM as NVML reports it (nvidia-smi memory.free); null when NVML is unavailable.</summary>
    public double? VramFreeMib { get; set; }

    public double? VramUsedMib { get; set; }

    public double? VramTotalMib { get; set; }

    public double RamAvailableGib { get; set; }

    public double RamTotalGib { get; set; }

    public bool Healthy => LeaseExpired == false;
}

public sealed class GpuLeaseResult
{
    public bool Ok { get; set; }

    public int ExitCode { get; set; }

    public GpuLeaseExitCode Code { get; set; }

    public string Message { get; set; } = "";

    public string? Detail { get; set; }

    public GpuLeaseRecord? Record { get; set; }

    /// <summary>Set while the grant still holds an uncommitted lease (job + fence). Always owns a job.</summary>
    public GpuLeaseSession? Session { get; set; }

    public List<GpuLeaseStep> Steps { get; } = new();

    public GpuLeaseStep Step(string name, GpuLeaseStepStatus status, string message)
    {
        var step = new GpuLeaseStep(name, status, message);
        Steps.Add(step);
        return step;
    }

    public static GpuLeaseResult Fail(GpuLeaseExitCode code, string message, string? detail = null)
        => new() { Ok = false, ExitCode = (int)code, Code = code, Message = message, Detail = detail };
}

public sealed class GpuLeaseSettings
{
    /// <summary>Strata binds :8080; ComfyUI binds :8188.</summary>
    public int StrataPort { get; set; } = 8080;

    public int ComfyPort { get; set; } = 8188;

    /// <summary>
    /// Legacy <c>--vram-line</c>. Values at or above 4096 MiB raise the gate's free-VRAM requirement;
    /// anything below is ignored with a warning by the caller, because a small absolute line is no
    /// longer a statement about the card being free (that is judged by the compute-app table).
    /// </summary>
    public double VramFreeBelowMib { get; set; } = 512;

    /// <summary>
    /// Free VRAM the grant requires, taken from the target profile's <c>min_free_vram_mib</c>. 0 means
    /// "derive from the card size": max(11500, total - 4500).
    /// </summary>
    public double MinFreeVramMib { get; set; }

    /// <summary>
    /// Minimum commit headroom in GiB. Zero selects the gate floor.
    /// </summary>
    public double MinCommitAvailableGib { get; set; } = 44.0;

    /// <summary>
    /// Compute-app name fragments that may stay resident during a grant even when they report memory
    /// (for example a continuously running desktop compositor on a driver that does report it).
    /// </summary>
    public List<string> AllowedComputeProcesses { get; set; } = new();

    /// <summary>How long the two sides may reject a cooperative cancel before the job is terminated.</summary>
    public int GraceSeconds { get; set; } = 3;

    /// <summary>How long a releaser may take to actually let go of its VRAM before the lease faults.</summary>
    public int ReclaimTimeoutSeconds { get; set; } = 90;

    /// <summary>A lease record older than this whose owner process is gone is treated as expired.</summary>
    public int LeaseMaxAgeMinutes { get; set; } = 30;

    public int PollMs { get; set; } = 500;

    /// <summary>How many times the reclaim has to miss its deadline before the side is marked faulted.</summary>
    public int FaultThreshold { get; set; } = 2;
}

/// <summary>Outcome of taking the named mutex the lease grant serializes on.</summary>
public enum GpuLeaseMutexResult
{
    Acquired,
    /// <summary>The previous holder died while holding it; the fence is now ours and recovered.</summary>
    AcquiredAfterAbandon,
    Timeout
}
