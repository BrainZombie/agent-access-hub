using StrataOps.Core;

namespace StrataPanel;

internal sealed class CacheEvents
{
    private readonly byte[] buffer = new byte[65536];
    private string? log;
    private int pid;
    private long position;
    private string? repeat;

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
        bool failed = false;
        try { Tail(snap); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        var info = snap?.Status;
        string kv = "KV 等待请求";
        if (info?.LastCached is int c && info.LastFresh is int n && c >= 0 && n >= 0 && c+n > 0)
            kv = $"上轮 KV 复用 {100.0*c/(c+n):0.0}%   ·   新读 {n:N0} / {c+n:N0} tokens";
        string warn = repeat ?? (failed || (snap?.PortOpen == true && log == null) ? "复读监测不可用" : "复读 暂无");
        return ($"{kv}   ·   {warn}", repeat != null || failed);
    }

}
