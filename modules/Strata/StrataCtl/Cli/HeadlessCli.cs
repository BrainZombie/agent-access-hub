using System.Globalization;
using System.Text;
using StrataOps.Core;

namespace StrataPanel;

internal static class HeadlessCli
{
    public static int Run(string[] args)
    {
        // WinExe has no reliable console codepage; emit UTF-8 explicitly.
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(stdout);

        var paths = OpsPaths.Default;
        var sys = Win32SystemOps.Instance;
        var probe = HttpProbeClient.Instance;
        var store = new ProfileStore(paths);
        var strata = new StrataController(paths, sys, probe);
        var omp = new OmpController(paths, sys, probe);
        var comfy = new ComfyController(paths, sys, probe);

        string cmd = args[0].TrimStart('-').ToLowerInvariant();
        string? target = null;
        string? profile = null;
        int? requestedPort = null;
        int lines = 20;

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (string.Equals(a, "--profile", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "-profile", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length) profile = args[++i];
            }
            else if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "-port", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                    return PrintUsage("--port 缺少端口值");
                string raw = args[++i];
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)
                    || !StrataPortResolver.IsValidPort(p))
                {
                    return PrintUsage($"无效端口: {raw}");
                }
                requestedPort = p;
            }
            else if (string.Equals(a, "-n", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--lines", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0)
                    lines = n;
            }
            else if (!a.StartsWith('-') && target == null)
            {
                target = a.ToLowerInvariant();
            }
        }

        if (string.IsNullOrWhiteSpace(profile))
        {
            try
            {
                profile = store.LoadRegistry().DefaultProfile;
            }
            catch
            {
                profile = "";
            }
            if (string.IsNullOrWhiteSpace(profile)) profile = "";
        }

        if (cmd == "help") { PrintUsage(); return 0; }
        if (target == "strata" && cmd is "start" or "restart")
        {
            if (string.IsNullOrWhiteSpace(profile)) return PrintUsage("请先配置档位或指定 --profile。");
            var entry = store.FindEntry(store.LoadRegistry(), profile);
            if (entry == null || !store.Resolve(entry).Ready) return PrintUsage("配置档不可用，未执行启停。");
        }

        // One resolution for every Strata command: --port > active.json.port > 默认 8080.
        int port = StrataPortResolver.Resolve(paths, requestedPort).Port;
        Action<string> log = Console.WriteLine;

        switch (cmd)
        {
            case "status":
                {
                    var snap = strata.GetSnapshot(port);
                    int sPid = snap.Listener?.Pid ?? snap.Status?.EnginePid ?? 0;
                    string sModel = snap.Status?.Model ?? snap.Health?.Model ?? "-";
                    string sState = snap.PortOpen
                        ? $"LISTENING    pid={sPid}  model={sModel}  managed={snap.IsManagedStrata}  readonly={!snap.CanControl}"
                        : "DOWN";
                    Console.WriteLine($"strata      :{port}  {sState}");

                    var ompSt = omp.GetStatus();
                    string oState = ompSt.PortOpen
                        ? $"LISTENING    pid={ompSt.Pid}  runtime={ompSt.RuntimeStatus ?? "unknown"}  {ompSt.Activity}"
                        : "DOWN";
                    Console.WriteLine($"ompstudio   :{OmpController.DefaultPort}  {oState}");

                    var comfySt = comfy.GetStatus();
                    string cState = comfySt.PortOpen ? (comfySt.Detected ? "UP" : "OCCUPIED")
                        : comfySt.Pid > 0 ? "STARTING" : "DOWN";
                    string detail = comfySt.PortOpen || comfySt.Pid > 0
                        ? $"  pid={comfySt.Pid}  managed={comfySt.IsManagedComfy}  instances={comfySt.InstanceCount}  readonly={comfySt.ReadOnly}" : "";
                    Console.WriteLine($"comfyui     :{comfySt.Port}  {cState}{detail} {comfySt.Summary}");
                    return 0;
                }

            case "start":
                {
                    if (target == null) return PrintUsage();
                    if (target == "strata")
                    {
                        var r = strata.Switch(profile, new SwitchOptions { RelaxRam = false, Port = port }, log);
                        PrintResult(r);
                        return r.ExitCode;
                    }
                    if (target is "ompstudio" or "omp")
                    {
                        var r = omp.Start(log);
                        PrintResult(r);
                        return r.ExitCode;
                    }
                    if (target is "comfyui" or "comfy")
                    {
                        var r = comfy.Start(log);
                        PrintResult(r);
                        return r.ExitCode;
                    }
                    return PrintUsage($"未知服务: {target}");
                }

            case "stop":
                {
                    if (target == null) return PrintUsage();
                    if (target == "strata")
                    {
                        var r = strata.Stop(port, log);
                        PrintResult(r);
                        return r.ExitCode;
                    }
                    if (target is "ompstudio" or "omp")
                    {
                        // Report OmpController.Stop verbatim; no extra kills here.
                        var r = omp.Stop(log);
                        PrintResult(r);
                        return ResultExitCode(r);
                    }
                    if (target is "comfyui" or "comfy")
                    {
                        var r = comfy.Stop(log);
                        PrintResult(r);
                        return ResultExitCode(r);
                    }
                    return PrintUsage($"未知服务: {target}");
                }

            case "restart":
                {
                    if (target == null) return PrintUsage();
                    if (target == "strata")
                    {
                        var stopRes = strata.Stop(port, log);
                        if (!stopRes.Ok)
                        {
                            // Never start on a half-stopped service: surface the stop failure and abort.
                            PrintResult(stopRes);
                            return ResultExitCode(stopRes);
                        }
                        var r = strata.Switch(profile, new SwitchOptions { RelaxRam = false, Port = port }, log);
                        PrintResult(r);
                        return r.ExitCode;
                    }
                    if (target is "ompstudio" or "omp")
                    {
                        var r = omp.Restart(log);
                        PrintResult(r);
                        return r.ExitCode;
                    }
                    if (target is "comfyui" or "comfy")
                    {
                        var r = comfy.Restart(log);
                        PrintResult(r);
                        return ResultExitCode(r);
                    }
                    return PrintUsage($"未知服务: {target}");
                }

            case "tail":
                {
                    if (target == null) return PrintUsage();
                    string? file = target is "comfyui" or "comfy"
                        ? FindComfyLog(paths)
                        : FindNewestLog(paths.LogDir, target);
                    if (string.IsNullOrEmpty(file) || !File.Exists(file))
                    {
                        Console.WriteLine($"未找到 {target} 的日志文件。");
                        return 1;
                    }
                    Console.WriteLine($"=== {file} ===");
                    string? tail = LogManager.TailLog(file, lines);
                    Console.WriteLine(string.IsNullOrEmpty(tail) ? "(空)" : LogManager.MaskSecrets(tail));
                    return 0;
                }

            default:
                return PrintUsage();
        }
    }

    private static string? FindNewestLog(string logDir, string target)
    {
        if (!Directory.Exists(logDir)) return null;

        string[] patterns = target switch
        {
            "strata" => new[] { "serve-*.out", "serve-*.log", "panel-strata.log", "*strata*.log" },
            "ompstudio" or "omp" => new[] { "*omp*.log", "*omp*.out", "*studio*.log" },
            _ => Array.Empty<string>()
        };

        var files = new List<FileInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in patterns)
        {
            try
            {
                foreach (string f in Directory.GetFiles(logDir, p))
                {
                    if (seen.Add(f))
                        files.Add(new FileInfo(f));
                }
            }
            catch
            {
                // Ignore pattern errors.
            }
        }

        if (files.Count == 0) return null;
        var nonEmpty = files.Where(f => f.Length > 0).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        return (nonEmpty ?? files.OrderByDescending(f => f.LastWriteTimeUtc).First()).FullName;
    }

    private static string? FindComfyLog(OpsPaths paths)
    {
        string launcherDir = paths.ComfyHome;
        return new[] { Path.Combine(launcherDir, "ComfyUI", "user", "comfyui.log"),
                       Path.Combine(launcherDir, "user", "comfyui.log"),
                       Path.ChangeExtension(paths.ComfyLauncherPath, ".log") }.FirstOrDefault(File.Exists);
    }

    private static void PrintResult(ActionResult r)
    {
        Console.WriteLine((r.Ok ? "[OK] " : $"[ERR {ResultExitCode(r)}] ") + r.Message);
        if (!string.IsNullOrWhiteSpace(r.Detail))
            Console.WriteLine(r.Detail);
    }

    /// <summary>Exit status of an action; a failed action never reports success.</summary>
    private static int ResultExitCode(ActionResult r)
        => r.Ok ? 0 : (r.ExitCode != 0 ? r.ExitCode : (int)SwitchExitCode.Error);

    private static int PrintUsage(string? error = null)
    {
        if (!string.IsNullOrEmpty(error))
            Console.WriteLine(error);
        Console.WriteLine("usage: llm panel [--status | --start <id> | --stop <id> | --restart <id> | --tail <id>] [--profile <id>] [--port <n>] [-n <lines>]");
        Console.WriteLine("ids: strata, ompstudio, comfyui");
        return 2;
    }
}
