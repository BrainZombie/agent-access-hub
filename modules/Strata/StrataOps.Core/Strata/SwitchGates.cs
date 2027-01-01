using System;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    /// <summary>
    /// H5/H2: waits until nothing listens on the port any more, refreshing the switch lock while
    /// polling so a long stop cannot lose ownership.
    /// </summary>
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
                TouchSwitchLock();
                Thread.Sleep(vramSleepMs);
                var next = _probe.QueryNvidiaSmiVram();
                if (next != null) vram = next;
            }
        }

        return vram;
    }
}
