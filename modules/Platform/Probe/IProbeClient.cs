namespace StrataOps.Core;

public interface IProbeClient
{
    bool IsPortOpen(int port, int timeoutMs = 260);
    int? ComfyRemaining(int port) => null;
    StrataHealth? GetHealth(int port, int timeoutMs = 2000);
    string? GetFirstModelId(int port, int timeoutMs = 2000);
    StrataStatusInfo? GetStatus(int port, int timeoutMs = 2000);
    StrataMetricsInfo? GetMetrics(int port, int timeoutMs = 3000);
    LivenessResult SendLivenessPrompt(int port, string modelId, string conversationId, int timeoutMs = 60000);
    VramInfo? QueryNvidiaSmiVram(int timeoutMs = 3000);

    /// <summary>
    /// Compute-context holders on the card; null when the query could not be read (never "empty").
    /// </summary>
    List<ComputeApp>? QueryComputeApps(int timeoutMs = 3000);
}
