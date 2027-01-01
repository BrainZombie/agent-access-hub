using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    /// <summary>
    /// Everything one serve launch needs, built once so the real launch, the preflight report and
    /// the rollback relaunch cannot drift apart.
    /// </summary>
    private sealed class ServeLaunchPlan
    {
        public string Stamp { get; init; } = "";
        public string OutFile { get; init; } = "";
        public string ErrFile { get; init; } = "";
        public string ReadyFile { get; init; } = "";
        public string Args { get; init; } = "";
    }

    /// <summary>
    /// Outcome of polling one launched serve until it answers or the budget expires.
    /// </summary>
    private sealed class ServeReadyPoll
    {
        public bool Ready { get; init; }
        public bool ChildExited { get; init; }
        public bool ReadyFileSeen { get; init; }
        public string? ModelId { get; init; }
        public StrataHealth? Health { get; init; }
        public StrataStatusInfo? Status { get; init; }
    }

    private static (string OutFile, string ErrFile) BuildServeLogFiles(string logDir, string profileId, string stamp, string? configuredLog)
    {
        // M2: profile_file.log is the serve stdout path when present; the stamped file is the fallback.
        string outFile = !string.IsNullOrWhiteSpace(configuredLog)
            ? configuredLog!
            : Path.Combine(logDir, $"serve-{profileId}-{stamp}.out");
        return (outFile, Path.Combine(logDir, $"serve-{profileId}-{stamp}.err"));
    }

    private static string ResolveLaunchCwd(ResolvedProfile resolved)
    {
        // M2: profile_file.cwd is the launch working directory when present (fallback: control dir).
        string? configured = resolved.Config?.Cwd;
        return string.IsNullOrWhiteSpace(configured) ? resolved.ControlDir : configured!;
    }

    // The engine publishes its instance record here once the API is bound and the model state is known;
    // serve/ready.py refuses a relative path or a missing parent directory, so the stamp matches out/err.
    internal static string BuildReadyFilePath(string logDir, string stamp)
    {
        return Path.Combine(logDir, $"ready-{stamp}.json");
    }

    /// <summary>
    /// Per-invocation stamp. The ready file is the identity marker of one launch, so a bare second
    /// timestamp is not enough: the pid and a nonce keep a retry inside the same second distinct.
    /// </summary>
    internal static string BuildLaunchStamp()
    {
        string nonce = Guid.NewGuid().ToString("N");
        return DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + "-"
            + Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + "-"
            + nonce[..8];
    }

    internal static string BuildServeArgs(ResolvedProfile resolved, string profileFile, int port, string readyFile)
    {
        // M16: every argument goes through CommandLineToArgvW quoting so paths with spaces survive.
        var parts = new List<string>(8)
        {
            Win32SystemOps.QuoteArgument(resolved.ControlScriptPath),
            "serve",
            "--profile",
            Win32SystemOps.QuoteArgument(profileFile),
            "--port",
            port.ToString(CultureInfo.InvariantCulture),
            "--ready-file",
            Win32SystemOps.QuoteArgument(readyFile)
        };
        return string.Join(" ", parts);
    }

    private ServeLaunchPlan PrepareServeLaunch(ResolvedProfile resolved, string profileFile, string profileId, int port)
    {
        string stamp = BuildLaunchStamp();
        var (outFile, errFile) = BuildServeLogFiles(_paths.LogDir, profileId, stamp, resolved.Config?.Log);
        string readyFile = BuildReadyFilePath(_paths.LogDir, stamp);

        return new ServeLaunchPlan
        {
            Stamp = stamp,
            OutFile = outFile,
            ErrFile = errFile,
            ReadyFile = readyFile,
            Args = BuildServeArgs(resolved, profileFile, port, readyFile)
        };
    }

    private static bool ReadyFileHasModel(string readyFile)
    {
        // A ready record names the model as "model_id" (older ones as "model"); the quoted-key prefix
        // covers both. A half-written or unreadable file reads as absent: the HTTP probes stay the
        // only success criterion, this merely sharpens the log line while they fail.
        try
        {
            return File.Exists(readyFile)
                && File.ReadAllText(readyFile).Contains("\"model", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Waits for one launched serve to answer /health or /v1/models. The probes share whatever is
    /// left of the budget (M8); an early child exit and an expired budget are reported separately so
    /// the caller can keep the original exit codes and log tail.
    /// </summary>
    private ServeReadyPoll PollServeReady(
        int port,
        int launchedPid,
        string readyFile,
        int timeoutSec,
        int pollMs,
        Action<string>? log)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, timeoutSec));
        const int probeBudgetMs = 2000;
        bool readyFileSeen = false;
        StrataHealth? health = null;
        string? modelId = null;
        StrataStatusInfo? status = null;

        while (true)
        {
            int remainingMs = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
            int probeMs = Math.Max(1, Math.Min(probeBudgetMs, remainingMs / 3));

            health = _probe.GetHealth(port, probeMs);
            modelId = _probe.GetFirstModelId(port, probeMs);
            status = _probe.GetStatus(port, probeMs);

            if (health?.Loaded == true || !string.IsNullOrWhiteSpace(modelId))
            {
                return new ServeReadyPoll
                {
                    Ready = true,
                    ReadyFileSeen = readyFileSeen,
                    ModelId = modelId,
                    Health = health,
                    Status = status
                };
            }

            if (launchedPid > 0 && !_sys.IsProcessAlive(launchedPid) && !_ports.IsListening(port))
            {
                return new ServeReadyPoll
                {
                    ChildExited = true,
                    ReadyFileSeen = readyFileSeen,
                    ModelId = modelId,
                    Health = health,
                    Status = status
                };
            }

            remainingMs = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
            if (remainingMs <= 0)
            {
                return new ServeReadyPoll
                {
                    ReadyFileSeen = readyFileSeen || ReadyFileHasModel(readyFile),
                    ModelId = modelId,
                    Health = health,
                    Status = status
                };
            }

            // The record proves the API bound even while /health and /v1/models still miss it.
            if (!readyFileSeen && ReadyFileHasModel(readyFile))
            {
                readyFileSeen = true;
                log?.Invoke($"引擎已落盘 {Path.GetFileName(readyFile)}，HTTP 探测尚未确认就绪，继续等待");
            }

            TouchSwitchLock();
            Thread.Sleep(Math.Max(1, Math.Min(pollMs, remainingMs)));
        }
    }

    private int LaunchServeProcess(ResolvedProfile resolved, string args, string outFile, string errFile, string readyFile)
    {
        EnsureParentDirectory(outFile);
        EnsureParentDirectory(errFile);
        EnsureParentDirectory(readyFile);

        return _sys.LaunchDetachedProcess(new DetachedLaunchRequest
        {
            FileName = resolved.ControlPythonPath,
            Arguments = args,
            WorkingDirectory = ResolveLaunchCwd(resolved),
            StdoutPath = outFile,
            StderrPath = errFile,
            BreakawayFromJob = true,
            CreateNoWindow = true,
            UseShellWindow = false
        });
    }

    private static void EnsureParentDirectory(string filePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }
        catch
        {
            // The launch itself fails with a readable message when the path is unusable.
        }
    }

    private static string BuildLogTail(string errFile, string outFile)
    {
        var parts = new List<string>();
        string? errTail = LogManager.TailLog(errFile, 12);
        if (!string.IsNullOrWhiteSpace(errTail))
            parts.Add($"--- stderr ({Path.GetFileName(errFile)}) ---\n{errTail}");

        string? outTail = LogManager.TailLog(outFile, 12);
        if (!string.IsNullOrWhiteSpace(outTail))
            parts.Add($"--- stdout ({Path.GetFileName(outFile)}) ---\n{outTail}");

        return parts.Count > 0 ? string.Join("\n", parts) : $"日志: {errFile} / {outFile}";
    }
}
