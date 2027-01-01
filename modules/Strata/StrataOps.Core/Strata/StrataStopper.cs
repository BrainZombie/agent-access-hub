using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    /// <summary>
    /// Stops the Strata serve that owns <paramref name="port"/>.
    /// </summary>
    /// <remarks>
    /// H1: scope is the port owner's process tree plus any other managed listener on that same port.
    /// A free port performs no kill at all. The stop shares the switch lock and refuses with
    /// <see cref="SwitchExitCode.LockHeld"/> instead of trampling a concurrent switch.
    /// </remarks>
    public ActionResult Stop(int port = 8080, Action<string>? log = null,
        int? expectedPid = null, string? expectedStarted = null)
    {
        // Reject an impossible port before loading state, taking the lock or touching any process.
        if (!PortRules.IsValid(port))
        {
            return ActionResult.Fail(
                SwitchExitCode.BadProfile,
                $"端口 {port} 无效（有效范围 {PortRules.Min}..{PortRules.Max}）",
                "未执行任何停止或状态清理。");
        }

        using var guard = LaunchGuard.TryEnter();
        if (guard == null)
            return ActionResult.Fail(SwitchExitCode.LockHeld, "另一个服务操作或专用协作正在进行。");
        if (LaunchGuard.CheckManualOperation(_paths, strataManagesLock: true) is { } blocked) return blocked;
        ProfileRegistry reg;
        try
        {
            reg = _store.LoadRegistry();
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(SwitchExitCode.BadProfile, "无法验证档位清单，未停止服务。", ex.GetType().Name);
        }

        var lockFailure = AcquireSwitchLock(new SwitchOptions(), (_, message) => log?.Invoke(message));
        if (lockFailure != null)
        {
            return lockFailure;
        }

        try
        {
            List<int> listenerPids = CollectListenerPids(port);
            bool listening = listenerPids.Count > 0 || _ports.IsListening(port);

            if (!listening)
            {
                log?.Invoke($"端口 {port} 无监听进程，未执行任何查杀");
                var idleFailure = InvalidateActiveAfterStop(port, $"Strata 未运行 (:{port} 无监听)");
                if (idleFailure != null)
                {
                    return idleFailure;
                }
                return ActionResult.Success($"Strata 未运行 (:{port} 无监听)");
            }

            if (listenerPids.Count == 0)
            {
                return ActionResult.Fail(
                    SwitchExitCode.PortForeign,
                    $"端口 {port} 正在监听，但无法从 TCP 表确定占用进程",
                    "拒绝盲杀。请用 netstat -ano 定位后手动处理。");
            }

            ActiveState? active = null;
            try
            {
                active = _store.ReadActiveState();
            }
            catch
            {
            }

            var managed = new List<ProcessSummary>(listenerPids.Count);
            foreach (int pid in listenerPids)
            {
                var proc = _sys.GetProcessInfo(pid);
                if (!IsManagedStrataProcess(proc, reg))
                {
                    if (LooksLikeElevationMismatch(proc, active))
                    {
                        return ActionResult.Fail(
                            SwitchExitCode.PortForeign,
                            $"端口 {port} 的 Strata 进程以管理员权限运行 (pid={pid}, name={proc?.Name ?? "?"})",
                            "当前非管理员面板/终端无权读取或停止高权限进程；请改用管理员权限执行 llm stop，或用普通权限重启 Strata。");
                    }

                    return ActionResult.Fail(
                        SwitchExitCode.PortForeign,
                        $"端口 {port} 被非本注册表管理的进程占用 (pid={pid}, name={proc?.Name ?? "?"})",
                        "拒绝盲杀外来进程。");
                }

                if (!CanStopListener(port, pid))
                    return ActionResult.Fail(SwitchExitCode.PortForeign, "引擎忙碌、归属变化或接口不兼容，未停止。");
                managed.Add(proc!);
            }

            foreach (var proc in managed)
            {
                log?.Invoke($"停止 Strata（端口 {port}，pid={proc.Pid}）");
                if (LaunchGuard.CheckManualOperation(_paths, strataManagesLock: true) is { } changed) return changed;
                if (!CanStopListener(port, proc.Pid) ||
                    (expectedPid.HasValue && proc.Pid != expectedPid) ||
                    (expectedStarted != null && (expectedStarted.Length == 0 || ProcessStartTimes.Read(proc.Pid) != expectedStarted)))
                    return ActionResult.Fail(SwitchExitCode.PortForeign, "Strata 忙闲状态或端口归属发生变化，未停止。");
                _sys.KillProcessTree(proc.Pid, log);
            }

            if (WaitForPortClosed(port, 15000, 250))
            {
                var stoppedFailure = InvalidateActiveAfterStop(port, $"Strata 已停止 (:{port})");
                if (stoppedFailure != null)
                {
                    return stoppedFailure;
                }
                return ActionResult.Success($"Strata 已停止 (:{port})");
            }

            return ActionResult.Fail(SwitchExitCode.Error, $"Strata 仍在监听 :{port}");
        }
        finally
        {
            ReleaseSwitchLock();
        }
    }

    /// <summary>
    /// The port is confirmed idle (either it never listened or the owned listener is gone).
    /// Removes the matching active.json; an IO failure is reported, never folded into success.
    /// </summary>
    private ActionResult? InvalidateActiveAfterStop(int port, string outcome)
    {
        try
        {
            _store.InvalidateActive(port);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ActionResult.Fail(
                SwitchExitCode.Error,
                $"{outcome}，但清理 active.json 失败: {ex.Message}",
                $"请检查 {_paths.StateDir} 的写入权限；运行状态尚未更新。");
        }
    }

    /// <summary>
    /// All pids the TCP table reports as listening on <paramref name="port"/> (IPv4 + IPv6).
    /// </summary>
    private List<int> CollectListenerPids(int port)
    {
        var pids = new List<int>();

        int ownerPid = _sys.GetPortOwnerPid(port);
        if (ownerPid > 0)
        {
            pids.Add(ownerPid);
        }

        try
        {
            foreach (var kv in _sys.GetListeningTcpPorts())
            {
                if (kv.Key == port && kv.Value > 0 && !pids.Contains(kv.Value))
                {
                    pids.Add(kv.Value);
                }
            }
        }
        catch
        {
            // Port table unavailable: the owner lookup above decides.
        }

        return pids;
    }
}
