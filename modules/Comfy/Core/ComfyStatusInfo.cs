namespace StrataOps.Core;

public sealed class ComfyStatusInfo
{
    public int Port { get; set; } = 8188;
    public bool PortOpen { get; set; }
    public int Pid { get; set; }
    public bool IsManagedComfy { get; set; }
    public int? Remaining { get; set; }
    public (int Pid, int Port)[] Instances { get; set; } = [];
    public (int Pid, int Port, int? Remaining)[] Queues { get; set; } = [];
    public int InstanceCount => Instances.Length;
    public bool Detected => InstanceCount > 0;
    public bool ReadOnly => InstanceCount != 1 || Port != ComfyController.DefaultPort ||
        !IsManagedComfy || !PortOpen || Remaining is null or < 0;
    public string Summary => !PortOpen ? (Pid > 0 ? "进程已启动 · 未监听" : "未运行")
        : Remaining is > 0 ? $"未完成 {Remaining} 项"
        : Remaining == 0 ? "空闲"
        : Detected ? "已监听 · 队列未知" : "端口占用 · 未确认";
    public ProcessSummary? Listener { get; set; }
}
