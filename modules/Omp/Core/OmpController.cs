using System;

namespace StrataOps.Core;

public sealed partial class OmpController
{
    public const int DefaultPort = 8560;

    private const int StatusCommandTimeoutMs = 15000;
    private const int ReadinessProbeTimeoutMs = 2000;
    private const long StatusCacheTtlMs = 5000;
    private const int StopCommandTimeoutMs = 15000;
    private const int RestartDrainBudgetMs = 20000;
    private const int RestartDrainStepMs = 500;

    // host 只有写出新的 host-endpoint.json 才算 IPC 起来；等不到就说明 host 启动失败
    // （典型是 "写 tmp → 原子改名" 撞上旧实例残留的句柄，得到 EPERM 后直接放弃）。
    private const int HostEndpointRefreshTimeoutMs = 20000;

    // QueryFullProcessImageNameW 的缓冲区单位是 WCHAR；NT 路径上限 32767 个字符。
    private const uint QueryImagePathBufferChars = 32768;

    private readonly OpsPaths _paths;
    private readonly ISystemOps _sys;
    private readonly IProbeClient _probe;
    private readonly string? _hostEndpointPath;

    private readonly object _statusGate = new();
    private OmpStatusInfo? _cachedStatus;
    private long _cachedStatusTick;

    public OmpController(
        OpsPaths paths,
        ISystemOps? sys = null,
        IProbeClient? probe = null,
        string? hostEndpointPath = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _sys = sys ?? Win32SystemOps.Instance;
        _probe = probe ?? HttpProbeClient.Instance;
        _hostEndpointPath = hostEndpointPath;
    }

    public OmpStatusInfo GetStatus() => GetStatusCore();

    public static OmpStatusInfo ParseStatusJson(string json, bool portOpen, int pid)
        => ParseStatusJsonCore(json, portOpen, pid);

    public ActionResult Start(Action<string>? log = null, int portTimeoutMs = 90000, int runtimeTimeoutMs = 120000)
        => StartCore(log, portTimeoutMs, runtimeTimeoutMs);

    public ActionResult Stop(Action<string>? log = null, int timeoutMs = 15000)
        => StopCore(log, timeoutMs, out _);

    public ActionResult Restart(Action<string>? log = null)
        => RestartCore(log);
}
