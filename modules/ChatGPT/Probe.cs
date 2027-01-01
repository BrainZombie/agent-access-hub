using AdminLauncher;

internal static class Module
{
    // The dashboard and the embedded pane use the same read-only two-sample check.
    // The probe never invokes the helper, even when the host is already elevated.
    public static Task<Reading> Sample()
    {
        var report = Inspection.Read();
        if (!report.Trusted) throw new ProbeFault("随附的 ChatGPT 启动助手缺失或验证失败");
        var state = report.Result.State;
        var code = report.Result.Code;
        string message = code switch {
            Status.Verified => "桌面端与 Codex 后端已提权",
            Status.Standard => "检测到普通权限进程",
            Status.NotRunning => "未检测到 ChatGPT 桌面端",
            Status.Missing => "未安装支持的 ChatGPT 商店包",
            Status.Untrusted => "无法离线验证商店来源、路径或签名",
            Status.Unsupported => "桌面包暂不可用或版本不支持",
            Status.UserMismatch => "无法确认与桌面账户一致",
            Status.IdentityMismatch => "桌面端包身份缺失或不匹配",
            _ => "暂时无法确认权限或身份"
        };
        string identity = state.Identity switch {
            DesktopIdentity.Verified => "MSIX 身份匹配",
            DesktopIdentity.Mismatch => "MSIX 身份不匹配",
            DesktopIdentity.None => "无包身份",
            _ => "未确认包身份"
        };
        bool idle = code is Status.NotRunning or Status.Missing;
        string policy = report.Policy switch {
            UacSetting.Disabled => "系统策略配置为关闭 UAC",
            UacSetting.SilentAdmins => "管理员提权免提示",
            UacSetting.PromptPolicy => "已配置 UAC 提示策略",
            _ => "无法读取 UAC 策略"
        };
        return Task.FromResult(new Reading(
            code == Status.Verified ? "ok" : idle ? "idle" : "warning",
            code == Status.Verified ? "已验证" : code == Status.Missing ? "未安装" : idle ? "未运行" : "待核实",
            message, identity + "  ·  " + policy,
            ["只读检查，未启动应用或请求提权。", "CUA 兼容监控  ·  " + report.Guard]));
    }
}
