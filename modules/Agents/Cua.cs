using System.Text.Json;

internal static class Module
{
    static (int watch, int worker, string ready) Activity(string file)
    {
        int watch = 0, worker = 0;
        string ready = "未知";
        if (!File.Exists(file)) return (watch, worker, ready);
        bool malformed = false;
        foreach (string line in Local.Tail(file).Reverse())
        {
            try
            {
                using var item = JsonDocument.Parse(line);
                var r = item.RootElement;
                if (!r.TryGetProperty("event", out var action) || action.ValueKind != JsonValueKind.String)
                { malformed = true; continue; }
                if (ready == "未知" && action.ValueEquals("window-launch-check"))
                {
                    if (!r.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String)
                    { malformed = true; continue; }
                    ready = state.ValueEquals("ready") ? "ready" : "待检查";
                }
                bool supervisor = watch == 0 && action.ValueEquals("supervisor-started");
                bool window = worker == 0 && action.ValueEquals("window-started");
                if (!supervisor && !window) continue;
                if (!r.TryGetProperty("pid", out var id) || !id.TryGetInt32(out int pid) || pid <= 0 ||
                    !r.TryGetProperty("utc", out var utc) || !utc.TryGetDateTime(out var at))
                { malformed = true; continue; }
                if (!Local.Live(pid, at, "pythonw")) continue;
                if (supervisor) watch = pid;
                if (window) worker = pid;
                if (worker != 0 && watch != 0 && ready != "未知") break;
            }
            catch (JsonException) { } // Partial first or last line.
            catch (InvalidOperationException) { malformed = true; }
        }
        if (malformed && (watch == 0 || worker == 0 || ready == "未知")) throw new JsonException();
        return (watch, worker, ready);
    }

    public static Task<Reading> Sample()
    {
        string root = Local.Folder(Local.Data("Codex-CUA-Compatibility"), "AGENTHUB_CUA_HOME");
        if (!Directory.Exists(root)) return Task.FromResult(new Reading("idle", "未发现", "未见 CUA 监控目录", "可单独检查桌面端", []));
        bool enabled = File.Exists(Path.Combine(root, "window-v1.enabled")) && !File.Exists(Path.Combine(root, "STOP"));
        string file = Path.Combine(root, "window-status.json");
        if (!File.Exists(file)) return Task.FromResult(new Reading("warning", "待核对", "未发现窗口监控状态", "未执行修复", []));
        string stamp, ready;
        int caches, watch, worker;
        try
        {
            var status = Local.ReadJson(file);
            stamp = status.GetProperty("checked").GetDateTime().ToLocalTime().ToString("g");
            caches = status.GetProperty("caches").GetInt32();
            if (caches < 0) throw new JsonException();
            (watch, worker, ready) = Activity(Path.Combine(root, "activity.jsonl"));
        }
        catch (Exception e) when (Local.FormatMismatch(e))
        {
            return Task.FromResult(Reading.Unsupported(enabled ? "监控开关已开启" : "监控开关未开启",
                "CUA 窗口状态或活动记录", ["已找到监控目录。未执行修复或模拟输入。"]));
        }
        string source = Path.Combine(root, "cua-window.mjs");
        string live = Path.Combine(Local.Folder(Local.Home(".codex"), "CODEX_HOME"), "cua-window.mjs");
        bool match = File.Exists(source) && File.Exists(live) && new FileInfo(source).Length > 0 &&
            Local.Bytes(source, 262144).AsSpan().SequenceEqual(Local.Bytes(live, 262144));
        bool ok = enabled && watch != 0 && worker != 0 && match && ready == "ready" && caches > 0;
        return Task.FromResult(new Reading(ok ? "ok" : "warning", ok ? "就绪" : "待核对",
            "窗口模块" + (match ? "一致" : "未匹配") + "  ·  上次 " + ready, $"守护 {watch}  ·  工作进程 {worker}",
            ["监控开关 · " + (enabled ? "已开启" : "未开启"), $"上次验证 · {stamp}  ·  插件缓存 {caches}",
             "进程按启动记录与创建时间核对。模块一致无法证明当前操作已获授权。",
             "未执行修复、模拟输入或修改授权。"]));
    }
}
