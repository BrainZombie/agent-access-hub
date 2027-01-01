using System.Globalization;

namespace StrataOps.Core;

internal static class NvidiaSmi
{
    private static readonly char[] LineSeparators = { '\r', '\n' };

    // No PATH lookup and no current-directory fallback, even on older drivers.
    internal static string? TrustedExecutable(Func<string, bool> exists)
    {
        string system = Environment.SystemDirectory;
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (string folder in new[] { system, Path.Combine(programs, "NVIDIA Corporation", "NVSMI") })
        {
            if (!Path.IsPathFullyQualified(folder)) continue;
            string path = Path.Combine(folder, "nvidia-smi.exe");
            if (exists(path)) return path;
        }
        return null;
    }

    public static VramInfo? QueryVram(int timeoutMs = 3000)
    {
        var executable = TrustedExecutable(File.Exists);
        if (executable == null) return null;
        CaptureResult capture = Win32SystemOps.Instance.RunCaptureDetailed(
            executable,
            "--query-gpu=name,memory.used,memory.total,memory.free --format=csv,noheader,nounits",
            Path.GetDirectoryName(executable)!,
            timeoutMs);

        // nvidia-smi 缺失/启动失败/超时（ExitCode -1，原因在 StdErr）与“机器上没有 GPU”都不可用，
        // 但失败时绝不拿 stderr 噪声去解析显存。
        if (capture.ExitCode != 0 || string.IsNullOrWhiteSpace(capture.StdOut))
        {
            return null;
        }

        string output = capture.StdOut;

        VramInfo? lowestFree = null;
        foreach (string rawLine in output.Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = rawLine.Split(',');
            if (parts.Length < 4)
            {
                continue;
            }

            if (!TryParseMib(parts[1], out double used) ||
                !TryParseMib(parts[2], out double total) ||
                !TryParseMib(parts[3], out double free))
            {
                continue;
            }

            var info = new VramInfo
            {
                GpuName = parts[0].Trim(),
                UsedMib = used,
                TotalMib = total,
                FreeMib = free
            };

            if (lowestFree == null || info.FreeMib < lowestFree.FreeMib)
            {
                lowestFree = info;
            }
        }

        return lowestFree;
    }

    private static bool TryParseMib(string text, out double value)
    {
        string cleaned = text.Replace("MiB", "", StringComparison.OrdinalIgnoreCase).Trim();
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Processes holding a COMPUTE context on the card (CUDA / OptiX / NvSciBuf), from
    /// <c>nvidia-smi --query-compute-apps=pid,used_gpu_memory</c>.
    /// </summary>
    /// <remarks>
    /// This is the orthogonal half of the hand-off gate, and the reason the old "desk floor" could go:
    /// DWM, Edge, Steam and the rest of the desktop hold GRAPHICS contexts and never appear in this
    /// table, while anything that would collide with the engine (strata, ComfyUI, a workflow runner)
    /// always does. So "the table is empty" answers "is the card free for compute" without being
    /// confused by 0.5-2.5 GiB of desktop surfaces.
    ///
    /// Returns null when the query itself failed: an unreadable table must never be read as "empty",
    /// because that would let the gate grant while a compute process is still resident.
    /// </remarks>
    public static List<ComputeApp>? QueryComputeApps(int timeoutMs = 3000)
    {
        var executable = TrustedExecutable(File.Exists);
        if (executable == null) return null;
        CaptureResult capture = Win32SystemOps.Instance.RunCaptureDetailed(
            executable,
            "--query-compute-apps=pid,used_gpu_memory --format=csv,noheader,nounits",
            Path.GetDirectoryName(executable)!,
            timeoutMs);

        if (capture.ExitCode != 0)
        {
            return null;
        }

        var apps = new List<ComputeApp>();
        string output = capture.StdOut ?? "";
        foreach (string rawLine in output.Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            string[] parts = line.Split(',');
            if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
            {
                // nvidia-smi prints nothing at all when no compute app exists; a non-pid line means the
                // output shape changed, which is a failure to read, not an empty card.
                return null;
            }

            double usedMib = TryParseMib(parts[1], out double used) ? used : -1;
            apps.Add(new ComputeApp { Pid = pid, UsedMib = usedMib });
        }

        // Keep all rows for resource accounting. Never ask the driver for full image paths.
        if (apps.Count > 0)
        {
            var names = ProcessSnapshot.SnapshotProcessEntries().ToDictionary(p => p.Pid, p => p.Name);
            foreach (var app in apps) app.ProcessName = names.GetValueOrDefault(app.Pid, "");
        }
        return apps;
    }
}
