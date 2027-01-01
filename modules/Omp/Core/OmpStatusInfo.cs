using System.Text.Json.Serialization;

namespace StrataOps.Core;

public sealed class OmpStatusInfo
{
    public bool PortOpen { get; set; }
    public int Pid { get; set; }
    public string? Origin { get; set; }
    public string? RuntimeStatus { get; set; }
    public bool Busy { get; set; }
    public bool BusyKnown { get; set; }
    public bool CanControl => PortOpen && Pid > 0 && BusyKnown && !Busy &&
        string.Equals(RuntimeStatus, "ready", StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrWhiteSpace(RestartBlocker);
    public string Activity => !BusyKnown ? "忙闲未知 · 只读" : Busy ? "忙碌" :
        CanControl ? "空闲" : "运行状态受限 · 只读";
    public string? RestartBlocker { get; set; }
    public string? Cwd { get; set; }
    [JsonIgnore]
    public string? RawOutput { get; set; }
}
