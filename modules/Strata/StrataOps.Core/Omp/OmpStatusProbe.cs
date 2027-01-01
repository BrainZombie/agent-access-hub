using System;
using System.IO;
using System.Text.Json;

namespace StrataOps.Core;

public sealed partial class OmpController
{
    // 端口未监听时立即返回，绝不 spawn node.exe / cmd.exe（面板每 3 秒轮询一次）；
    // 端口监听时把解析结果缓存约 5 秒，避免每次轮询都拉起宿主进程。
    private OmpStatusInfo GetStatusCore()
    {
        if (!_probe.IsPortOpen(DefaultPort))
        {
            InvalidateStatusCache();
            return new OmpStatusInfo { PortOpen = false, Pid = 0, RawOutput = "" };
        }

        int pid = _sys.GetPortOwnerPid(DefaultPort);

        lock (_statusGate)
        {
            if (_cachedStatus != null && _cachedStatus.Pid == pid && Environment.TickCount64 - _cachedStatusTick < StatusCacheTtlMs)
            {
                return CopyStatus(_cachedStatus, pid);
            }
        }

        OmpStatusInfo fresh = QueryStatus(StatusCommandTimeoutMs);
        lock (_statusGate)
        {
            _cachedStatus = fresh;
            _cachedStatusTick = Environment.TickCount64;
        }

        return CopyStatus(fresh, pid);
    }

    private static OmpStatusInfo ParseStatusJsonCore(string json, bool portOpen, int pid)
    {
        var info = new OmpStatusInfo
        {
            PortOpen = portOpen,
            Pid = pid,
            RawOutput = json
        };

        if (string.IsNullOrWhiteSpace(json))
            return info;

        // 用花括号深度扫描找出第一个完整的 JSON 对象；字符串字面量内的 {} 不计入深度。
        int searchFrom = 0;
        while (searchFrom < json.Length)
        {
            int open = json.IndexOf('{', searchFrom);
            if (open < 0)
                break;

            int close = FindObjectEnd(json, open);
            if (close < 0)
                break;

            string candidate = json.Substring(open, close - open + 1);
            try
            {
                using var doc = JsonDocument.Parse(candidate);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = doc.RootElement;
                    info.Origin = ReadStringProp(root, "origin");
                    info.RuntimeStatus = ReadStringProp(root, "runtimeStatus") ?? ReadStringProp(root, "runtime_status");
                    if (info.RuntimeStatus is string state &&
                        (state.Length > 40 || !state.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
                        info.RuntimeStatus = null;
                    info.BusyKnown = root.TryGetProperty("busy", out var busy) &&
                        busy.ValueKind is JsonValueKind.True or JsonValueKind.False;
                    info.Busy = info.BusyKnown && busy.GetBoolean();
                    info.RestartBlocker = ReadStringProp(root, "restartBlocker") ?? ReadStringProp(root, "restart_blocker");
                    info.Cwd = ReadStringProp(root, "cwd");
                    return info;
                }
            }
            catch (JsonException)
            {
                // 花括号平衡但不是合法 JSON（stdout 噪声），从下一个 '{' 继续找。
            }

            searchFrom = open + 1;
        }

        return info;
    }

    private static int FindObjectEnd(string text, int openBrace)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = openBrace; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    if (depth == 0)
                        return i;
                    if (depth < 0)
                        return -1;
                    break;
            }
        }

        return -1;
    }

    private OmpStatusInfo QueryStatus(int commandTimeoutMs)
    {
        int owner = _sys.GetPortOwnerPid(DefaultPort);
        if (!IsLocalStudio(owner))
            return new OmpStatusInfo { PortOpen = true, Pid = owner, RawOutput = "未确认本机 OMP 归属，已跳过主机查询" };
        CaptureResult capture = RunHostCommandDetailed("status", commandTimeoutMs);
        var status = ParseStatusJson(capture.Text, portOpen: true, pid: _sys.GetPortOwnerPid(DefaultPort));

        // 宿主进程起不来时 ParseStatusJson 只能返回空状态；把退出码/stderr 的失败原因留下来，
        // 避免把“status 根本没跑起来”当成“status 没有输出”。
        if (status.Pid != owner || capture.ExitCode != 0 || capture.TimedOut)
        {
            status.BusyKnown = false;
            status.RuntimeStatus = null;
            status.RawOutput = status.Pid != owner ? "监听进程已经变化" : capture.TimedOut
                ? $"status 超时（{commandTimeoutMs}ms）" : $"status 退出码 {capture.ExitCode}";
        }

        return status;
    }

    private static OmpStatusInfo CopyStatus(OmpStatusInfo source, int pid)
    {
        return new OmpStatusInfo
        {
            PortOpen = source.PortOpen,
            Pid = pid,
            Origin = source.Origin,
            RuntimeStatus = source.RuntimeStatus,
            Busy = source.Busy,
            BusyKnown = source.BusyKnown,
            RestartBlocker = source.RestartBlocker,
            Cwd = source.Cwd,
            RawOutput = source.RawOutput
        };
    }

    private void InvalidateStatusCache()
    {
        lock (_statusGate)
        {
            _cachedStatus = null;
        }
    }

    private CaptureResult RunHostCommandDetailed(string subcommandAndArgs, int timeoutMs = 15000)
    {
        string nodeExe = Path.Combine(_paths.OmpStudioDir, "node", "node.exe");
        string hostMjs = Path.Combine(_paths.OmpStudioDir, "web", "host.mjs");
        if (File.Exists(nodeExe) && File.Exists(hostMjs))
        {
            return _sys.RunCaptureDetailed(nodeExe, $"\"{hostMjs}\" {subcommandAndArgs}", _paths.OmpStudioDir, timeoutMs);
        }

        string script = Path.Combine(_paths.OmpStudioDir, "omp-studio-web.cmd");
        if (!File.Exists(script))
            return new CaptureResult { ExitCode = -1, StdErr = "未配置 OMP Studio 主机目录，无法验证运行状态。" };
        return _sys.RunCaptureDetailed(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /s /c \"\"{script}\" {subcommandAndArgs}\"", _paths.OmpStudioDir, timeoutMs);
    }

    private static string? ReadStringProp(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var prop))
            return null;

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => name.StartsWith("restart", StringComparison.Ordinal) ? "unknown" : null
        };
    }

}
