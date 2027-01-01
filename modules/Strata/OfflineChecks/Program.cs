using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AIHub;
using StrataOps.Core;

static void Check(bool valid, string name)
{
    if (!valid) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}

// Use a nonexistent path. The checks must never create this directory.
var empty = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"), "empty home"));
Environment.SetEnvironmentVariable("AGENTHUB_STRATA_HOME", empty);
Environment.SetEnvironmentVariable("AGENTHUB_OMP_HOME", Path.Combine(empty, "omp"));
Environment.SetEnvironmentVariable("AGENTHUB_COMFY_HOME", Path.Combine(empty, "comfy"));
Environment.SetEnvironmentVariable("AGENTHUB_STRATA_PORT", null);
var paths = OpsPaths.Default;
Check(paths.Root == empty && paths.OmpStudioDir == Path.Combine(empty, "omp") &&
    paths.ComfyHome == Path.Combine(empty, "comfy"), "custom roots");
Check(StrataPortResolver.Resolve(paths).Port == PortRules.Default, "missing state uses default port");
Check(new ProfileStore(paths).ReadActiveState() == null, "no active model");
Check(typeof(StrataView).GetMethod(nameof(StrataView.Create), Type.EmptyTypes)?.ReturnType == typeof(Form)
    && typeof(StrataView).GetMethod(nameof(StrataView.CaptureIdle), [typeof(Form)])?.ReturnType == typeof(string)
    && typeof(StrataView).GetMethod(nameof(StrataView.CanClose), [typeof(Form), typeof(CloseReason)])?.ReturnType == typeof(bool)
    && typeof(StrataView).GetMethod(nameof(StrataView.Close), [typeof(Form), typeof(CloseReason)])?.ReturnType == typeof(bool),
    "view factory and shutdown API (metadata only)");
var panel = typeof(StrataView).Assembly.GetType("StrataPanel.MainForm", true)!;
Check(panel.GetMethod("StartStartupLogRotation", BindingFlags.Instance | BindingFlags.NonPublic) == null,
    "no startup log rotation");
var machine = DispatchProxy.Create<ISystemOps, Offline>();
var probes = DispatchProxy.Create<IProbeClient, Offline>();
var state = (Offline)machine;
var queue = (Offline)probes;
var comfy = new ComfyController(paths, machine, probes);
Check(!comfy.GetStatus().Detected, "empty process table");
state.Ports[8188] = 10;
state.Processes.Add(new ProcessSummary { Pid = 10, Name = "other" });
Check(comfy.GetStatus() is { PortOpen: true, Detected: false, ReadOnly: true }, "occupied default port");
state.Ports[32119] = 20;
state.Processes.Add(new ProcessSummary { Pid = 20, Name = "python", CommandLine = "python worker.py" });
queue.Counts[32119] = 0;
Check(comfy.GetStatus() is { Pid: 20, Port: 32119, ReadOnly: true, Remaining: 0, InstanceCount: 1 },
    "temporary Python worker discovered from queue response on a random port");
state.Ports[31317] = 21;
state.Processes.Add(new ProcessSummary { Pid = 21, Name = "python", CommandLine = "python -s ComfyUI\\main.py --port 31317" });
queue.Counts[31317] = 3;
Check(comfy.GetStatus() is { Pid: 21, Remaining: 3, ReadOnly: true, InstanceCount: 2 },
    "multiple instances prefer busy worker and stay read-only");
Check(!ComfyController.IsComfyProcess(state.Processes[0]), "port ownership alone does not imply ComfyUI");
static JsonElement Parse(string text) => JsonSerializer.Deserialize<JsonElement>(text);
Check(HttpProbeClient.ParseComfyRemaining(Parse("""{"exec_info":{"queue_remaining":0}}""")) == 0,
    "ComfyUI valid queue");
Check(new[] { "{}", "[]", """{"exec_info":{"queue_remaining":-1}}""",
    """{"exec_info":{"queue_remaining":"0"}}""", """{"new_api":{"queue_remaining":0}}""" }
    .All(x => HttpProbeClient.ParseComfyRemaining(Parse(x)) == null), "unknown ComfyUI payload is never idle");
queue.Counts.Remove(31317);
state.Processes[2].CommandLine = "";
Check(comfy.GetStatus() is { Pid: 21, ReadOnly: true, Remaining: null }, "queue unavailable stays read-only");
state.Ports.Remove(31317);
state.Ports[32119] = 22;
state.Processes.Add(new ProcessSummary { Pid = 22, Name = "python.exe" });
queue.Counts.Clear();
Check(!comfy.GetStatus().Detected, "new owner cannot inherit a previous queue confirmation");
state.Ports[32119] = 23;
state.Processes.Add(new ProcessSummary { Pid = 23, Name = "pythonw.exe" });
queue.Counts[32119] = 4;
var firstReading = comfy.GetStatus();
queue.Counts[32119] = 0;
Check(firstReading is { Pid: 23, Remaining: 4, InstanceCount: 1 } &&
    comfy.GetStatus() is { Pid: 23, Remaining: 0, InstanceCount: 1 } && firstReading.Remaining == 4,
    "port reuse bypasses old owner's negative cache and every refresh checks the live queue");
state.Ports.Remove(32119);
Check(!comfy.GetStatus().Detected, "departed listener is removed even while the process remains");

static byte[] ListenerTable<T>(params T[] rows) where T : unmanaged
{
    var bytes = MemoryMarshal.AsBytes(rows.AsSpan());
    var table = new byte[sizeof(int) + bytes.Length];
    BitConverter.TryWriteBytes(table, rows.Length);
    bytes.CopyTo(table.AsSpan(sizeof(int)));
    return table;
}
static uint NetworkPort(int port) => (ushort)IPAddress.HostToNetworkOrder((short)port);
var listeners = new Dictionary<int, int>();
var v4 = ListenerTable(new MIB_TCPROW_OWNER_PID { dwLocalPort = NetworkPort(8188), dwOwningPid = 20 });
var v6 = ListenerTable(new MIB_TCP6ROW_OWNER_PID { dwLocalPort = NetworkPort(8188), dwOwningPid = 21 },
    new MIB_TCP6ROW_OWNER_PID { dwLocalPort = NetworkPort(51001), dwOwningPid = 22 });
TcpPortTable.AddRows(NativeMethods.AfInet, v4, listeners);
TcpPortTable.AddRows(NativeMethods.AfInet6, v6, listeners);
Check(listeners.Count == 2 && listeners[8188] == 20 && listeners[51001] == 22,
    "dual-stack listener tables preserve IPv4 precedence and IPv6-only high ports");
listeners.Clear();
TcpPortTable.AddRows(NativeMethods.AfInet, v4.AsSpan(0, 3), listeners);
TcpPortTable.AddRows(NativeMethods.AfInet6, v6.AsSpan(0, v6.Length - 1), listeners);
Check(listeners.Count == 0, "truncated native listener rows are ignored");
var largeRows = Enumerable.Range(1, 400).Select(i => new MIB_TCPROW_OWNER_PID
    { dwLocalPort = NetworkPort(40000 + i), dwOwningPid = (uint)(300 + i) }).ToArray();
TcpPortTable.AddRows(NativeMethods.AfInet, ListenerTable(largeRows), listeners);
Check(listeners.Count == 400 && listeners[40400] == 700, "listener tables larger than the initial buffer retain every row");
static OmpStatusInfo Omp(string text) => OmpController.ParseStatusJson(text, true, 11);
Check(Omp("""{"runtimeStatus":"ready","busy":false}""").CanControl, "OMP ready + explicit idle");
Check(new[] { "{}", "bad input", """{"runtime_status":"ready"}""", """{"runtimeStatus":"ready","busy":"false"}""",
    """{"runtimeStatus":"ready","busy":true}""", """{"runtimeStatus":"new-state","busy":false}""",
    """{"runtimeStatus":"ready","busy":false,"restartBlocker":"active"}""" }
    .All(x => !Omp(x).CanControl), "OMP busy, blocked, malformed or unknown cannot be controlled");
var snap = new StrataLiveSnapshot
{
    PortOpen = true, IsManagedStrata = true,
    Health = HttpProbeClient.ParseHealth(Parse("""{"model":"fixture","loaded":true}""")),
    Status = HttpProbeClient.ParseStatus(Parse("""{"model":"fixture","loaded":true,"activity":{"in_flight":0}}"""))
};
Check(snap.CanControl, "matching Strata endpoints with zero in-flight requests");
foreach (var body in new[] { "{}", """{"model":"fixture","loaded":true}""",
    """{"model":"other","loaded":true,"activity":{"in_flight":0}}""",
    """{"model":"fixture","loaded":true,"activity":{"in_flight":1}}""",
    """{"model":"fixture","loaded":true,"activity":{"in_flight":0.25}}""",
    """{"model":"fixture","loaded":"true","activity":{"in_flight":0}}""" })
{
    snap.Status = HttpProbeClient.ParseStatus(Parse(body));
    if (snap.CanControl) throw new InvalidOperationException("unsafe Strata response");
}
Check(!snap.CanControl && HttpProbeClient.ParseHealth(Parse("""{"status":"ok"}""")) == null,
    "Strata missing activity, busy, inconsistent or malformed responses stay read-only");
Check(!Directory.Exists(Path.GetDirectoryName(empty)), "no local state created");
Check(ExternalReservation.Inspect(paths.StateDir) == null && !Directory.Exists(Path.GetDirectoryName(empty)),
    "absent external records do not create state or launch a helper");
Check(new[] { "Antigravity.exe", "agy.exe", "ANTIGRAVITY-tools", "agy-helper.exe", "cmd.exe",
    "python-custom.exe", "chrome.exe", @"tools\antigravity\python.exe" }.All(name => !ProcessSnapshot.IsCandidate(name)),
    "protected and unrelated executables are outside the candidate list");
Check(new[] { "node.exe", "OMP Studio.exe" }.All(name =>
    ProcessSnapshot.IsCandidate(name) && !ProcessSnapshot.IsStrataCandidate(name) && !ProcessSnapshot.IsComfyCandidate(name)),
    "OMP candidates only provide names");
Check(ProcessSnapshot.HasExcludedAncestor(23, new() { [23] = 22, [22] = 21 }, [21]),
    "descendants of protected apps are excluded");
var cycle = new Dictionary<int, int> { [23] = 22, [22] = 21, [21] = 22 };
Check(!ProcessSnapshot.HasExcludedAncestor(23, cycle, [30]) &&
    ProcessSnapshot.HasExcludedAncestor(23, cycle, [21]), "parent cycles terminate and preserve protected ancestors");
Check(new[] { "AgY.EXE/Python.exe", @"tools\AGY-helper\PYTHON3.exe", @"Agy_tools\Comfy.exe", "tools/antiGravity/node" }
    .All(name => ProcessSnapshot.IsExcluded(name) && !ProcessSnapshot.IsCandidate(name)),
    "protected directories with mixed separators and case stay excluded");
Check(new[] { @"example\bin\PyTHon.EXE", "PythonW", "python3", "ComfyUI Desktop.EXE", "comfy", "STRATA-cpu.exe", "strata" }
    .All(name => ProcessSnapshot.IsCandidate(name) && (ProcessSnapshot.IsComfyCandidate(name) || ProcessSnapshot.IsStrataCandidate(name))),
    "candidate names retain suffix and full path support");
state.Processes.Clear();
state.Ports.Clear();
queue.Counts.Clear();
state.Ports[8188] = 60;
state.Processes.Add(new ProcessSummary { Pid = 60, Name = "agy.exe" });
queue.Counts[8188] = 0;
queue.QueueReads = 0;
Check(comfy.GetStatus() is { PortOpen: true, ReadOnly: true, Detected: false } && queue.QueueReads == 0,
    "unrelated owner of default port receives no Comfy request");
state.Processes[0].Name = "python.exe";
Check(comfy.GetStatus() is { Pid: 60, Port: 8188, ReadOnly: true, Remaining: 0, Detected: true } &&
    !comfy.Stop().Ok, "third-party Comfy on the default port detected without arguments and never stopped");
state.Processes[0].Name = "agy.exe";
var worker = new ProcessSummary { Pid = 61, ParentPid = 62, Name = "python.exe", CommandLine = @"python -s .\ComfyUI\main.py" };
var owned = new ComfyController.Ownership(61, 62, 8188, "birth");
Check(comfy.MatchesWorker(worker, owned, (pid, start) => pid == 61 && start == "birth") &&
    !comfy.MatchesWorker(worker, null, (_, _) => true) &&
    !comfy.MatchesWorker(worker, owned, (_, _) => false) &&
    !comfy.MatchesWorker(worker, owned with { Pid = 63 }, (_, _) => true) &&
    !comfy.MatchesWorker(worker, owned with { ParentPid = 64 }, (_, _) => true),
    "worker ownership requires launch record, PID, parent and creation time");
worker.CommandLine = @"python -s ..\external\ComfyUI\main.py";
Check(!comfy.MatchesWorker(worker, owned, (_, _) => true), "other Comfy installation cannot inherit ownership");
state.Ports[8188] = worker.Pid;
state.Processes.Add(worker);
state.Processes.Add(new ProcessSummary { Pid = 63, ParentPid = 62, Name = "python.exe", CommandLine = "python other.py" });
Check(!comfy.Stop().Ok && state.Processes.Count == 3, "external and sibling workers stay untouched");
var candidates = new List<string>();
Check(NvidiaSmi.TrustedExecutable(p => { candidates.Add(p); return false; }) == null &&
    candidates.Count > 0 && candidates.All(p => Path.IsPathFullyQualified(p) && Path.GetFileName(p) == "nvidia-smi.exe") &&
    candidates[0] == Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
    "GPU tool lookup restricted to absolute installation paths");
state.Ports.Clear();
var detector = new StrataController(paths, machine, probes);
Check(!detector.GetSnapshot().PortOpen && queue.GpuReads == 0, "closed Strata port skips GPU command");
state.Ports[8080] = 60;
Check(detector.GetSnapshot() is { PortOpen: true, Status: null, CanControl: false } &&
    queue.ApiReads == 0 && queue.GpuReads == 0, "excluded Strata port owner skips HTTP and GPU probes");
state.Ports[8080] = 65;
state.Processes.Add(new ProcessSummary { Pid = 65, Name = "strata.exe" });
detector.GetSnapshot();
detector.GetSnapshot();
Check(queue.ApiReads == 4 && queue.GpuReads == 1, "passive GPU fallback is throttled independently from live status");
LaunchChecks.Run(Check);
BerthChecks.Run(Check);

// Unexpected calls fail the test, including all process launch and termination methods.
public class Offline : DispatchProxy
{
    public readonly List<ProcessSummary> Processes = [];
    public readonly Dictionary<int, int> Ports = [];
    public readonly Dictionary<int, int> Counts = [];
    public int QueueReads, GpuReads, ApiReads;
    public MemoryInfo Memory = new();
    public VramInfo? Gpu;
    public StrataHealth? Health = new();
    public StrataStatusInfo? Status = new();
    public Action? OnReadGpu;
    public bool Timeout;
    public int UnexpectedCalls;
    private int? ReadQueue(int port)
    {
        QueueReads++;
        return Counts.TryGetValue(port, out int count) ? count : null;
    }
    private T ReadEndpoint<T>(T result)
    {
        Interlocked.Increment(ref ApiReads);
        return result;
    }
    private VramInfo? ReadGpu() { GpuReads++; OnReadGpu?.Invoke(); return Gpu; }
    private object Unexpected(string? name)
    {
        UnexpectedCalls++;
        throw new InvalidOperationException(name);
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(ISystemOps.GetListeningTcpPorts) => Ports,
        nameof(ISystemOps.GetPortOwnerPid) => Ports.GetValueOrDefault((int)args![0]!),
        nameof(ISystemOps.GetProcessInfo) => Processes.FirstOrDefault(p => p.Pid == (int)args![0]!),
        nameof(ISystemOps.GetMemoryInfo) => Memory,
        nameof(ISystemOps.IsProcessAlive) => Processes.Any(p => p.Pid == (int)args![0]!),
        nameof(ISystemOps.ListProcesses) => Processes,
        nameof(IProbeClient.IsPortOpen) => false,
        nameof(IProbeClient.ComfyRemaining) => ReadQueue((int)args![0]!),
        nameof(IProbeClient.GetHealth) => ReadEndpoint(Health),
        nameof(IProbeClient.GetStatus) => Timeout ? throw new TimeoutException() : ReadEndpoint(Status),
        nameof(IProbeClient.QueryComputeApps) => new List<ComputeApp>(),
        nameof(IProbeClient.QueryNvidiaSmiVram) => ReadGpu(),
        _ => Unexpected(method?.Name)
    };
}
