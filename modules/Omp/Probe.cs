using StrataOps.Core;

internal static class Module
{
    public static Task<Reading> Sample()
    {
        var paths = OpsPaths.Default;
        var s = new OmpController(paths).GetStatus();
        string port = "端口 " + OmpController.DefaultPort;
        if (s.Pid > 0) port += $"  ·  PID {s.Pid}";
        bool known = !string.IsNullOrWhiteSpace(s.RuntimeStatus) && s.Pid > 0;
        bool blocked = !string.IsNullOrWhiteSpace(s.RestartBlocker);
        Reading data = !s.PortOpen
            ? new("idle", "未运行", "没有活动的 OMP 服务", port, ["此处只读取运行状态，不启动 OMP。"])
            : !known
            ? new("warning", "未确认", "端口已监听，OMP 身份或运行时未确认", port, ["只读，请检查主机目录、进程权限和接口版本。"])
            : !s.BusyKnown
            ? new("warning", "待适配", "OMP 忙闲状态未知", port + "  ·  只读", ["缺少可确认的 busy 字段，已限制管理操作。"])
            : new(s.Busy ? "busy" : s.CanControl ? "ok" : "warning", s.Busy ? "处理中" : s.CanControl ? "在线" : "受限",
                "运行时  ·  " + LogManager.MaskSecrets(s.RuntimeStatus!), port,
                [s.Activity, blocked ? "主机报告重启阻止项" : "未报告重启限制"]);
        return Task.FromResult(data with { readiness = new(
            paths.OmpHostInstalled ? Signal.Yes("已找到本机服务入口") :
                File.Exists(paths.OmpDesktopExe) ? Signal.Part("找到桌面端，未确认主机入口") : Signal.Unknown("未确认本机安装"),
            Signal.Unknown("未读取模型或账号配置"), Signal.NA("本机状态检查不要求账号登录"),
            s.PortOpen && known && s.BusyKnown ? Signal.Yes("运行状态与忙闲可读，未验证模型请求") : Signal.Unknown("未确认运行状态")) });
    }
}
