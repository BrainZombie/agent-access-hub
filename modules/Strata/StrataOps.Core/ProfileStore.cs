using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace StrataOps.Core;

public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // 注册表能按当前字段布局解析的唯一版本前缀；不匹配的注册表在入口处拒绝，而不是静默读到默认值。
    private const string RegistrySchemaPrefix = "strata-ops/3";

    private readonly OpsPaths _paths;

    public ProfileStore(OpsPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public ProfileRegistry LoadRegistry()
    {
        if (!File.Exists(_paths.ProfilesConfigPath))
        {
            throw new FileNotFoundException("尚未配置 profiles.json，运行 llm paths 查看路径。", _paths.ProfilesConfigPath);
        }

        string json = File.ReadAllText(_paths.ProfilesConfigPath, Encoding.UTF8);
        var registry = JsonSerializer.Deserialize<ProfileRegistry>(json, JsonOptions)
            ?? throw new InvalidDataException($"Failed to parse profile registry: {_paths.ProfilesConfigPath}");

        // 校验原始 JSON 里的版本字段：ProfileRegistry.Schema 自带 "strata-ops/3" 默认值，
        // 文件没写版本时反序列化会把它补上，只有读原始文本才能区分“声明了版本”和“根本没声明”。
        // 注册表文件用 "schema"；同时接受 "_schema"，两者都没有视为缺失。
        string? rawSchema = ReadRegistrySchema(json);
        if (rawSchema == null)
        {
            throw new InvalidDataException($"注册表 schema 不受支持：缺失（期望 {RegistrySchemaPrefix}…）");
        }
        if (!string.Equals(rawSchema, RegistrySchemaPrefix, StringComparison.Ordinal) &&
            !rawSchema.StartsWith(RegistrySchemaPrefix + ".", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"注册表 schema 不受支持：{rawSchema}（期望 {RegistrySchemaPrefix}…）");
        }
        registry.Schema = rawSchema;
        registry.Profiles ??= new List<ProfileEntry>();
        foreach (var entry in registry.Profiles)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Id))
                throw new InvalidDataException("profiles.json 包含无效档位。");
            entry.Aliases ??= [];
            if (!string.IsNullOrWhiteSpace(entry.ProfileFile))
                entry.ProfileFile = Path.GetFullPath(entry.ProfileFile, _paths.Root);
            if (!string.IsNullOrWhiteSpace(entry.ControlDir))
                entry.ControlDir = Path.GetFullPath(entry.ControlDir, _paths.Root);
        }
        return registry;
    }

    private static string? ReadRegistrySchema(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? underscore = null;
        string? plain = null;
        foreach (JsonProperty property in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(property.Name, "_schema", StringComparison.OrdinalIgnoreCase))
            {
                underscore = SchemaText(property.Value);
            }
            else if (string.Equals(property.Name, "schema", StringComparison.OrdinalIgnoreCase))
            {
                plain = SchemaText(property.Value);
            }
        }

        return underscore ?? plain;
    }

    private static string? SchemaText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Null => null,
        _ => value.GetRawText()
    };

    // 公开实例 API（与 Resolve/ResolveAll 一致）：改成 static 会破坏既有 store.FindEntry(...) 调用方。
    [SuppressMessage("Performance", "CA1822", Justification = "ProfileStore 的实例 API 契约，改 static 会破坏调用方。")]
    public ProfileEntry? FindEntry(ProfileRegistry reg, string idOrAlias)
    {
        if (reg == null || string.IsNullOrWhiteSpace(idOrAlias))
        {
            return null;
        }

        string key = idOrAlias.Trim();

        foreach (var entry in reg.Profiles)
        {
            if (string.Equals(entry.Id, key, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        foreach (var entry in reg.Profiles)
        {
            if (entry.Aliases == null)
            {
                continue;
            }

            foreach (string alias in entry.Aliases)
            {
                if (string.Equals(alias, key, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }

        return null;
    }

    public ResolvedProfile Resolve(ProfileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        string controlDir = !string.IsNullOrWhiteSpace(entry.ControlDir)
            ? entry.ControlDir
            : _paths.DefaultControlDir;
        string controlPython = Path.Combine(controlDir, "python", "python.exe");
        string controlScript = Path.Combine(controlDir, "strata.py");
        bool controlExists = File.Exists(controlPython) && File.Exists(controlScript);

        var resolved = new ResolvedProfile
        {
            Entry = entry,
            ControlDir = controlDir,
            ControlPythonPath = controlPython,
            ControlScriptPath = controlScript,
            ControlExists = controlExists,
            ModelName = entry.ModelName ?? "",
            MaxContext = entry.MaxContext,
            EffectivePort = PortRules.Default
        };

        // 注册表缺省 port 时反序列化会得到有效默认值 8080；能读到 0/负数/70000 只可能是文件显式写的，
        // 因此这里拒绝整个 profile。校验与优先级无关：即使 profile_file 的端口会覆盖注册表也要拒绝。
        int registryPort = entry.Port;
        if (!PortRules.IsValid(registryPort))
        {
            resolved.Ready = false;
            resolved.Reason = $"registry port out of range ({PortRules.Min}..{PortRules.Max}): {registryPort.ToString(CultureInfo.InvariantCulture)}";
            return resolved;
        }
        resolved.EffectivePort = registryPort;

        if (string.IsNullOrWhiteSpace(entry.ProfileFile) || !File.Exists(entry.ProfileFile))
        {
            resolved.Ready = false;
            resolved.Reason = $"profile_file missing: {entry.ProfileFile}";
            return resolved;
        }

        ProfileFileConfig? cfg;
        try
        {
            string raw = File.ReadAllText(entry.ProfileFile, Encoding.UTF8);
            cfg = JsonSerializer.Deserialize<ProfileFileConfig>(raw, JsonOptions);
        }
        catch (Exception ex)
        {
            resolved.Ready = false;
            resolved.Reason = $"profile_file invalid JSON: {ex.Message}";
            return resolved;
        }

        if (cfg == null)
        {
            resolved.Ready = false;
            resolved.Reason = $"profile_file empty: {entry.ProfileFile}";
            return resolved;
        }

        cfg.Args ??= new List<string>();
        resolved.Config = cfg;

        if (!string.IsNullOrWhiteSpace(cfg.ModelName))
        {
            resolved.ModelName = cfg.ModelName;
        }

        int? argsCtx = ParseMaxContextFromArgs(cfg.Args);
        if (argsCtx is > 0)
        {
            resolved.MaxContext = argsCtx.Value;
        }
        else if (cfg.MaxContext is > 0)
        {
            resolved.MaxContext = cfg.MaxContext.Value;
        }

        // 缺失的 profile_file.port 仍然是“未声明”，回落到注册表端口；
        // 但显式写的越界值（含 0/负数/70000）必须拒绝，不能让优先级把它掩盖掉。
        int? filePort = cfg.Port;
        if (filePort.HasValue && !PortRules.IsValid(filePort.Value))
        {
            resolved.Ready = false;
            resolved.Reason = $"profile_file port out of range ({PortRules.Min}..{PortRules.Max}): {filePort.Value.ToString(CultureInfo.InvariantCulture)}";
            return resolved;
        }

        // M1: precedence is profile_file.port > registry.port > 8080 (--port is applied by the caller).
        // When both sources are present and disagree, record one line so the caller can warn instead
        // of silently overriding one of them.
        resolved.EffectivePort = filePort ?? registryPort;
        if (filePort.HasValue && filePort.Value != registryPort)
        {
            resolved.PortWarning =
                $"端口不一致: profiles.json={registryPort.ToString(CultureInfo.InvariantCulture)} / " +
                $"profile_file={filePort.Value.ToString(CultureInfo.InvariantCulture)}，" +
                $"以 profile_file 为准（端口 {resolved.EffectivePort.ToString(CultureInfo.InvariantCulture)}）";
        }

        resolved.ExeExists = !string.IsNullOrWhiteSpace(cfg.Exe) && File.Exists(cfg.Exe);
        resolved.TokenizerExists = string.IsNullOrWhiteSpace(cfg.Tokenizer)
            || Directory.Exists(cfg.Tokenizer)
            || File.Exists(cfg.Tokenizer);

        var missing = new List<string>();
        if (!resolved.ExeExists)
        {
            missing.Add($"exe missing ({cfg.Exe})");
        }
        if (!string.IsNullOrWhiteSpace(cfg.Tokenizer) && !resolved.TokenizerExists)
        {
            missing.Add($"tokenizer missing ({cfg.Tokenizer})");
        }
        if (!resolved.ControlExists)
        {
            missing.Add($"control missing ({controlDir})");
        }
        if (string.IsNullOrWhiteSpace(resolved.ModelName))
        {
            missing.Add("model_name empty");
        }

        resolved.Ready = missing.Count == 0;
        resolved.Reason = resolved.Ready ? "ready" : string.Join("; ", missing);
        return resolved;
    }

    public List<ResolvedProfile> ResolveAll(ProfileRegistry reg)
    {
        ArgumentNullException.ThrowIfNull(reg);

        var list = new List<ResolvedProfile>(reg.Profiles.Count);
        foreach (var entry in reg.Profiles)
        {
            list.Add(Resolve(entry));
        }
        return list;
    }

    // last-success.json / last-failure.json 与 active.json 同目录，文件名是面板/CLI 的稳定契约。
    private string LastSuccessPath => Path.Combine(_paths.StateDir, "last-success.json");

    private string LastFailurePath => Path.Combine(_paths.StateDir, "last-failure.json");

    // 旧版 active.json 可能没有 "port"：反序列化会套用模型默认值 8080，但那份值不是文件记录的内容。
    // 这里不臆造来源、也不改接口——端口来源标注（active.json / 默认值）由 CLI 负责。
    // 读取用 FileShare.ReadWrite | Delete：写入方靠同目录 rename 发布，读方不能把文件独占锁死。
    public ActiveState? ReadActiveState()
    {
        try
        {
            string? json = ReadAllTextShared(_paths.ActiveStatePath);
            if (json == null)
            {
                return null;
            }

            return JsonSerializer.Deserialize<ActiveState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 用与 active.json 相同的反序列化契约解析一份已读快照。
    /// 调用方（doctor）先读原文、再用同一份 JsonElement 校验，避免二次读盘期间状态被切换。
    /// </summary>
    public static ActiveState? ParseActiveState(JsonElement element)
        => element.Deserialize<ActiveState>(JsonOptions);

    /// <summary>
    /// 把 <paramref name="state"/> 同时发布为 active.json 与 last-success.json。
    /// 两份文件先各自写临时文件并 flush，再发布：last-success 先、active 后，
    /// 旧 last-success 在发布时被 rename 到备份而不是直接覆盖；active 发布失败时
    /// 只需把备份 rename 回来，旧内容全程都在磁盘上（即使磁盘已满也能恢复）。
    /// </summary>
    public void WriteActiveState(ActiveState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        string activeTmp = WriteJsonTemp(_paths.ActiveStatePath, state);
        string successTmp;
        try
        {
            successTmp = WriteJsonTemp(LastSuccessPath, state);
        }
        catch
        {
            TryDelete(activeTmp);
            throw;
        }

        string? successBackup = null;
        bool successPublished = false;
        bool keepBackup = false;
        try
        {
            if (File.Exists(LastSuccessPath))
            {
                successBackup = NewTempPath(LastSuccessPath, ".bak");
                try
                {
                    File.Replace(successTmp, LastSuccessPath, successBackup);
                }
                catch (FileNotFoundException)
                {
                    // 目标在存在性检查后被删除：退化为 Move，此时没有旧内容需要备份。
                    successBackup = null;
                    File.Move(successTmp, LastSuccessPath);
                }
            }
            else
            {
                File.Move(successTmp, LastSuccessPath);
            }
            successPublished = true;

            PublishTemp(activeTmp, _paths.ActiveStatePath);
        }
        catch
        {
            if (successPublished)
            {
                keepBackup = !RestoreLastSuccess(LastSuccessPath, successBackup);
            }
            throw;
        }
        finally
        {
            TryDelete(activeTmp);
            TryDelete(successTmp);
            if (!keepBackup)
            {
                TryDelete(successBackup);
            }
        }
    }

    /// <summary>
    /// active.json 记录的端口仍是 <paramref name="port"/> 时，先把这份记录保留为
    /// last-success.json，再只删除匹配的 active.json；端口不匹配或没有 active 时不做任何改动。
    /// </summary>
    public void InvalidateActive(int port)
    {
        ActiveState? active = ReadActiveState();
        if (active == null || active.Port != port)
        {
            return;
        }

        WriteJsonAtomic(LastSuccessPath, active);
        File.Delete(_paths.ActiveStatePath);
    }

    /// <summary>
    /// 原子写入 last-failure.json，只记录失败切换的身份与结果；
    /// 原始日志细节留在 logs/，不复制进这里。
    /// </summary>
    public void WriteSwitchFailure(string profile, int port, ActionResult failure, string? rollback)
    {
        ArgumentNullException.ThrowIfNull(failure);

        var record = new SwitchFailureState
        {
            Profile = profile,
            Port = port,
            ExitCode = failure.ExitCode,
            Message = failure.Message,
            Rollback = rollback,
            Timestamp = DateTimeOffset.Now.ToString("O")
        };
        WriteJsonAtomic(LastFailurePath, record);
    }

    // 同目录唯一临时文件：CreateNew 拒绝并发覆盖，关闭前 Flush(true) 保证内容已落盘。
    private static string WriteJsonTemp<T>(string targetPath, T value)
        => CreateTempFile(targetPath, stream => JsonSerializer.Serialize(stream, value, JsonOptions));

    // 同目录、唯一、带后缀的临时路径；调用方只负责后续 rename/删除。
    private static string NewTempPath(string targetPath, string suffix)
    {
        string directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException($"State file path has no directory: {targetPath}");
        Directory.CreateDirectory(directory);

        return Path.Combine(
            directory,
            $"{Path.GetFileName(targetPath)}.{Environment.ProcessId}.{Guid.NewGuid():N}{suffix}");
    }

    private static string CreateTempFile(string targetPath, Action<FileStream> write)
    {
        string tmpPath = NewTempPath(targetPath, ".tmp");

        try
        {
            using (var stream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            return tmpPath;
        }
        catch
        {
            TryDelete(tmpPath);
            throw;
        }
    }

    private static void WriteJsonAtomic<T>(string targetPath, T value)
    {
        string tmpPath = WriteJsonTemp(targetPath, value);
        try
        {
            PublishTemp(tmpPath, targetPath);
        }
        finally
        {
            TryDelete(tmpPath);
        }
    }

    // 同目录 rename：目标已存在走 File.Replace，不存在（或被并发删掉）退化为 Move；
    // 两种情况都不会把半截 JSON 暴露到目标路径。
    private static void PublishTemp(string tmpPath, string targetPath)
    {
        if (File.Exists(targetPath))
        {
            try
            {
                File.Replace(tmpPath, targetPath, destinationBackupFileName: null);
                return;
            }
            catch (FileNotFoundException)
            {
                // 目标在存在性检查后消失：下面的 Move 仍然只做同目录 rename。
            }
        }

        File.Move(tmpPath, targetPath);
    }

    private static string? ReadAllTextShared(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    // active 发布失败后的恢复：旧 last-success 内容在 backupPath 里，只需 rename 回来
    //（不重新序列化、不额外写数据）；之前没有 last-success 时删掉本次新发布的文件。
    // 返回 true 表示已恢复（或本来就无需恢复），false 表示备份仍未归位、调用方应保留它。
    private static bool RestoreLastSuccess(string path, string? backupPath)
    {
        try
        {
            if (backupPath != null && File.Exists(backupPath))
            {
                try
                {
                    File.Replace(backupPath, path, destinationBackupFileName: null);
                }
                catch (FileNotFoundException)
                {
                    File.Move(backupPath, path, overwrite: true);
                }
                return true;
            }

            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static int? ParseMaxContextFromArgs(List<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if ((string.Equals(arg, "--max-context", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(arg, "--ctx", StringComparison.OrdinalIgnoreCase))
                && i + 1 < args.Count)
            {
                if (int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) && val > 0)
                {
                    return val;
                }
            }
            else if (arg.StartsWith("--max-context=", StringComparison.OrdinalIgnoreCase))
            {
                string rawVal = arg["--max-context=".Length..];
                if (int.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) && val > 0)
                {
                    return val;
                }
            }
            else if (arg.StartsWith("--ctx=", StringComparison.OrdinalIgnoreCase))
            {
                string rawVal = arg["--ctx=".Length..];
                if (int.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) && val > 0)
                {
                    return val;
                }
            }
        }

        return null;
    }
}
