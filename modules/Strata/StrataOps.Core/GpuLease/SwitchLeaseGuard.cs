using System;

namespace StrataOps.Core;

/// <summary>
/// The lease-generation guard a long switch has to consult while it waits.
/// </summary>
/// <remarks>
/// t24 / agy must-fix 2: the A4 gate waits (port closed, RAM recovery, VRAM recovery) used to call only
/// <c>TouchSwitchLock()</c>, which refreshes OUR OWN switch-lock marker. That answers "am I still alive",
/// never "am I still the lease holder". So a 90 s gate wait could lose the lease to someone else and
/// still launch the engine, putting two owners on one card.
///
/// This guard answers the right question. It is set by whoever owns a lease (the arbiter, the holder
/// process, <c>gpu-lease run</c>) and is asked once per wait iteration. A generation mismatch does not
/// get "logged and ignored": it aborts the wait, and the caller maps the abort to
/// <see cref="GpuLeaseExitCode.ReclaimTimeout"/> so the reason reaches the operator unchanged.
/// </remarks>
public static class SwitchLeaseGuard
{
    /// <summary>Thread-local so two switches in one process (tests, the panel) never share a guard.</summary>
    [ThreadStatic]
    private static Func<string>? _check;

    /// <summary>Set this process's guard for the current thread; pass null to clear it.</summary>
    public static void Install(Func<string>? check) => _check = check;

    /// <summary>
    /// True when this thread has no guard installed (a plain <c>llm switch</c> outside any lease) or when
    /// the installed guard still sees its lease as current. False means: stop waiting, do not launch.
    /// </summary>
    public static bool IsSatisfied(out string reason)
    {
        var check = _check;
        if (check == null)
        {
            reason = "";
            return true;
        }

        try
        {
            reason = check() ?? "";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            reason = $"租约校验失败：{ex.Message}";
        }

        return string.IsNullOrWhiteSpace(reason);
    }

    /// <summary>Message used when a wait was aborted because the lease moved.</summary>
    public static string AbortReason(string why)
        => string.IsNullOrWhiteSpace(why) ? "租约已失效，停止等待并放弃启动" : $"租约已失效：{why}";

    /// <summary>
    /// Throws <see cref="LeaseLostException"/> when this thread's lease is no longer current. Callers use
    /// this at the last possible moment before an irreversible step (creating the engine process), where
    /// a poll-interval window is still too wide.
    /// </summary>
    public static void ThrowIfLost()
    {
        if (!IsSatisfied(out string why))
        {
            throw new LeaseLostException(why);
        }
    }
}
