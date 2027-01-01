using System.Text;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    public static int Main(string[] args)
    {
        if (!ServiceLocations.Load() && args.Length > 0 && args[0] is not ("--help" or "help" or "-h"))
        {
            Console.Error.WriteLine("无法读取 Hub 本机路径设置，未执行命令。");
            return 2;
        }
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch
        {
            // Ignore when stdout is redirected to a non-console stream that rejects encoding changes.
        }

        var paths = OpsPaths.Default;
        var sys = Win32SystemOps.Instance;
        var probe = HttpProbeClient.Instance;
        var store = new ProfileStore(paths);
        var strata = new StrataController(paths, sys, probe);
        var omp = new OmpController(paths, sys, probe);

        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        string cmd = args[0].Trim();
        string lower = cmd.ToLowerInvariant();
        string[] rest = args.Length > 1 ? args[1..] : Array.Empty<string>();

        try
        {
            return lower switch
            {
                "help" or "--help" or "-h" or "/?" => RunHelp(),
                "panel" => StrataPanel.HeadlessCli.Run(rest.Length > 0 ? rest : ["--help"]),
                "preset" => RunPreset(rest, strata, store, omp),
                "comfy-check" => PrintComfyCheck(paths, rest),
                "status" => RunStatus(rest, store, strata, omp),
                "list" or "ls" => RunList(rest, store),
                "doctor" => RunDoctor(rest, paths, store, strata, omp),
                "check" => RunCheckOrDry(rest, strata, checkOnly: true, dryRun: false),
                "dry" or "dry-run" => RunCheckOrDry(rest, strata, checkOnly: false, dryRun: true),
                "stop" => RunStop(rest, strata, store),
                "comfy" => RunComfy(rest, strata, store, sys, probe),
                "download" or "dl" => RunDownload(rest),
                "gpu-lease" or "gpulease" or "lease" or "gpu-lease-holder" or "--gpu-lease-cuda-smoke"
                    => RetiredScheduler(),
                "omp" => RunOmp(rest, omp),
                "stopall" or "stop-all" => RunStopAll(rest, strata, store, omp),
                "logs" or "log" => RunLogs(rest, paths),
                "rotate-logs" or "rotatelogs" => RunRotateLogs(rest, paths),
                "paths" => RunPaths(paths),
                _ => RunProfileOrUnknown(cmd, rest, store, strata)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ERR] {ex.Message}");
            return (int)SwitchExitCode.Error;
        }
    }

    // Never let an obsolete action fall through to a similarly named model profile.
    private static int RetiredScheduler()
    {
        Console.Error.WriteLine("旧 GPU 租约命令已移除。请使用「资源调度」或 HubCoord.exe，详见 HANDOFF.md。");
        return 64;
    }

    private static int RunHelp()
    {
        PrintHelp();
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
llm — Agent Access Hub 本地服务管理

配置本机模型
  llm paths                   查看运行目录、应用路径和配置位置
  llm <id>                    切换到 profiles.json 中定义的模型档位
  llm panel --status          查看三项服务，含 ComfyUI 自动发现
  llm panel --help            查看面板命令行用法

常用命令：
  llm status [--json] [--port N]     查看 Strata (:8080)、OMP Studio (:8560)、上下文验证与配置档状态
  llm list [--json]                  分组列出所有日常档与对照档及其就绪状态
  llm doctor [--json] [--port N]     只读体检：注册表、配置档、active.json、引擎、OMP Studio、日志（不启停、不加锁）
  llm check <id> [--json] [选项]     静态 + 运行时预检（不启停服务；有阻塞项时返回 3/4/9）
  llm dry <id> [选项]                演练切换流程（不修改进程）
  llm stop [--port N]                停止已核实空闲的 Strata 引擎
  llm comfy [--port N]               停 Strata 释放显存与内存给 ComfyUI（打印前后对比）
  llm comfy-check                    只读检查 ComfyUI 启动条件，不启停任何服务
  llm preset start <端口> <档位>     组合启动 Strata 与 OMP Studio
  llm preset stop <端口> -           组合停止 Strata 与 OMP Studio
  llm download (--url URL|--hf repo:file) --out PATH [--conns 16] [--sha256 HEX]  多片并发断点续传下载
  GPU 协作请使用面板「资源调度」或 HubCoord.exe（见 HANDOFF.md）。
  llm omp [status|start|stop|restart] 管理 OMP Studio 桌面端 (:8560)
  llm stopall [--dry-run] [--port N] 停止 Strata + OMP Studio
  llm logs [strata|omp|panel] [-n N] 查看最新日志末尾（自动脱敏，默认 30 行）
  llm rotate-logs [--keep 30] [--days 14]  清理历史旧日志
  llm paths                          打印关键目录、配置与端点

端口解析顺序: --port > state\active.json 的 port > 8080（status/stop/comfy/stopall 一致）。

切换选项（可用于 llm <id> / check / dry）：
  --check            仅预检
  --dry-run / -WhatIf 仅演练
  --relax-ram        使用宽松内存阈值 (relax_ram_gib)
  --timeout N        启动超时秒数 (1..3600)
  --port N           指定端口 (1..65535)
  --skip-liveness    跳过首 token 活性验证
  --skip-vram        跳过显存门禁（VRAM 探测不可用时唯一放行方式）
  --rollback         切换失败时回滚到已停止的已知上一档（默认关闭；见 README 的安全边界）
  --min-ram N        覆盖最低可用内存 (GiB, 1..1024)
  --min-vram N       覆盖最低可用显存 (MiB, 0..262144)

参数支持 --flag=value 与 --flag value 两种写法；重复选项以最后一次为准；非法值退出码 2。
--rollback 仅在原始切换失败、last-success.json 记录的上一档已知且其引擎已停止时生效；
结果写入 last-failure.json，记录不可安全复用即标记失效（invalidation），不做破坏性停止或覆盖。

status 的上下文只显示引擎实时上报值：引擎未运行显示未验证，在线但未上报或缺少期望记录显示未知，
与 active.json 的 expected_context 不符时明确标记，不会用配置档上下文冒充实际值。
active.json 的 expected_context / observed_context / context_verified 记录最近一次切换；
ctx=0（或 expected_context=0）表示未上报，按未知处理。status --json 的 context.observed_context
是实时探测值（缺失为 null），历史值只保留在 strata 的 active 记录里。匹配档要求模型名与实时上下文同时命中，
只有名字相同或上下文缺失时只显示记录档，不冒充已验证的匹配档。
""");
    }
}
