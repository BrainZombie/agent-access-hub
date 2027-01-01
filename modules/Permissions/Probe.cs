using System.Text.Json;
internal static class Module
{
    public static async Task<Reading> Sample()
    {
        var monitor=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,@"..\tools\Permissions\AgentPermissions.exe"));
        var (code,body)=await Local.Run(monitor,"--json");
        if(code is not (0 or 2 or 3))throw new ProbeFault("监测器退出码 "+code);
        using var json=JsonDocument.Parse(body);
        var root=json.RootElement;
        if(root.GetProperty("Schema").GetInt32()!=1)throw new ProbeFault("不支持此监测器版本");
        int warn=root.GetProperty("Warnings").GetInt32(), unknown=root.GetProperty("Unknown").GetInt32();
        var rows=root.GetProperty("Processes").EnumerateArray().ToArray();
        int high=rows.Count(r=>r.GetProperty("Elevated").ValueKind==JsonValueKind.True);
        if(!root.TryGetProperty("Denied",out var rejected))throw new ProbeFault("监测器版本过旧，缺少文件权限检查");
        int denied=rejected.GetInt32(),unread=root.GetProperty("Unchecked").GetInt32();
        var detail=new List<string>{"按进程令牌评估 DACL，未测试应用内授权。请在进程权限页选中进程查看完整结果。"};
        int budget=62000,shown=0;
        foreach(var r in rows.OrderByDescending(r=>r.GetProperty("Denied").GetInt32()+r.GetProperty("Unchecked").GetInt32())){
            var checks=r.GetProperty("Checks").EnumerateArray().Select(x=>x.GetString()??"").ToList();
            string flow=r.GetProperty("Chain").GetString()??"";
            var group=new List<string>{$"{flow}  ·  {r.GetProperty("Level")}  ·  {r.GetProperty("Note")}"};
            if(checks.Count>0)group.Add("    "+string.Join("；",checks.Select(x=>x.Contains(" · 允许 · ")?x.Split(" · ")[0]+"允许":x)));
            budget-=JsonSerializer.SerializeToUtf8Bytes(group).Length;
            if(budget<0 || detail.Count>=91)break;
            detail.AddRange(group);shown++;
        }
        if(shown<rows.Length)detail.Add($"另有 {rows.Length-shown} 个进程，请在进程权限页查看。");
        return new(code!=0 || warn+unknown+denied+unread>0 || rows.Length==0?"warning":"ok",
            denied>0?"受限":warn>0?"有差异":unknown+unread>0 || rows.Length==0?"未确认":"无差异",
            $"已识别 {rows.Length} 个进程  ·  {high} 个已提权",$"{warn} 处权限差异  ·  {denied} 项拒绝  ·  {unknown+unread} 项未确认",detail.ToArray());
    }
}
