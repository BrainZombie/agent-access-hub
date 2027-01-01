using System;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    /// <summary>
    /// H5/H2: waits until nothing listens on the port any more, refreshing the switch lock while
    /// polling so a long stop cannot lose ownership.
    /// </summary>
    /// <remarks>
    /// Refreshing the lock is not enough (t24 / must-fix 2): the lock says "I am still running", and the
    /// gate still needs to know "I am still the lease holder". Every iteration therefore also asks
    /// <see cref="SwitchLeaseGuard"/>; a generation mismatch aborts the wait and the caller refuses to
    /// launch.
    /// </remarks>
    private bool WaitForPortClosed(int port, int timeoutMs, int pollMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(0, timeoutMs));
        int sleepMs = Math.Max(10, Math.Min(pollMs, 400));

        while (DateTime.UtcNow < deadline)
        {
            if (!_ports.IsListening(port))
            {
                return true;
            }

            if (!CheckLeaseGeneration(out string why))
            {
                EmitLeaseAbort("port-closed", why);
                return false;
            }

            TouchSwitchLock();
            Thread.Sleep(sleepMs);
        }

        return !_ports.IsListening(port);
    }

    private double WaitForRam(double needRamGib, int pollMs, int waitSec)
    {
        double bestGib = _sys.GetMemoryInfo().AvailableGib;
        if (bestGib < needRamGib && waitSec > 0)
        {
            var ramDeadline = DateTime.UtcNow.AddSeconds(waitSec);
            int ramSleepMs = Math.Max(10, Math.Min(pollMs, 500));
            while (bestGib < needRamGib && DateTime.UtcNow < ramDeadline)
            {
                if (!CheckLeaseGeneration(out string whyRam))
                {
                    EmitLeaseAbort("ram", whyRam);
                    throw new LeaseLostException(whyRam);
                }

                TouchSwitchLock();
                Thread.Sleep(ramSleepMs);
                double cur = _sys.GetMemoryInfo().AvailableGib;
                if (cur > bestGib) bestGib = cur;
            }
        }

        return bestGib;
    }

    private VramInfo? WaitForVram(int needVramMib, int pollMs)
    {
        var vram = _probe.QueryNvidiaSmiVram();
        if (vram == null)
            return null;

        if (vram.FreeMib < needVramMib)
        {
            int vramSleepMs = pollMs < 100 ? Math.Max(10, pollMs) : 1000;
            const int maxChecks = 10;
            for (int i = 0; i < maxChecks && vram.FreeMib < needVramMib; i++)
            {
                if (!CheckLeaseGeneration(out string whyVram))
                {
                    EmitLeaseAbort("vram", whyVram);
                    throw new LeaseLostException(whyVram);
                }

                TouchSwitchLock();
                Thread.Sleep(vramSleepMs);
                var next = _probe.QueryNvidiaSmiVram();
                if (next != null) vram = next;
            }
        }

        return vram;
    }

    /// <summary>
    /// Asks the installed lease guard whether this switch is still the holder. Returns true when there is
    /// no guard (a plain switch) or when the guard still sees its lease as current.
    /// </summary>
    private static bool CheckLeaseGeneration(out string why) => SwitchLeaseGuard.IsSatisfied(out why);

    private static void EmitLeaseAbort(string stage, string why)
        => Console.Error.WriteLine(
            LogManager.SanitizeLine($"gpu-lease: {stage} 等待期间租约失效，停止等待并且不启动引擎（{SwitchLeaseGuard.AbortReason(why)}）"));
}

/// <summary>
/// Raised by a switch gate when the lease it was working under moved while it waited. The controller
/// turns this into <see cref="GpuLeaseExitCode.ReclaimTimeout"/> and never launches.
/// </summary>
public sealed class LeaseLostException : Exception
{
    public LeaseLostException(string reason)
        : base(SwitchLeaseGuard.AbortReason(reason))
    {
        Reason = reason;
    }

    public string Reason { get; }
}
