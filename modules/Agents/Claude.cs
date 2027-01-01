using System.Text.Json;

internal static class Module
{
    static bool Rules(string file, List<string> details)
    {
        var reader = Local.Reader(Local.Bytes(file));
        if (!Local.Member(ref reader, "permissions")) return false;
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        bool denied = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string? kind = reader.ValueTextEquals("deny") ? "deny" : reader.ValueTextEquals("ask") ? "ask" :
                reader.ValueTextEquals("allow") ? "allow" : null;
            if (!reader.Read()) throw new JsonException();
            if (kind == null) { reader.Skip(); continue; }
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
            int count = 0;
            var names = new HashSet<string>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.String) throw new JsonException();
                count++;
                // Do not retain rule arguments, paths or arbitrary tool names.
                var bytes = reader.ValueSpan;
                int end = bytes.IndexOf((byte)'(');
                if (end >= 0) bytes = bytes[..end];
                foreach (var tool in Tools)
                    if (bytes.SequenceEqual(tool.Bytes)) names.Add(tool.Name);
            }
            denied |= kind == "deny" && count > 0;
            details.Add($"用户级 {kind} · {count} 条" + (names.Count > 0 ? " · " + string.Join(" / ", names) : ""));
        }
        return denied;
    }

    static readonly (string Name, byte[] Bytes)[] Tools =
        new[] { "Bash", "Read", "Write", "Edit", "WebFetch", "PowerShell", "WebSearch" }
            .Select(name => (name, System.Text.Encoding.UTF8.GetBytes(name))).ToArray();

    public static Task<Reading> Sample()
    {
        var dirs = Local.Bins(Local.Home(".local", "bin"), Local.Roam("npm"), Local.Data("Microsoft", "WinGet", "Links"),
            Local.Home("scoop", "shims"));
        string[] names = ["claude.exe", "claude.cmd", "claude.ps1"];
        string? cli = dirs.SelectMany(dir => names.Select(name => Path.Combine(dir, name))).FirstOrDefault(File.Exists);
        string root = Local.Folder(Local.Home(".claude"), "AGENTHUB_CLAUDE_HOME", "CLAUDE_CONFIG_DIR");
        string file = Path.Combine(root, "settings.json");
        bool settings = File.Exists(file);
        var details = new List<string>
        {
            "检查用户安装目录、npm、WinGet、Scoop 和本机 PATH。未执行 CLI。",
            "仅统计用户级规则类别。项目、组织策略及实际授权状态未确认。"
        };
        string primary = cli == null ? "Claude Code 入口未发现" : Path.GetFileName(cli) + Local.VersionSuffix(cli);
        bool deny;
        try { deny = settings && Rules(file, details); }
        catch (JsonException) { return Task.FromResult(Reading.Unsupported(primary, "Claude 用户设置", details)); }
        string state = cli == null ? Directory.Exists(root) ? "warning" : "idle" : deny ? "warning" : "ok";
        return Task.FromResult(new Reading(state, cli == null ? "未发现" : deny ? "有拒绝规则" : "已定位",
            primary,
            deny ? "用户级存在拒绝规则" : settings ? "已发现用户设置" : "未发现用户级规则文件", details.ToArray()));
    }
}
