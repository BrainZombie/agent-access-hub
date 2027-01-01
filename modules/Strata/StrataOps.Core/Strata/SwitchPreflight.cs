using System;
using System.Collections.Generic;
using System.Linq;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    private ActionResult? CheckLaunchSafety(ProfileEntry entry, double ram, int vram, bool skipVram)
    {
        var conflict = LaunchGuard.CheckComfy(_paths, _sys, _probe);
        if (conflict != null) return conflict;
        var memory = LaunchGuard.CheckMemory(_sys.GetMemoryInfo(), ram, entry.MinCommitAvailableGib ?? ram);
        if (memory != null) return memory;
        if (!skipVram && vram > 0)
        {
            var gpu = _probe.QueryNvidiaSmiVram();
            if (!LaunchGuard.ValidVram(gpu) || gpu!.FreeMib < vram)
                return ActionResult.Fail(SwitchExitCode.LowVram, $"显存余量不足或未知，要求 {vram} MiB。");
        }
        return null;
    }

    private ActionResult RunPreflightReport(
        ProfileRegistry reg,
        ResolvedProfile resolved,
        int port,
        int timeoutSec,
        double needRamGib,
        int needVramMib,
        SwitchOptions opt,
        Action<string>? log)
    {
        var entry = resolved.Entry;
        string mode = opt.DryRun ? "DRY-RUN" : "CHECK";

        var mem = _sys.GetMemoryInfo();
        VramInfo? vram = needVramMib > 0 && !opt.SkipVram ? _probe.QueryNvidiaSmiVram() : null;
        int ownerPid = _sys.GetPortOwnerPid(port);
        ProcessSummary? listener = ownerPid > 0 ? _sys.GetProcessInfo(ownerPid) : null;
        bool isManaged = listener != null && IsManagedStrataProcess(listener, reg);

        // M5: every blocking item carries the SwitchExitCode the caller must return.
        var blockers = new List<(SwitchExitCode Code, string Text)>();
        if ((listener == null && _ports.IsListening(port)) || (isManaged && !CanStopListener(port, ownerPid)))
            blockers.Add((SwitchExitCode.PortForeign, "端口归属或空闲状态无法确认，不可切换 (退出码 3)"));
        var conflict = LaunchGuard.CheckComfy(_paths, _sys, _probe);
        if (conflict != null) blockers.Add(((SwitchExitCode)conflict.ExitCode, conflict.Message));
        var memory = LaunchGuard.CheckMemory(mem, needRamGib, entry.MinCommitAvailableGib ?? needRamGib);
        if (memory != null) blockers.Add(((SwitchExitCode)memory.ExitCode, memory.Message));
        if (needVramMib > 0 && !opt.SkipVram)
        {
            if (vram == null || !LaunchGuard.ValidVram(vram))
                blockers.Add((SwitchExitCode.LowVram, $"nvidia-smi 不可用，无法验证门槛 {needVramMib} MiB (退出码 {(int)SwitchExitCode.LowVram})"));
            else if (vram.FreeMib < needVramMib)
                blockers.Add((SwitchExitCode.LowVram, $"空闲 VRAM {vram.FreeMib:0} MiB < 门槛 {needVramMib} MiB (退出码 {(int)SwitchExitCode.LowVram})"));
        }
        if (listener != null && !isManaged)
            blockers.Add((SwitchExitCode.PortForeign, $"端口 {port} 被外部进程占用 pid={listener.Pid} ({listener.Name}) (退出码 {(int)SwitchExitCode.PortForeign})"));

        log?.Invoke($"== {mode} 预检报告（不写锁、不启停进程、不改文件） ==");
        log?.Invoke($"  profile       : {entry.Id} ({entry.Label})  purpose={entry.Purpose}");
        log?.Invoke($"  profile_file  : {entry.ProfileFile}");
        log?.Invoke($"  control_dir   : {resolved.ControlDir} (control={resolved.ControlExists})");
        log?.Invoke($"  exe           : {resolved.Config?.Exe} (exists={resolved.ExeExists})");
        log?.Invoke($"  tokenizer     : {resolved.Config?.Tokenizer ?? "(none)"} (exists={resolved.TokenizerExists})");
        log?.Invoke($"  cwd           : {ResolveLaunchCwd(resolved)}");
        log?.Invoke($"  serve_log     : {(string.IsNullOrWhiteSpace(resolved.Config?.Log) ? $"自动 logs\\serve-{entry.Id}-<stamp>.out" : resolved.Config!.Log!)}");
        if (!string.IsNullOrWhiteSpace(entry.Notes))
            log?.Invoke($"  notes         : {entry.Notes}");
        log?.Invoke($"  model / ctx   : {resolved.ModelName}  ctx={resolved.MaxContext}  port={port}  timeout={timeoutSec}s");
        log?.Invoke($"  RAM           : 可用 {mem.AvailableGib:0.00} GiB / 门槛 {needRamGib:0.0} GiB -> {(mem.AvailableGib >= needRamGib ? "PASS" : "WARN")}");
        log?.Invoke($"  commit        : 可用 {mem.CommitAvailableGib:0.00} GiB / 门槛 {entry.MinCommitAvailableGib ?? needRamGib:0.0} GiB");

        if (needVramMib > 0)
        {
            if (opt.SkipVram)
                log?.Invoke($"  VRAM          : --skip-vram 已设置，跳过门槛 {needVramMib} MiB");
            else if (vram != null)
                log?.Invoke($"  VRAM          : 空闲 {vram.FreeMib:0} MiB / 门槛 {needVramMib} MiB -> {(vram.FreeMib >= needVramMib ? "PASS" : "WARN")}");
            else
                log?.Invoke($"  VRAM          : nvidia-smi 不可用 -> 无法验证门槛 {needVramMib} MiB (退出码 {(int)SwitchExitCode.LowVram}) -> FAIL");
        }
        else if (opt.SkipVram)
        {
            log?.Invoke("  VRAM          : --skip-vram 已设置（本 profile 无 VRAM 门槛）");
        }

        if (listener == null)
            log?.Invoke($"  端口 {port}      : 空闲");
        else
            log?.Invoke($"  端口 {port}      : pid={listener.Pid} ({listener.Name}) managed={isManaged} -> {(isManaged ? "将按进程树停止" : "REFUSE 外部进程")}");

        log?.Invoke("  计划步骤:");
        log?.Invoke($"    1. 获取锁 {_paths.LockPath}");
        log?.Invoke(listener == null
            ? $"    2. 端口 {port} 空闲，跳过停旧"
            : $"    2. 停止端口 {port} 上的托管 serve (pid={listener.Pid}) 并等待释放");
        log?.Invoke($"    3. RAM 门禁 (>= {needRamGib:0.0} GiB)" +
                     (needVramMib > 0
                         ? (opt.SkipVram ? " + VRAM 门禁已跳过 (--skip-vram)" : $" + VRAM 门禁 (>= {needVramMib} MiB)")
                         : ""));
        // 与真正启动共用同一套参数构造：预检打印的命令不会和 ServeLaunch 再次漂移。
        string readyFilePlan = BuildReadyFilePath(_paths.LogDir, "<stamp>");
        string serveArgsPlan = BuildServeArgs(resolved, entry.ProfileFile, port, readyFilePlan);
        log?.Invoke($"    4. 启动: {Win32SystemOps.QuoteArgument(resolved.ControlPythonPath)} {serveArgsPlan}");
        log?.Invoke($"    5. 轮询就绪 (预算 {timeoutSec}s) -> 校验 model={resolved.ModelName}，期望 ctx={resolved.MaxContext}（无实测值则标记未验证）");
        log?.Invoke(opt.SkipLiveness
            ? "    6. 跳过探活 (--skip-liveness)"
            : "    6. 发送短探活请求验证生成");
        log?.Invoke("    7. 更新 active.json 和 last-success.json 并轮转日志");
        if (opt.RollbackOnFailure)
            log?.Invoke("    8. 失败时仅尝试恢复本次实际停止且已确认归属的旧配置");

        string detail;
        if (blockers.Count > 0)
        {
            detail = string.Join("；", blockers.Select(b => b.Text));
            log?.Invoke($"  运行时预检警告: {detail}");
        }
        else
        {
            detail = "所有静态与运行时门禁均满足";
            log?.Invoke($"  运行时预检结论: PASS ({detail})");
        }

        string msg = blockers.Count > 0
            ? $"{mode} 静态校验通过，但存在运行时阻塞项: {detail}"
            : $"{mode} 预检通过 ({entry.Id} -> {resolved.ModelName}, ctx={resolved.MaxContext}, :{port})";

        if (blockers.Count == 0)
            return ActionResult.Success(msg, detail);

        // M5: --check 以首个阻塞项的退出码失败；--dry-run 只是演练，阻塞项照常打印但不致命。
        if (!opt.DryRun)
            return ActionResult.Fail(blockers[0].Code, msg, detail);

        return ActionResult.Success($"DRY-RUN 可执行，但运行时会被阻塞：{detail}", detail);
    }
}
