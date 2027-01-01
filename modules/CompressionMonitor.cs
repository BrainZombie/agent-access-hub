using System.Text.Json;

namespace AIHub;

// One instance per visible, opted-in interval. Never enumerate existing sessions.
internal sealed class CompressionMonitor : IDisposable
{
    private readonly string root;
    private readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly byte[] buffer = new byte[65536];
    private readonly DateTimeOffset opened = DateTimeOffset.UtcNow;
    private DateTimeOffset? last;
    private FileSystemWatcher? watcher;
    private volatile bool stopped;
    private volatile bool limited;

    private readonly string application;
    internal CompressionMonitor(bool pi = false)
    {
        application = pi ? "Pi" : "OMP";
        var dir = pi ? Environment.GetEnvironmentVariable("AGENTHUB_PI_HOME") : null;
        root = Path.Combine(string.IsNullOrWhiteSpace(dir) ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            pi ? ".pi" : ".omp", "agent") : dir, "sessions");
    }

    private void Changed(object sender, FileSystemEventArgs e)
    {
        lock (changed)
        {
            if (stopped) return;
            if (changed.Count < 12) changed.Add(e.FullPath);
            else if (!changed.Contains(e.FullPath)) limited = true;
        }
    }

    // Poll is serialized on a background thread. Dispose can race with discovery.
    internal string Poll()
    {
        if (stopped) return "";
        if (watcher == null)
        {
            if (!Directory.Exists(root)) return $"未找到 {application} 会话目录";
            var candidate = new FileSystemWatcher(root, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
            };
            candidate.Changed += Changed;
            candidate.Created += Changed;
            candidate.Renamed += Changed;
            candidate.Error += (_, _) => limited = true;
            lock (changed)
            {
                if (stopped) { candidate.Dispose(); return ""; }
                try
                {
                    candidate.EnableRaisingEvents = true;
                    watcher = candidate;
                }
                catch
                {
                    candidate.Dispose();
                    throw;
                }
            }
        }

        string[] batch;
        lock (changed) { batch = changed.ToArray(); changed.Clear(); }
        foreach (string file in batch)
        {
            if (stopped) break;
            try
            {
                using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Position = Math.Max(0, stream.Length - buffer.Length);
                if (stopped) break;
                int count = stream.ReadAtLeast(buffer, buffer.Length, false);
                var bytes = buffer.AsSpan(0, count);
                int at = bytes.LastIndexOf("{\"type\":\"compaction\","u8);
                if (at < 0 || (at > 0 && bytes[at - 1] != 10)) continue;
                var header = bytes.Slice(at, Math.Min(300, count - at));
                var json = new Utf8JsonReader(header, isFinalBlock: false, state: default);
                while (json.Read())
                {
                    if (json.CurrentDepth != 1 || json.TokenType != JsonTokenType.PropertyName ||
                        !json.ValueTextEquals("timestamp"u8)) continue;
                    if (json.Read() && json.TokenType == JsonTokenType.String &&
                        json.TryGetDateTimeOffset(out var stamp) && stamp >= opened &&
                        (last == null || stamp > last)) last = stamp;
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                limited = true;
            }
            finally { Array.Clear(buffer); }
        }
        string label = last is { } time ? $"{application} 压缩 {time.LocalDateTime:HH:mm:ss}" : "暂无新压缩事件";
        return limited ? label + "  ·  监测受限" : label;
    }

    public void Dispose()
    {
        lock (changed)
        {
            stopped = true;
            changed.Clear();
        }
        watcher?.Dispose();
    }
}
