using System.Text.Json;

internal static class Module
{
    static string? FindCli()
    {
        string? custom = Environment.GetEnvironmentVariable("AGENTHUB_ORCA_HOME");
        string[] roots = !string.IsNullOrWhiteSpace(custom)
            ? [Local.Folder(Local.App("Orca"), "AGENTHUB_ORCA_HOME")]
            : [Local.App("Orca"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Orca")];
        return roots.Where(Local.IsLocal).Select(dir => Path.Combine(dir, "resources", "bin", "orca.exe")).FirstOrDefault(File.Exists);
    }

    static async Task<JsonElement> Query(string cli, string group, string action, params string[] options)
    {
        var (code, body) = await Local.Run(cli, [group, action, ..options, "--environment", "local", "--json"]);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (code != 0 || !root.GetProperty("ok").GetBoolean())
            {
                string? reason = root.TryGetProperty("error", out var e) && e.TryGetProperty("code", out var why) ? why.GetString() : null;
                throw new ProbeFault(reason switch
                {
                    "runtime_access_denied" => "访问被拒绝，请核对宿主与守护进程权限",
                    "runtime_unavailable" => "Orca 运行时不可用",
                    _ => "Orca 查询失败 · " + code
                });
            }
            return root.GetProperty("result").Clone();
        }
        catch (Exception e) when (code != 0 && Local.FormatMismatch(e))
        { throw new ProbeFault("Orca 查询失败 · " + code); }
    }

    public static async Task<Reading> Sample()
    {
        string? cli = FindCli();
        int count = Local.Count("Orca");
        var stages=new Readiness(cli!=null ? Signal.Yes("已定位本机 Orca CLI") :
            count>0?Signal.Part("桌面进程存在，未定位 CLI"):Signal.Unknown("未定位本机入口"),
            Signal.Unknown("未读取会话或账号配置"),Readiness.NoLogin,Readiness.NotTested);
        string primary = $"Orca 进程 {count} 个  ·  " + (cli == null ? "未发现 CLI" : "已定位 CLI" + Local.VersionSuffix(cli));
        if (count == 0 || cli == null || !Entry.Details)
            return new Reading(count == 0 ? "idle" : cli == null ? "warning" : "ok",
                count == 0 ? "未运行" : "运行中", primary,
                "未查询会话和派单", ["仅手动检查详情时调用运行中的 Orca 本机 CLI。不会启动桌面应用。"]){readiness=stages};
        try { return await Inspect(cli, primary,stages); }
        catch (Exception e) when (Local.FormatMismatch(e)) { return Reading.Unsupported(primary, "Orca 会话响应", []) with {readiness=stages}; }
        catch (ProbeFault e) { return new Reading("warning", "查询失败", primary, e.Message, []){readiness=stages}; }
    }

    static async Task<Reading> Inspect(string cli, string primary,Readiness stages)
    {
        var sessionRead = Query(cli, "agent", "list");
        var workerRead = Query(cli, "orchestration", "worker-list");
        try { await Task.WhenAll(sessionRead,workerRead); }
        catch { /* Handle each operation below so a partial summary survives. */ }
        var sessions = await sessionRead;
        var agents = sessions.GetProperty("agents").EnumerateArray().ToArray();
        if (agents.Any(a => a.GetProperty("state").ValueKind != JsonValueKind.String ||
            a.GetProperty("agent").ValueKind != JsonValueKind.String)) throw new JsonException();
        int busy = agents.Count(a => a.GetProperty("state").ValueEquals("working"));
        bool truncated = sessions.TryGetProperty("truncated", out var t) && t.GetBoolean();
        string first = $"{agents.Length}{(truncated ? "+" : "")} 个会话  ·  {busy} 个工作中";
        var detail = agents.GroupBy(a => a.GetProperty("agent").GetString() switch
        {
            "pi" => "Pi", "codex" => "Codex", "claude" => "Claude", "dsh" => "DSH", _ => "其他"
        }).Select(g => $"{g.Key}  ·  {g.Count()} 个会话").ToList();
        detail.Add(primary);
        try
        {
            var runs = await workerRead;
            var workers = runs.GetProperty("workers").EnumerateArray().ToArray();
            if (workers.Any(w => w.GetProperty("state").ValueKind != JsonValueKind.String ||
                w.GetProperty("terminalState").ValueKind != JsonValueKind.String)) throw new JsonException();
            int live = workers.Count(OrcaLink.Active);
            string status = workers.Length == 0 ? "未发现派单" : "最近派单" + OrcaLink.State(workers[0]);
            if (workers.Length>0 && OrcaLink.Keys(workers[0]) is { } key)
            {
                try
                {
                    var match=Query(cli,"orchestration","dispatch-show","--task",key.task);
                    var worker=Query(cli,"orchestration","worker-show","--dispatch",key.dispatch,"--full");
                    await Task.WhenAll(match,worker);
                    detail.InsertRange(0,OrcaLink.Describe(agents,workers[0],await match,await worker));
                }
                catch (Exception) { detail.Add("最近派单的关联信息暂不可用，保留派单摘要。"); }
            }
            int i = 0;
            foreach (var w in workers.Take(5)) detail.Add($"派单 {++i}  ·  {OrcaLink.State(w)}  ·  {OrcaLink.Release(w)}");
            return new Reading(status == "最近派单失败" ? "warning" : "ok", "已连接", first, $"活跃工作进程 {live}  ·  {status}", detail.ToArray()){
                readiness=stages with {configuration=Signal.Part("本地守护进程可连接"),
                    availability=Signal.Part("会话和编排查询正常，未派发新任务")}};
        }
        catch (Exception e) when (Local.FormatMismatch(e)) { return Reading.Unsupported(first, "Orca 编排响应", detail) with {readiness=stages}; }
        catch (Exception) { return new Reading("warning", "部分可用", first, "编排状态读取失败", detail.ToArray()){readiness=stages}; }
    }
}
