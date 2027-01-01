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

    // A terminal can have a newer PATH than the already-running desktop.
    // A user override is authoritative. Never execute a shim or inspect its arguments.
    static IEnumerable<string> Bins()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AGENTHUB_CLAUDE_BIN")))
            return [Local.Folder("", "AGENTHUB_CLAUDE_BIN")];
        string Env(string key) => Environment.GetEnvironmentVariable(key)?.Trim(' ', '"') ?? "";
        var stored = new[] { EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User }
            .SelectMany(target => (Environment.GetEnvironmentVariable("Path",target) ?? "").Split(';'))
            .Select(dir => dir.Trim(' ', '"'));
        return Local.Bins().Concat(stored).Concat(new[] {
            Local.Home(".local","bin"), Local.Roam("npm"), Env("NPM_CONFIG_PREFIX"), Env("PNPM_HOME"),
            Local.Data("pnpm"), Local.Home(".bun","bin"), Local.Data("Microsoft","WinGet","Links"),
            Local.Home("scoop","shims"), Local.Home(".claude","local","node_modules",".bin")
        }).Distinct(StringComparer.OrdinalIgnoreCase).Where(Local.IsLocal);
    }

    // Read only the DOS/PE signatures, never load the binary or trust its signature here.
    static bool WindowsImage(string file)
    {
        if (!File.Exists(file)) return false;
        using var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader = new BinaryReader(stream);
        if (stream.Length<64 || reader.ReadUInt16()!=0x5a4d) return false;
        stream.Position=0x3c;
        int offset=reader.ReadInt32();
        if (offset<64 || offset>stream.Length-24) return false;
        stream.Position=offset;
        return reader.ReadUInt32()==0x4550;
    }

    static (string? entry, bool broken) Locate(List<string> details)
    {
        foreach (string dir in Bins())
        {
            string native = Path.Combine(dir,"claude.exe");
            if (File.Exists(native))
            {
                if (dir.Contains(@"\AnthropicClaude\", StringComparison.OrdinalIgnoreCase) ||
                    dir.EndsWith(@"\AnthropicClaude", StringComparison.OrdinalIgnoreCase)) continue;
                return ("claude.exe" + Local.VersionSuffix(native), !WindowsImage(native));
            }
            var shim = new[] { "claude.cmd", "claude.ps1", "claude.bat" }
                .FirstOrDefault(name => File.Exists(Path.Combine(dir,name)));
            if (shim == null) continue;
            string npm = Path.Combine(dir,"node_modules","@anthropic-ai","claude-code");
            string manifest = Path.Combine(npm,"package.json");
            if (!File.Exists(manifest)) return (shim, false);
            var meta = Local.ReadJson(manifest);
            if (!meta.TryGetProperty("name",out var name) || name.GetString()!="@anthropic-ai/claude-code" ||
                !meta.TryGetProperty("version",out var version) || !Version.TryParse(version.GetString(),out var number))
                throw new JsonException();
            string entry = "Claude Code " + number + " · npm";
            details.Add("终端入口 · " + shim + " · @anthropic-ai/claude-code");
            if (!meta.TryGetProperty("bin",out var bin)) throw new JsonException();
            string? target = (bin.ValueKind==JsonValueKind.String ? bin : bin.GetProperty("claude")).GetString();
            switch (target?.Replace('\\','/'))
            {
                case "bin/claude.exe": case "./bin/claude.exe":
                    string file = Path.Combine(npm,"bin","claude.exe");
                    if (WindowsImage(file))
                    {
                        details.Add("npm 原生程序 · 找到 Windows 映像文件头");
                        return (entry,false);
                    }
                    details.Add("原生文件缺失或仍是安装占位文件。检查 npm 的安装脚本执行结果。");
                    return (entry,true);
                case "cli.js": case "./cli.js":
                    bool script = File.Exists(Path.Combine(npm,"cli.js"));
                    details.Add(script ? "npm 脚本入口 · cli.js" : "npm 脚本入口缺失");
                    return (entry,!script);
                default: throw new JsonException();
            }
        }
        return (null,false);
    }

    public static Task<Reading> Sample()
    {
        string root = Local.Folder(Local.Home(".claude"), "AGENTHUB_CLAUDE_HOME", "CLAUDE_CONFIG_DIR");
        string file = Path.Combine(root, "settings.json");
        bool settings = File.Exists(file);
        var details = new List<string>
        {
            "只读检查终端入口和本机安装位置。未执行 CLI。",
            "仅统计用户级规则类别。项目、组织策略及实际授权状态未确认。"
        };
        bool switchData = File.Exists(Local.Home(".cc-switch","cc-switch.db"));
        bool profile = settings || (string.Equals(root,Local.Home(".claude"),StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Local.Home(".claude.json")));
        if (switchData) details.Add("发现 CC Switch 数据目录，未读取数据库或推断当前提供商。");
        int candidates = Local.Count("claude");
        details.Add(candidates==0 ? "未见 claude.exe，Node 入口请查看进程权限。" :
            $"同名进程 {candidates} 个，可能包含桌面应用。请在进程权限页核对角色。");
        string? cli;
        bool broken;
        try { (cli,broken)=Locate(details); }
        catch (Exception e) when (Local.FormatMismatch(e))
        { return Task.FromResult(Reading.Unsupported("已找到终端入口","Claude Code npm 元数据",details)); }
        string primary = cli ?? (profile ? "发现用户数据，未定位终端入口" : "未定位 Claude Code 命令");
        bool deny;
        try { deny = settings && Rules(file, details); }
        catch (JsonException) { return Task.FromResult(Reading.Unsupported(primary, "Claude 用户设置", details)); }
        if (cli==null) details.Add("可在面板路径设置中指定终端命令目录。用户数据、SDK 和 CC Switch 不证明 CLI 已安装。");
        string state = broken || deny ? "warning" : cli!=null ? "ok" : profile || candidates>0 ? "warning" : "idle";
        string title = broken ? "安装不完整" : deny ? "有拒绝规则" : cli!=null ? "已定位" : profile ? "仅有用户数据" : "入口未定位";
        string secondary = broken ? "请检查程序文件及安装结果" : deny ? "用户级存在拒绝规则" :
            settings ? "已发现用户设置" : "未配置可选用户规则";
        return Task.FromResult(new Reading(state,title,primary,secondary,details.ToArray()));
    }
}
