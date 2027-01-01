using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class OmpController
{
    private ActionResult StartCore(Action<string>? log, int portTimeoutMs, int runtimeTimeoutMs)
    {
        if (_probe.IsPortOpen(DefaultPort))
            return string.IsNullOrWhiteSpace(GetStatus().RuntimeStatus)
                ? ActionResult.Fail(SwitchExitCode.PortForeign, $"端口 :{DefaultPort} 已占用，未确认 OMP Studio。")
                : ActionResult.Success($"omp-studio 已在 :{DefaultPort} 运行，跳过启动");

        InvalidateStatusCache();

        if (string.IsNullOrWhiteSpace(_paths.OmpDesktopExe) || !File.Exists(_paths.OmpDesktopExe))
        {
            return ActionResult.Fail(
                SwitchExitCode.Error,
                $"OMP Studio 桌面端可执行文件不存在: {_paths.OmpDesktopExe}");
        }

        bool endpointExisted = File.Exists(HostEndpointPath);
        DateTime endpointBeforeUtc = endpointExisted ? HostEndpointWriteTimeUtc() : DateTime.MinValue;

        // Inherit the user's environment without injecting proxy settings or credentials.
        var envOverrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["ELECTRON_RUN_AS_NODE"] = null
        };
        string workingDir = Path.GetDirectoryName(_paths.OmpDesktopExe) ?? _paths.OmpStudioDir;
        log?.Invoke("启动 OMP Studio 桌面端…");

        try
        {
            _sys.LaunchDetachedProcess(new DetachedLaunchRequest
            {
                FileName = _paths.OmpDesktopExe,
                Arguments = "",
                WorkingDirectory = workingDir,
                EnvironmentOverrides = envOverrides,
                BreakawayFromJob = true,
                CreateNoWindow = false,
                UseShellWindow = true
            });
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(SwitchExitCode.Error, $"启动 OMP Studio 失败: {ex.Message}");
        }

        var portSw = Stopwatch.StartNew();
        bool portOpened = _probe.IsPortOpen(DefaultPort);
        bool endpointStalled = false;
        while (!portOpened && portSw.ElapsedMilliseconds < portTimeoutMs)
        {
            Thread.Sleep(250);
            portOpened = _probe.IsPortOpen(DefaultPort);

            // host 写不出 endpoint 时端口永远不会开：提前按失败返回，不必等满 portTimeoutMs。
            if (!portOpened &&
                endpointExisted &&
                portSw.ElapsedMilliseconds >= HostEndpointRefreshTimeoutMs &&
                HostEndpointWriteTimeUtc() <= endpointBeforeUtc)
            {
                endpointStalled = true;
                break;
            }
        }

        if (!portOpened)
        {
            if (endpointStalled)
            {
                string stalledMessage =
                    $"host 未写入新的 host-endpoint.json（{HostEndpointRefreshTimeoutMs / 1000}s 内 mtime 未变化），Host IPC 未就绪";
                log?.Invoke(stalledMessage);
                return ActionResult.Fail(SwitchExitCode.StartTimeout, stalledMessage);
            }

            return ActionResult.Fail(
                SwitchExitCode.Error,
                $"omp-studio 启动超时（{portTimeoutMs / 1000.0:0.#}s 内 :{DefaultPort} 未监听）");
        }

        // 端口通不等于 host 起来：host 起来时一定会重写 host-endpoint.json。
        // 等不到刷新就说明 host 在写 endpoint 时失败了（典型是旧实例句柄导致的 rename EPERM）。
        if (endpointExisted)
        {
            var endpointSw = Stopwatch.StartNew();
            bool endpointRefreshed = false;
            while (endpointSw.ElapsedMilliseconds < HostEndpointRefreshTimeoutMs)
            {
                if (HostEndpointWriteTimeUtc() > endpointBeforeUtc)
                {
                    endpointRefreshed = true;
                    break;
                }

                Thread.Sleep(200);
            }

            if (!endpointRefreshed)
            {
                string message =
                    $"host 未写入新的 host-endpoint.json（{HostEndpointRefreshTimeoutMs / 1000}s 内 mtime 未变化），Host IPC 未就绪";
                log?.Invoke(message);
                return ActionResult.Fail(SwitchExitCode.StartTimeout, message);
            }

            log?.Invoke($"host-endpoint.json 已刷新（{endpointSw.Elapsed.TotalSeconds:F1} 秒）");
        }

        if (!_paths.OmpHostInstalled)
            return ActionResult.Fail(SwitchExitCode.Error, "桌面端已启动，未配置 OMP 主机目录，无法确认运行时状态。");
        log?.Invoke($"web 宿主已在 :{DefaultPort}，等待 runtime 就绪…");
        var rtSw = Stopwatch.StartNew();
        string? lastState = null;

        while (true)
        {
            // 就绪探测走短超时，不继承 status 命令的 15 秒上限。
            var st = QueryStatus(ReadinessProbeTimeoutMs);
            if (!string.IsNullOrEmpty(st.RuntimeStatus) &&
                !string.Equals(st.RuntimeStatus, lastState, StringComparison.Ordinal))
            {
                lastState = st.RuntimeStatus;
                log?.Invoke("runtime 状态：" + lastState);
            }

            if (string.Equals(st.RuntimeStatus, "ready", StringComparison.OrdinalIgnoreCase))
            {
                log?.Invoke($"runtime ready（{rtSw.Elapsed.TotalSeconds:F1} 秒）");
                return ActionResult.Success($"omp-studio 已就绪 :{DefaultPort} (runtime ready, {rtSw.Elapsed.TotalSeconds:F1}s)");
            }

            if (rtSw.ElapsedMilliseconds >= runtimeTimeoutMs)
                break;

            int remaining = (int)Math.Max(0, runtimeTimeoutMs - rtSw.ElapsedMilliseconds);
            Thread.Sleep(Math.Min(2000, remaining));
        }

        string detail = !string.IsNullOrEmpty(lastState)
            ? $"runtime 超时，最后状态: {lastState}"
            : "runtime 超时，status 无响应";
        log?.Invoke(detail);

        bool stillOpen = _probe.IsPortOpen(DefaultPort);
        return stillOpen
            ? ActionResult.Fail(SwitchExitCode.StartTimeout, $"端口 :{DefaultPort} 已监听，运行时未就绪", detail)
            : ActionResult.Fail(SwitchExitCode.Error, $"omp-studio 启动异常（:{DefaultPort} 已断开，{detail}）", detail);
    }

    private ActionResult StopCore(Action<string>? log, int timeoutMs, out List<int> stoppedPids)
    {
        stoppedPids = new List<int>();
        InvalidateStatusCache();

        bool portOpen = _probe.IsPortOpen(DefaultPort);
        int pid = portOpen ? _sys.GetPortOwnerPid(DefaultPort) : 0;

        if (portOpen)
        {
            if (!IsLocalStudio(pid))
                return ActionResult.Fail(SwitchExitCode.PortForeign, "无法确认 OMP Studio 端口归属，未停止。");
            var status = QueryStatus(ReadinessProbeTimeoutMs);
            if (status.Pid != pid || !status.CanControl)
                return ActionResult.Fail(SwitchExitCode.Error, "OMP Studio 忙碌、接口未确认或禁止重启，未停止。");
            if (_sys.GetPortOwnerPid(DefaultPort) != pid)
                return ActionResult.Fail(SwitchExitCode.PortForeign, "OMP Studio 端口归属已变化，未停止。");
            log?.Invoke($"停止 omp-studio（端口 {DefaultPort}，pid={pid}）");

            try
            {
                var result = RunHostCommandDetailed("stop", StopCommandTimeoutMs);
                if (result.TimedOut || result.ExitCode != 0)
                    return ActionResult.Fail(SwitchExitCode.Error, "OMP 主机拒绝停止、超时或接口变化。已取消，不强制结束。");
                stoppedPids.Add(pid);
            }
            catch (Exception ex)
            {
                return ActionResult.Fail(SwitchExitCode.Error, "OMP 停止请求失败 · " + ex.GetType().Name);
            }
        }

        if (!portOpen)
            return ActionResult.Success($"omp-studio 未运行 (:{DefaultPort} 无监听)");

        var sw = Stopwatch.StartNew();
        while (_probe.IsPortOpen(DefaultPort) && sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(200);
        }

        bool closed = !_probe.IsPortOpen(DefaultPort);
        return closed
            ? ActionResult.Success($"omp-studio 已停止 (:{DefaultPort})")
            : ActionResult.Fail(SwitchExitCode.Error, $"omp-studio 仍在监听 :{DefaultPort}");
    }

    private ActionResult RestartCore(Action<string>? log)
    {
        if (!File.Exists(_paths.OmpDesktopExe) || !_paths.OmpHostInstalled)
            return ActionResult.Fail(SwitchExitCode.Error, "请先配置 OMP Studio 桌面端和主机目录，未执行重启。");
        var stop = StopCore(log, timeoutMs: 15000, out List<int> stoppedPids);
        log?.Invoke(stop.Message);

        // 停止失败（端口仍在监听、被其他进程占用）时绝不启动：否则会在旧实例仍持有会话时
        // 拉起新实例，触发 "Session is already owned by another Worker"。
        if (!stop.Ok)
            return stop;

        if (!DrainStoppedProcesses(stoppedPids))
            return ActionResult.Fail(SwitchExitCode.Error, "旧 OMP 主机或端点尚未释放，已取消重启。");
        return Start(log);
    }
}
