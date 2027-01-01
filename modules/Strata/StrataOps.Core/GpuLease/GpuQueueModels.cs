using System.Globalization;
using System.Text.Json;

namespace StrataOps.Core;

/// <summary>
/// The four things this machine does with the card. The lease itself knows two owners
/// (<c>strata</c> and <c>comfyui</c>); the queue knows four kinds of work, because "the detector gate
/// wants the card for 40 seconds" and "ComfyUI wants it for a batch" must not be the same request:
/// they differ in how long they hold, whether switching is worth its cost, and who waits for whom.
/// </summary>
public static class GpuLeaseKind
{
    /// <summary>The LLM engine on :8080.</summary>
    public const string Strata = "strata";

    /// <summary>ComfyUI on :8188 (images, video, and the workflows built on it).</summary>
    public const string Comfy = "comfyui";

    /// <summary>A detector pass outside ComfyUI (the 640 gate, a scoring script): short, external, no port.</summary>
    public const string Qa = "qa";

    /// <summary>Nobody holds the card. The only request that drains the whole queue.</summary>
    public const string Idle = "idle";

    /// <summary>Order the gate uses when two requests are ready: a queued item may only jump a lower rank.</summary>
    public static int Rank(string kind) => kind switch
    {
        Strata => 2,
        Comfy => 3,
        Qa => 4,
        Idle => 9,
        _ => 8
    };

    public static bool IsKnown(string kind)
        => kind is Strata or Comfy or Qa or Idle;

    /// <summary>
    /// Which lease side a request needs exclusive use of. <c>idle</c> maps to <c>strata</c> because the
    /// arbiter's holder field must name a real side; the <c>idle</c> marker in the queue row is what
    /// tells the next gate that the holder is intentionally nothing.
    /// </summary>
    public static string HolderSide(string kind) => kind switch
    {
        Strata => GpuLeaseArbiter.HolderStrata,
        Comfy => GpuLeaseArbiter.HolderComfy,
        Qa => GpuLeaseArbiter.HolderStrata,
        Idle => GpuLeaseArbiter.HolderStrata,
        _ => ""
    };
}

public enum GpuQueueStatus
{
    /// <summary>Waiting for the card.</summary>
    Queued,

    /// <summary>Holds the card (or is inside the acquire chain becoming the holder).</summary>
    Running,

    /// <summary>Finished and handed the card back.</summary>
    Done,

    /// <summary>The request failed; the card is released.</summary>
    Failed,

    /// <summary>The requester died without releasing; the row is kept until the sweep explains it.</summary>
    Orphaned,

    /// <summary>Taken out of the queue by the operator before it ran.</summary>
    Cancelled
}

/// <summary>One unit of GPU work on the queue. Written by the requester, updated by the gate.</summary>
public sealed class GpuQueueItem
{
    public string Schema { get; set; } = "strata-ops/gpu-queue/1";

    /// <summary>FIFO key. Assigned under the queue lock; strictly increasing, never reused.</summary>
    public long Sequence { get; set; }

    /// <summary>Server-owned identifier (<c>seq-k</c>). Never taken from the caller.</summary>
    public string Ticket { get; set; } = "";

    /// <summary>strata | comfyui | qa | idle.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Free-form label shown by <c>queue</c>: what the work is.</summary>
    public string Label { get; set; } = "";

    /// <summary>
    /// Who asked (<c>owner</c> on the CLI). The pre-flight gate keys on it, so the same work cannot be
    /// gated twice by accident and two different works cannot borrow each other's gate.
    /// </summary>
    public string Owner { get; set; } = "";

    /// <summary>Process that asked. Used by the sweep to tell "still waiting" from "requester died".</summary>
    public int Pid { get; set; }

    public string ProcessStartTime { get; set; } = "";

    public string RequestedAt { get; set; } = "";

    /// <summary>
    /// The profile id for a <c>strata</c> request, or the ComfyUI launch switch for <c>comfyui</c>
    /// (<c>--start</c> / <c>--no-start</c>).
    /// </summary>
    public string Target { get; set; } = "";

    public GpuQueueStatus Status { get; set; } = GpuQueueStatus.Queued;

    public string StartedAt { get; set; } = "";

    public string FinishedAt { get; set; } = "";

    /// <summary>The lease this item was granted; empty until the gate grants it.</summary>
    public string LeaseUuid { get; set; } = "";

    /// <summary>Measured wall clock from claim to finish, seconds.</summary>
    public double? DurationSeconds { get; set; }

    /// <summary>Measured wall clock the acquire chain took for this item, seconds.</summary>
    public double? SwitchSeconds { get; set; }

    /// <summary>Why the item ended the way it did; never empty for Failed.</summary>
    public string Note { get; set; } = "";
}

/// <summary>
/// The measured cost of one switch (or of one item that did not need a switch).
/// </summary>
/// <remarks>
/// Everything here is a measurement taken by the gate or by an operator bench run; the budget table in
/// the documentation is derived from these rows and from nothing else. A table of guessed seconds would
/// be worse than no table, because it would be used to decide when to cut a job in half.
/// </remarks>
public sealed class GpuSwitchSample
{
    public string Schema { get; set; } = "strata-ops/gpu-switch/1";

    public string At { get; set; } = "";

    /// <summary>What was measured: <c>strata-stop</c>, <c>comfy-stop</c>, <c>handoff</c>, <c>item</c>.</summary>
    public string Phase { get; set; } = "";

    /// <summary>The kind whose item produced this row (empty for a bare bench run).</summary>
    public string Kind { get; set; } = "";

    public string FromHolder { get; set; } = "";

    public string ToHolder { get; set; } = "";

    /// <summary>True when the card actually changed hands; false when the request found the card already free.</summary>
    public bool Switched { get; set; }

    public double Seconds { get; set; }

    public double? VramFreeBeforeMib { get; set; }

    public double? VramFreeAfterMib { get; set; }

    public double? RamAvailableBeforeGib { get; set; }

    public double? RamAvailableAfterGib { get; set; }

    /// <summary>The <c>llm comfy</c> output, kept verbatim because it is the only evidence for the engine stop.</summary>
    public List<string> StrataStopLines { get; set; } = new();

    public string Source { get; set; } = "";
}

/// <summary>
/// The pre-flight gate: <b>no GPU work is queued without a token</b>, and the token is issued only when
/// the measured cost of switching is worth it.
/// </summary>
/// <remarks>
/// The rule the gate enforces is the one the budget table documents: an item whose estimated work is
/// shorter than the switch it would have to pay for is refused with the numbers that made it shorter,
/// because the operator's alternative is to wait — waiting costs the same minutes and does not evict
/// whatever is on the card. <c>--force</c> overrides it and is recorded on the row, so the override is
/// visible in the log afterwards rather than being invisible.
/// </remarks>
public static class GpuSwitchBudget
{
    /// <summary>
    /// Conservative fallback costs in seconds, used until a local sample exists for that phase.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, double> SeedCostsSeconds = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
    {
        ["strata-stop"] = 12,
        ["comfy-stop"] = 8,
        ["handoff"] = 45,
        ["comfy-cold"] = 60
    };

    /// <summary>
    /// How long an item of this size is expected to hold the card. This is the other half of the
    /// comparison, and it is deliberately blunt: four buckets the operator can defend.
    /// </summary>
    /// <remarks>
    /// <c>strata</c> is the LLM engine: it does not answer in "one image" units at all, which is why its
    /// <c>single</c> bucket estimates a short answer.
    /// </remarks>
    public static double EstimateWorkSeconds(string kind, string size)
    {
        string s = (size ?? "").Trim().ToLowerInvariant();
        return (kind, s) switch
        {
            (GpuLeaseKind.Qa, "small") => 20,
            (GpuLeaseKind.Qa, "single") => 20,
            (GpuLeaseKind.Qa, "batch") => 120,
            (GpuLeaseKind.Qa, "long") => 600,

            (GpuLeaseKind.Comfy, "small") => 15,
            (GpuLeaseKind.Comfy, "single") => 15,
            (GpuLeaseKind.Comfy, "batch") => 180,
            (GpuLeaseKind.Comfy, "long") => 1200,

            (GpuLeaseKind.Strata, "small") => 8,
            (GpuLeaseKind.Strata, "single") => 8,
            (GpuLeaseKind.Strata, "batch") => 600,
            (GpuLeaseKind.Strata, "long") => 1800,

            _ => 60
        };
    }

    /// <summary>The size words this table knows, in the order <c>budget</c> prints them.</summary>
    public static readonly string[] KnownSizes = { "small", "single", "batch", "long" };

    /// <summary>Whether the operator's size word is one this table knows (so a typo never reads as "long").</summary>
    public static bool IsKnownSize(string size)
        => Array.IndexOf(KnownSizes, (size ?? "").Trim().ToLowerInvariant()) >= 0;

    /// <summary>
    /// The cost of turning <paramref name="fromHolder"/> into <paramref name="toHolder"/>, from the
    /// measured samples when there are any and the seed costs otherwise.
    /// </summary>
    public static SwitchCostEstimate Estimate(string fromHolder, string toHolder, IReadOnlyList<GpuSwitchSample> history)
    {
        var estimate = new SwitchCostEstimate
        {
            FromHolder = fromHolder,
            ToHolder = toHolder,
            Swapped = !string.Equals(fromHolder, toHolder, StringComparison.OrdinalIgnoreCase)
        };

        if (!estimate.Swapped)
        {
            estimate.Seconds = 0;
            estimate.Basis = "卡片已在目标持有方手上，无需切换";
            return estimate;
        }

        bool stopComfy = string.Equals(fromHolder, GpuLeaseArbiter.HolderComfy, StringComparison.OrdinalIgnoreCase);
        bool stopStrata = string.Equals(fromHolder, GpuLeaseArbiter.HolderStrata, StringComparison.OrdinalIgnoreCase);

        double stop = MeasuredOrSeed(history, stopComfy ? "comfy-stop" : "strata-stop", out string stopBasis);
        double handoff = MeasuredOrSeed(history, "handoff", out string handoffBasis);

        // Starting the granted side is part of the cost, and it is the part people forget: coming back
        // to ComfyUI means loading a checkpoint, which is minute-scale, not second-scale.
        double start = 0;
        if (string.Equals(toHolder, GpuLeaseArbiter.HolderComfy, StringComparison.OrdinalIgnoreCase))
        {
            start = MeasuredOrSeed(history, "comfy-cold", out _);
        }

        estimate.Seconds = stop + handoff + start;
        estimate.StopSeconds = stop;
        estimate.HandoffSeconds = handoff;
        estimate.StartSeconds = start;
        estimate.Basis = $"停止 {stop:0.0}s（{stopBasis}）+ 交租门禁 {handoff:0.0}s（{handoffBasis}）"
            + (start > 0 ? $" + 目标方冷启动 {start:0.0}s" : "");
        estimate.StoppedSide = stopComfy ? GpuLeaseArbiter.HolderComfy : stopStrata ? GpuLeaseArbiter.HolderStrata : "";
        return estimate;
    }

    private static double MeasuredOrSeed(IReadOnlyList<GpuSwitchSample> history, string phase, out string basis)
    {
        var rows = history.Where(s => string.Equals(s.Phase, phase, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0)
        {
            basis = "种子值（尚无实测）";
            return SeedCostsSeconds[phase];
        }

        // The median, not the mean: one 90-second timeout must not decide the budget for a month.
        var sorted = rows.Select(r => r.Seconds).OrderBy(v => v).ToList();
        double median = sorted.Count % 2 == 1
            ? sorted[sorted.Count / 2]
            : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2.0;
        basis = $"实测中位数 n={rows.Count}";
        return median;
    }
}

public sealed class SwitchCostEstimate
{
    public string FromHolder { get; set; } = "";

    public string ToHolder { get; set; } = "";

    public bool Swapped { get; set; }

    public double Seconds { get; set; }

    public double StopSeconds { get; set; }

    public double HandoffSeconds { get; set; }

    public double StartSeconds { get; set; }

    /// <summary>Which side has to be stopped (empty when nothing is running).</summary>
    public string StoppedSide { get; set; } = "";

    public string Basis { get; set; } = "";
}

/// <summary>What the gate decided, with the numbers behind it.</summary>
public sealed class GpuAdmissionDecision
{
    public bool Admitted { get; set; }

    public string Code { get; set; } = "";

    public string Reason { get; set; } = "";

    public double EstimateWorkSeconds { get; set; }

    public double EstimatedSwitchSeconds { get; set; }

    public double BreakEvenFactor { get; set; } = 1.0;

    /// <summary>What is on the card now: a holder side, or empty when nothing runs.</summary>
    public string CurrentHolder { get; set; } = "";

    public string Basis { get; set; } = "";

    public List<string> Notes { get; } = new();

    /// <summary>Queue position when admitted (0 = next).</summary>
    public int Position { get; set; }

    public string Ticket { get; set; } = "";

    public static GpuAdmissionDecision Refuse(string code, string reason) => new() { Code = code, Reason = reason };
}

/// <summary>Where a ticket sits in the line, in words, for <c>llm gpu-lease queue</c>.</summary>
public static class GpuQueueStatusText
{
    public static string Of(GpuQueueStatus status) => status switch
    {
        GpuQueueStatus.Queued => "排队",
        GpuQueueStatus.Running => "持有中",
        GpuQueueStatus.Done => "完成",
        GpuQueueStatus.Failed => "失败",
        GpuQueueStatus.Orphaned => "过期（申请者已退出）",
        GpuQueueStatus.Cancelled => "已取消",
        _ => status.ToString()
    };
}

/// <summary>One request to the queue, already parsed and normalized.</summary>
public sealed class GpuQueueRequest
{
    public string Kind { get; set; } = "";

    public string Label { get; set; } = "";

    public string Owner { get; set; } = "";

    public string Target { get; set; } = "";

    /// <summary>small | single | batch | long — the operator's size word for the budget comparison.</summary>
    public string Size { get; set; } = "batch";

    /// <summary>Bypass the budget gate. Recorded on the row.</summary>
    public bool Force { get; set; }

    /// <summary>Admit even though the requester is inside a job object (the diagnostics path).</summary>
    public bool AllowNested { get; set; }
}

/// <summary>
/// One drained turn of the queue: which items the gate walked, which it granted, which it left and why.
/// </summary>
public sealed class GpuQueueDrainReport
{
    public string Holder { get; set; } = "";

    public string LeaseUuid { get; set; } = "";

    public bool GrantOk { get; set; }

    public double SwitchSeconds { get; set; }

    public long? LastServedSequence { get; set; }

    public List<string> Lines { get; } = new();

    public int Served => _served.Count;

    private readonly List<GpuQueueItem> _served = new();

    public IReadOnlyList<GpuQueueItem> ServedItems => _served;

    internal void AddServed(GpuQueueItem item) => _served.Add(item);
}

/// <summary>Small helpers shared by the queue and the store.</summary>
internal static class GpuQueueCodec
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static string Now() => DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);

    public static string Ticket(long sequence) => "seq-" + sequence.ToString(CultureInfo.InvariantCulture);
}
