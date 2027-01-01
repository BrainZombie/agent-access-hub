namespace AIHub.Coordination;

public sealed record Threshold(double? Value, string Source);
public sealed record PlanBudget(Threshold RamGiB, Threshold CommitGiB, Threshold VramMiB);
public sealed record ComfySample(int Pid, int Port, int? Remaining, bool Managed, string? StartedUtc);
public sealed record StrataSample(int Pid, int Port, bool? Loaded, string? Model, int? Context,
    int? InFlight, bool Consistent, bool Managed, string? Profile, string? StartedUtc);

// Only display-safe fields cross the CLI/GUI boundary. No process objects, profile
// arguments, service paths, log tails or raw HTTP bodies are part of a report.
public sealed record PlanReport(string Target, int Port, string? Profile, DateTimeOffset ObservedAt,
    ResourceSample Resources, PlanBudget Budget, StrataSample[] Strata, ComfySample[] Comfy,
    string Decision, string Summary, string[] Reasons, string[] Details)
{
    public bool ReadOnly => true;
}

internal sealed class Observation(string target, ResourceSample resources)
{
    internal string Target => target;
    internal ResourceSample Resources => resources;
    internal DateTimeOffset ObservedAt { get; init; } = DateTimeOffset.UtcNow;
    internal int Port { get; set; }
    internal string? Profile { get; set; }
    internal List<ComfySample> Comfy { get; } = [];
    internal List<StrataSample> Strata { get; } = [];
    internal List<string> Notes { get; } = [];
    internal List<string> Invalid { get; } = [];
    internal List<string> Missing { get; } = [];
    internal List<string> Waiting { get; } = [];
}

public static partial class ResourcePlanner
{
    internal static PlanReport Decide(Observation o, PlanBudget budget)
    {
        var resources = o.Resources;
        List<string> invalid = [.. o.Invalid], unknown = [.. o.Missing], wait = [.. o.Waiting], low = [];
        var lines = new List<string>(o.Notes);
        bool comfy = o.Target == "comfy";
        if (o.Strata.Count == 0) lines.Add("Strata · 未确认到在线实例");
        if (o.Comfy.Count == 0) lines.Add("ComfyUI · 未确认到在线实例");
        foreach (var s in o.Strata)
        {
            string model = s.Model ?? "模型未知";
            string state = !s.Consistent ? "状态未核实" : s.Loaded == true ? "已加载" : "未加载或加载中";
            string activity = s.InFlight is int n ? $"在途 {n}" : "在途未知";
            lines.Add($"Strata :{s.Port} · PID {s.Pid} · {Owner(s.Managed)} · {state} · {activity} · " +
                $"{model} · 上下文 {s.Context?.ToString() ?? "未知"} · 档位 {s.Profile ?? "未确认"}");
            if (s.InFlight > 0) wait.Add($"等待 Strata :{s.Port} 的 {s.InFlight} 个在途请求自然完成。");
            if (!s.Consistent || s.Loaded != true || s.InFlight is null or < 0)
                unknown.Add($"Strata :{s.Port} 的健康、加载或忙闲状态不完整，需重新核对。");
            if (!s.Managed) unknown.Add($"Strata :{s.Port} 归属未核实，无法协调让路。");
        }
        foreach (var c in o.Comfy)
        {
            string count = c.Remaining is >= 0 ? $"未完成 {c.Remaining} 项" : "队列未知";
            lines.Add($"ComfyUI :{c.Port} · PID {c.Pid} · {Owner(c.Managed)} · {count}");
            if (c.Remaining > 0) wait.Add($"等待 ComfyUI :{c.Port} 的 {c.Remaining} 项全部完成（含运行与排队）。");
            if (c.Remaining is null or < 0) unknown.Add($"无法核实 ComfyUI :{c.Port} 队列，不能视为空闲。");
            if (!c.Managed) unknown.Add($"ComfyUI :{c.Port} 为外部实例或缺少启动凭据，仅观察。");
        }
        if (o.Comfy.Count > 1 || o.Strata.Count > 1) unknown.Add("存在多个实例，需逐一核实归属和设备映射。");

        bool already = comfy
            ? o.Comfy.Count == 1 && o.Comfy.Any(c => c.Port == o.Port && c.Managed && c.Remaining >= 0 && c.StartedUtc != null)
            : o.Strata.Any(s => s.Port == o.Port && s.Managed && s.Consistent && s.Loaded == true &&
                s.Profile != null && s.Profile == o.Profile && s.InFlight >= 0);
        lines.Add($"启动门槛 · RAM {Describe(budget.RamGiB, "GiB")} · 提交 {Describe(budget.CommitGiB, "GiB")} · 显存 {Describe(budget.VramMiB, "MiB")}");
        lines.Add("同卡高负载默认串行。启动门槛不保证工作流峰值，不能据此提交任务或自动让路。");
        Check("物理内存", "GiB", resources.RamGiB, resources.TotalRamGiB, budget.RamGiB);
        Check("系统提交", "GiB", resources.CommitGiB, resources.CommitLimitGiB, budget.CommitGiB);
        if (resources.Devices.Length == 0) unknown.Add("NVIDIA 设备余量不可用，请核实驱动及 nvidia-smi 读取权限。");
        if (resources.Devices.Length > 1) unknown.Add("检测到多张 GPU，设备映射未核实，不能合并显存或自动准入。");
        foreach (var gpu in resources.Devices)
            Check($"GPU {gpu.Index} · {gpu.Name} 显存", "MiB", gpu.FreeMiB, gpu.TotalMiB, budget.VramMiB,
                mapped: resources.Devices.Length == 1);
        if (!already && resources.Devices.Length > 1 && resources.Devices.All(d => d.TotalMiB < budget.VramMiB.Value))
            invalid.Add("任意单卡显存容量均低于门槛。");

        bool release = o.Strata.Count > 0 || o.Comfy.Count > 0;
        if (release && !already && wait.Count == 0 && unknown.Count == 0 && invalid.Count == 0)
            low.Insert(0, "服务当前空闲但仍驻留，需确认安全让路且复测余量后再启动。");
        string[] reasons = [.. invalid, .. wait, .. unknown, .. low];
        var (key, summary) = invalid.Count != 0 ? ("impossible", invalid[0])
            : already && unknown.Count == 0 && o.Waiting.Count == 0 ? ("already_running", "目标已在线，无需重复启动。")
            : wait.Count != 0 ? ("wait", wait[0])
            : unknown.Count != 0 ? ("unknown", unknown[0])
            : release ? ("release", low[0])
            : low.Count != 0 ? ("wait", low[0])
            : ("ready", "本次启动门槛已满足，执行前仍需重新预检。");
        lines.AddRange(reasons);
        return new(o.Target, o.Port, o.Profile, o.ObservedAt, resources, budget, [.. o.Strata], [.. o.Comfy],
            key, summary, reasons, [.. lines]);

        static string Owner(bool managed) => managed ? "受管" : "外部或归属未知";
        static string Describe(Threshold t, string unit) =>
            (t.Value is double n ? $"{n:0.##} {unit}" : "未知") + $"（{t.Source}）";
        void Check(string label, string unit, double free, double total, Threshold threshold, bool mapped = true)
        {
            if (total <= 0) { unknown.Add($"{label}余量未知。"); return; }
            lines.Add($"{label} · 可用 {free:0.##} / {total:0.##} {unit}");
            if (already || !mapped) return; // Don't charge a resident allocation again.
            if (threshold.Value is not > 0) unknown.Add($"{label}缺少有效门槛，请指定预算。");
            else if (total < threshold.Value) invalid.Add($"{label}容量无法容纳 {threshold.Value:0.##} {unit}。");
            else if (free < threshold.Value) low.Add($"{label}余量不足，尚缺 {threshold.Value - free:0.##} {unit}。");
        }
    }
}
