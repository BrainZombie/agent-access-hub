using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

/// <summary>
/// One live GPU lease held by this process: the named mutex that fences the grant from the release,
/// the kill-on-close job that owns the granted side's whole tree, and the record it published.
/// </summary>
/// <remarks>
/// The mutex is what turns "acquire" and "release" into a sequence: only one of them is inside the
/// critical section at a time, so a release can never cancel a target the acquirer just launched and
/// an acquirer can never hand out VRAM a release is still reclaiming.
///
/// Recovery verifies process identity and does not rely on WAIT_ABANDONED.
/// </remarks>
public sealed class GpuLeaseSession : IDisposable
{
    /// <summary>The named mutex that fences every grant from every release (Global\ so it is cross-session).</summary>
    public const string MutexName = @"Global\strata-ops.gpu-lease";

    /// <summary>Session-scoped companion fence; the drill uses it when the global one is not observable.</summary>
    public const string LocalMutexName = @"Local\strata-ops.gpu-lease";

    /// <summary>Per-test override so an in-process test run does not serialize with a live CLI.</summary>
    public static string FenceName { get; set; } = MutexName;

    public static string LocalFenceName { get; set; } = LocalMutexName;

    /// <summary>How long a caller may queue behind another lease operation.</summary>
    public static int FenceWaitSeconds { get; set; } = 120;

    /// <summary>
    /// The wait the abandon drill's child dies inside. Signalled only by an explicit test; a drill run
    /// lets the parent kill the child there.
    /// </summary>
    public const string AbandonTriggerName = @"Global\strata-ops.gpu-lease.abandon-trigger";

    private readonly object _gate = new();
    private Mutex? _mutex;
    private Mutex? _localMutex;
    private nint _job;
    private IGpuJobObjects? _jobOwner;
    private bool _mutexHeld;
    private bool _abandonedOnEntry;
    private bool _released;
    private int _targetPid;
    private string _state = "held";

    internal GpuLeaseSession(string leaseUuid, bool abandonedOnEntry)
    {
        LeaseUuid = leaseUuid;
        _abandonedOnEntry = abandonedOnEntry;
    }

    public string LeaseUuid { get; }

    /// <summary>True when this entry observed WAIT_ABANDONED; the caller must repair what it reads.</summary>
    public bool AbandonedOnEntry => _abandonedOnEntry;

    public int TargetPid
    {
        get
        {
            lock (_gate)
            {
                return _targetPid;
            }
        }
    }

    public nint JobHandle
    {
        get
        {
            lock (_gate)
            {
                return _job;
            }
        }
    }

    public static string NewLeaseUuid() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Applies fence names from <c>STRATAOPS_GPU_LEASE_FENCE</c> / <c>..._LOCAL_FENCE</c>. The abandon
    /// drill starts a child for the same test run, and the child has to fence on the same names.
    /// </summary>
    public static void ApplyEnvironmentOverrides()
    {
        string? fence = Environment.GetEnvironmentVariable("STRATAOPS_GPU_LEASE_FENCE");
        string? local = Environment.GetEnvironmentVariable("STRATAOPS_GPU_LEASE_LOCAL_FENCE");
        if (!string.IsNullOrWhiteSpace(fence))
        {
            FenceName = fence;
        }

        if (!string.IsNullOrWhiteSpace(local))
        {
            LocalFenceName = local;
        }
    }

    /// <summary>
    /// Takes the fence. <see cref="GpuLeaseMutexResult.AcquiredAfterAbandon"/> is the self-recovery
    /// path: the previous holder died while holding it, so the caller must repair the stale record
    /// before it trusts anything it reads.
    /// </summary>
    public static GpuLeaseSession? TryEnter(TimeSpan timeout, out GpuLeaseMutexResult result)
    {
        double budgetMs = Math.Min(timeout.TotalMilliseconds, Math.Max(1000, FenceWaitSeconds * 1000.0));
        int wait = checked((int)Math.Clamp(budgetMs, 1, int.MaxValue));
        var deadline = DateTime.UtcNow.AddMilliseconds(wait);

        var mutex = new Mutex(false, FenceName);
        bool acquired = false;
        bool abandoned = false;

        try
        {
            abandoned = TryWait(mutex, wait, out acquired);
        }
        catch (UnauthorizedAccessException)
        {
            // A mutex created by another integrity level cannot be opened here; the assertion below
            // reports the fence as held-by-unknown, never as free.
            acquired = false;
        }

        if (!acquired)
        {
            mutex.Dispose();
            result = GpuLeaseMutexResult.Timeout;
            return null;
        }

        result = abandoned ? GpuLeaseMutexResult.AcquiredAfterAbandon : GpuLeaseMutexResult.Acquired;
        return new GpuLeaseSession(NewLeaseUuid(), abandoned) { _mutex = mutex, _mutexHeld = true };
    }

    private static bool TryWait(Mutex mutex, int milliseconds, out bool acquired)
    {
        try
        {
            acquired = mutex.WaitOne(milliseconds);
            return acquired && false;
        }
        catch (AbandonedMutexException)
        {
            // The exception *grants* ownership: the dead holder's fence is now ours.
            acquired = true;
            return true;
        }
    }

    private static bool TryAbandonTrigger()
    {
        try
        {
            using var probe = new Mutex(false, AbandonTriggerName);
            probe.WaitOne(0);
            return false;
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates the kill-on-close job for the granted side. Done while the fence is held so the job
    /// exists before any grant can be read by someone else.
    /// </summary>
    public bool PrepareJob(IGpuJobObjects jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        lock (_gate)
        {
            if (_job != nint.Zero)
            {
                return true;
            }

            nint job = jobs.CreateKillOnCloseJob();
            if (job == nint.Zero)
            {
                return false;
            }

            _job = job;
            _jobOwner = jobs;
            return true;
        }
    }

    /// <summary>Builds a session around a job the caller already owns (used to launch a managed child).</summary>
    public static GpuLeaseSession ForOwnedJob(nint job) => new(NewLeaseUuid(), abandonedOnEntry: false) { _job = job };

    /// <summary>Puts the granted side's process into the job. Called with the launch still suspended.</summary>
    public bool ClaimTarget(IGpuJobObjects jobs, int pid)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        lock (_gate)
        {
            if (_job == nint.Zero || pid <= 0)
            {
                return false;
            }

            if (!jobs.Assign(_job, pid))
            {
                return false;
            }

            _targetPid = pid;
            return true;
        }
    }

    /// <summary>
    /// Ends the granted side's whole tree. Only ever through the job: killing the recorded pid would
    /// miss the engine children and could hit an unrelated process that reused the pid.
    /// </summary>
    public bool KillJobTree(IGpuJobObjects jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        nint job;
        lock (_gate)
        {
            job = _job;
        }

        return job != nint.Zero && jobs.Terminate(job);
    }

    public int CountJobProcesses(IGpuJobObjects jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        nint job;
        lock (_gate)
        {
            job = _job;
        }

        return job == nint.Zero ? -1 : jobs.CountActiveProcesses(job);
    }

    /// <summary>Closes the job (killing anything left inside) and lets the fence go.</summary>
    public void Dispose()
    {
        nint job;
        IGpuJobObjects? jobOwner;
        Mutex? mutex;
        Mutex? localMutex;
        lock (_gate)
        {
            if (_released)
            {
                return;
            }

            _released = true;
            _state = "released";
            job = _job;
            jobOwner = _jobOwner;
            _job = nint.Zero;
            _jobOwner = null;
            mutex = _mutexHeld ? _mutex : null;
            localMutex = _mutexHeld ? _localMutex : null;
            _mutexHeld = false;
            _mutex = null;
            _localMutex = null;
        }

        if (job != nint.Zero)
        {
            if (jobOwner != null)
            {
                jobOwner.Close(job);
            }
            else
            {
                // KILL_ON_JOB_CLOSE: closing the last handle ends whatever is still inside.
                NativeMethods.CloseHandle(job);
            }
        }

        ReleaseMutexQuietly(mutex);
        ReleaseMutexQuietly(localMutex);
    }

    private static void ReleaseMutexQuietly(Mutex? mutex)
    {
        if (mutex == null)
        {
            return;
        }

        try
        {
            mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Owned by another thread; the kernel still sees the handle go away on dispose.
        }

        mutex.Dispose();
    }

    public string Describe()
    {
        lock (_gate)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "lease_uuid={0} job=0x{1:X} target_pid={2} abandoned_on_entry={3} state={4}",
                LeaseUuid,
                _job.ToInt64(),
                _targetPid,
                _abandonedOnEntry,
                _state);
        }
    }
}

/// <summary>Which side a process belongs to: the strata engine or ComfyUI.</summary>
public static class GpuTargets
{
    /// <summary>
    /// A strata serve: the control python running <c>strata.py</c>, or the <c>strata.exe</c> engine
    /// beneath it. Both are recognised so a kill that lands on either one lands on the tree.
    /// </summary>
    public static bool IsStrata(ProcessSummary? proc)
    {
        if (proc == null || string.IsNullOrEmpty(proc.CommandLine))
        {
            return false;
        }

        string cmd = proc.CommandLine;
        bool control = cmd.Contains("strata.py", StringComparison.OrdinalIgnoreCase)
                       && cmd.Contains("serve", StringComparison.OrdinalIgnoreCase);
        bool engine = string.Equals(Path.GetFileNameWithoutExtension(proc.Name), "strata", StringComparison.OrdinalIgnoreCase);
        return control || engine;
    }

    /// <summary>
    /// ComfyUI's server process. The port table gives the pid when ComfyUI was started from a shell;
    /// the command line gives it when the pid is not the listener.
    /// </summary>
    public static bool IsComfyUi(ProcessSummary? proc, int portPid)
    {
        return proc is { Pid: > 0 } && (portPid <= 0 || portPid == proc.Pid)
            && ComfyController.IsComfyProcess(proc);
    }
}
