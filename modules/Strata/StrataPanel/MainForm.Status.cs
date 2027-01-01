using StrataOps.Core;

namespace StrataPanel;

internal sealed partial class MainForm
{
    private sealed class StatusPayload
    {
        public StrataLiveSnapshot? Strata { get; init; }
        public OmpStatusInfo? Omp { get; init; }
        public ComfyStatusInfo? Comfy { get; init; }
        public (string Text, bool Warning) Cache { get; init; }
        public int ObservationVersion { get; init; }
        public bool OmpInstalled { get; init; }
        public bool ComfyInstalled { get; init; }
        public VramInfo? FallbackVram { get; init; }
        public string? StrataError { get; init; }
        public string? OmpError { get; init; }
        public string? ComfyError { get; init; }
        public string? VramError { get; init; }
        public int Port { get; init; } = PortRules.Default;
        public string PortSource { get; init; } = StrataPortResolver.SourceDefault;

        /// <summary>Coordinator generation captured when this probe started; stale payloads are dropped.</summary>
        public int Generation { get; init; }
    }

    // Cached on the UI thread from the refresh payload so repaints and actions never read
    // state\active.json; only the background refresher resolves it.
    private int strataPort = PortRules.Default;
    private string strataPortSource = StrataPortResolver.SourceDefault;
    private const double VramProbeIntervalSec = 12;

    // ---------- Async Status Refresh ----------

    private void TriggerRefreshStatus()
    {
        if (IsDisposed || closing || !Visible || busy) return;
        if (!refresh.TryBeginRefresh(out int generation)) return; // coalesced into the running probe

        Task.Run(() => RefreshLoopAsync(generation));
    }

    private async Task RefreshLoopAsync(int generation)
    {
        while (true)
        {
            // A pending timer tick may outlive a tab change or action start.
            if (pageVisible && !busy && !closing)
            {
                try
                {
                    StatusPayload payload = await ProbeStatusAsync(generation).ConfigureAwait(false);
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

    private async Task<StatusPayload> ProbeStatusAsync(int generation)
    {
        int version = Volatile.Read(ref observationVersion);
        StrataLiveSnapshot? snap = null;
        OmpStatusInfo? ompSt = null;
        ComfyStatusInfo? comfySt = null;
        string? snapErr = null;
        string? ompErr = null;
        string? comfyErr = null;
        PortResolution resolved = StrataPortResolver.Resolve(paths);

        // Probe services concurrently: a slow Strata snapshot must not delay the OMP or ComfyUI row.
        Task snapTask = Task.Run(() =>
        {
            try { snap = strata.GetSnapshot(resolved.Port); }
            catch (Exception ex) { snapErr = ex.Message; }
        });
        Task ompTask = Task.Run(() =>
        {
            try { ompSt = omp.GetStatus(); }
            catch (Exception ex) { ompErr = ex.Message; }
        });
        Task comfyTask = Task.Run(() =>
        {
            try { comfySt = comfy.GetStatus(); }
            catch (Exception ex) { comfyErr = ex.Message; }
        });

        await snapTask.ConfigureAwait(false);

        // The VRAM fallback query runs while the OMP/ComfyUI probes are still in flight.
        VramInfo? fallbackVram = RefreshFallbackVram(snap, out string? vramErr);

        await Task.WhenAll(ompTask, comfyTask).ConfigureAwait(false);

        return new StatusPayload
        {
            Strata = snap,
            Omp = ompSt,
            Comfy = comfySt,
            ObservationVersion = version,
            OmpInstalled = File.Exists(paths.OmpDesktopExe),
            ComfyInstalled = File.Exists(paths.ComfyLauncherPath),
            Cache = cacheEvents.Poll(snap),
            FallbackVram = fallbackVram,
            StrataError = snapErr,
            OmpError = ompErr,
            ComfyError = comfyErr,
            VramError = vramErr,
            Port = resolved.Port,
            PortSource = resolved.Source,
            Generation = generation
        };
    }

    // The core throttles passive GPU probes. Reuse results of a recent manual
    // operation, without launching a second nvidia-smi when the first failed.
    private VramInfo? RefreshFallbackVram(StrataLiveSnapshot? snap, out string? vramError)
    {
        vramError = null;
        if (snap?.Vram is not null) return snap.Vram;
        lock (vramCacheLock)
            return (DateTime.UtcNow - lastVramProbeUtc).TotalSeconds < VramProbeIntervalSec ? cachedVram : null;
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
