namespace StrataPanel;

/// <summary>
/// UI-independent scheduling state shared by the status refresher and the service actions.
/// Only one probe runs at a time; requests arriving meanwhile coalesce into exactly one rerun.
/// Only one service action may run at a time, and every action start/finish advances a
/// generation so payloads and errors produced for an older generation are dropped.
/// </summary>
internal sealed class RefreshCoordinator
{
    private int refreshInFlight;
    private int refreshPending;
    private int actionInFlight;
    private int generation;
    private int closed;

    // Once a user action has started, keep its diagnostics alive until explicit close.
    public bool Pristine => Volatile.Read(ref generation)==0 && Volatile.Read(ref closed)==0 &&
        Volatile.Read(ref refreshInFlight)==0 && Volatile.Read(ref actionInFlight)==0;

    /// <summary>Claims the single action slot and invalidates every payload produced before it.</summary>
    public bool TryBeginAction()
    {
        if (Volatile.Read(ref closed) != 0) return false;
        if (Interlocked.CompareExchange(ref actionInFlight, 1, 0) != 0) return false;
        Interlocked.Increment(ref generation);
        return true;
    }

    /// <summary>Releases the action slot and invalidates payloads probed while the action ran.</summary>
    public void CompleteAction()
    {
        Interlocked.Increment(ref generation);
        Interlocked.Exchange(ref actionInFlight, 0);
    }

    /// <summary>
    /// Claims the probe slot. When a probe is already running, the request is remembered and
    /// <see cref="TryContinueRefresh"/> reruns exactly once after it finishes.
    /// </summary>
    public bool TryBeginRefresh(out int snapshotGeneration)
    {
        snapshotGeneration = 0;
        if (Volatile.Read(ref closed) != 0) return false;
        if (Interlocked.CompareExchange(ref refreshInFlight, 1, 0) != 0)
        {
            Interlocked.Exchange(ref refreshPending, 1);
            return false;
        }

        snapshotGeneration = Volatile.Read(ref generation);
        return true;
    }

    /// <summary>
    /// Releases the current probe slot and, if a request was coalesced meanwhile, claims the slot
    /// again for a rerun against the current generation. False means the loop is finished.
    /// </summary>
    public bool TryContinueRefresh(out int nextGeneration)
    {
        nextGeneration = 0;
        Interlocked.Exchange(ref refreshInFlight, 0);
        if (Interlocked.Exchange(ref refreshPending, 0) == 0) return false;
        if (Volatile.Read(ref closed) != 0) return false;

        // Another trigger may have claimed the slot after it was released; its probe already
        // satisfies the coalesced request, so this loop can stop.
        if (Interlocked.CompareExchange(ref refreshInFlight, 1, 0) != 0) return false;

        nextGeneration = Volatile.Read(ref generation);
        return true;
    }

    /// <summary>True while no action has started or finished since the payload generation.</summary>
    public bool IsCurrent(int snapshotGeneration)
        => Volatile.Read(ref closed) == 0
            && Volatile.Read(ref generation) == snapshotGeneration;

    /// <summary>Stops scheduling; in-flight work may finish but its payloads will not apply.</summary>
    public void Close()
    {
        Interlocked.Exchange(ref closed, 1);
        Interlocked.Exchange(ref refreshPending, 0);
    }
}
