using AdminLauncher;

internal static class Module
{
    public static Task<Reading> Sample()
    {
        var report = Inspection.Read();
        var status = report.Summary;
        string integrity = report.Trusted ? "" : "  ·  启动组件校验失败，已禁用管理操作";
        bool config=report.Profile!=null && Local.IsLocal(report.Profile) && File.Exists(Path.Combine(report.Profile,"config.toml"));
        var stages=new Readiness(
            report.Package!=null ? Signal.Yes("已验证桌面包和程序签名") :
                report.Result.Code==Status.Missing?Signal.No("当前用户未注册桌面包"):Signal.Unknown("桌面包无法核实"),
            config ? Signal.Part("发现 Codex 配置文件，未解析凭据或校验路由") : Signal.Unknown("未见 Codex 配置，可使用默认值"),
            Signal.Unknown("独立 Codex CLI 可手动检查，桌面账号单独判断"),
            status.Links?.Any(link=>link.Role=="app-server")==true ? Signal.Part("已定位桌面后端，未验证模型请求") : Readiness.NotTested);
        return Task.FromResult(new Reading(
            report.Trusted ? status.State : "warning", status.Title, status.Primary,
            status.Secondary + integrity, [..status.Details, "CUA 兼容监控  ·  " + report.Guard]){readiness=stages});
    }
}
