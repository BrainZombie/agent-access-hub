using StrataOps.Core;
internal static class Module
{
    public static Task<Reading> Sample()
    {
        var s=new OmpController(OpsPaths.Default).GetStatus();
        string port="端口 "+OmpController.DefaultPort;
        Reading data=!s.PortOpen?new("idle","未运行","没有活动的 OMP 服务",port,["此处只读取运行状态，不启动 OMP。"])
            : !s.BusyKnown && s.RuntimeStatus!=null ? new("warning","待适配","OMP 忙闲状态未知",port+"  ·  只读",["缺少可确认的 busy 字段，已限制管理操作。"])
            : new(s.RuntimeStatus==null?"warning":s.Busy?"busy":s.CanControl?"ok":"warning",s.RuntimeStatus==null?"未确认":s.Busy?"处理中":"在线",
                "运行时  ·  "+(s.RuntimeStatus??"未知"),$"{port}  ·  PID {s.Pid}",
                [s.Activity,s.RestartBlocker==null?"未报告重启限制":"当前不宜重启"]);
        return Task.FromResult(data);
    }
}
