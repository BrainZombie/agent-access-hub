internal static class Module
{
    public static Task<Reading> Sample()
    {
        int desktop = Local.Count("Antigravity"), cli = Local.Count("agy");
        bool running = desktop + cli > 0;
        return Task.FromResult(new Reading(running ? "ok" : "idle", running ? "运行中" : "未运行",
            $"桌面进程 {desktop}  ·  agy {cli}", "仅统计当前登录会话的进程名",
            ["桌面进程数包含辅助进程。没有进程时无法判断是否安装。",
             "不读取目录、进程参数、配置、凭据、日志或接口。"]){
                readiness=new(running?Signal.Part("仅见同名进程"):Signal.Unknown("未运行不能推断未安装"),
                    Signal.Unknown("仅计数，未检查配置"),Signal.Unknown("仅计数，未检查账户"),Signal.Unknown("仅计数，未调用接口"))});
    }
}
