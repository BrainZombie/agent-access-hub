// Copyright 2026 Trevin Tindall (T-Crypt)
// SPDX-License-Identifier: Apache-2.0
// Adapted from Berth internal/gpu/gpu_test.go (411c80312f20); C# checks include
// conservative multi-device admission, invalid fields and duplicate device IDs.
using StrataOps.Core;

internal static class BerthChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const string device = "1, X, 00000000:02:00.0, 24564, 500, 24064\n";
        const string telemetry = "0, NVIDIA GeForce RTX 4090, 00000000:01:00.0, 24564, 23134, 1030, 97, 71, 402.55, 450.00, [N/A], 2730, 10501, 4, 16\n";
        check(BerthDeviceReader.ReadMinimum("1,X,24564,500,24064")?.FreeMib == 24064, "Berth compact query");
        check(BerthDeviceReader.ReadMinimum(device) is { UsedMib: 500, TotalMib: 24564 }, "Berth PCI query");
        check(BerthDeviceReader.ReadMinimum(device+telemetry)?.FreeMib == 1030, "Berth mixed device minimum");
        check(BerthDeviceReader.ReadMinimum(device+device) == null, "duplicate index refused");
        foreach (var row in new[] { "0, X, 24564, 500", "0, X, 00000000:02:00.0, 24564, 500, 24064, 50",
            "0, X, 1024, 800, 500", "0, X, 1000, 1, N/A", "0, X, 1000, 1, NaN" })
            check(BerthDeviceReader.ReadMinimum(device+row) == null, "one ambiguous GPU blocks admission");
    }
}
