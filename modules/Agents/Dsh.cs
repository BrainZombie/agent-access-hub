using System.Net.NetworkInformation;
using System.Text.Json;

internal static class Module
{
    static string Preflight(string path)
    {
        if (!File.Exists(path)) return "未发现 ACL 回执";
        bool malformed = false;
        foreach (string line in Local.Tail(path).Reverse())
        {
            try
            {
                using var entry = JsonDocument.Parse(line);
                var root = entry.RootElement;
                if (!root.TryGetProperty("event", out var action) || action.ValueKind != JsonValueKind.String || !root.TryGetProperty("pid", out var id) ||
                    !id.TryGetInt32(out int pid) || !root.TryGetProperty("at", out var when) ||
                    !when.TryGetDateTime(out var at)) { malformed = true; continue; }
                if (!Local.Live(pid, at, "DeepSeek Harness")) continue;
                return action.ValueEquals("verified") ? "ACL 预检已有回执" : "ACL 未见通过回执";
            }
            catch (JsonException) { } // The bounded tail can start in the middle of an event.
            catch (InvalidOperationException) { malformed = true; }
        }
        if (malformed) throw new JsonException();
        return "本次 ACL 预检未确认";
    }

    static string Bridge(string path)
    {
        if (!File.Exists(path)) return "未发现桥接登记";
        var data = Local.Bytes(path);
        var reader = Local.Reader(data);
        if (!Local.Member(ref reader, "pid") || !reader.TryGetInt32(out int pid) || pid <= 0) throw new JsonException();
        // Only use registration metadata. No bridge credentials or requests.
        reader = Local.Reader(data);
        if (!Local.Member(ref reader, "port") || !reader.TryGetInt32(out int port) || port is < 1 or > 65535)
            throw new JsonException();
        reader = Local.Reader(data);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        if (Local.Member(ref reader, "updatedAt") && !reader.TryGetDateTime(out stamp)) throw new JsonException();
        if (!Local.Live(pid, stamp)) return "桥接登记进程未确认";
        bool open = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == port);
        return open ? "桥接进程存在且端口监听中" : "桥接端口未监听";
    }

    public static async Task<Reading> Sample()
    {
        int n = Local.Count("DeepSeek Harness");
        string root = Local.Folder(Local.Home(".dsh"), "AGENTHUB_DSH_HOME", "DSH_HOME");
        bool entry=Local.Bins().Any(dir=>File.Exists(Path.Combine(dir,"dsh.cmd")) || File.Exists(Path.Combine(dir,"dsh.exe")));
        var stages=new Readiness(
            n>0 && entry ? Signal.Yes("已发现桌面进程和 DSH 命令") :
            n>0 || entry ? Signal.Part(n>0?"已见桌面进程，未定位命令":"仅发现 DSH 命令") : Signal.Unknown("未定位本机入口"),
            File.Exists(Path.Combine(root,"profiles","desktop","cordis.yml")) ?
                Signal.Part("发现桌面配置文件，未读取内容") : Signal.Unknown("未发现标准桌面配置"),
            Readiness.NoLogin,Readiness.NotTested);
        if (n == 0) return new Reading("idle", "未运行", "未检测到 DSH 桌面进程", "未访问健康接口", []){readiness=stages};
        bool issue = false;
        string state = $"桌面进程 {n} 个";
        var details = new List<string>();
        var incompatible = new List<string>();
        if (Local.Port("AGENTHUB_DSH_PORT") is int port)
        {
            try
            {
                var response = await Local.Loopback(port, "/health");
                issue = !response.GetProperty("ok").GetBoolean();
                if (!issue && response.GetProperty("routes").ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
                    throw new JsonException();
                state = issue ? "健康响应未确认" : "本地 Agent API 健康";
                if(!issue)stages=stages with {availability=Signal.Part("本机健康接口正常，未测试鉴权和模型请求")};
            }
            catch (Exception e) when (Local.FormatMismatch(e)) { incompatible.Add("健康响应"); }
            catch (Exception e) { issue = true; state = e is ProbeFault ? e.Message : "Agent API 未确认"; }
            details.Add("只访问本机 /health，未测试受保护的 API。");
        }
        else details.Add("未设置 AGENTHUB_DSH_PORT，未访问健康接口。");
        string acl;
        try { acl = Preflight(Path.Combine(root, "home-acl-updates.jsonl")); }
        catch (JsonException) { incompatible.Add("ACL 回执"); acl = "ACL 预检未确认"; }
        catch (Exception) { acl = "ACL 回执不可读"; }
        try { details.Add(Bridge(Path.Combine(root, "dsh-builtin-browser-bridge.json"))); }
        catch (Exception e) when (Local.FormatMismatch(e)) { incompatible.Add("桥接登记"); }
        catch (Exception) { details.Add("桥接登记无法核实"); }
        details.Add("桥接按需启动。未核实监听者归属或浏览器控制权限。");
        if (incompatible.Count > 0)
            return Reading.Unsupported($"桌面进程 {n} 个", "DSH " + string.Join("、", incompatible), [..details, state, acl]) with {readiness=stages};
        return new Reading(issue ? "warning" : "ok", issue ? "待核对" : "运行中", state, acl, details.ToArray()){readiness=stages};
    }
}
