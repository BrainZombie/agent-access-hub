using StrataOps.Core;

namespace StrataPanel;

internal sealed partial class MainForm
{
    private sealed class StatusPayload
    {
        public StrataLiveSnapshot? Strata { get; init; }
        public (string Text, bool Warning) Cache { get; init; }
        public string? StrataError { get; init; }
        public int Port { get; init; } = PortRules.Default;
        public string PortSource { get; init; } = StrataPortResolver.SourceDefault;

        /// <summary>Coordinator generation captured when this probe started; stale payloads are dropped.</summary>
        public int Generation { get; init; }
    }

    // Cached on the UI thread from the refresh payload so repaints and actions never read
    // state\active.json; only the background refresher resolves it.
    private int strataPort = PortRules.Default;
    private string strataPortSource = StrataPortResolver.SourceDefault;

    // ---------- Async Status Refresh ----------

    private void TriggerRefreshStatus()
    {
        if (IsDisposed || closing || !Visible || busy) return;
        if (!refresh.TryBeginRefresh(out int generation)) return; // coalesced into the running probe

        Task.Run(() => RefreshLoop(generation));
    }

    private void RefreshLoop(int generation)
    {
        while (true)
        {
            // A pending timer tick may outlive a tab change or action start.
            if (pageVisible && !busy && !closing)
            {
                try
                {
                    StatusPayload payload = ProbeStatus(generation);
                    PostToUi(() => ApplyStatus(payload));
                }
                catch (Exception ex)
                {
                    int failedGeneration = generation;
                    PostToUi(() => ShowRefreshError(failedGeneration, "状态刷新异常：" + ex.Message));
                }
            }

            if (!refresh.TryContinueRefresh(out generation)) return;
        }
    }

    private StatusPayload ProbeStatus(int generation)
    {
        StrataLiveSnapshot? snap = null;
        string? snapErr = null;
        PortResolution resolved = StrataPortResolver.Resolve(paths);

        try { snap = strata.GetSnapshot(resolved.Port); }
        catch (Exception ex) { snapErr = ex.Message; }

        return new StatusPayload
        {
            Strata = snap,
            Cache = cacheEvents.Poll(snap),
            StrataError = snapErr,
            Port = resolved.Port,
            PortSource = resolved.Source,
            Generation = generation
        };
    }

    private void PostToUi(Action action)
    {
        if (closing || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // Form went away between the check and the marshal (ObjectDisposedException derives from this).
        }
    }
}
