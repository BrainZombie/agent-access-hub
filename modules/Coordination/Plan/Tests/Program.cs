using System.Text.Json;
using AIHub.Coordination;
using StrataOps.Core;

// Offline only. These are invented resource and protocol observations. No driver,
// real process table, environment settings, service calls or files are needed.
var gpu = new DeviceSample(0, "Card A", "01:00.0", 8192, 12288);
var memory = new ResourceSample(32, 64, 60, 96, [gpu]);
var budget = new PlanBudget(new(20, "test"), new(40, "test"), new(6144, "test"));
var strata = new StrataSample(100, 8080, true, "model", 1024, 0, true, true, "large", "t1");
var comfy = new ComfySample(200, 8188, 0, true, "t2");
int passed = 0;
void Verify(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    passed++;
}
Observation Plan(string target = "comfy", ResourceSample? sample = null) =>
    new(target, sample ?? memory) { Port = target == "comfy" ? 8188 : 8080, Profile = target == "comfy" ? null : "large" };
void Expect(string expected, Observation o, PlanBudget? limits = null)
{
    var report = ResourcePlanner.Decide(o, limits ?? budget);
    Verify(report.Decision == expected && report.ReadOnly, $"expected {expected}, got {report.Decision}: {report.Summary}");
    using var json = JsonDocument.Parse(JsonSerializer.Serialize(report));
    Verify(json.RootElement.GetProperty("ReadOnly").GetBoolean(), "read-only report contract");
}

Expect("ready", Plan());
Expect("ready", Plan("strata", memory with { RamGiB = 20, CommitGiB = 40 }));
Expect("wait", Plan(sample: memory with { CommitGiB = 39 }));
Expect("wait", Plan(sample: memory with { RamGiB = 19 }));
Expect("wait", Plan(sample: memory with { Devices = [gpu with { FreeMiB = 5100 }] }));
Expect("unknown", Plan(sample: memory with { Devices = [] }));
Expect("unknown", Plan(sample: memory with { CommitLimitGiB = 0, CommitGiB = 0 }));
Expect("unknown", Plan(sample: memory with { Devices = [gpu, gpu with { Index = 1 }] }));
Expect("impossible", Plan(), budget with { RamGiB = new(65, "test") });
Expect("impossible", Plan(), budget with { CommitGiB = new(100, "test") });
Expect("impossible", Plan(), budget with { VramMiB = new(12500, "test") });
Expect("unknown", Plan(), budget with { VramMiB = new(null, "test") });

var forward = Plan();
forward.Strata.Add(strata);
Expect("release", forward);
forward.Strata[0] = strata with { InFlight = 2 };
Expect("wait", forward);
forward.Strata[0] = strata with { InFlight = null };
Expect("unknown", forward);
forward.Strata[0] = strata with { Managed = false };
Expect("unknown", forward);
forward.Strata[0] = strata with { Loaded = false };
Expect("unknown", forward);
forward.Strata[0] = strata with { Consistent = false };
Expect("unknown", forward);

var reverse = Plan("strata");
reverse.Comfy.Add(comfy);
Expect("release", reverse);
reverse.Comfy[0] = comfy with { Remaining = null };
Expect("unknown", reverse);
reverse.Comfy[0] = comfy with { Managed = false, Port = 55514 };
Expect("unknown", reverse);
reverse.Comfy.Add(comfy with { Pid = 201, Remaining = 3 });
Expect("wait", reverse);
var details = string.Join("\n", ResourcePlanner.Decide(reverse, budget).Details);
Verify(details.Contains(":55514") && details.Contains("未完成 3 项") && !details.Contains("排队 3"), "all queues, not waiting only");
reverse.Invalid.Add("invalid profile");
Expect("impossible", reverse);
var same = Plan("strata", memory with { RamGiB = 0, CommitGiB = 0 });
same.Strata.Add(strata);
Expect("already_running", same);
same.Profile = "other";
Expect("release", same);
var online = Plan();
online.Comfy.Add(comfy);
Expect("already_running", online);
online.Comfy[0] = comfy with { Managed = false };
Expect("unknown", online);
var denied = Plan();
denied.Missing.Add("permission");
Expect("unknown", denied);
var locked = Plan();
locked.Waiting.Add("lease");
Expect("wait", locked);

var registry = new ProfileRegistry { Profiles = [
    new() { Id = "p", ModelName = "m", MaxContext = 4096, ProfileFile = @"C:\cfg folder\test.json" }
] };
var proc = new ProcessSummary { Pid = 123, CommandLine = "python strata.py serve --profile \"C:/cfg folder/test.json\"" };
var health = new StrataHealth { Loaded = true, Model = "m", MaxContext = 4096 };
var status = new StrataStatusInfo { Loaded = true, Model = "m", NativeContext = 4096, InFlight = 0 };
StrataSample Match(string? time = "t1") => ResourcePlanner.CrossCheck(proc, 8080, time, health, status, registry);
Verify(Match() is { Managed: true, Profile: "p", Consistent: true }, "cross-checked managed profile");
Verify(Match(null) is { Managed: false, Consistent: false, InFlight: null }, "identity changed");
status.NativeContext = 512;
Verify(!Match().Consistent, "context mismatch");
status.NativeContext = 4096;
health.Model = "another";
Verify(!Match().Consistent, "live model mismatch");
health.Model = "m";
proc.CommandLine = proc.CommandLine.Replace(".json", ".json.bak");
Verify(!Match().Managed, "different file with shared prefix");

const string card = "0, A, 01:00.0, 100, 30, 69";
var samples = ResourcePlanner.ReadDevices($"2, B, 02:00.0, 200, 150, 50\n{card}");
Verify(samples is [{ Index: 0, FreeMiB: 69 }, { Index: 2, FreeMiB: 50 }], "ordered, measured free values");
foreach (var extra in new[] { card, "2, X, 01:01.0, 200, N/A, 130", "2, X, bus, 100, 90, 70", "warning" })
    Verify(ResourcePlanner.ReadDevices(card + "\n" + extra).Length == 0, "ambiguous table");

var custom = Plan();
var launch = ResourcePlanner.Budget(custom, null, 8, 4000, 12, null, 1,
    key => key == "AGENTHUB_COMFY_MIN_COMMIT_GIB" ? "24.5" : null);
Verify(launch.RamGiB.Value == 12 && launch.CommitGiB.Value == 24.5 && launch.VramMiB.Value == 4000,
    "budget sources and startup floors");
var entry = new ProfileEntry { MinRamGib = 15, MinFreeVramMib = 7000 };
var profile = ResourcePlanner.Budget(Plan("strata"), entry, null, null, null, null, null, _ => null);
Verify(profile.CommitGiB.Value == 15 && profile.VramMiB.Value == 7000, "profile defaults");
Verify(ResourcePlanner.Budget(Plan("strata"),entry,null,null,null,null,2000,_=>null).VramMiB.Value==7000,
    "explicit budget never lowers the profile floor");
entry.MinFreeVramMib=0;
Verify(ResourcePlanner.Budget(Plan("strata"),entry,null,null,null,null,8000,_=>null).VramMiB.Value==8000,
    "explicit budget supplies an absent profile floor");
var fallback = ResourcePlanner.Budget(Plan(), null, null, null, null, null, null, _ => null);
Verify(fallback.RamGiB.Value == 6.4 && fallback.CommitGiB.Value == 6.4, "startup fallback");
foreach (var n in new[] { double.NaN, double.PositiveInfinity, 0, -1 })
{
    var bad = Plan();
    Expect("impossible", bad, ResourcePlanner.Budget(bad, null, null, null, n, null, null, _ => null));
}
Console.WriteLine($"Hub.Plan offline checks passed: {passed}");
