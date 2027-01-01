using System.Globalization;

namespace StrataOps.Core;

/// <summary>
/// <c>llm gpu-lease fence-abandon-child</c>: takes the fence, publishes a lease with a real process
/// inside a kill-on-close job, then waits forever instead of releasing anything.
/// </summary>
/// <remarks>
/// The drill kills it. What that death has to leave behind is: a job the kernel reclaims
/// (KILL_ON_JOB_CLOSE), a record whose owner pid is gone (expired by evidence), and a fence the next
/// acquirer can still take. Whether the fence reports WAIT_ABANDONED is recorded, never required —
/// see <see cref="GpuLeaseSession"/> for what was measured on this machine.
/// </remarks>
public static class GpuLeaseAbandonChild
{
    public const string Verb = "fence-abandon-child";

    /// <summary>Named event the child waits on; never signalled by production code.</summary>
    private const string ParkEventName = @"Global\strata-ops.gpu-lease.park";

    public static int Run(string[] args, OpsPaths paths)
    {
        string root = paths.Root;
        GpuLeaseSession.ApplyEnvironmentOverrides();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--root=", StringComparison.OrdinalIgnoreCase))
            {
                root = args[i]["--root=".Length..];
            }
            else if (string.Equals(args[i], "--root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                root = args[i + 1];
            }
        }

        var childPaths = new OpsPaths(root);
        var settings = new GpuLeaseSettings();
        var jobs = Win32JobObjects.Instance;
        var store = new GpuLeaseStore(childPaths.StateDir);

        var session = GpuLeaseSession.TryEnter(TimeSpan.FromSeconds(10), out var entered);
        if (session == null)
        {
            Console.WriteLine($"abandon-child: 无法取得围栏（{entered}）");
            return 1;
        }

        nint job = jobs.CreateKillOnCloseJob();
        if (job == nint.Zero)
        {
            Console.WriteLine("abandon-child: 无法创建作业对象");
            return 2;
        }

        var jobSession = GpuLeaseSession.ForOwnedJob(job);
        JobLaunchResult launch;
        try
        {
            // A leaf that exits on its own after a few seconds: `ping` would leave a PING.EXE child
            // that inherits the job handles and keeps the job alive after everything else is gone.
            launch = Win32SystemOps.LaunchInJob(
                new JobLaunchRequest
                {
                    FileName = "cmd.exe",
                    Arguments = "/c exit 0",
                    WorkingDirectory = Environment.SystemDirectory
                },
                job);
        }
        catch (Exception ex) when (ex is JobObjectException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            Console.WriteLine($"abandon-child: 拉起被托管进程失败: {ex.Message}");
            return 3;
        }

        jobSession.ClaimTarget(jobs, launch.Pid);
        Win32SystemOps.CloseHandles(launch.hProcess, launch.hThread);

        store.Write(new GpuLeaseRecord
        {
            Holder = GpuLeaseArbiter.HolderComfy,
            LeaseUuid = session.LeaseUuid,
            Pid = Environment.ProcessId,
            ProcessStartTime = ProcessStartTimes.Read(Environment.ProcessId),
            Port = settings.ComfyPort,
            GrantedAt = DateTimeOffset.Now.ToString("O"),
            Ports = new List<int> { settings.StrataPort, settings.ComfyPort },
            Reclaimed = "abandon-drill"
        });

        Console.WriteLine($"abandon-child: pid={Environment.ProcessId} lease_uuid={session.LeaseUuid} target_pid={launch.Pid}");
        Console.Out.Flush();

        // Hold the fence and the job, release nothing, and let the drill kill this process. The wait is
        // on a named event nobody signals, so the exit cannot happen before the record is read.
        try
        {
            using var park = new EventWaitHandle(false, EventResetMode.ManualReset, ParkEventName);
            park.WaitOne();
        }
        catch (UnauthorizedAccessException)
        {
            Thread.Sleep(Timeout.Infinite);
        }

        return 96;
    }

    public static bool TryParseChildLine(string text, out int pid, out string leaseUuid, out int targetPid)
    {
        pid = 0;
        leaseUuid = "";
        targetPid = 0;

        var m = System.Text.RegularExpressions.Regex.Match(
            text,
            @"pid=(\d+) lease_uuid=([0-9a-f]+) target_pid=(\d+)",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!m.Success)
        {
            return false;
        }

        pid = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        leaseUuid = m.Groups[2].Value;
        targetPid = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return true;
    }
}
