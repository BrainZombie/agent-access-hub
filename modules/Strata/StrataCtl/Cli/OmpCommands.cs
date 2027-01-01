using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private static int RunOmp(string[] args, OmpController omp)
    {
        string sub = args.Length == 0 ? "status" : args[0].Trim().ToLowerInvariant();
        switch (sub)
        {
            case "status":
                {
                    var st = omp.GetStatus();
                    Console.WriteLine($"=== OMP Studio :{OmpController.DefaultPort} ===");
                    if (st.PortOpen)
                    {
                        Console.WriteLine($"  状态    : 已监听  PID={st.Pid}");
                        Console.WriteLine($"  Runtime : {st.RuntimeStatus ?? "unknown"}  ({st.Activity})");
                        if (!string.IsNullOrWhiteSpace(st.Origin))
                            Console.WriteLine($"  Origin  : {st.Origin}");
                        if (!string.IsNullOrWhiteSpace(st.Cwd))
                            Console.WriteLine($"  Cwd     : {st.Cwd}");
                        if (!string.IsNullOrWhiteSpace(st.RestartBlocker))
                            Console.WriteLine($"  Blocker : {st.RestartBlocker}");
                    }
                    else
                    {
                        Console.WriteLine("  状态    : 未运行");
                    }
                    return 0;
                }
            case "start":
                {
                    var res = omp.Start(Console.WriteLine);
                    PrintActionResult(res);
                    return res.ExitCode;
                }
            case "stop":
                {
                    var res = omp.Stop(Console.WriteLine);
                    PrintActionResult(res);
                    return res.ExitCode;
                }
            case "restart":
                {
                    var res = omp.Restart(Console.WriteLine);
                    PrintActionResult(res);
                    return res.ExitCode;
                }
            default:
                Console.Error.WriteLine($"未知 omp 子命令: {sub}");
                Console.Error.WriteLine("用法: llm omp [status|start|stop|restart]");
                return 2;
        }
    }

    private static int RunStopAll(string[] args, StrataController strata, ProfileStore store, OmpController omp)
    {
        bool dryRun = false;
        int? requestedPort = null;

        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--dry-run", "-dry-run", "-whatif", "--whatif", "dry", "whatif"))
            {
                if (inline != null)
                {
                    Console.Error.WriteLine(NoValueError(name));
                    return 2;
                }
                dryRun = true;
            }
            else if (IsFlag(name, "--port", "-port"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, PortMin, PortMax, out int port, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
                requestedPort = port;
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                Console.Error.WriteLine("用法: llm stopall [--dry-run] [--port N]");
                return 2;
            }
        }

        int resolvedPort = ResolvePort(requestedPort, store, out string portSource);
        AnnouncePort(resolvedPort, portSource);

        Console.WriteLine($"[stopall] 组合成员：Strata :{resolvedPort}、OMP Studio :{OmpController.DefaultPort}");
        if (dryRun)
        {
            var snap = strata.GetSnapshot(resolvedPort);
            var ompSt = omp.GetStatus();
            Console.WriteLine("[DRY-RUN] 将停止以下服务（未实际执行）：");
            if (snap.PortOpen)
            {
                int pid = snap.Listener?.Pid ?? snap.Status?.EnginePid ?? 0;
                string model = snap.Status?.Model ?? snap.Health?.Model ?? "未知模型";
                Console.WriteLine($"  - Strata 引擎 :{snap.Port}  PID={pid}  模型={model}  ({(snap.CanControl ? "受管且空闲" : "忙碌或无法确认，拒绝停止")})");
            }
            else
            {
                Console.WriteLine($"  - Strata 引擎 :{snap.Port}  (未运行)");
            }

            if (ompSt.PortOpen)
            {
                Console.WriteLine($"  - OMP Studio :{OmpController.DefaultPort}  PID={ompSt.Pid}  runtime={ompSt.RuntimeStatus ?? "unknown"}  {ompSt.Activity}");
            }
            else
            {
                Console.WriteLine($"  - OMP Studio :{OmpController.DefaultPort}  (未运行)");
            }

            return 0;
        }

        Console.WriteLine("[stopall] 停止 Strata 引擎…");
        var rStrata = strata.Stop(resolvedPort, Console.WriteLine);
        PrintActionResult(rStrata);

        Console.WriteLine("[stopall] 停止 OMP Studio…");
        var rOmp = omp.Stop(Console.WriteLine);
        PrintActionResult(rOmp);

        if (!rStrata.Ok) return rStrata.ExitCode != 0 ? rStrata.ExitCode : 1;
        if (!rOmp.Ok) return rOmp.ExitCode != 0 ? rOmp.ExitCode : 1;
        return 0;
    }
}
