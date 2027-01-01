using System.Reflection;
using System.Text.Json;
using AIHub;
using StrataOps.Core;

static void Check(bool valid, string name)
{
    if (!valid) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}

// Use a nonexistent path. The checks must never create this directory.
var empty = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"), "empty home");
Environment.SetEnvironmentVariable("AGENTHUB_STRATA_HOME", empty);
Environment.SetEnvironmentVariable("AGENTHUB_OMP_HOME", Path.Combine(empty, "omp"));
Environment.SetEnvironmentVariable("AGENTHUB_COMFY_HOME", Path.Combine(empty, "comfy"));
var paths = OpsPaths.Default;
Check(paths.Root == empty && paths.OmpStudioDir == Path.Combine(empty, "omp") &&
    paths.ComfyHome == Path.Combine(empty, "comfy"), "custom roots");
Check(StrataPortResolver.Resolve(paths).Port == PortRules.Default, "missing state uses default port");
Check(new ProfileStore(paths).ReadActiveState() == null, "no active model");
Check(typeof(StrataView).GetMethod(nameof(StrataView.Create), Type.EmptyTypes)?.ReturnType == typeof(Form)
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
Check(!GpuTargets.IsComfyUi(state.Processes[0], 10), "port ownership alone does not imply ComfyUI");
static JsonElement Parse(string text) => JsonSerializer.Deserialize<JsonElement>(text);
Check(HttpProbeClient.ParseComfyRemaining(Parse("""{"exec_info":{"queue_remaining":0}}""")) == 0,
    "ComfyUI valid queue");
Check(new[] { "{}", "[]", """{"exec_info":{"queue_remaining":-1}}""",
    """{"exec_info":{"queue_remaining":"0"}}""", """{"new_api":{"queue_remaining":0}}""" }
    .All(x => HttpProbeClient.ParseComfyRemaining(Parse(x)) == null), "unknown ComfyUI payload is never idle");
queue.Counts.Remove(31317);
state.Processes[2].CommandLine = "";
Check(comfy.GetStatus() is { Pid: 21, ReadOnly: true, Remaining: null }, "queue unavailable stays read-only");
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
Check(!new GpuLeaseArbiter(paths, machine, probes).Acquire("strata", startEngine: true).Ok &&
    !new GpuLeaseArbiter(paths, machine, probes).Acquire("comfyui", startComfy: true).Ok &&
    !Directory.Exists(Path.GetDirectoryName(empty)), "missing launch config blocks leases before reclaim");
Check(new[] { "Antigravity.exe", "agy.exe", "ANTIGRAVITY-tools", "agy-helper.exe", "cmd.exe",
    "python-custom.exe", "chrome.exe", @"tools\antigravity\python.exe" }.All(name => !ProcessSnapshot.IsCandidate(name)),
    "protected and unrelated executables are outside the candidate list");
Check(new[] { "node.exe", "OMP Studio.exe" }.All(name =>
    ProcessSnapshot.IsCandidate(name) && !ProcessSnapshot.IsStrataCandidate(name) && !ProcessSnapshot.IsComfyCandidate(name)),
    "OMP candidates only provide names");
Check(ProcessSnapshot.HasExcludedAncestor(23, new() { [23] = 22, [22] = 21 }, [21]),
    "descendants of protected apps are excluded");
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

// Unexpected calls fail the test, including all process launch and termination methods.
public class Offline : DispatchProxy
{
    public readonly List<ProcessSummary> Processes = [];
    public readonly Dictionary<int, int> Ports = [];
    public readonly Dictionary<int, int> Counts = [];
    public int QueueReads, GpuReads, ApiReads;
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
    private VramInfo? ReadGpu() { GpuReads++; return null; }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(ISystemOps.GetListeningTcpPorts) => Ports,
        nameof(ISystemOps.GetPortOwnerPid) => Ports.GetValueOrDefault((int)args![0]!),
        nameof(ISystemOps.GetProcessInfo) => Processes.FirstOrDefault(p => p.Pid == (int)args![0]!),
        nameof(ISystemOps.GetMemoryInfo) => new MemoryInfo(),
        nameof(ISystemOps.ListProcesses) => Processes,
        nameof(IProbeClient.IsPortOpen) => false,
        nameof(IProbeClient.ComfyRemaining) => ReadQueue((int)args![0]!),
        nameof(IProbeClient.GetHealth) => ReadEndpoint(new StrataHealth()),
        nameof(IProbeClient.GetStatus) => ReadEndpoint(new StrataStatusInfo()),
        nameof(IProbeClient.QueryNvidiaSmiVram) => ReadGpu(),
        _ => throw new InvalidOperationException(method?.Name)
    };
}
