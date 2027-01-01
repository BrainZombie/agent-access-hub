using System.Globalization;
using StrataOps.Core;

namespace AIHub.Coordination;

public sealed record DeviceSample(int Index, string Name, string Bus, double FreeMiB, double TotalMiB);

public sealed record ResourceSample(double RamGiB, double TotalRamGiB, double CommitGiB, double CommitLimitGiB,
    DeviceSample[] Devices)
{
    public double[] FreeMiB => Devices.Select(d => d.FreeMiB).ToArray();
    public double[] TotalMiB => Devices.Select(d => d.TotalMiB).ToArray();
}

public static partial class ResourcePlanner
{
    // No cached UI values or driver-reported model use in a resource check.
    public static ResourceSample Measure()
    {
        DeviceSample[] devices = [];
        var sys = Win32SystemOps.Instance;
        try
        {
            if (NvidiaSmi.TrustedExecutable(File.Exists) is { } exe)
            {
                var result = sys.RunCaptureDetailed(exe,
                    $"--query-gpu={BerthDeviceReader.Query} --format=csv,noheader,nounits",
                    Path.GetDirectoryName(exe)!, 2500);
                if (result.ExitCode == 0 && !result.TimedOut) devices = ReadDevices(result.StdOut);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        MemoryInfo mem;
        try { mem = sys.GetMemoryInfo(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { mem = new(); }
        static bool Valid(double free, double total) =>
            double.IsFinite(total) && total > 0 && free >= 0 && free <= total;
        bool ram = Valid(mem.AvailableGib, mem.TotalGib);
        bool commit = Valid(mem.CommitAvailableGib, mem.CommitLimitGib);
        return new(ram ? mem.AvailableGib : 0, ram ? mem.TotalGib : 0,
            commit ? mem.CommitAvailableGib : 0, commit ? mem.CommitLimitGib : 0, devices);
    }

    internal static DeviceSample[] ReadDevices(string output)
    {
        // Validate the entire table first, including duplicate indices. Never silently
        // turn a partially unreadable multi-GPU host into a single-GPU host.
        if (BerthDeviceReader.ReadMinimum(output) == null) return [];
        var devices = new List<DeviceSample>();
        using var rows = new StringReader(output);
        while (rows.ReadLine() is { } row)
        {
            if (string.IsNullOrWhiteSpace(row)) continue;
            var fields = row.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 6 || BerthDeviceReader.ReadMinimum(row) is not { } reading) return [];
            devices.Add(new(int.Parse(fields[0], CultureInfo.InvariantCulture), Display(fields[1]),
                Display(fields[2]), reading.FreeMib, reading.TotalMib));
        }
        return devices.OrderBy(d => d.Index).ToArray();
    }

    private static string Display(string? text) => LogManager.MaskSecrets(LogManager.SanitizeLine(text, 144));
}
