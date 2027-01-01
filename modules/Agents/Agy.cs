internal static class Module
{
    public static Task<Reading> Sample()
    {
        int desktop = Local.Count("Antigravity"), cli = Local.Count("agy");
        bool running = desktop + cli > 0;
        return Task.FromResult(new Reading(running ? "ok" : "idle", running ? "运行中" : "未运行",
            $"桌面进程 {desktop}  ·  agy {cli}", "仅统计当前登录会话的进程名",
            ["桌面进程数包含辅助进程。没有进程时无法判断是否安装。",
             "不读取目录、进程参数、配置、凭据、日志或接口。"]));
    }
}
