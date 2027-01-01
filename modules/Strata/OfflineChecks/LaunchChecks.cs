using System.Reflection;
using System.Text.Json;
using StrataOps.Core;

internal static class LaunchChecks
{
    public static void Run(Action<bool, string> check)
    {
        // Every path and mutex below is scoped to this isolated test process.
        using var workspace = new Fixture();
        var paths = workspace.Paths;
        var machine = DispatchProxy.Create<ISystemOps, Offline>();
        var probes = DispatchProxy.Create<IProbeClient, Offline>();
        var state = (Offline)machine;
        var api = (Offline)probes;
        state.Memory = new() { TotalGib = 64, AvailableGib = 50, CommitAvailableGib = 80 };
        api.Gpu = new() { TotalMib = 16000, FreeMib = 15000 };
        var comfy = new ComfyController(paths, machine, probes);
        check(!comfy.Start().Ok && !comfy.Restart().Ok, "missing launcher blocks start and restart");
        File.WriteAllText(paths.ComfyLauncherPath, $"rem AgentAccessHub-Portable-v1 60 1000\r\nset \"HUB_ROOT={paths.Root}\"\r\n");
        check(!comfy.CheckLauncher().Ok, "incomplete portable launcher blocks handoff");
        foreach (string file in new[]{"python_embeded/python.exe", "ComfyUI/main.py", "app/tools/Comfy/ComfyCheck.exe"})
        {
            if (file.EndsWith("ComfyCheck.exe", StringComparison.Ordinal))
                check(!comfy.CheckLauncher().Ok, "missing guard blocks handoff before stopping a service");
            var path = Path.Combine(paths.Root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fixture");
        }
        check(comfy.CheckLauncher().Ok && comfy.Preflight().ExitCode == (int)SwitchExitCode.LowRam,
            "portable defaults apply before invoking a launcher");
        File.WriteAllText(paths.ComfyLauncherPath, "rem inert fixture");
        check(comfy.Preflight().Ok && !Directory.Exists(paths.StateDir), "valid Chinese path and read-only preflight");
        check(LaunchGuard.PairName.StartsWith(@"Local\hub-check-",StringComparison.Ordinal),
            "dedicated pair guard uses the isolated fixture namespace");
        using (var pair = new Mutex(false,LaunchGuard.PairName))
        {
            check(LaunchGuard.DedicatedPairActive() && !comfy.Preflight().Ok &&
                LaunchGuard.CheckComfy(paths,machine,probes)!=null,"dedicated pair prevents both standard launch paths");
        }
        check(!LaunchGuard.DedicatedPairActive() && comfy.Preflight().Ok,"launch guard clears after dedicated exit");

        void Reject(SwitchExitCode code, string name)
        {
            check(comfy.Preflight().ExitCode == (int)code && comfy.Start().ExitCode == (int)code &&
                comfy.Restart().ExitCode == (int)code && state.UnexpectedCalls == 0, name);
        }

        state.Memory.AvailableGib = 0.5;
        Reject(SwitchExitCode.LowRam, "low physical RAM");
        state.Memory.AvailableGib = 50;
        state.Memory.CommitAvailableGib = 0.5;
        Reject(SwitchExitCode.LowRam, "commit shortage despite plentiful VRAM");
        state.Memory.CommitAvailableGib = -1;
        Reject(SwitchExitCode.LowRam, "unknown commit");
        state.Memory.CommitAvailableGib = 80;
        api.Gpu.FreeMib = 100;
        Reject(SwitchExitCode.LowVram, "low VRAM");
        api.Gpu = null;
        Reject(SwitchExitCode.LowVram, "GPU tool unavailable");
        api.Gpu = new() { TotalMib = 16000, FreeMib = 15000 };
        Environment.SetEnvironmentVariable("COMFY_MIN_FREE_VRAM_MIB", "15500");
        Reject(SwitchExitCode.LowVram, "legacy launcher VRAM requirement");
        Environment.SetEnvironmentVariable("AGENTHUB_COMFY_MIN_VRAM_MIB", "NaN");
        Reject(SwitchExitCode.BadProfile, "malformed budget is not a bypass");
        Environment.SetEnvironmentVariable("AGENTHUB_COMFY_MIN_VRAM_MIB", "12000");
        check(comfy.Preflight().Ok, "explicit Hub budget overrides legacy launcher default");

        var strata = new ProcessSummary { Pid = 5001, Name = "strata.exe" };
        state.Processes.Add(strata);
        state.Ports[8080] = strata.Pid;
        api.Health = new() { Loaded = true, Model = "test" };
        api.Status = new() { Loaded = true, InFlight = 1, Model = "test" };
        Reject(SwitchExitCode.PortForeign, "Strata has in-flight work");
        check(comfy.Preflight().WaitForStrata, "only confirmed in-flight work requests a bounded wait");
        api.Status.InFlight = 0;
        Reject(SwitchExitCode.PortForeign, "idle resident Strata has not yielded");
        api.Status = null;
        Reject(SwitchExitCode.PortForeign, "unconfirmed Strata status");
        api.Timeout = true;
        Reject(SwitchExitCode.Error, "Strata probe timeout");
        api.Timeout = false;
        state.Ports.Clear();
        Reject(SwitchExitCode.PortForeign, "Strata process without listener");
        state.Processes.Clear();
        api.OnReadGpu = () => state.Ports[8080] = strata.Pid;
        check(!comfy.Start().Ok && state.UnexpectedCalls == 0, "new listener during budget check cancels launch");
        api.OnReadGpu = null;
        state.Ports.Clear();
        Directory.CreateDirectory(paths.StateDir);
        File.WriteAllText(paths.LockPath, "pending");
        Reject(SwitchExitCode.LockHeld, "switch already pending");
        File.Delete(paths.LockPath);
        File.WriteAllText(paths.ActiveStatePath, """{"port":30111}""");
        state.Ports[30111] = 5002;
        Reject(SwitchExitCode.PortForeign, "non-default Strata port in active record");
        state.Ports.Clear();
        File.Delete(paths.ActiveStatePath);

        state.Processes.Add(new() { Pid = 5010, Name = "python.exe", CommandLine = @"python -s ComfyUI\main.py --port 32222" });
        state.Ports[32222] = 5010;
        api.Counts[32222] = 2;
        var engine = new StrataController(paths, machine, probes);
        var profile = workspace.Profile();
        check(engine.Switch("test", new() { CheckOnly = true }).ExitCode == (int)SwitchExitCode.PortForeign &&
              engine.Switch("test").ExitCode == (int)SwitchExitCode.PortForeign,
            "Strata dry checks and the actual switch path both refuse busy Comfy");
        check(LaunchGuard.CheckComfy(paths,machine, probes) != null,
            "non-default busy Comfy blocks reverse handoff");
        api.Counts.Clear();
        check(LaunchGuard.CheckComfy(paths,machine, probes) != null,
            "missing Comfy queue does not permit reclaim");
        state.Ports.Clear();
        state.Processes.Clear();
        state.Processes.Add(new() { Pid = 5100, Name = "python.exe", CommandLine = $"python strata.py serve --profile \"{profile.ProfileFile}\"" });
        state.Ports[8080] = 5100;
        api.Status = new() { Loaded = true, InFlight = 0, Model = "test" };
        check(engine.Switch("test", new() { CheckOnly = true }).Ok, "valid managed idle Strata snapshot permits a dry check");
        state.Memory.CommitAvailableGib = 0.5;
        check(engine.Switch("test").ExitCode == (int)SwitchExitCode.LowRam && state.Ports[8080] == 5100,
            "low commit blocks a switch before stopping the managed listener");
        state.Memory.CommitAvailableGib = 80;
        api.Status.InFlight = 2;
        check(engine.Switch("test").ExitCode == (int)SwitchExitCode.PortForeign && state.Ports[8080] == 5100,
            "in-flight requests block a manual Strata switch");
        api.Status.InFlight = 0;
        var changed = engine.Switch("test", log: line =>
        {
            if (line.Contains("结束旧 serve", StringComparison.Ordinal)) File.Delete(profile.ProfileFile);
        });
        check(changed.ExitCode == (int)SwitchExitCode.BadProfile && state.Ports[8080] == 5100,
            "target disappearing during preflight is rechecked before stopping an idle server");
        check(engine.Switch("test").ExitCode == (int)SwitchExitCode.BadProfile && state.Ports[8080] == 5100,
            "missing replacement profile leaves the existing service intact");
        state.Ports.Clear();
        state.Processes.Clear();
        CheckExternalReservations(paths, comfy, engine, check);
        check(state.UnexpectedCalls == 0 && api.UnexpectedCalls == 0, "no process launch, stop or mutating probes");
    }

    private static void CheckExternalReservations(OpsPaths paths, ComfyController controller, StrataController engine, Action<bool,string> check)
    {
        var queue = Path.Combine(paths.StateDir, "gpu-queue.json");
        var lease = Path.Combine(paths.StateDir, "gpu-lease.json");
        bool StopsBlocked() => controller.Stop().ExitCode == (int)SwitchExitCode.LockHeld &&
            engine.Stop().ExitCode == (int)SwitchExitCode.LockHeld;
        using (var pair = new Mutex(false, LaunchGuard.PairName))
            check(StopsBlocked(), "dedicated pair blocks both manual stop paths");
        File.WriteAllText(paths.LockPath + ".guard", "pending");
        check(ExternalReservation.Inspect(paths) is { Unknown:false } && !controller.Preflight().Ok &&
            controller.Stop().ExitCode == (int)SwitchExitCode.LockHeld, "switch interlock also applies to manual Comfy stop");
        File.Delete(paths.LockPath + ".guard");
        var id = Environment.ProcessId;
        string Holder(string started) => JsonSerializer.Serialize(new { Schema="strata-ops/gpu-lease/1",
            Holder="strata", Pid=id, ProcessStartTime=started });
        string live = Holder(ProcessStartTimes.Read(id));
        File.WriteAllText(lease, live);
        check(ExternalReservation.Inspect(paths) is { Unknown:false } && StopsBlocked() &&
            File.ReadAllText(lease)==live, "active owner blocks stops without changing ownership");
        File.WriteAllText(lease, Holder(DateTime.UnixEpoch.ToString("O")));
        check(ExternalReservation.Inspect(paths) is { Unknown:true } && StopsBlocked(), "reused PID cannot authorize a stop");
        File.WriteAllText(lease, "{}");
        check(ExternalReservation.Inspect(paths.StateDir) is { Unknown:true } &&
            controller.Preflight().ExitCode == (int)SwitchExitCode.LockHeld && File.ReadAllText(lease) == "{}",
            "unconfirmed external holder blocks launch without reclaim");
        File.Delete(lease);
        foreach (var status in new[] { "Running", "Queued", "Done", "Failed", "Orphaned", "Cancelled", "Other" })
        {
            string row = JsonSerializer.Serialize(new { Schema="strata-ops/gpu-queue-file/1",
                Items=new[] { new { Schema="strata-ops/gpu-queue/1", Status=status } } });
            File.WriteAllText(queue, row);
            bool closed = status is "Running" or "Queued" or "Other";
            check((!closed || StopsBlocked()) && (ExternalReservation.Inspect(paths.StateDir) != null) == closed &&
                controller.Preflight().Ok != closed && File.ReadAllText(queue) == row,
                "read-only external queue: " + status);
        }
        foreach (string broken in new[] { "", "{", "[]", "{}", "{\"Schema\":\"other\",\"Items\":[]}" })
        {
            File.WriteAllText(queue, broken);
            check(ExternalReservation.Inspect(paths.StateDir) is { Unknown:true } && !controller.Preflight().Ok,
                "unrecognized external state cannot grant a launch");
        }
        File.Delete(queue);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Hub 启动检查 ");
        internal OpsPaths Paths { get; }
        internal Fixture()
        {
            LaunchGuard.FenceName = "Local\\hub-check-" + Guid.NewGuid().ToString("N");
            Paths = new OpsPaths(root.FullName, comfyLauncherPath: Path.Combine(root.FullName, "启动 脚本.cmd"));
            foreach (string key in new[] { "AGENTHUB_COMFY_MIN_RAM_GIB", "AGENTHUB_COMFY_MIN_COMMIT_GIB",
                "AGENTHUB_COMFY_MIN_VRAM_MIB", "COMFY_MIN_FREE_RAM_GIB", "COMFY_MIN_FREE_VRAM_MIB" })
                Environment.SetEnvironmentVariable(key, null);
        }
        internal ProfileEntry Profile()
        {
            var profile = new ProfileEntry
            {
                Id = "test", ModelName = "test", MinFreeVramMib = 12000, MinCommitAvailableGib = 40,
                ControlDir = root.FullName, ProfileFile = Path.Combine(root.FullName, "test.json")
            };
            var python = Directory.CreateDirectory(Path.Combine(root.FullName, "python"));
            File.WriteAllText(Path.Combine(python.FullName, "python.exe"), "fixture");
            File.WriteAllText(Path.Combine(root.FullName, "strata.py"), "fixture");
            File.WriteAllText(profile.ProfileFile, JsonSerializer.Serialize(new ProfileFileConfig { Exe = Paths.ComfyLauncherPath }));
            File.WriteAllText(Paths.ProfilesConfigPath, JsonSerializer.Serialize(new ProfileRegistry { Profiles = [profile] }));
            return profile;
        }
        public void Dispose()
        {
            if (!root.Name.StartsWith("Hub 启动检查 ", StringComparison.Ordinal) ||
                !string.Equals(Path.GetFullPath(root.Parent!.FullName), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                    StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected fixture directory.");
            root.Delete(recursive: true);
        }
    }
}
