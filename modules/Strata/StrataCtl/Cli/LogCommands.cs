using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private static int RunLogs(string[] args, OpsPaths paths)
    {
        string target = "strata";
        int lines = 30;
        bool targetSet = false;

        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "-n", "--lines", "-lines"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, int.MinValue, 100000, out lines, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
                if (lines <= 0) lines = 30;
            }
            else if (!name.StartsWith('-') && !targetSet && inline == null)
            {
                target = name.ToLowerInvariant();
                targetSet = true;
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                Console.Error.WriteLine("用法: llm logs [strata|omp|panel] [-n 30]");
                return 2;
            }
        }

        if (target is not ("strata" or "omp" or "ompstudio" or "panel"))
        {
            Console.Error.WriteLine($"未知日志目标: {target}（可选: strata | omp | panel）");
            return 2;
        }

        string? logFile = FindNewestLogFile(paths.LogDir, target);
        if (string.IsNullOrEmpty(logFile) || !File.Exists(logFile))
        {
            Console.WriteLine($"未在 {paths.LogDir} 找到匹配 \"{target}\" 的日志文件。");
            return 1;
        }

        Console.WriteLine($"=== {logFile} (最后 {lines} 行) ===");
        string? tail = LogManager.TailLog(logFile, lines);
        if (string.IsNullOrEmpty(tail))
        {
            Console.WriteLine("(文件为空)");
            return 0;
        }

        Console.WriteLine(LogManager.MaskSecrets(tail));
        return 0;
    }

    private static int RunRotateLogs(string[] args, OpsPaths paths)
    {
        int keep = 30;
        int days = 14;

        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--keep", "-keep"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, int.MinValue, 100000, out keep, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--days", "-days"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, int.MinValue, 100000, out days, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                Console.Error.WriteLine("用法: llm rotate-logs [--keep 30] [--days 14]");
                return 2;
            }
        }

        int removed = LogManager.RotateLogs(paths.LogDir, keep, days);
        Console.WriteLine($"已轮转日志目录 {paths.LogDir}：清理 {removed} 个旧文件（保留最新 {keep} 个，最久 {days} 天）。");
        return 0;
    }

    private static int RunPaths(OpsPaths paths)
    {
        string selfExe = Environment.ProcessPath ?? Path.Combine(paths.Root, "llm.exe");
        string panel = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "views", "Strata", "HubView.Strata.dll"));

        Console.WriteLine($"Root               : {paths.Root}");
        Console.WriteLine($"profiles.json      : {paths.ProfilesConfigPath}");
        Console.WriteLine($"profiles\\          : {paths.ProfilesDir}");
        Console.WriteLine($"logs\\              : {paths.LogDir}");
        Console.WriteLine($"state\\active.json  : {paths.ActiveStatePath}");
        int? active = new ProfileStore(paths).ReadActiveState()?.Port;
        int port = active.HasValue && PortRules.IsValid(active.Value) ? active.Value : PortRules.Default;
        Console.WriteLine($"Strata             : http://127.0.0.1:{port}/v1");
        Console.WriteLine($"OMP Studio         : http://127.0.0.1:{OmpController.DefaultPort}/  ({paths.OmpStudioDir})");
        Console.WriteLine($"OMP Desktop EXE    : {paths.OmpDesktopExe}");
        Console.WriteLine($"ComfyUI launcher   : {paths.ComfyLauncherPath}");
        Console.WriteLine($"llm.exe            : {selfExe}");
        Console.WriteLine($"Strata view        : {panel}");
        return 0;
    }

    private static string? FindNewestLogFile(string logDir, string target)
    {
        if (!Directory.Exists(logDir)) return null;

        string[] patterns = target switch
        {
            "omp" or "ompstudio" => new[] { "*omp*.log", "*omp*.out", "*studio*.log" },
            "panel" => new[] { "panel-ui.log", "panel-error.log", "panel*.log" },
            _ => new[] { "serve-*.out", "serve-*.log", "panel-strata.log", "*strata*.log", "serve-*.err" }
        };

        var files = new List<FileInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in patterns)
        {
            try
            {
                foreach (string path in Directory.GetFiles(logDir, p))
                {
                    if (seen.Add(path))
                        files.Add(new FileInfo(path));
                }
            }
            catch
            {
                // Ignore individual search pattern errors.
            }
        }

        if (files.Count == 0) return null;

        // Prefer non-empty files when timestamps tie or empty .err files exist next to active .out logs.
        var nonEmpty = files.Where(f => f.Length > 0).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        return (nonEmpty ?? files.OrderByDescending(f => f.LastWriteTimeUtc).First()).FullName;
    }
}
