using System.Globalization;
using System.Text.Json;

namespace StrataOps.Core;

/// <summary>
/// Reads and writes <c>state\gpu-lease.json</c> and the fence marker that guards it.
/// </summary>
/// <remarks>
/// The record is published the same way <see cref="ProfileStore"/> publishes active.json: write a
/// sibling <c>*.tmp</c>, flush it, then rename over the target. A reader therefore sees either the
/// old record or the new one, never half of each, and a crash leaves at most a stray tmp.
/// Missing, empty or unparsable content is <c>null</c>, never a made-up record: "no lease" and
/// "corrupt lease" must not be the same value to the gate.
/// </remarks>
public sealed class GpuLeaseStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _dir;

    public GpuLeaseStore(string stateDir)
    {
        if (string.IsNullOrWhiteSpace(stateDir))
        {
            throw new ArgumentException("state dir is required", nameof(stateDir));
        }

        _dir = stateDir;
        LeasePath = Path.Combine(_dir, "gpu-lease.json");
        FencePath = Path.Combine(_dir, "gpu-lease.fence");
        FaultPath = Path.Combine(_dir, "gpu-lease-fault.json");
    }

    public string LeasePath { get; }

    public string FencePath { get; }

    public string FaultPath { get; }

    public GpuLeaseRecord? Read()
    {
        if (!File.Exists(LeasePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(LeasePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var record = JsonSerializer.Deserialize<GpuLeaseRecord>(text, JsonOptions);
            if (record == null || string.IsNullOrWhiteSpace(record.Holder))
            {
                return null;
            }

            return record;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Write(GpuLeaseRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        Directory.CreateDirectory(_dir);
        PublishAtomically(LeasePath, JsonSerializer.Serialize(record, JsonOptions));
    }

    /// <summary>
    /// Deletes the record only when it is still exactly the lease the caller handed back. That check
    /// is what keeps a stale releaser from dropping a lease someone else already re-granted.
    /// </summary>
    public bool ReleaseExactly(string leaseUuid)
    {
        var current = Read();
        if (current == null || !string.Equals(current.LeaseUuid, leaseUuid, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            File.Delete(LeasePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gives the lease back the way a persistent acquisition must: the record is retired instead of
    /// being silently dropped, so a waiter can still tell "the holder I was waiting on has finished"
    /// from "there was never a holder".
    /// </summary>
    public bool RetireExactly(string leaseUuid, out string detail)
    {
        detail = "";
        var current = Read();
        if (current == null)
        {
            detail = "no lease on record";
            return false;
        }

        if (!string.Equals(current.LeaseUuid, leaseUuid, StringComparison.Ordinal))
        {
            detail = $"lease generation moved: on disk {current.LeaseUuid}, caller {leaseUuid}";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(current.RetiredAt))
        {
            detail = $"lease {leaseUuid} was already retired at {current.RetiredAt}";
            return false;
        }

        current.RetiredAt = DateTimeOffset.Now.ToString("O");
        current.ReleasedAt = current.RetiredAt;
        PublishAtomically(LeasePath, JsonSerializer.Serialize(current, JsonOptions));
        detail = $"retired by {current.Holder} at {current.RetiredAt}";
        return true;
    }

    /// <summary>
    /// The single question every waiter asks: is <paramref name="leaseUuid"/> still the generation on
    /// disk, is it still unretired, and is the holder still alive with the recorded start time?
    /// </summary>
    public GpuLeaseGeneration CheckGeneration(string leaseUuid, ISystemOps sys, int maxAgeMinutes)
    {
        var current = Read();
        if (current == null)
        {
            return new GpuLeaseGeneration { LeaseUuid = leaseUuid, Matched = false, Reason = "租约记录已不存在" };
        }

        if (!string.Equals(current.LeaseUuid, leaseUuid, StringComparison.Ordinal))
        {
            return new GpuLeaseGeneration
            {
                LeaseUuid = leaseUuid,
                CurrentUuid = current.LeaseUuid,
                Holder = current.Holder,
                Matched = false,
                Reason = $"租约 generation 已变（磁盘 {current.LeaseUuid}，本次 {leaseUuid}）"
            };
        }

        if (!string.IsNullOrWhiteSpace(current.RetiredAt))
        {
            return new GpuLeaseGeneration
            {
                LeaseUuid = leaseUuid,
                CurrentUuid = current.LeaseUuid,
                Holder = current.Holder,
                Matched = false,
                Reason = $"租约已于 {current.RetiredAt} 交还"
            };
        }

        if (IsExpired(current, maxAgeMinutes, sys, out string why))
        {
            return new GpuLeaseGeneration
            {
                LeaseUuid = leaseUuid,
                CurrentUuid = current.LeaseUuid,
                Holder = current.Holder,
                Matched = false,
                Reason = $"租约已过期：{why}"
            };
        }

        return new GpuLeaseGeneration
        {
            LeaseUuid = leaseUuid,
            CurrentUuid = current.LeaseUuid,
            Holder = current.Holder,
            OwnerPid = current.Pid,
            Matched = true,
            Reason = "租约有效"
        };
    }

    public static bool IsExpired(GpuLeaseRecord record, int maxAgeMinutes, ISystemOps sys, out string reason)
    {
        reason = "";
        // The syscheck answers "is some process using this pid"; the start time answers "is it the same
        // process". A pid that is busy but not ours is reuse, not liveness, and that order matters:
        // otherwise a lease looks alive because an unrelated process happened to take its pid.
        bool pidBusy = record.Pid > 0 && sys.IsProcessAlive(record.Pid);
        bool startMatches = pidBusy && ProcessStartTimes.Matches(record.Pid, record.ProcessStartTime);

        DateTimeOffset granted;
        bool parsed = DateTimeOffset.TryParse(record.GrantedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out granted);
        double ageMinutes = parsed ? (DateTimeOffset.Now - granted).TotalMinutes : double.MaxValue;

        if (!pidBusy)
        {
            reason = $"租约持有进程 pid={record.Pid} 已退出";
            return true;
        }

        if (!string.IsNullOrWhiteSpace(record.ProcessStartTime) && !startMatches)
        {
            reason = $"租约上的进程启动时间与 pid={record.Pid} 不符（pid 已被复用）";
            return true;
        }

        if (ageMinutes > maxAgeMinutes)
        {
            reason = string.Format(CultureInfo.InvariantCulture, "租约已存在 {0:0.0} 分钟（上限 {1} 分钟）", ageMinutes, maxAgeMinutes);
            return true;
        }

        return false;
    }

    /// <summary>The side that could not release its VRAM and must not be granted again.</summary>
    public GpuFaultRecord? ReadFault(string? side = null)
    {
        if (!File.Exists(FaultPath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(FaultPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var all = JsonSerializer.Deserialize<Dictionary<string, GpuFaultRecord>>(text, JsonOptions);
            if (all == null)
            {
                return null;
            }

            if (side == null)
            {
                return all.Values.FirstOrDefault(f => f.Faulted);
            }

            return all.TryGetValue(side, out var record) ? record : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void WriteFault(GpuFaultRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        Directory.CreateDirectory(_dir);

        var all = new Dictionary<string, GpuFaultRecord>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(FaultPath))
        {
            try
            {
                string text = File.ReadAllText(FaultPath);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, GpuFaultRecord>>(text, JsonOptions);
                    if (loaded != null)
                    {
                        foreach (var kv in loaded)
                        {
                            all[kv.Key] = kv.Value;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // A corrupt fault file is rewritten from the new record; it never grants anything.
            }
        }

        all[record.Side] = record;
        PublishAtomically(FaultPath, JsonSerializer.Serialize(all, JsonOptions));
    }

    public void ClearFault(string side)
    {
        if (!File.Exists(FaultPath))
        {
            return;
        }

        try
        {
            string text = File.ReadAllText(FaultPath);
            var all = string.IsNullOrWhiteSpace(text)
                ? new Dictionary<string, GpuFaultRecord>(StringComparer.OrdinalIgnoreCase)
                : JsonSerializer.Deserialize<Dictionary<string, GpuFaultRecord>>(text, JsonOptions)
                  ?? new Dictionary<string, GpuFaultRecord>(StringComparer.OrdinalIgnoreCase);
            if (all.Remove(side))
            {
                PublishAtomically(FaultPath, JsonSerializer.Serialize(all, JsonOptions));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Clearing is best effort; a leftover fault only refuses a grant, never causes one.
        }
    }

    private static void PublishAtomically(string target, string content)
    {
        string dir = Path.GetDirectoryName(target)!;
        string stamp = Guid.NewGuid().ToString("N");
        string tmp = Path.Combine(dir, $"{Path.GetFileName(target)}.{stamp}.tmp");

        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(true);
            }

            File.Move(tmp, target, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover tmp is inert: readers only ever open the published name.
            }
        }
    }
}

/// <summary>Explicit "this side is broken" record: set when a reclaim misses its deadline.</summary>
public sealed class GpuFaultRecord
{
    public string Side { get; set; } = "";

    public bool Faulted { get; set; }

    public string Reason { get; set; } = "";

    public string LastSmoke { get; set; } = "";

    public double? VramFreeMib { get; set; }

    public string At { get; set; } = "";

    public int Failures { get; set; }
}
