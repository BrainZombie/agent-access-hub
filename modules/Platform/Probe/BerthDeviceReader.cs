// Copyright 2026 Trevin Tindall (T-Crypt)
// SPDX-License-Identifier: Apache-2.0
// Modified for Agent Access Hub: C# port of Berth internal/gpu/gpu.go ParseDevices
// at 411c80312f20b4bfb5f619a30e503dccf0ae1d6a. Keep MiB, validate unique IDs,
// reject impossible readings, ignore extended sensors and never control the GPU.
using System.Globalization;

namespace StrataOps.Core;

internal static class BerthDeviceReader
{
    internal const string Query = "index,name,pci.bus_id,memory.total,memory.used,memory.free";

    internal static VramInfo? ReadMinimum(string output)
    {
        var indices = new HashSet<int>();
        VramInfo? minimum = null;
        using var rows = new StringReader(output);
        while (rows.ReadLine() is { } row)
        {
            if (string.IsNullOrWhiteSpace(row)) continue;
            var fields = row.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length is not (5 or 6 or 15) ||
                !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                !indices.Add(index) || fields[1].Length == 0) return null;
            int first = fields.Length == 5 ? 2 : 3;
            if (!ReadMib(fields[first], out var total) || !ReadMib(fields[first+1], out var used) ||
                !ReadMib(fields[first+2], out var free) || total == 0 || used > total || free > total ||
                (long)used + free > (long)total + 1) return null;
            if (minimum == null || free < minimum.FreeMib)
                minimum = new VramInfo { GpuName=fields[1], UsedMib=used, TotalMib=total, FreeMib=free };
        }
        return minimum;
    }

    private static bool ReadMib(string field, out uint value) =>
        uint.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
