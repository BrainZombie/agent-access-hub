using StrataOps.Core;
using System.Text;

namespace StrataPanel;

internal sealed class CacheEvents : IDisposable
{
    private readonly byte[] buffer = new byte[65536];
    private readonly string? home;
    private volatile SessionMonitor? sessions;
    private string? log;
    private int pid;
    private long position;
    private string? repeat;

    public CacheEvents(string? home = null) => this.home = home;

    // The UI owns the opt-in. Discovery and reads take place on the probe thread only.
    public void ObserveSessions(bool enabled)
    {
        if (enabled) sessions ??= new SessionMonitor();
        else Interlocked.Exchange(ref sessions, null)?.Dispose();
    }

    private sealed class SessionMonitor : IDisposable
    {
        private readonly List<FileSystemWatcher> watchers = [];
        private readonly Dictionary<string,string> changed = new(StringComparer.OrdinalIgnoreCase);
        private readonly byte[] buffer = new byte[65536];
        private readonly DateTime opened = DateTime.UtcNow;
        private DateTime compactAt;
        private bool started;
        private volatile bool stopped;
        public string Compact { get; private set; } = "压缩 暂无";

        public void Start(string? home)
        {
            if (started || stopped) return;
            started = true;
            foreach (var app in new[] { "pi", "omp" })
            {
                if (stopped) return;
                string root = Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "." + app, "agent", "sessions");
                if (!Directory.Exists(root)) continue;
                try
                {
                    var watcher = new FileSystemWatcher(root, "*.jsonl") {
                        IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size
                    };
                    watcher.Changed += (_, e) => {
                        lock (changed) if (!stopped && changed.Count < 12) changed[e.FullPath] = app == "pi" ? "Pi" : "OMP";
                    };
                    lock (watchers)
                    {
                        if (stopped) { watcher.Dispose(); return; }
                        watchers.Add(watcher);
                        watcher.EnableRaisingEvents = true;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                { Compact = "压缩监测受限"; }
            }
            if (watchers.Count == 0) Compact = "未监测到会话目录";
        }

        public void Sessions()
        {
            KeyValuePair<string,string>[] batch;
            lock (changed) { if (changed.Count == 0) return; batch = changed.ToArray(); changed.Clear(); }
            foreach (var pair in batch)
            {
                if (stopped) return;
                try
                {
                    using var f = File.Open(pair.Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    f.Position = Math.Max(0, f.Length - buffer.Length);
                    var bytes = buffer.AsSpan(0, f.ReadAtLeast(buffer, buffer.Length, false));
                    int at = bytes.LastIndexOf("{\"type\":\"compaction\","u8);
                    if (at < 0 || (at > 0 && bytes[at-1] != 10)) continue;
                    var head = bytes.Slice(at, Math.Min(300, bytes.Length - at));
                    int ts = head.IndexOf("\"timestamp\":\""u8);
                    if (ts < 0) continue;
                    var stamp = head[(ts+13)..];
                    int end = stamp.IndexOf((byte)'"');
                    if (end > 0 && DateTimeOffset.TryParse(Encoding.UTF8.GetString(stamp[..end]), out var time)
                        && time.UtcDateTime >= opened && time.UtcDateTime > compactAt)
                    {
                        compactAt = time.UtcDateTime;
                        Compact = $"{pair.Value} 压缩 {time.LocalDateTime:HH:mm:ss}";
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                finally { Array.Clear(buffer); }
            }
        }

        public void Dispose()
        {
            stopped = true;
            lock (watchers) foreach (var watcher in watchers) watcher.Dispose();
            lock (changed) changed.Clear();
        }
    }

    private void Tail(StrataLiveSnapshot? snap)
    {
        string? path = snap?.ArenaHealth?.LogPath;
        int current = snap?.Status?.EnginePid ?? snap?.Listener?.Pid ?? 0;
        if (path != log || pid != current) { log = path; pid = current; position = -1; repeat = null; }
        if (path == null) return;
        using var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (f.Length == position) return;
        if (position < 0 || position > f.Length) { position = f.Length; repeat = null; return; }
        f.Position = Math.Max(Math.Max(0,position-64), f.Length-buffer.Length);
        int count = f.ReadAtLeast(buffer, buffer.Length, false);
        var bytes = buffer.AsSpan(0,count);
        int index = bytes.LastIndexOf("the reply repeated one token"u8);
        if (index >= 0 && f.Position-count+index+"the reply repeated one token"u8.Length > position)
            repeat = $"复读截停 {DateTime.Now:HH:mm:ss}";
        position = f.Position;
    }

    public (string Text, bool Warning) Poll(StrataLiveSnapshot? snap)
    {
        var monitor = sessions;
        monitor?.Start(home);
        monitor?.Sessions();
        string compact = monitor != null && monitor == sessions ? monitor.Compact : "会话监测关闭";
        bool failed = false;
        try { Tail(snap); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        var info = snap?.Status;
        string kv = "KV 等待请求";
        if (info?.LastCached is int c && info.LastFresh is int n && c >= 0 && n >= 0 && c+n > 0)
            kv = $"上轮 KV 复用 {100.0*c/(c+n):0.0}%   ·   新读 {n:N0} / {c+n:N0} tokens";
        string warn = repeat ?? (failed || (snap?.PortOpen == true && log == null) ? "复读监测不可用" : "复读 暂无");
        return ($"{kv}   ·   {compact}   ·   {warn}", repeat != null || failed);
    }

    public void Dispose() => ObserveSessions(false);
}
