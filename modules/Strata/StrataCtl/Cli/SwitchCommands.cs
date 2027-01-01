using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private static readonly Regex ExitCodeHintRegex = new(@"退出码\s*(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex PlanStepRegex = new(@"^\d+\.\s", RegexOptions.CultureInvariant);

    private static int RunCheckOrDry(string[] args, StrataController strata, bool checkOnly, bool dryRun)
    {
        string verb = checkOnly ? "check" : "dry";

        // --json 只属于 check：先摘掉再交给 CliArgs，--port 与 --flag=value 的解析保持不变。
        bool json = false;
        string[] switchArgs = args;
        if (checkOnly)
        {
            var kept = new List<string>(args.Length);
            foreach (string arg in args)
            {
                SplitInlineValue(arg, out string name, out string? inline);
                if (IsFlag(name, "--json", "-json"))
                {
                    if (inline != null)
                    {
                        Console.Error.WriteLine(NoValueError(name));
                        return 2;
                    }
                    json = true;
                    continue;
                }
                kept.Add(arg);
            }
            switchArgs = kept.ToArray();
        }

        if (!TryParseSwitchOptions(switchArgs, out var opts, out string? err, out var positionals))
        {
            Console.Error.WriteLine(err);
            return 2;
        }

        if (positionals.Count == 0)
        {
            Console.Error.WriteLine($"缺少配置档参数。用法: llm {verb} <profile> [选项]");
            return 2;
        }

        if (positionals.Count > 1)
        {
            Console.Error.WriteLine($"只能指定一个配置档（收到: {string.Join(", ", positionals)}）。");
            return 2;
        }

        if (checkOnly) opts.CheckOnly = true;
        if (dryRun) opts.DryRun = true;

        return RunSwitchWithReport(positionals[0], opts, strata, json);
    }

    private static int RunProfileOrUnknown(string cmd, string[] rest, ProfileStore store, StrataController strata)
    {
        if (!TryParseSwitchOptions(rest, out var opts, out string? err, out var positionals))
        {
            Console.Error.WriteLine(err);
            return 2;
        }

        if (positionals.Count > 0)
        {
            Console.Error.WriteLine($"未知参数: {positionals[0]}（配置档请放在命令位置，如 \"llm {cmd} --port 8080\"）。");
            return 2;
        }

        ProfileRegistry reg;
        try
        {
            reg = store.LoadRegistry();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ERR] 无法加载配置档注册表: {ex.Message}");
            return (int)SwitchExitCode.Error;
        }

        var entry = store.FindEntry(reg, cmd);
        if (entry == null)
        {
            Console.Error.WriteLine($"未知命令或配置档: {cmd}");
            Console.Error.WriteLine("提示: 运行 \"llm help\" 查看命令用法，或运行 \"llm list\" 查看所有配置档。");
            return 2;
        }

        return RunSwitchWithReport(cmd, opts, strata);
    }

    private static int RunSwitchWithReport(string profileId, SwitchOptions opts, StrataController strata, bool json = false)
    {
        var lines = new List<string>();
        var res = strata.Switch(profileId, opts, line =>
        {
            lines.Add(line);
            // --json：报告只用于提取 plan/blockers，不再刷终端，保证纯 JSON 输出。
            if (!json)
                Console.WriteLine(line);
        });

        int blockerCode = 0;
        bool hasTextBlocker = res.Ok && opts.CheckOnly && TryGetPreflightBlockerExitCode(lines, res, out blockerCode);

        if (json)
        {
            int exitCode = hasTextBlocker ? blockerCode : res.ExitCode;
            var blockers = BuildCheckBlockers(exitCode, res);
            WriteJson(new
            {
                profile = profileId,
                ready = blockers.Count == 0,
                exit_code = exitCode,
                blockers,
                plan = ExtractPlanSteps(lines)
            });
            return exitCode;
        }

        // The controller reports preflight blockers as a successful check; surface the blocker code so scripts can gate on it.
        if (hasTextBlocker)
        {
            Console.WriteLine($"[ERR {blockerCode.ToString(CultureInfo.InvariantCulture)}] {res.Message}");
            if (!string.IsNullOrWhiteSpace(res.Detail))
                Console.WriteLine(res.Detail);
            return blockerCode;
        }

        PrintActionResult(res);
        return res.ExitCode;
    }

    private sealed class CheckBlocker
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = "";

        [JsonPropertyName("exit_code")]
        public int ExitCode { get; init; }

        [JsonPropertyName("message")]
        public string Message { get; init; } = "";
    }

    // 阻塞项仍由控制器判定；这里只把退出码映射成稳定的 JSON id，并复用 Detail 里的“退出码 N”提示。
    private static List<CheckBlocker> BuildCheckBlockers(int exitCode, ActionResult res)
    {
        var blockers = new List<CheckBlocker>();
        if (exitCode == (int)SwitchExitCode.Ok)
            return blockers;

        if (IsBlockerCode(exitCode) && !string.IsNullOrWhiteSpace(res.Detail))
        {
            foreach (string text in res.Detail.Split('；', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int code = BlockerHintCode(text) ?? exitCode;
                blockers.Add(new CheckBlocker { Id = BlockerId(code), ExitCode = code, Message = text });
            }
        }

        if (blockers.Count == 0)
            blockers.Add(new CheckBlocker { Id = BlockerId(exitCode), ExitCode = exitCode, Message = res.Message });

        return blockers;
    }

    private static int? BlockerHintCode(string text)
    {
        foreach (Match m in ExitCodeHintRegex.Matches(text))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && IsBlockerCode(parsed))
                return parsed;
        }
        return null;
    }

    private static string BlockerId(int exitCode) => exitCode switch
    {
        (int)SwitchExitCode.LowRam => "low_ram",
        (int)SwitchExitCode.LowVram => "low_vram",
        (int)SwitchExitCode.PortForeign => "port_foreign",
        (int)SwitchExitCode.Ok => "ok",
        _ => "bad_profile"
    };

    private static List<string> ExtractPlanSteps(List<string> lines)
    {
        var plan = new List<string>();
        bool inPlan = false;
        foreach (string line in lines)
        {
            string trimmed = line.TrimStart();
            if (!inPlan)
            {
                if (trimmed.StartsWith("计划步骤", StringComparison.Ordinal))
                    inPlan = true;
                continue;
            }

            if (PlanStepRegex.IsMatch(trimmed))
            {
                plan.Add(trimmed);
                continue;
            }

            if (plan.Count > 0)
                break;
        }

        return plan;
    }

    private static bool TryGetPreflightBlockerExitCode(List<string> lines, ActionResult res, out int code)
    {
        code = 0;
        var codes = new SortedSet<int>();
        var texts = new List<string>(lines);

        foreach (string text in texts)
        {
            foreach (Match m in ExitCodeHintRegex.Matches(text))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && IsBlockerCode(parsed))
                    codes.Add(parsed);
            }

            if (IsBlockerLine(text))
            {
                if (text.Contains("LowRam", StringComparison.Ordinal) || (text.Contains("RAM", StringComparison.Ordinal) && text.Contains("WARN", StringComparison.Ordinal)))
                    codes.Add((int)SwitchExitCode.LowRam);
                if (text.Contains("LowVram", StringComparison.Ordinal) || (text.Contains("VRAM", StringComparison.Ordinal) && text.Contains("WARN", StringComparison.Ordinal)))
                    codes.Add((int)SwitchExitCode.LowVram);
                if (text.Contains("PortForeign", StringComparison.Ordinal) || text.Contains("REFUSE", StringComparison.Ordinal))
                    codes.Add((int)SwitchExitCode.PortForeign);
            }
        }

        if (res.Detail != null)
        {
            foreach (Match m in ExitCodeHintRegex.Matches(res.Detail))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && IsBlockerCode(parsed))
                    codes.Add(parsed);
            }
        }

        if (codes.Count == 0)
            return false;

        // An occupied port refuses the switch outright, then memory, then VRAM.
        foreach (int candidate in new[] { (int)SwitchExitCode.PortForeign, (int)SwitchExitCode.LowRam, (int)SwitchExitCode.LowVram })
        {
            if (codes.Contains(candidate))
            {
                code = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool IsBlockerLine(string text) =>
        text.Contains("阻塞", StringComparison.Ordinal)
        || text.Contains("预检警告", StringComparison.Ordinal)
        || text.Contains("REFUSE", StringComparison.Ordinal)
        || text.Contains("WARN", StringComparison.Ordinal);

    private static bool IsBlockerCode(int code) =>
        code == (int)SwitchExitCode.PortForeign
        || code == (int)SwitchExitCode.LowRam
        || code == (int)SwitchExitCode.LowVram;

    private static int RunStop(string[] args, StrataController strata, ProfileStore store)
    {
        int? requestedPort = null;
        bool force = false;
        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--port", "-port"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, PortMin, PortMax, out int port, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
                requestedPort = port;
            }
            else if (IsFlag(name, "--force", "-force"))
            {
                if (inline != null)
                {
                    Console.Error.WriteLine(NoValueError(name));
                    return 2;
                }
                force = true;
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                Console.Error.WriteLine("用法: llm stop [--port N] [--force]");
                return 2;
            }
        }

        int resolvedPort = ResolvePort(requestedPort, store, out string portSource);
        AnnouncePort(resolvedPort, portSource);

        var res = strata.Stop(resolvedPort, Console.WriteLine, force);
        PrintActionResult(res);
        return res.ExitCode;
    }

    private static int RunComfy(string[] args, StrataController strata, ProfileStore store, Win32SystemOps sys, HttpProbeClient probe)
    {
        int? requestedPort = null;
        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--port", "-port"))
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
                Console.Error.WriteLine("用法: llm comfy [--port N]");
                return 2;
            }
        }

        int port = ResolvePort(requestedPort, store, out string portSource);
        AnnouncePort(port, portSource);

        var memBefore = sys.GetMemoryInfo();
        var vramBefore = probe.QueryNvidiaSmiVram();
        Console.WriteLine($"[让路 ComfyUI] 停止前 — 可用 RAM: {F1(memBefore.AvailableGib)} / {F1(memBefore.TotalGib)} GiB"
            + (vramBefore != null ? $"  |  空闲 VRAM: {F0(vramBefore.FreeMib)} / {F0(vramBefore.TotalMib)} MiB" : ""));

        var res = strata.Stop(port, Console.WriteLine);

        var memAfter = sys.GetMemoryInfo();
        var vramAfter = probe.QueryNvidiaSmiVram();
        double ramDelta = memAfter.AvailableGib - memBefore.AvailableGib;
        string ramDeltaText = ramDelta >= 0
            ? "+" + F1(ramDelta)
            : F1(ramDelta);
        string vramSummary = "";
        if (vramAfter != null)
        {
            string vDeltaText = "";
            if (vramBefore != null)
            {
                double vd = vramAfter.FreeMib - vramBefore.FreeMib;
                vDeltaText = vd >= 0 ? $" (+{F0(vd)} MiB)" : $" ({F0(vd)} MiB)";
            }
            vramSummary = $"  |  空闲 VRAM: {F0(vramAfter.FreeMib)} / {F0(vramAfter.TotalMib)} MiB{vDeltaText}";
        }

        Console.WriteLine($"[让路 ComfyUI] 停止后 — 可用 RAM: {F1(memAfter.AvailableGib)} / {F1(memAfter.TotalGib)} GiB ({ramDeltaText} GiB){vramSummary}");
        PrintActionResult(res);
        return res.ExitCode;
    }
}
