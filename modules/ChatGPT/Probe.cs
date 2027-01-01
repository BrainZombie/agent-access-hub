using AdminLauncher;

internal static class Module
{
    public static Task<Reading> Sample()
    {
        var report = Inspection.Read();
        var status = report.Summary;
        string integrity = report.Trusted ? "" : "  ·  启动助手校验失败，已禁用管理操作";
        return Task.FromResult(new Reading(
            report.Trusted ? status.State : "warning", status.Title, status.Primary,
            status.Secondary + integrity, [..status.Details, "CUA 兼容监控  ·  " + report.Guard]));
    }
}
