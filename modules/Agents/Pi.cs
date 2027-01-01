using System.Text.Json;

internal static class Module
{
    static bool Strata(string file)
    {
        var reader = Local.Reader(Local.Bytes(file));
        if (!Local.Member(ref reader, "defaultProvider")) return false;
        if (reader.TokenType != JsonTokenType.String) throw new JsonException();
        return reader.ValueTextEquals("strata");
    }

    static string Version(string file)
    {
        if (!File.Exists(file)) return "";
        var reader = Local.Reader(Local.Bytes(file));
        if (!Local.Member(ref reader, "version") || reader.TokenType != JsonTokenType.String ||
            reader.ValueSpan.Length > 80) throw new JsonException();
        string core = reader.GetString()!.Split('-', '+')[0];
        return System.Version.TryParse(core, out var version) ? " " + version : throw new JsonException();
    }

    public static async Task<Reading> Sample()
    {
        string root = Local.Folder(Local.Home(".pi", "agent"), "AGENTHUB_PI_HOME", "PI_CODING_AGENT_DIR");
        var bins = Local.Bins(Local.Roam("npm"), Local.Home(".local", "bin"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs")).ToArray();
        string[] names = ["pi.exe", "pi.cmd", "pi.ps1"];
        string? cli = bins.SelectMany(dir => names.Select(name => Path.Combine(dir, name))).FirstOrDefault(File.Exists);
        bool node = bins.Any(dir => File.Exists(Path.Combine(dir, "node.exe")));
        bool ext = new[] { "index.ts", "core.mjs" }.All(n => File.Exists(Path.Combine(root, "extensions", "orca-codex", n)));
        bool native = string.Equals(Path.GetExtension(cli), ".exe", StringComparison.OrdinalIgnoreCase);
        string? package = cli == null ? null : new[] { "@earendil-works", "@mariozechner" }
            .Select(scope => Path.Combine(Path.GetDirectoryName(cli)!, "node_modules", scope, "pi-coding-agent"))
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "dist", "cli.js")));
        var details = new List<string>
        {
            "Pi 入口 · " + (cli == null ? "未找到" : Path.GetFileName(cli)),
            "Node.js · " + (node ? "已定位" : "未找到"),
            "npm 包 · " + (package != null ? "已定位" : "未匹配"),
            "Orca 扩展 · " + (ext ? "文件齐全" : "未安装或文件不全") + " · 未检查加载状态",
            "不读取模型凭据文件，不执行 Pi 或提交推理。"
        };
        string settings = Path.Combine(root, "settings.json");
        bool configured = File.Exists(settings);
        string primary = cli == null ? "未找到 Pi 入口" : "Pi" + Local.VersionSuffix(cli);
        if (package != null && !native)
        {
            try { primary += Version(Path.Combine(package, "package.json")); }
            catch (JsonException) { return Reading.Unsupported(primary, "Pi 软件包元数据", details); }
        }
        bool strata;
        try { strata = configured && Strata(settings); }
        catch (JsonException) { return Reading.Unsupported(primary, "Pi 用户设置", details); }
        if (cli != null) primary += ext ? "  ·  有 Orca 扩展" : "  ·  无 Orca 扩展";
        bool ok = cli != null && (native || (node && package != null)) && configured;
        string summary = !configured ? "未发现用户设置" : strata ? "默认提供方为 Strata" : "已发现用户设置";
        Signal available=Readiness.NotTested;
        if (Entry.Details)
        {
            if (Local.Port("AGENTHUB_STRATA_PORT") is int port)
            {
                try
                {
                    var response = await Local.Loopback(port, "/v1/models");
                    var models = response.GetProperty("data");
                    int count = models.GetArrayLength();
                    if (models.EnumerateArray().Any(m => m.GetProperty("id").ValueKind != JsonValueKind.String))
                        throw new JsonException();
                    ok &= count > 0;
                    summary = $"本机模型目录返回 {count} 项";
                    available=Signal.Part("本机模型目录可查询，未验证 Pi 推理");
                    details.Add("仅按指定端口查询，未确认与默认模型或提供方匹配。");
                }
                catch (Exception e) when (Local.FormatMismatch(e)) { return Reading.Unsupported(primary, "模型目录响应", details); }
                catch (Exception e) { ok = false; summary = e is ProbeFault ? e.Message : "本机模型目录未确认"; }
            }
            else summary = "未设置 AGENTHUB_STRATA_PORT，跳过查询";
        }
        bool missing = cli == null && !Directory.Exists(root);
        return new Reading(missing ? "idle" : ok ? "ok" : "warning", missing ? "未发现" : ok ? configured?"已配置":"已定位" : "待核对",
            primary, summary, details.ToArray()){readiness=new(
                cli==null?Signal.Unknown("未定位 Pi 命令"):native||node&&package!=null?Signal.Yes("已找到 Pi 运行入口"):Signal.Part("包装脚本依赖未确认"),
                configured ? Signal.Yes(strata?"用户设置指定 Strata":"已读取用户设置") : Signal.No("未发现用户级设置"),
                strata?Signal.NA("本地提供方不以 Pi 账号登录判断，未验证服务鉴权"):Readiness.NoLogin,available)};
    }
}
