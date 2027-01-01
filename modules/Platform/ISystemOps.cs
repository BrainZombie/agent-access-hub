namespace StrataOps.Core;

public interface ISystemOps
{
    MemoryInfo GetMemoryInfo();
    Dictionary<int, int> GetListeningTcpPorts();
    int GetPortOwnerPid(int port);
    ProcessSummary? GetProcessInfo(int pid);
    List<ProcessSummary> ListProcesses();
    bool IsProcessAlive(int pid);
    List<int> KillProcessTree(int rootPid, Action<string>? log = null);
    int LaunchDetachedProcess(DetachedLaunchRequest req);
    CaptureResult RunCaptureDetailed(string fileName, string arguments, string workingDirectory, int timeoutMs = 15000);
}
