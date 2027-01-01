using System.Diagnostics;
using System.Globalization;

namespace StrataOps.Core;

/// <summary>Start-time evidence for the (pid, start time) pair a lease record carries.</summary>
public static class ProcessStartTimes
{
    /// <summary>
    /// Start-time reader. Tests replace it so a synthetic lease (fake process table, fake pid) is not
    /// judged against the real Windows process whose pid happens to match.
    /// </summary>
    public static Func<int, string> Reader { get; set; } = Read;

    /// <summary>Round-trip start time of a live process; empty when it cannot be read.</summary>
    public static string Read(int pid)
    {
        if (pid <= 0)
        {
            return "";
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.StartTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// True when the live process at <paramref name="pid"/> started at <paramref name="expected"/>.
    /// An unreadable start time is a mismatch: "cannot prove it is the same process" must never be
    /// read as "it is the same process".
    /// </summary>
    public static bool Matches(int pid, string expected)
    {
        if (pid <= 0 || string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        string live = Reader(pid);
        if (live.Length == 0)
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(live, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var now))
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(expected, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var want))
        {
            return false;
        }

        return Math.Abs((now - want).TotalSeconds) < 2.0;
    }
}
