using System.Globalization;
using System.Text.Json;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    // PortMin/PortMax stay as aliases so every CLI command parses ports through the Core rule.
    private const int DefaultStrataPort = PortRules.Default;
    private const int PortMin = PortRules.Min;
    private const int PortMax = PortRules.Max;
    private const int TimeoutMinSec = 1;
    private const int TimeoutMaxSec = 3600;
    private const double MinRamMinGib = 1.0;
    private const double MinRamMaxGib = 1024.0;
    private const int MinVramMinMib = 0;
    private const int MinVramMaxMib = 262144;

    private static bool IsFlag(string actual, params string[] candidates)
    {
        foreach (string c in candidates)
        {
            if (string.Equals(actual, c, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // Supports --flag=value as well as --flag value; bare tokens come back unchanged.
    private static void SplitInlineValue(string token, out string name, out string? inlineValue)
    {
        int eq = token.IndexOf('=');
        if (eq > 1 && token[0] == '-')
        {
            name = token[..eq];
            inlineValue = token[(eq + 1)..];
            return;
        }

        name = token;
        inlineValue = null;
    }

    private static bool TryReadValue(string[] args, ref int index, string flagName, string? inlineValue, out string value, out string? error)
    {
        error = null;
        if (inlineValue != null)
        {
            value = inlineValue;
            if (value.Length == 0)
            {
                error = $"参数 {flagName} 需要一个值（用法: {flagName}=<值>）。";
                return false;
            }
            return true;
        }

        if (index + 1 >= args.Length)
        {
            value = "";
            error = $"参数 {flagName} 需要一个值。";
            return false;
        }

        value = args[++index];
        return true;
    }

    private static bool TryReadIntValue(
        string[] args,
        ref int index,
        string flagName,
        string? inlineValue,
        int min,
        int max,
        out int value,
        out string? error)
    {
        value = 0;
        if (!TryReadValue(args, ref index, flagName, inlineValue, out string raw, out error))
            return false;

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            error = $"参数 {flagName} 需要整数（收到 \"{raw}\"）。";
            return false;
        }

        if (value < min || value > max)
        {
            error = $"参数 {flagName} 必须在 {min.ToString(CultureInfo.InvariantCulture)}..{max.ToString(CultureInfo.InvariantCulture)} 之间（收到 {value.ToString(CultureInfo.InvariantCulture)}）。";
            return false;
        }

        return true;
    }

    private static bool TryReadDoubleValue(
        string[] args,
        ref int index,
        string flagName,
        string? inlineValue,
        double min,
        double max,
        out double value,
        out string? error)
    {
        value = 0;
        if (!TryReadValue(args, ref index, flagName, inlineValue, out string raw, out error))
            return false;

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            error = $"参数 {flagName} 需要数字（收到 \"{raw}\"）。";
            return false;
        }

        if (value < min || value > max)
        {
            error = $"参数 {flagName} 必须在 {min.ToString("0.###", CultureInfo.InvariantCulture)}..{max.ToString("0.###", CultureInfo.InvariantCulture)} 之间（收到 {value.ToString("0.###", CultureInfo.InvariantCulture)}）。";
            return false;
        }

        return true;
    }

    private static string NoValueError(string flagName) => $"参数 {flagName} 不接受值。";

    private static bool TryParseSwitchOptions(string[] args, out SwitchOptions opts, out string? error, out List<string> positionals)
    {
        opts = new SwitchOptions();
        error = null;
        positionals = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (name.StartsWith('-'))
            {
                if (!TryApplySwitchFlag(args, ref i, name, inline, opts, out error))
                    return false;
            }
            else
            {
                positionals.Add(args[i]);
            }
        }

        return true;
    }

    private static bool TryApplySwitchFlag(
        string[] args,
        ref int index,
        string name,
        string? inline,
        SwitchOptions opts,
        out string? error)
    {
        error = null;

        if (IsFlag(name, "--check", "-check"))
        {
            if (inline != null) { error = NoValueError(name); return false; }
            opts.CheckOnly = true;
            return true;
        }

        if (IsFlag(name, "--dry-run", "-dry-run", "-whatif", "--whatif"))
        {
            if (inline != null) { error = NoValueError(name); return false; }
            opts.DryRun = true;
            return true;
        }

        if (IsFlag(name, "--relax-ram", "-relaxram", "--relaxram"))
        {
            if (inline != null) { error = NoValueError(name); return false; }
            opts.RelaxRam = true;
            return true;
        }

        if (IsFlag(name, "--skip-liveness", "-skipliveness", "--skipliveness"))
        {
            if (inline != null) { error = NoValueError(name); return false; }
            opts.SkipLiveness = true;
            return true;
        }

        if (IsFlag(name, "--force", "-force"))
        {
            if (inline != null) { error = NoValueError(name); return false; }
            opts.Force = true;
            return true;
        }

        if (IsFlag(name, "--skip-vram", "-skipvram", "--skipvram"))
        {
            if (inline != null) { error = NoValueError(name); return false; }
            opts.SkipVram = true;
            return true;
        }

        if (IsFlag(name, "--rollback", "-rollback"))
        {
            if (inline != null) { error = NoValueError(name); return false; }
            opts.RollbackOnFailure = true;
            return true;
        }

        if (IsFlag(name, "--port", "-port"))
        {
            if (!TryReadIntValue(args, ref index, name, inline, PortMin, PortMax, out int port, out error))
                return false;
            opts.Port = port;
            return true;
        }

        if (IsFlag(name, "--timeout", "-timeout"))
        {
            if (!TryReadIntValue(args, ref index, name, inline, TimeoutMinSec, TimeoutMaxSec, out int timeout, out error))
                return false;
            opts.TimeoutSec = timeout;
            return true;
        }

        if (IsFlag(name, "--min-ram", "-minram", "--minram"))
        {
            if (!TryReadDoubleValue(args, ref index, name, inline, MinRamMinGib, MinRamMaxGib, out double minRam, out error))
                return false;
            opts.MinRamGib = minRam;
            return true;
        }

        if (IsFlag(name, "--min-vram", "-minvram", "--minvram"))
        {
            if (!TryReadIntValue(args, ref index, name, inline, MinVramMinMib, MinVramMaxMib, out int minVram, out error))
                return false;
            opts.MinFreeVramMib = minVram;
            return true;
        }

        error = $"未知切换参数: {name}（运行 \"llm help\" 查看支持的参数）";
        return false;
    }

    private const string PortSourceFlag = "--port";
    private const string PortSourceActiveJson = @"state\active.json";
    private const string PortSourceDefault = "默认 8080";
    private const string ActiveJsonMissingPortHint = "（active.json 无 port 字段，切换一次后会自动补全）";

    // Single source of truth for the Strata port: --port, then state\active.json .port, then 默认 8080.
    // store stays in the signature for the shared CLI callers; the port itself comes from the raw read.
    private static int ResolvePort(int? requestedPort, ProfileStore store, out string source)
    {
        if (requestedPort.HasValue)
        {
            source = PortSourceFlag;
            return requestedPort.Value;
        }

        // One raw read decides both "file has a port" and its value, so an atomic publish between two
        // reads cannot mix the old record's value with the new file's field set.
        if (ActiveJsonPort() is int filePort)
        {
            source = PortSourceActiveJson;
            return filePort;
        }

        source = PortSourceDefault;
        return DefaultStrataPort;
    }

    // active.json 里可用的 port；文件不存在、字段缺失、值为 0 或越界、读取/解析失败都返回 null。
    // 用 FileShare.Delete 打开：写入方靠同目录 rename 原子发布，读取不能把待替换的文件锁死。
    private static int? ActiveJsonPort() => ReadActiveJsonPort(out _);

    private static int? ReadActiveJsonPort(out bool fileOpened)
    {
        fileOpened = false;
        try
        {
            using FileStream stream = new(
                OpsPaths.Default.ActiveStatePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            fileOpened = true;

            using JsonDocument doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("port", out JsonElement portEl)
                || !portEl.TryGetInt32(out int port)
                || !PortRules.IsValid(port))
            {
                return null;
            }

            return port;
        }
        catch
        {
            return null;
        }
    }

    private static bool ActiveJsonLacksPort() =>
        ReadActiveJsonPort(out bool fileOpened) is null && fileOpened;

    private static void AnnouncePort(int port, string source, bool toStdErr = false)
    {
        string line = $"端口: {port.ToString(CultureInfo.InvariantCulture)}（来源: {source}）";
        if (toStdErr) Console.Error.WriteLine(line);
        else Console.WriteLine(line);

        // 只有回落到默认端口、且 active.json 确实存在却没有 port 字段时才提示，避免默认值被误认为生效端口。
        if (string.Equals(source, PortSourceDefault, StringComparison.Ordinal) && ActiveJsonLacksPort())
        {
            if (toStdErr) Console.Error.WriteLine(ActiveJsonMissingPortHint);
            else Console.WriteLine(ActiveJsonMissingPortHint);
        }
    }
}
