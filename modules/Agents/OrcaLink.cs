using System.Text.Json;
using System.Text.RegularExpressions;

// Logical delegation is proven by the dispatch record, never by PID or timing.
internal static class OrcaLink
{
    static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var field) ? field : default;
    static string Text(JsonElement item, string name) =>
        Field(item,name) is { ValueKind: JsonValueKind.String } field ? field.GetString() ?? "" : "";
    static bool SafeKey(string key, string prefix) => key.StartsWith(prefix,StringComparison.Ordinal) &&
        key.Length > prefix.Length && key.Length <= 96 &&
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    internal static (string task,string dispatch)? Keys(JsonElement row)
    {
        var task=Text(row,"taskId");
        var dispatch=Text(row,"dispatchId");
        return SafeKey(task,"task_") && SafeKey(dispatch,"ctx_") ? (task,dispatch) : null;
    }
    internal static string State(JsonElement row) => Text(row,"state") switch {
        "succeeded" => "成功", "failed" => "失败", "cancelled" or "canceled" => "已取消",
        "working" or "running" => "执行中", "queued" or "pending" => "等待中",
        "ready" when Text(row,"outcome")=="in_progress" && Text(row,"terminalState")=="active" &&
            Text(row,"liveness")=="live" => "执行中",
        "ready" => "已就绪", _ => "状态未知"
    };
    internal static bool Active(JsonElement row) =>
        Text(row,"terminalState")=="active" && Text(row,"liveness") is not ("lost" or "exited") &&
        State(row) is not ("成功" or "失败" or "已取消");
    internal static string Release(JsonElement row) => Text(row,"terminalState") switch {
        "released" => "已释放", "reclaimable" => "等待释放", "active" => "已连接", _ => "资源状态待确认"
    };
    static string Agent(string id) => id switch {
        "pi"=>"Pi","codex"=>"Codex","claude"=>"Claude Code","dsh"=>"DSH",
        "omp"=>"OMP","opencode2"=>"OpenCode","antigravity"=>"Antigravity",_=>"未核实"
    };
    internal static string[] Describe(JsonElement[] agents,JsonElement row,JsonElement dispatchResult,JsonElement full)
    {
        string[] unknown=["最近派单的关联信息不可核实，保留派单摘要。"];
        var d=Field(dispatchResult,"dispatch");
        var worker=Field(full,"worker");
        var task=Field(full,"dispatch");
        if(Keys(row) is not { } key || Text(d,"id")!=key.dispatch || Text(d,"task_id")!=key.task ||
           Text(worker,"dispatchId")!=key.dispatch || Text(task,"id")!=key.dispatch ||
           Text(task,"taskId")!=key.task || Text(d,"status")!=Text(task,"status")) return unknown;
        var creator=Text(d,"creator_orca_session_id");
        var actors=agents.Where(a=>Text(a,"orcaSessionId")==creator).ToArray();
        var options=Field(worker,"startOptions");
        string from=creator.Length>0 && actors.Length==1 ? Agent(Text(actors[0],"agent")) : "未核实";
        string to=Agent(Text(options,"agent"));
        var runtime=Field(options,"runtime");
        string model=Text(runtime,"model");
        string effort=Text(runtime,"effort");
        string execution=Text(runtime,"source")=="admitted" && Regex.IsMatch(model,@"\A[a-zA-Z0-9][a-zA-Z0-9._/-]{0,79}\z")
            ? model : "未核实";
        if(execution!="未核实" && effort is "minimal" or "low" or "medium" or "high" or "xhigh" or "max" or "ultra" or "persistent")
            execution+="  ·  "+effort;
        string status=Text(d,"status")=="completed" && State(row)=="成功" ?
            "工人任务已完成。协调者是否收到消息或完成总结需另行核实。" : "工人状态不能证明协调者已收到结果。";
        return [$"派发关系  {from} → Orca → {to}", "运行记录  "+execution,
                "工人  "+State(row)+"  ·  "+Release(row),status,
                "进程权限页按 Windows 父子关系显示，协调者和工人可能同属 Orca 守护进程。"];
    }
}
