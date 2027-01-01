using System.Text.Json.Serialization;

namespace StrataOps.Core;

public enum SwitchExitCode
{
    Ok = 0,
    Error = 1,
    BadProfile = 2,
    PortForeign = 3,
    LowRam = 4,
    StartTimeout = 5,
    NameMismatch = 6,
    LivenessFail = 7,
    LockHeld = 8,
    LowVram = 9
}

public sealed class ProfileRegistry
{
    [JsonPropertyName("schema")]
    public string Schema { get; set; } = "strata-ops/3";

    [JsonPropertyName("default_profile")]
    public string DefaultProfile { get; set; } = "";

    [JsonPropertyName("profiles")]
    public List<ProfileEntry> Profiles { get; set; } = new();

    /// <summary>
    /// Free-form key=value block (one per line) for settings that are not a profile: the ComfyUI launch
    /// shape used by the GPU lease, for example. Absent in older registries, which stays valid.
    /// </summary>
    [JsonPropertyName("parameters")]
    public string? Parameters { get; set; }
}

public sealed class ProfileEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("tier")]
    public string Tier { get; set; } = "daily";

    [JsonPropertyName("compare_only")]
    public bool CompareOnly { get; set; }

    [JsonPropertyName("aliases")]
    public List<string> Aliases { get; set; } = new();

    [JsonPropertyName("purpose")]
    public string Purpose { get; set; } = "";

    [JsonPropertyName("profile_file")]
    public string ProfileFile { get; set; } = "";

    [JsonPropertyName("control_dir")]
    public string ControlDir { get; set; } = "";

    [JsonPropertyName("model_name")]
    public string ModelName { get; set; } = "";

    [JsonPropertyName("max_context")]
    public int MaxContext { get; set; } = 262144;

    [JsonPropertyName("port")]
    public int Port { get; set; } = 8080;

    [JsonPropertyName("min_ram_gib")]
    public double MinRamGib { get; set; } = 23.0;

    [JsonPropertyName("relax_ram_gib")]
    public double RelaxRamGib { get; set; } = 17.0;

    [JsonPropertyName("min_free_vram_mib")]
    public int MinFreeVramMib { get; set; } = 0;

    /// <summary>
    /// Per-profile commit headroom required before granting the GPU lease.
    /// </summary>
    [JsonPropertyName("min_commit_available_gib")]
    public double? MinCommitAvailableGib { get; set; }

    [JsonPropertyName("timeout_sec")]
    public int TimeoutSec { get; set; } = 120;

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = "";
}

public sealed class ProfileFileConfig
{
    [JsonPropertyName("exe")]
    public string Exe { get; set; } = "";

    [JsonPropertyName("args")]
    public List<string> Args { get; set; } = new();

    [JsonPropertyName("cwd")]
    public string? Cwd { get; set; }

    [JsonPropertyName("tokenizer")]
    public string? Tokenizer { get; set; }

    [JsonPropertyName("model_name")]
    public string ModelName { get; set; } = "";

    [JsonPropertyName("port")]
    public int? Port { get; set; }

    [JsonPropertyName("log")]
    public string? Log { get; set; }

    [JsonPropertyName("max_context")]
    public int? MaxContext { get; set; }
}

public sealed class ResolvedProfile
{
    public ProfileEntry Entry { get; set; } = new();
    public ProfileFileConfig? Config { get; set; }
    public bool Ready { get; set; }
    public string Reason { get; set; } = "";
    public bool ExeExists { get; set; }
    public bool TokenizerExists { get; set; }
    public string ControlDir { get; set; } = "";
    public string ControlPythonPath { get; set; } = "";
    public string ControlScriptPath { get; set; } = "";
    public bool ControlExists { get; set; }
    public string ModelName { get; set; } = "";
    public int MaxContext { get; set; }
    public int EffectivePort { get; set; } = 8080;

    /// <summary>
    /// Non-empty when the registry port and the profile-file port disagree; the profile file wins.
    /// </summary>
    public string PortWarning { get; set; } = "";
}

public sealed class ActiveState
{
    [JsonPropertyName("profile")]
    public string Profile { get; set; } = "";

    [JsonPropertyName("profile_file")]
    public string ProfileFile { get; set; } = "";

    [JsonPropertyName("model_name")]
    public string ModelName { get; set; } = "";

    /// <summary>
    /// Legacy single context value; kept for older records and callers.
    /// </summary>
    [JsonPropertyName("ctx")]
    public int Ctx { get; set; }

    [JsonPropertyName("expected_context")]
    public int ExpectedContext { get; set; }

    [JsonPropertyName("observed_context")]
    public int? ObservedContext { get; set; }

    [JsonPropertyName("context_verified")]
    public bool ContextVerified { get; set; }

    [JsonPropertyName("pid")]
    public int Pid { get; set; }

    [JsonPropertyName("port")]
    public int Port { get; set; } = 8080;

    [JsonPropertyName("control_dir")]
    public string ControlDir { get; set; } = "";

    [JsonPropertyName("switched_at")]
    public string SwitchedAt { get; set; } = "";

    [JsonPropertyName("elapsed_s")]
    public double ElapsedS { get; set; }
}

public sealed class MemoryInfo
{
    public double TotalGib { get; set; }
    public double AvailableGib { get; set; }
    public double UsedGib { get; set; }
    public uint MemoryLoadPct { get; set; }

    /// <summary>
    /// Commit charge still available to this machine: <c>MEMORYSTATUSEX.ullAvailPageFile</c> in GiB
    /// (RAM + page file minus what is already committed). Negative means "could not be read", which the
    /// gates must treat as insufficient rather than as plenty.
    /// </summary>
    public double CommitAvailableGib { get; set; } = -1.0;

    /// <summary>Committed bytes in GiB (total page file minus what is still free).</summary>
    public double CommitUsedGib { get; set; } = -1.0;

    public double CommitLimitGib { get; set; } = -1.0;
}

public sealed class VramInfo
{
    public string? GpuName { get; set; }
    public double UsedMib { get; set; }
    public double TotalMib { get; set; }
    public double FreeMib { get; set; }
}

/// <summary>One process holding a compute context on the card, as nvidia-smi reports it.</summary>
public sealed class ComputeApp
{
    public int Pid { get; set; }

    public string ProcessName { get; set; } = "";

    /// <summary>Driver-reported usage; -1 when the driver prints N/A (it does for some WSL/driver pairs).</summary>
    public double UsedMib { get; set; } = -1;
}

public sealed class StrataHealth
{
    public string? Status { get; set; }
    public string? Model { get; set; }
    public int? MaxContext { get; set; }
    public bool Loaded { get; set; }
    public bool Images { get; set; }
}

public sealed class StrataStatusInfo
{
    public string? Model { get; set; }
    public bool Loaded { get; set; }
    public string? EngineVersion { get; set; }
    public int? NativeContext { get; set; }
    public int? EnginePid { get; set; }
    public double? RamUsedGib { get; set; }
    public double? RamTotalGib { get; set; }
    public double? VramUsedMib { get; set; }
    public double? VramTotalMib { get; set; }
    public double? UptimeS { get; set; }
    public double? LastPrefillTokS { get; set; }
    public double? LastDecodeTokS { get; set; }
    public int? LastDraftAccepted { get; set; }
    public int? LastDraftTotal { get; set; }
    public int? LastCached { get; set; }
    public int? LastFresh { get; set; }
    public double? GpuUtilPct { get; set; }
    public double? GpuTempC { get; set; }
    public double? GpuPowerW { get; set; }
    public int? RequestCount { get; set; }
    public int? InFlight { get; set; }
}

public sealed class StrataArenaHealth
{
    public string? LogPath { get; set; }
    public bool ArenaOk { get; set; }
    public bool ArenaDegraded { get; set; }
    public double? ArenaLoadedGib { get; set; }
    public int? PinnedSlices { get; set; }
    public double? PinnedGib { get; set; }
    public bool PinnedAll { get; set; }
    public bool PleInRam { get; set; }
    public string? DraftMode { get; set; }
    public string? KvMode { get; set; }
    public int? KvStreamingCells { get; set; }
    public int? ExpertSlots { get; set; }
    public int? AdaptFetch { get; set; }
    public bool LargePagesRefused { get; set; }
    public int? PageSizeBytes { get; set; }
    public int? LargePageError { get; set; }
    public string? TokenEmbedding { get; set; }
    public bool MmapFallback { get; set; }
    public int? PromptChunkTokens { get; set; }
    public bool PromptChunkThrottled { get; set; }
    public bool ExpertCacheShrunk { get; set; }
    public string PageStatus => PageSizeBytes switch
    {
        4096 => LargePageError is int error ? $"4KB页 ({error})" : "4KB页",
        2097152 => "2MB大页",
        int bytes => $"页大小 {bytes} B",
        _ => LargePagesRefused ? "大页申请失败" : "页大小未确认"
    };
    public bool HcQ8Enabled { get; set; }
}

public sealed class StrataMetricsInfo
{
    public string? Model { get; set; }
    public int? Context { get; set; }
    public string? Kv { get; set; }
    public int? ExpertSlots { get; set; }
    public int? VramFreeMib { get; set; }
}

public sealed class LivenessResult
{
    public bool Ok { get; set; }
    public int PredictedN { get; set; }
    public double PredictedMs { get; set; }
    public double PromptMs { get; set; }
    public double DecodeTokPerSec { get; set; }
    public string? Error { get; set; }
}

public sealed class ProcessSummary
{
    public int Pid { get; set; }
    public int ParentPid { get; set; }
    public string Name { get; set; } = "";
    [JsonIgnore]
    public string CommandLine { get; set; } = "";
}

public sealed class DetachedLaunchRequest
{
    public string FileName { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public string? StdoutPath { get; set; }
    public string? StderrPath { get; set; }
    public Dictionary<string, string?>? EnvironmentOverrides { get; set; }
    public bool BreakawayFromJob { get; set; } = true;
    public bool CreateNoWindow { get; set; } = true;
    public bool UseShellWindow { get; set; }
}

public sealed class OmpStatusInfo
{
    public bool PortOpen { get; set; }
    public int Pid { get; set; }
    public string? Origin { get; set; }
    public string? RuntimeStatus { get; set; }
    public bool Busy { get; set; }
    public bool BusyKnown { get; set; }
    public bool CanControl => PortOpen && Pid > 0 && BusyKnown && !Busy &&
        string.Equals(RuntimeStatus, "ready", StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrWhiteSpace(RestartBlocker);
    public string Activity => !BusyKnown ? "忙闲未知 · 只读" : Busy ? "忙碌" :
        CanControl ? "空闲" : "运行状态受限 · 只读";
    public string? RestartBlocker { get; set; }
    public string? Cwd { get; set; }
    [JsonIgnore]
    public string? RawOutput { get; set; }
}

public sealed class ComfyStatusInfo
{
    public int Port { get; set; } = 8188;
    public bool PortOpen { get; set; }
    public int Pid { get; set; }
    public bool IsManagedComfy { get; set; }
    public int? Remaining { get; set; }
    public (int Pid, int Port)[] Instances { get; set; } = [];
    public int InstanceCount => Instances.Length;
    public bool Detected => InstanceCount > 0;
    public bool ReadOnly => InstanceCount != 1 || Port != ComfyController.DefaultPort ||
        !IsManagedComfy || !PortOpen || Remaining is null or < 0;
    public string Summary => !PortOpen ? (Pid > 0 ? "进程已启动 · 未监听" : "未运行")
        : Remaining is > 0 ? $"队列 {Remaining} 项"
        : Remaining == 0 ? "空闲"
        : Detected ? "已监听 · 队列未知" : "端口占用 · 未确认";
    public ProcessSummary? Listener { get; set; }
}

public sealed class ActionResult
{
    public bool Ok { get; set; }
    public int ExitCode { get; set; }
    public string Message { get; set; } = "";
    public string? Detail { get; set; }

    public ActionResult() { }

    public ActionResult(bool ok, int exitCode, string message, string? detail = null)
    {
        Ok = ok;
        ExitCode = exitCode;
        Message = message;
        Detail = detail;
    }

    public static ActionResult Success(string message, string? detail = null)
        => new(true, 0, message, detail);

    public static ActionResult Fail(SwitchExitCode code, string message, string? detail = null)
        => new(false, (int)code, message, detail);
}

/// <summary>
/// Content of state\last-failure.json. Deliberately excludes raw log detail;
/// the log stays in logs/ and this record only names the failed switch.
/// </summary>
public sealed class SwitchFailureState
{
    [JsonPropertyName("profile")]
    public string Profile { get; set; } = "";

    [JsonPropertyName("port")]
    public int Port { get; set; }

    [JsonPropertyName("exit_code")]
    public int ExitCode { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("rollback")]
    public string? Rollback { get; set; }

    [JsonPropertyName("timestamp")]
    public string Timestamp { get; set; } = "";
}

public sealed class SwitchOptions
{
    public int? Port { get; set; }

    /// <summary>Registry id or alias to switch to; set by the CLI, read by the GPU lease.</summary>
    public string? ProfileId { get; set; }

    public int? TimeoutSec { get; set; }
    public double? MinRamGib { get; set; }
    public int? MinFreeVramMib { get; set; }
    public bool RelaxRam { get; set; }
    public bool CheckOnly { get; set; }
    public bool DryRun { get; set; }
    public bool SkipLiveness { get; set; }
    public bool SkipVram { get; set; }

    /// <summary>
    /// Opt-in: when a switch fails, try to restore the previously active profile.
    /// </summary>
    public bool RollbackOnFailure { get; set; }

    /// <summary>
    /// Opt-in: allows the unscoped name/command-line sweep for leftover Strata processes.
    /// </summary>
    public bool Force { get; set; }
    public int RamWaitSec { get; set; } = 90;
    public int PortWaitSec { get; set; } = 30;
    public double LockStaleMinutes { get; set; } = 5.0;
    public int PollIntervalMs { get; set; } = 700;
}

public sealed class StrataLiveSnapshot
{
    public int Port { get; set; } = 8080;
    public bool PortOpen { get; set; }
    public ProcessSummary? Listener { get; set; }
    public bool IsManagedStrata { get; set; }
    public bool CanControl => PortOpen && IsManagedStrata && !IsElevationMismatch &&
        Health is { Loaded: true } && Status is { Loaded: true, InFlight: 0 } &&
        !string.IsNullOrWhiteSpace(Status.Model) &&
        string.Equals(Health.Model, Status.Model, StringComparison.Ordinal);
    public bool IsElevationMismatch { get; set; }
    public MemoryInfo Memory { get; set; } = new();
    public VramInfo? Vram { get; set; }
    public StrataHealth? Health { get; set; }
    public StrataStatusInfo? Status { get; set; }
    public StrataArenaHealth? ArenaHealth { get; set; }
    public ProfileEntry? MatchedProfile { get; set; }
    public ActiveState? ActiveRecord { get; set; }

    /// <summary>
    /// Failure text for probes that did not return data (empty when every probe succeeded).
    /// </summary>
    public string SnapshotError { get; set; } = "";
}
