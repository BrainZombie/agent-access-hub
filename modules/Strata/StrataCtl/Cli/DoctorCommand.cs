using System.Text;
using System.Text.Json;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private const int DoctorMaxLogFiles = 300;
    private const int DoctorMaxLogMib = 200;
    private const long DoctorMaxLogBytes = DoctorMaxLogMib * 1024L * 1024L;
    private const int DoctorMissingPreviewLimit = 4;
    private const string DoctorPass = "PASS";
    private const string DoctorWarn = "WARN";
    private const string DoctorFail = "FAIL";
    private const string DoctorUsage = "用法: llm doctor [--json] [--port N]";

    private sealed record DoctorCheck(string Id, string Status, string Detail);

    // 单点规范化：注册表/active.json/引擎/宿主输出都是外部文本，换行会伪造额外行，统一压成一行。
    private static DoctorCheck Doctor(string id, string status, string detail)
        => new(id, status, LogManager.SanitizeLine(detail));

    // 只读体检：只读注册表、active.json、日志目录与端口状态，不加锁、不写状态、不结束任何进程。
    // 退出码 0 = 全部 PASS/WARN；1 = 任一 FAIL；2 = 参数错误。--json 时 stdout 只有 JSON。
    private static int RunDoctor(string[] args, OpsPaths paths, ProfileStore store, StrataController strata, OmpController omp)
    {
        bool json = false;
        int? requestedPort = null;

        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--json", "-json"))
            {
                if (inline != null)
                {
                    Console.Error.WriteLine(NoValueError(name));
                    return 2;
                }
                json = true;
            }
            else if (IsFlag(name, "--port", "-port"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, PortMin, PortMax, out int parsedPort, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
                requestedPort = parsedPort;
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                Console.Error.WriteLine(DoctorUsage);
                return 2;
            }
        }

        int port = ResolvePort(requestedPort, store, out _);

        var registryCheck = CheckRegistry(paths, store, out ProfileRegistry? registry);
        var checks = new List<DoctorCheck>(7)
        {
            registryCheck,
            CheckProfiles(store, registry),
            CheckActiveState(paths, store, registry),
            CheckEngine(strata, port),
            CheckArenaAndLargePages(strata, port),
            CheckOmpStudio(omp),
            CheckLogs(paths)
        };

        bool ok = true;
        foreach (var check in checks)
        {
            if (string.Equals(check.Status, DoctorFail, StringComparison.Ordinal))
            {
                ok = false;
                break;
            }
        }

        if (json)
        {
            var payload = new
            {
                ok,
                checks = checks.Select(c => new { id = c.Id, status = c.Status, detail = c.Detail }).ToList()
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOutOptions));
        }
        else
        {
            foreach (var check in checks)
            {
                Console.WriteLine($"[{check.Status}] {check.Id,-11} {check.Detail}");
            }
        }

        return ok ? 0 : 1;
    }

    private static DoctorCheck CheckRegistry(OpsPaths paths, ProfileStore store, out ProfileRegistry? registry)
    {
        registry = null;
        try
        {
            registry = store.LoadRegistry();
        }
        catch (FileNotFoundException)
        {
            registry = new ProfileRegistry();
            return Doctor("registry", DoctorWarn, $"尚未配置 Strata 模型：{paths.ProfilesConfigPath}");
        }
        catch (InvalidDataException ex)
        {
            return Doctor("registry", DoctorFail, $"profiles.json 校验失败: {ex.Message}");
        }
        catch (JsonException ex)
        {
            return Doctor("registry", DoctorFail, $"profiles.json 解析失败: {ex.Message}");
        }
        catch (Exception ex)
        {
            return Doctor("registry", DoctorFail, $"profiles.json 读取失败: {ex.Message}");
        }

        if (registry.Profiles.Count == 0)
        {
            return Doctor("registry", DoctorWarn, $"profiles 为空: {paths.ProfilesConfigPath}");
        }

        if (store.FindEntry(registry, registry.DefaultProfile) == null)
        {
            return Doctor("registry", DoctorFail, $"default_profile 未注册: {registry.DefaultProfile}");
        }

        return Doctor("registry", DoctorPass,
            $"schema={registry.Schema}  default_profile={registry.DefaultProfile}  共 {registry.Profiles.Count} 档");
    }

    // 缺项严重度：日常档缺失记 FAIL，仅对照档缺失记 WARN。
    private static DoctorCheck CheckProfiles(ProfileStore store, ProfileRegistry? registry)
    {
        if (registry == null)
        {
            return Doctor("profiles", DoctorFail, "注册表不可用，无法检查配置档");
        }

        if (registry.Profiles.Count == 0)
            return Doctor("profiles", DoctorWarn, "没有可检查的模型档位。");
        var dailyMissing = new List<string>();
        var compareMissing = new List<string>();
        int dailyCount = 0;
        int compareCount = 0;

        foreach (ProfileEntry entry in registry.Profiles)
        {
            bool compareOnly = entry.CompareOnly
                || string.Equals(entry.Tier, "compare", StringComparison.OrdinalIgnoreCase);
            if (compareOnly)
                compareCount++;
            else
                dailyCount++;

            var resolved = store.Resolve(entry);
            var missing = new List<string>(3);

            // profile_file 缺失/无效时 Resolve 在读到配置前就返回，exe/tokenizer/control 无从判断，只报这一项。
            if (string.IsNullOrWhiteSpace(entry.ProfileFile) || !File.Exists(entry.ProfileFile))
            {
                missing.Add("profile_file 缺失");
            }
            else if (resolved.Config == null)
            {
                missing.Add("profile_file 无效");
            }
            else
            {
                if (!resolved.ExeExists)
                    missing.Add("exe 缺失");
                if (!resolved.TokenizerExists)
                    missing.Add("tokenizer 缺失");

                var controlMissing = new List<string>(2);
                if (!File.Exists(resolved.ControlPythonPath))
                    controlMissing.Add("python.exe");
                if (!File.Exists(resolved.ControlScriptPath))
                    controlMissing.Add("strata.py");
                if (controlMissing.Count > 0)
                    missing.Add($"control 缺 {string.Join("/", controlMissing)}");
            }

            if (missing.Count == 0)
                continue;

            string item = $"{entry.Id}（{string.Join("、", missing)}）";
            if (compareOnly)
                compareMissing.Add(item);
            else
                dailyMissing.Add(item);
        }

        if (dailyMissing.Count == 0 && compareMissing.Count == 0)
        {
            return Doctor("profiles", DoctorPass, $"{dailyCount} 日常档 / {compareCount} 对照档 全部就绪");
        }

        var parts = new List<string>(2);
        if (dailyMissing.Count > 0)
            parts.Add($"日常档缺失 {dailyMissing.Count} 档: {PreviewMissing(dailyMissing)}");
        if (compareMissing.Count > 0)
            parts.Add($"对照档缺失 {compareMissing.Count} 档: {PreviewMissing(compareMissing)}");

        string status = dailyMissing.Count > 0 ? DoctorFail : DoctorWarn;
        return Doctor("profiles", status, string.Join("；", parts));
    }

    private static string PreviewMissing(List<string> items)
    {
        if (items.Count <= DoctorMissingPreviewLimit)
            return string.Join("、", items);
        return string.Join("、", items.Take(DoctorMissingPreviewLimit)) + $" 等 {items.Count} 档";
    }

    private static DoctorCheck CheckActiveState(OpsPaths paths, ProfileStore store, ProfileRegistry? registry)
    {
        if (!File.Exists(paths.ActiveStatePath))
        {
            return Doctor("active_json", DoctorWarn, $"无活动记录（未切换、已停止或切换失败）: {paths.ActiveStatePath}");
        }

        string raw;
        try
        {
            using var file = File.Open(paths.ActiveStatePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(file, Encoding.UTF8);
            raw = reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            return Doctor("active_json", DoctorFail, $"active.json 读取失败: {ex.Message}");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        }
        catch (JsonException ex)
        {
            return Doctor("active_json", DoctorFail, $"active.json 解析失败: {ex.Message}");
        }

        bool hasPort;
        int filePort = 0;
        ActiveState? state;
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Doctor("active_json", DoctorFail, "active.json 顶层不是 JSON 对象");
            }

            // 旧版 active.json 没有 "port"；反序列化的默认值 8080 不能当成文件记录，必须回看原文。
            hasPort = doc.RootElement.TryGetProperty("port", out JsonElement portElement)
                && portElement.ValueKind == JsonValueKind.Number
                && portElement.TryGetInt32(out filePort)
                && PortRules.IsValid(filePort);
            try
            {
                state = ProfileStore.ParseActiveState(doc.RootElement);
            }
            catch (JsonException ex)
            {
                return Doctor("active_json", DoctorFail, $"active.json 字段类型不合法: {ex.Message}");
            }
        }

        if (state == null)
        {
            return Doctor("active_json", DoctorFail, "active.json 字段类型不合法，无法反序列化");
        }

        var fails = new List<string>(2);
        var warns = new List<string>(1);

        if (registry == null)
        {
            fails.Add("注册表不可用，无法比对 profile/model_name");
        }
        else if (store.FindEntry(registry, state.Profile) is not ProfileEntry entry)
        {
            fails.Add($"profile 未注册: {state.Profile}");
        }
        else if (!string.Equals(state.ModelName, entry.ModelName, StringComparison.Ordinal))
        {
            fails.Add($"model_name 不一致: active={state.ModelName} / registry={entry.ModelName}");
        }

        if (!hasPort)
        {
            warns.Add("active.json 缺少有效端口，切换一次后会自动补全");
        }
        if (!state.ContextVerified || state.ObservedContext is not > 0)
        {
            warns.Add("上下文未验证");
        }
        else if (state.ObservedContext != state.ExpectedContext || state.Ctx != state.ObservedContext)
        {
            fails.Add($"上下文记录不一致: expected={state.ExpectedContext} observed={state.ObservedContext} ctx={state.Ctx}");
        }

        if (fails.Count > 0)
        {
            var parts = new List<string>(fails);
            parts.AddRange(warns);
            return Doctor("active_json", DoctorFail, $"profile={state.Profile}  {string.Join("；", parts)}");
        }

        if (warns.Count > 0)
        {
            return Doctor("active_json", DoctorWarn,
                $"profile={state.Profile}  model_name={state.ModelName}；{string.Join("；", warns)}");
        }

        return Doctor("active_json", DoctorPass,
            $"profile={state.Profile}  model_name={state.ModelName}  port={filePort}");
    }

    // The engine is optional. A stopped engine is not a failed installation.
    private static DoctorCheck CheckEngine(StrataController strata, int port)
    {
        var snap = strata.GetSnapshot(port);
        if (!snap.PortOpen)
        {
            return Doctor("engine", DoctorWarn, $":{port} 未监听（Strata 未运行）");
        }

        int pid = snap.Listener?.Pid ?? snap.Status?.EnginePid ?? 0;
        string pidText = pid > 0 ? $" (PID={pid})" : "";

        if (!snap.IsManagedStrata)
        {
            string ownerText = snap.Listener is { } listener && !string.IsNullOrWhiteSpace(listener.Name)
                ? $"  {listener.Name}"
                : "";
            return Doctor("engine", DoctorWarn, $":{port} 监听者不是本注册表托管的 serve{pidText}{ownerText}");
        }

        string? model = snap.Status?.Model ?? snap.Health?.Model;
        string modelText = string.IsNullOrWhiteSpace(model) ? "" : $"  model={model}";
        return Doctor("engine", DoctorPass, $":{port} 受管 serve 运行中{pidText}{modelText}");
    }

    private static DoctorCheck CheckArenaAndLargePages(StrataController strata, int port)
    {
        bool hasPriv = Win32PrivilegeCheck.HasPrivilege("SeLockMemoryPrivilege", out bool privEnabled);
        string lpText = hasPriv
            ? (privEnabled ? "SeLockMemoryPrivilege=已启用" : "SeLockMemoryPrivilege=已授权")
            : "SeLockMemoryPrivilege=未授权";

        var snap = strata.GetSnapshot(port);
        if (!snap.PortOpen || snap.ArenaHealth == null)
        {
            return Doctor("arena", hasPriv ? DoctorPass : DoctorWarn,
                $"引擎未运行或无日志；{lpText}");
        }

        var ah = snap.ArenaHealth;
        if (ah.ArenaDegraded)
        {
            string how = ah.MmapFallback ? "已回退 mmap/盘读，未加载完整 Expert Arena" : "可用内存不足，已回退慢速盘读";
            return Doctor("arena", DoctorFail,
                $"Arena 降级运行（{how}）；{lpText}");
        }

        string slotsText = ah.ExpertSlots is int s ? $", {s} slots" + (ah.ExpertCacheShrunk ? "（已自动收缩）" : "") : "";
        string pinText = ah.PinnedGib is double pg ? $", {F0(pg)} GiB pinned" : "";
        if (!ah.ArenaOk)
        {
            return Doctor("arena", DoctorWarn, $"当前日志未确认 Arena 已加载，{lpText}");
        }
        string pageText = $"{ah.PageStatus}（{lpText}）";
        string chunkText = ah.PromptChunkTokens is int chunk ? $", chunk {chunk / 1024.0:0.#}K" : "";
        string chunkWarn = ah.PromptChunkThrottled ? "；chunk 自动降至 8K（可用内存偏紧）" : "";
        string status = ah.PromptChunkThrottled || (ah.LargePagesRefused && !hasPriv) ? DoctorWarn : DoctorPass;
        return Doctor("arena", status,
            $"Arena 正常{pinText}{slotsText}{chunkText}；{pageText}{chunkWarn}");
    }

    private static DoctorCheck CheckOmpStudio(OmpController omp)
    {
        var status = omp.GetStatus();
        int port = OmpController.DefaultPort;
        if (!status.PortOpen)
        {
            return Doctor("omp_studio", DoctorWarn, $":{port} 未运行");
        }

        string pidText = status.Pid > 0 ? $" (PID={status.Pid})" : "";
        if (string.Equals(status.RuntimeStatus, "ready", StringComparison.OrdinalIgnoreCase) && status.BusyKnown)
        {
            string busyText = status.Busy ? "，忙碌" : "";
            return Doctor("omp_studio", DoctorPass, $":{port} 运行中，runtime ready{busyText}{pidText}");
        }

        string runtime = string.IsNullOrWhiteSpace(status.RuntimeStatus) ? "unknown" : status.RuntimeStatus;
        string reasonText = string.IsNullOrWhiteSpace(status.RuntimeStatus) && !string.IsNullOrWhiteSpace(status.RawOutput)
            ? $"：{status.RawOutput}"
            : "";
        return Doctor("omp_studio", DoctorWarn,
            $":{port} 已监听，未确认运行时就绪 (runtimeStatus={runtime}){pidText}{LogManager.MaskSecrets(reasonText)}");
    }

    private static DoctorCheck CheckLogs(OpsPaths paths)
    {
        if (!Directory.Exists(paths.LogDir))
        {
            return Doctor("logs", DoctorPass, $"日志目录不存在（0 个文件）: {paths.LogDir}");
        }

        int files = 0;
        long bytes = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(paths.LogDir, "*", SearchOption.TopDirectoryOnly))
            {
                files++;
                bytes += new FileInfo(file).Length;
            }
        }
        catch (Exception ex)
        {
            return Doctor("logs", DoctorWarn, $"读取日志目录失败: {ex.Message}");
        }

        string summary = $"{files} 个文件 / {F1(bytes / (1024.0 * 1024.0))} MiB";
        if (files > DoctorMaxLogFiles || bytes > DoctorMaxLogBytes)
        {
            return Doctor("logs", DoctorWarn,
                $"{summary}，超过阈值（{DoctorMaxLogFiles} 个 / {DoctorMaxLogMib} MiB），提示: llm rotate-logs");
        }

        return Doctor("logs", DoctorPass, summary);
    }
}
