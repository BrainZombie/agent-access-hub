using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    internal bool CanStopListener(int port, int ownerPid)
    {
        if (ownerPid <= 0) return false;
        var snap = GetSnapshot(port);
        return snap.CanControl && snap.Listener?.Pid == ownerPid && _sys.GetPortOwnerPid(port) == ownerPid;
    }

    private const int SnapshotProbeBudgetMs = 2000;
    private static readonly object PassiveVramLock = new();
    private static (long Until, VramInfo? Value) passiveVram;
    private (int Pid, string? Path, long Until, StrataArenaHealth? Health) arenaMemo;
    private readonly object arenaLock = new();

    public StrataLiveSnapshot GetSnapshot(int port = PortRules.Default)
    {
        var snap = new StrataLiveSnapshot { Port = port };

        if (!PortRules.IsValid(port))
        {
            try { snap.Memory = _sys.GetMemoryInfo(); }
            catch { snap.Memory = new MemoryInfo(); }

            snap.SnapshotError = $"端口 {port} 无效（允许 {PortRules.Min}..{PortRules.Max}），已跳过在线探测。";
            return snap;
        }

        try { snap.Memory = _sys.GetMemoryInfo(); }
        catch { snap.Memory = new MemoryInfo(); }

        ProfileRegistry? reg = null;
        try { reg = _store.LoadRegistry(); }
        catch { }

        try { snap.ActiveRecord = _store.ReadActiveState(); }
        catch { }

        snap.PortOpen = _ports.IsListening(port);
        if (snap.PortOpen)
        {
            // Only inspect a named candidate for the actual listening PID.
            int ownerPid = _sys.GetPortOwnerPid(port);
            if (ownerPid > 0)
            {
                snap.Listener = _sys.GetProcessInfo(ownerPid);
                if (snap.Listener == null || !ProcessSnapshot.IsStrataCandidate(snap.Listener.Name))
                {
                    snap.SnapshotError = "端口监听者无法确认为 Strata 候选，已跳过接口探测。";
                    return snap;
                }
                if (snap.Listener != null && reg != null)
                {
                    snap.IsManagedStrata = IsManagedStrataProcess(snap.Listener, reg);
                }

                if (!snap.IsManagedStrata && snap.Listener != null)
                {
                    snap.IsElevationMismatch = LooksLikeElevationMismatch(snap.Listener, snap.ActiveRecord);
                }
            }

            if (ownerPid <= 0)
            {
                snap.SnapshotError = "无法确认监听进程，已跳过接口探测。";
                return snap;
            }
            ProbeLiveEndpoints(snap);

            if (reg != null)
            {
                string? liveModel = !string.IsNullOrWhiteSpace(snap.Status?.Model)
                    ? snap.Status.Model
                    : snap.Health?.Model;
                int? liveCtx = snap.Status?.NativeContext is > 0
                    ? snap.Status.NativeContext
                    : snap.Health?.MaxContext;

                if (!string.IsNullOrWhiteSpace(liveModel))
                {
                    snap.MatchedProfile = MatchLiveProfile(reg, liveModel, liveCtx);
                }
            }

            try
            {
                string? logPath = ResolveEngineLogPath(reg, snap.MatchedProfile, snap.ActiveRecord);
                // Startup facts do not change with every generated token.
                int pid = snap.Status?.EnginePid ?? snap.Listener?.Pid ?? 0;
                lock (arenaLock)
                {
                    if (pid <= 0 || arenaMemo.Pid != pid || arenaMemo.Path != logPath ||
                        Environment.TickCount64 >= arenaMemo.Until)
                    {
                        var health = StrataArenaHealthParser.ReadFromLog(logPath);
                        arenaMemo = (pid, logPath, Environment.TickCount64 +
                            (snap.Status?.Loaded == true && health != null ? 120000 : 3000), health);
                    }
                    snap.ArenaHealth = arenaMemo.Health;
                }
            }
            catch
            {
            }
        }

        if (snap.Status?.VramUsedMib is double usedMib &&
            snap.Status?.VramTotalMib is double totalMib &&
            totalMib > 0)
        {
            snap.Vram = new VramInfo
            {
                UsedMib = usedMib,
                TotalMib = totalMib,
                FreeMib = Math.Max(0, totalMib - usedMib)
            };
        }
        else if (snap.PortOpen && (snap.Health != null || snap.Status != null))
        {
            // Only passive UI polling may reuse samples. Memory gates always probe afresh.
            lock (PassiveVramLock)
            {
                if (Environment.TickCount64 >= passiveVram.Until)
                {
                    VramInfo? value = null;
                    try { value = _probe.QueryNvidiaSmiVram(); }
                    catch { }
                    passiveVram = (Environment.TickCount64 + 15000, value);
                }
                snap.Vram = passiveVram.Value;
            }
        }

        return snap;
    }

    /// <summary>
    /// M11: /health and /v1/status run concurrently under one budget; whatever did not answer is
    /// reported through <see cref="StrataLiveSnapshot.SnapshotError"/> instead of being swallowed.
    /// </summary>
    private void ProbeLiveEndpoints(StrataLiveSnapshot snap)
    {
        var healthTask = Task.Run(() => _probe.GetHealth(snap.Port, SnapshotProbeBudgetMs));
        var statusTask = Task.Run(() => _probe.GetStatus(snap.Port, SnapshotProbeBudgetMs));

        bool allFinished;
        try
        {
            allFinished = Task.WaitAll(new Task[] { healthTask, statusTask }, SnapshotProbeBudgetMs + 250);
        }
        catch (AggregateException)
        {
            allFinished = true;
        }

        if (healthTask.IsCompletedSuccessfully)
            snap.Health = healthTask.Result;

        if (statusTask.IsCompletedSuccessfully)
            snap.Status = statusTask.Result;

        var errors = new List<string>(3);
        if (snap.Health == null)
            errors.Add(healthTask.IsFaulted ? $"/health 探测异常: {DescribeFailure(healthTask)}" : "/health 无响应");
        if (snap.Status == null)
            errors.Add(statusTask.IsFaulted ? $"/v1/status 探测异常: {DescribeFailure(statusTask)}" : "/v1/status 无响应或格式不兼容");
        else if (snap.Status.InFlight == null)
            errors.Add("缺少有效的 activity.in_flight，忙闲未知 · 只读");
        if (!allFinished)
            errors.Add($"探针在 {SnapshotProbeBudgetMs + 250} ms 内未全部返回");

        snap.SnapshotError = errors.Count > 0 ? string.Join("；", errors) : "";
    }

    private static string DescribeFailure(Task task)
        => task.Exception?.GetBaseException().Message ?? "未知错误";

    // A name-only match is not a verified profile: without a positive live context bound to the
    // profile's max_context there is nothing to verify, and a different ctx must not be accepted
    // as the same profile.
    private static ProfileEntry? MatchLiveProfile(ProfileRegistry reg, string liveModel, int? liveCtx)
    {
        if (liveCtx is not > 0)
            return null;

        return reg.Profiles.FirstOrDefault(p =>
            string.Equals(p.ModelName, liveModel, StringComparison.Ordinal) &&
            p.MaxContext == liveCtx.Value);
    }

    private string? ResolveEngineLogPath(ProfileRegistry? reg, ProfileEntry? matched, ActiveState? active)
    {
        string? profileId = matched?.Id ?? active?.Profile;
        if (reg != null && !string.IsNullOrWhiteSpace(profileId))
        {
            var entry = _store.FindEntry(reg, profileId);
            if (entry != null)
            {
                var cfg = _store.Resolve(entry).Config;
                if (!string.IsNullOrWhiteSpace(cfg?.Log) && File.Exists(cfg.Log))
                {
                    return cfg.Log;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(active?.ProfileFile))
        {
            try
            {
                string fullProfilePath = Path.IsPathRooted(active.ProfileFile)
                    ? active.ProfileFile
                    : Path.Combine(_paths.Root, active.ProfileFile);
                if (File.Exists(fullProfilePath))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fullProfilePath));
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("log", out var logEl) &&
                        logEl.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        string? logCandidate = logEl.GetString();
                        if (!string.IsNullOrWhiteSpace(logCandidate) && File.Exists(logCandidate))
                        {
                            return logCandidate;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        if (Directory.Exists(_paths.LogDir))
        {
            string pattern = !string.IsNullOrWhiteSpace(profileId) ? $"serve-{profileId}-*.out" : "serve-*.out";
            string? newest = Directory.EnumerateFiles(_paths.LogDir, pattern, SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (!string.IsNullOrEmpty(newest))
            {
                return newest;
            }
        }

        return null;
    }
}
