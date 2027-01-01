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

    static void SwitchHints(List<string> details)
    {
        try{
            string dir=Local.Home(".cc-switch");
            if(!Local.IsLocal(dir) || !Directory.Exists(dir) ||
                (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return;
            string settings=Path.Combine(dir,"settings.json"),live=Path.Combine(dir,"live-state.json");
            if(File.Exists(settings) && (File.GetAttributes(settings)&FileAttributes.ReparsePoint)==0){
                var reader=Local.Reader(Local.Bytes(settings));
                bool selected=Local.Member(ref reader,"currentProviderClaude") &&
                    reader.TokenType==JsonTokenType.String && reader.ValueSpan.Length>0;
                details.Add(selected?"CC Switch 设置中有 Claude 直连指针，未验证目标。":
                    "CC Switch 设置中未见 Claude 直连指针。未查询数据库回退项。");
            }
            if(File.Exists(live) && (File.GetAttributes(live)&FileAttributes.ReparsePoint)==0){
                var reader=Local.Reader(Local.Bytes(live));
                if(Local.Member(ref reader,"apps") && Local.Member(ref reader,"claude") &&
                   Local.Member(ref reader,"mode") && reader.TokenType==JsonTokenType.String){
                    details.Add(reader.ValueTextEquals("direct")?"CC Switch 记录为直连，不能证明请求去向。":
                        reader.ValueTextEquals("proxy")?"CC Switch 记录为代理，未验证是否实际接管。":"CC Switch 路由模式待适配。");
                }
            }
        }catch(Exception){details.Add("CC Switch 辅助信息不可用，保留 CLI 检查结果。");}
    }
    public static Task<Reading> Sample()
    {
        string root = Local.Folder(Local.Home(".claude"), "AGENTHUB_CLAUDE_HOME", "CLAUDE_CONFIG_DIR");
        string file = Path.Combine(root, "settings.json");
        bool settings=false,unreadable=false;
        try{settings=(File.GetAttributes(file)&FileAttributes.Directory)==0;}
        catch(FileNotFoundException){}
        catch(DirectoryNotFoundException){}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){unreadable=true;}
        var details = new List<string>
        {
            "自动采样只检查本机证据，登录检查需单独触发。",
            "仅统计用户级规则类别。项目、组织策略及实际授权状态未确认。"
        };
        bool switchData = File.Exists(Local.Home(".cc-switch","cc-switch.db"));
        bool profile = settings || (string.Equals(root,Local.Home(".claude"),StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Local.Home(".claude.json")));
        if (switchData) SwitchHints(details);
        int candidates = Local.Count("claude");
        details.Add(candidates==0 ? "当前没有运行中的 claude.exe 进程。Node 入口请查看进程权限。" :
            $"同名进程 {candidates} 个，可能包含桌面应用。请在进程权限页核对角色。");
        string? cli;
        bool broken;
        try { (cli,broken)=Locate(details); }
        catch (Exception e) when (Local.FormatMismatch(e))
        { return Task.FromResult(Reading.Unsupported("已找到终端入口","Claude Code npm 元数据",details)); }
        string primary = cli ?? (profile ? "发现用户数据，未定位终端入口" : "未定位 Claude Code 命令");
        var install=cli==null ? Signal.Unknown("未定位终端命令，用户数据不能证明安装") :
            broken ? Signal.Part("已找到入口，程序文件不完整") :
            cli.EndsWith(".cmd")||cli.EndsWith(".bat")||cli.EndsWith(".ps1") ?
                Signal.Part("发现命令包装脚本，未核实目标") : Signal.Yes(primary);
        bool env=new[]{"ANTHROPIC_BASE_URL","ANTHROPIC_API_KEY","ANTHROPIC_AUTH_TOKEN","CLAUDE_CODE_USE_VERTEX",
            "CLAUDE_CODE_USE_BEDROCK","CLAUDE_CODE_USE_FOUNDRY"}.Any(k=>!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k)));
        var facts=new Readiness(install,unreadable ? Signal.Unknown("用户设置不可见，无法确认是否配置") :
            settings ? Signal.Yes("已见用户设置，不代表有模型路由") :
            env ? Signal.Part("发现环境配置线索，未验证目标和凭据") :
            Signal.No("未见用户设置和常规环境覆盖，仍可使用默认值"),
            Signal.Unknown("待手动检查 Claude Code 登录状态"),
            broken?Signal.No("当前入口缺少有效的程序文件"):Readiness.NotTested);
        bool deny;
        try { deny = settings && Rules(file, details); }
        catch (JsonException) { return Task.FromResult(Reading.Unsupported(primary, "Claude 用户设置", details)
            with {readiness=facts with {configuration=Signal.Unknown("用户设置格式无法确认")}}); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ProbeFault){
            unreadable=true;
            deny=false;
            facts=facts with {configuration=Signal.Unknown("设置不可读或超出检查范围")};
        }
        if (cli==null) details.Add("可在面板路径设置中指定终端命令目录。用户数据、SDK 和 CC Switch 不证明 CLI 已安装。");
        string state = broken || deny || unreadable ? "warning" : cli!=null ? "ok" : profile || candidates>0 ? "warning" : "idle";
        string title = broken ? "安装不完整" : deny ? "有拒绝规则" : cli!=null ? "已定位" : profile ? "仅有用户数据" : "入口未定位";
        string secondary = broken ? "请检查程序文件及安装结果" : deny ? "用户级存在拒绝规则" :
            unreadable ? "观察受限，无法核实用户设置" : settings ? "已发现用户设置" : "未配置可选用户规则";
        return Task.FromResult(new Reading(state,title,primary,secondary,details.ToArray()){readiness=facts});
    }
}
