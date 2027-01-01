using System.Diagnostics;
using System.Globalization;

namespace StrataOps.Core;

/// <summary>
/// The gate a lease must pass before the card is granted: two consecutive NVML reads that show
/// ENOUGH free VRAM (see <see cref="WaitForQuiet"/>), plus RAM and commit-charge headroom, plus both
/// ports quiet, plus no faulted side on record.
/// </summary>
/// <remarks>
/// Two reads, not one: a single sample can land in the middle of a context teardown where the driver
/// has already stopped counting a buffer it is still holding, and the "free" number jumps around while
/// the previous owner exits. Consecutive samples with the gap between them is the cheapest evidence
/// that the card really is idle, and the gate must be conservative because granting early means two
/// owners writing to the same VRAM.
/// </remarks>
public sealed class GpuHandoffGate
{
    public const double DefaultMinAvailableRamGib = 24.0;

    /// <summary>
    /// Floor of the per-profile commit requirement (GiB), used when the target profile does not name its
    /// own <c>min_commit_available_gib</c>.
    /// </summary>
    public const double MinCommitAvailableGib = 44.0;

    /// <summary>
    /// Absolute floor of the free-VRAM requirement when neither the profile nor the card size names one.
    /// </summary>
    public const double MinFreeVramAbsoluteMib = 11500.0;

    /// <summary>Free VRAM the desktop is allowed to keep even on a small card (card size minus this).</summary>
    public const double DesktopReserveMib = 4500.0;

    private readonly ISystemOps _sys;
    private readonly IProbeClient _probe;
    private readonly GpuLeaseSettings _settings;

    public GpuHandoffGate(ISystemOps sys, IProbeClient probe, GpuLeaseSettings settings)
    {
        _sys = sys ?? throw new ArgumentNullException(nameof(sys));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public double? LastVramFreeMib { get; private set; }

    public double? LastVramUsedMib { get; private set; }

    public double? LastVramTotalMib { get; private set; }

    public double LastRamAvailableGib { get; private set; }

    /// <summary>Commit charge still available when the card was last read; -1 when unreadable.</summary>
    public double LastCommitAvailableGib { get; private set; } = -1.0;

    /// <summary>Commit charge needed by the last read's target profile (see <see cref="RequiredCommitGib"/>).</summary>
    public double LastRequiredCommitGib { get; private set; }

    /// <summary>Compute-context holders seen on the last read; null when the query could not be read.</summary>
    public List<ComputeApp>? LastComputeApps { get; private set; }

    /// <summary>Free VRAM the grant required on the last read (see <see cref="RequiredFreeVramMib"/>).</summary>
    public double LastRequiredFreeVramMib { get; private set; }

    public bool LastReadOk { get; private set; }

    /// <summary>
    /// The free-VRAM requirement for this grant: the profile's <c>min_free_vram_mib</c> when it names
    /// one, otherwise max(absolute floor, card size - desktop reserve).
    /// The legacy <see cref="GpuLeaseSettings.VramFreeBelowMib"/> (CLI <c>--vram-line</c>) can only raise
    /// it, never lower it below the profile value.
    /// </summary>
    public double RequiredFreeVramMib(double totalMib)
    {
        double byProfile = _settings.MinFreeVramMib > 0
            ? _settings.MinFreeVramMib
            : Math.Max(MinFreeVramAbsoluteMib, totalMib - DesktopReserveMib);

        // --vram-line is kept for CLI compatibility, but a value under 4096 cannot mean "the card is
        // free": it is a leftover from the days when the gate compared against an absolute small line.
        if (_settings.VramFreeBelowMib >= 4096)
        {
            return Math.Max(byProfile, _settings.VramFreeBelowMib);
        }

        return byProfile;
    }

    /// <summary>
    /// The commit requirement for this grant: the profile's value when it has one, otherwise the floor.
    /// </summary>
    public double RequiredCommitGib => _settings.MinCommitAvailableGib > 0
        ? _settings.MinCommitAvailableGib
        : MinCommitAvailableGib;

    /// <summary>
    /// Whether a compute-app row may stay resident during a grant.
    /// </summary>
    /// <remarks>
    /// Graphics contexts can appear in the compute table without memory allocations.
    /// </remarks>
    public static bool IsAllowedComputeApp(ComputeApp app, IReadOnlyList<string> allowed)
    {
        // A row that reports no memory holds nothing measurable; the free-VRAM criterion covers any real
        // usage it might have.
        if (app.UsedMib <= 0.5)
        {
            return true;
        }

        string name = Path.GetFileName(app.ProcessName ?? "");
        foreach (string pattern in allowed)
        {
            if (pattern.Length == 0)
            {
                continue;
            }

            if (name.Contains(pattern, StringComparison.OrdinalIgnoreCase)
                || (app.ProcessName ?? "").Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One NVML read plus the RAM reading that goes with it.</summary>
    public bool ReadCardOnce()
    {
        var vram = _probe.QueryNvidiaSmiVram();
        var mem = _sys.GetMemoryInfo();
        LastRamAvailableGib = mem.AvailableGib;
        LastCommitAvailableGib = mem.CommitAvailableGib;
        LastComputeApps = _probe.QueryComputeApps();
        if (vram == null)
        {
            LastReadOk = false;
            LastVramFreeMib = null;
            LastVramUsedMib = null;
            LastVramTotalMib = null;
            return false;
        }

        LastReadOk = true;
        LastVramFreeMib = vram.FreeMib;
        LastVramUsedMib = vram.UsedMib;
        LastVramTotalMib = vram.TotalMib;
        return true;
    }

    /// <summary>
    /// Waits until <paramref name="streak"/> consecutive reads show ENOUGH free VRAM and enough RAM and
    /// commit headroom. An unreadable card never counts as free: it retries until the deadline and then
    /// fails.
    /// </summary>
    /// <remarks>
    /// Judgment direction, spelled out because the variable names were the bug (t24): the gate passes
    /// when free VRAM is AT LEAST the required line — <c>freeVramMib &gt;= requiredFreeVramMib</c>.
    /// "Required" is <c>max(absolute line, measured desk floor)</c>: the absolute line (default 512 MiB)
    /// asks for an almost empty card, and the desk floor is the lowest free value seen since the gate
    /// started — a desktop that always keeps 1.5-2 GB of surfaces can never satisfy the absolute line,
    /// so the floor is measured rather than excused. Free VRAM BELOW that requirement means the previous
    /// owner still holds memory and the streak resets.
    /// </remarks>
    public bool WaitForQuiet(int streak, int timeoutMs, int pollMs, Action<string>? log = null)
    {
        int need = Math.Max(2, streak);
        int consecutive = 0;
        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(0, timeoutMs));
        int sleepMs = Math.Max(50, pollMs);

        do
        {
            if (ReadCardOnce())
            {
                // Two orthogonal hard criteria. The old "desk floor" was self-referential — the floor was
                // the minimum of observed free VRAM, so the requirement could never exceed what was just
                // measured and the gate passed no matter what was resident. Both halves are now external
                // facts about the machine rather than a function of the sample itself:
                //   1) no process holds a compute context (desktop graphics contexts do not appear);
                //   2) free VRAM is at least the profile's requirement.
                LastRequiredFreeVramMib = RequiredFreeVramMib(LastVramTotalMib!.Value);
                LastRequiredCommitGib = RequiredCommitGib;
                double requiredFreeVramMib = LastRequiredFreeVramMib;
                // A compute-context holder is a process that reports a real allocation or that the caller
                // explicitly allows. Zero-byte graphics contexts are not evidence of an allocation.
                var allowed = _settings.AllowedComputeProcesses;
                int? appCount = LastComputeApps?.Count;
                var blockers = (LastComputeApps ?? new List<ComputeApp>())
                    .Where(a => !IsAllowedComputeApp(a, allowed))
                    .ToList();

                // An unreadable table is a refusal, not an empty card: the query failing says nothing about
                // what is resident, and granting on "unknown" is exactly how two owners end up on one GPU.
                bool noComputeApps = LastComputeApps != null && blockers.Count == 0;
                bool vramFreeEnough = LastVramFreeMib!.Value >= requiredFreeVramMib;
                bool ramOk = LastRamAvailableGib >= DefaultMinAvailableRamGib;
                bool commitOk = LastCommitAvailableGib >= LastRequiredCommitGib && LastCommitAvailableGib >= 0;
                bool pass = noComputeApps && vramFreeEnough && ramOk && commitOk;
                string text = string.Format(
                    CultureInfo.InvariantCulture,
                    "算力进程 {0}/{1} 占用（要求 0 个实际占用），NVML 空闲 {2:0} MiB（要求 ≥{3:0} MiB），"
                    + "可用 RAM {4:0.0} GiB（要求 ≥{5:0.0} GiB），可提交 commit {6:0.0} GiB（要求 ≥{7:0.0} GiB），连续 {8}/{9}",
                    blockers.Count,
                    appCount?.ToString(CultureInfo.InvariantCulture) ?? "不可读",
                    LastVramFreeMib.Value,
                    requiredFreeVramMib,
                    LastRamAvailableGib,
                    DefaultMinAvailableRamGib,
                    LastCommitAvailableGib,
                    LastRequiredCommitGib,
                    consecutive + (pass ? 1 : 0),
                    need);
                log?.Invoke(text);

                if (pass)
                {
                    consecutive++;
                }
                else
                {
                    consecutive = 0;
                }

                if (consecutive >= need)
                {
                    return true;
                }
            }
            else
            {
                log?.Invoke("NVML 不可读（nvidia-smi 未返回），本次不计入连续读数");
                consecutive = 0;
            }

            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            Thread.Sleep(sleepMs);
        }
        while (true);

        return false;
    }

    /// <summary>
    /// The port of the side being handed the card must be free before the grant starts it, and the OTHER
    /// side's port must be free because that side had to let go.
    /// </summary>
    /// <remarks>
    /// <paramref name="grantSidePort"/> is the port the grant will start. A comfyui grant legitimately
    /// leaves :8188 listening (that is what was just started), so waiting for "both ports quiet" made
    /// every comfyui acquire fail its port gate after the reclaim succeeded.
    /// </remarks>
    public bool WaitForPortsQuiet(int timeoutMs, int pollMs, out string reason, int grantSidePort = 0)
    {
        reason = "";
        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(0, timeoutMs));
        int sleepMs = Math.Max(50, pollMs);

        do
        {
            int strata = _sys.GetPortOwnerPid(_settings.StrataPort);
            int comfy = _sys.GetPortOwnerPid(_settings.ComfyPort);

            // Only the side NOT receiving the grant has to be silent.
            bool otherSideQuiet = grantSidePort switch
            {
                var p when p == _settings.StrataPort => comfy <= 0,
                var p when p == _settings.ComfyPort => strata <= 0,
                _ => strata <= 0 && comfy <= 0
            };

            if (otherSideQuiet)
            {
                return true;
            }

            reason = string.Format(
                CultureInfo.InvariantCulture,
                "端口未释放：:{0} pid={1}，:{2} pid={3}",
                _settings.StrataPort,
                strata,
                _settings.ComfyPort,
                comfy);

            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            Thread.Sleep(sleepMs);
        }
        while (true);

        return false;
    }

    public static string DescribeVram(double? freeMib, double? usedMib, double? totalMib)
    {
        if (freeMib == null)
        {
            return "VRAM 不可读（NVML 不可用）";
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "空闲 VRAM {0:0} MiB / 总计 {1:0} MiB（已用 {2:0} MiB）",
            freeMib.Value,
            totalMib ?? 0,
            usedMib ?? 0);
    }
}
