using System.Text.Json;

namespace StrataOps.Core;

/// <summary>Read-only interlock for work started outside the Hub coordinator.</summary>
public sealed record ExternalReservation(string Reason, bool Unknown)
{
    private static readonly ExternalReservation Unreadable = new("外部 GPU 占用记录不可读或格式未知，未执行操作。", true);
    private static readonly ExternalReservation Waiting = new("外部 GPU 队列仍有待处理或运行中的任务。", false);

    // Outside the Strata switch transaction, its lock also applies to us.
    public static ExternalReservation? Inspect(OpsPaths paths)
    {
        try
        {
            if (Present(paths.LockPath) || Present(paths.LockPath + ".guard"))
                return new("Strata 切换锁尚未释放，请等待并复查。", false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new("无法确认 Strata 切换锁状态，未执行操作。", true);
        }
        return Inspect(paths.StateDir);
    }

    private static bool Present(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    public static ExternalReservation? Inspect(string stateDirectory)
    {
        try
        {
            // Treat only a missing file or directory as absence. Access denied
            // and partial writes must not permit a conflicting launch.
            using var lease = Read(Path.Combine(stateDirectory, "gpu-lease.json"));
            if (lease != null)
            {
                var r = lease.RootElement;
                if (Text(r, "Schema") != "strata-ops/gpu-lease/1" ||
                    Text(r, "Holder") is not ("strata" or "comfyui") ||
                    !r.TryGetProperty("Pid", out var pid) || !pid.TryGetInt32(out var id) ||
                    !ProcessStartTimes.Matches(id, Text(r, "ProcessStartTime")))
                    return new("存在外部 GPU 租约，无法确认持有者。请核对原任务。", true);
                return new($"外部 GPU 租约仍由 PID {id} 持有。", false);
            }

            using var queue = Read(Path.Combine(stateDirectory, "gpu-queue.json"));
            if (queue == null) return null;
            var root = queue.RootElement;
            if (Text(root, "Schema") != "strata-ops/gpu-queue-file/1" ||
                !root.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array ||
                root.TryGetProperty("Corrupt", out var corrupt) && corrupt.ValueKind != JsonValueKind.False)
                return Unreadable;
            foreach (var row in items.EnumerateArray())
            {
                if (Text(row, "Schema") != "strata-ops/gpu-queue/1") return Unreadable;
                switch (Text(row, "Status"))
                {
                    case "Queued": case "Running": return Waiting;
                    case "Done": case "Cancelled": case "Failed": case "Orphaned": break;
                    default: return Unreadable;
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or JsonException or InvalidOperationException)
        {
            return Unreadable;
        }
    }

    private static string Text(JsonElement row, string key) =>
        row.TryGetProperty(key, out var field) ? field.GetString() ?? "" : "";

    private static JsonDocument? Read(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is 0 or > 4194304) throw new JsonException();
            return JsonDocument.Parse(stream);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}
