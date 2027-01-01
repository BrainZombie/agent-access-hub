using StrataOps.Core;
internal static class Module
{
    // The per-PID negative cache lives across refreshes while the dashboard is open.
    static readonly ComfyController detector=new(OpsPaths.Default);
    public static Task<Reading> Sample()
    {
        var s=detector.GetStatus();
        var points=s.Instances.Select(p=>$"PID {p.Pid}  ·  端口 {p.Port}"+(p.Pid==s.Pid?"  ·  "+s.Summary:"")).ToList();
        points.Add("仅观察本机实例。外部脚本和随机端口按本机进程与监听端口交叉核对。");
        string mode=s.ReadOnly?"只读监测":"本机托管 · 面板只读";
        string port=$"端口 {s.Port}";
        Reading data = !s.Detected && !s.PortOpen && s.Pid<=0
            ? new("idle","未运行","等待 ComfyUI 实例","自动发现临时进程和随机端口",points.ToArray())
            : !s.Detected ? new("warning","端口占用",port+" 未确认服务","没有认定为 ComfyUI",points.ToArray())
            : new(!s.PortOpen ? "busy" : s.Remaining==null ? "warning":s.Remaining>0?"busy":"ok",
                !s.PortOpen?"启动中":s.Remaining==null?"队列未知":s.Remaining>0?"处理中":"空闲",
                $"{s.InstanceCount} 个实例  ·  {port}  ·  PID {s.Pid}",
                (s.Remaining!=null?$"队列 {s.Remaining} 项  ·  ":"")+mode,points.ToArray());
        return Task.FromResult(data);
    }
}
