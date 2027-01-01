namespace StrataOps.Core;

public interface ISystemOps
{
    MemoryInfo GetMemoryInfo();
    Dictionary<int, int> GetListeningTcpPorts();
    int GetPortOwnerPid(int port);
    ProcessSummary? GetProcessInfo(int pid);
    List<ProcessSummary> ListProcesses();
    bool IsProcessAlive(int pid);
    int CountProcessesByName(string processNameWithoutExe);
    List<int> KillProcessTree(int rootPid, Action<string>? log = null);
    List<int> KillProcessesByName(string processNameWithoutExe, Action<string>? log = null);
    List<int> KillProcessesByCommandLine(string regexPattern, Action<string>? log = null);
    int LaunchDetachedProcess(DetachedLaunchRequest req);
    string RunCapture(string fileName, string arguments, string workingDirectory, int timeoutMs = 15000);
    CaptureResult RunCaptureDetailed(string fileName, string arguments, string workingDirectory, int timeoutMs = 15000);
}
