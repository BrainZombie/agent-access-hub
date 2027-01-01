#nullable disable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace AdminLauncher;

// SWbemLocator is part of Windows. Keep the original WMI fields and classifier
// without shipping the Framework-only System.Management assembly.
internal static partial class ProcessInspector
{
    internal static bool StandardShell() => StandardDesktop(GetShellWindow());

    private static void Release(object value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    private static void Query(string fields, string filter, Action<Func<string, object>> consume)
    {
        using var current = Process.GetCurrentProcess();
        string query = $"SELECT {fields} FROM Win32_Process WHERE SessionId={current.SessionId}" +
            (filter == null ? "" : " AND (" + filter + ")");
        dynamic locator = null, services = null, rows = null;
        try
        {
            locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true));
            services = locator.ConnectServer(".", @"root\cimv2");
            rows = services.ExecQuery(query, "WQL", 0x10);
            int count = rows.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic row = rows.ItemIndex(i);
                try
                {
                    dynamic properties = row.Properties_;
                    try
                    {
                        consume(name => {
                            dynamic prop = properties.Item(name);
                            try { return prop.Value; }
                            finally { Release(prop); }
                        });
                    }
                    finally { Release(properties); }
                }
                finally { Release(row); }
            }
        }
        finally { Release(rows); Release(services); Release(locator); }
    }

    internal static Snapshot Capture(DesktopPackage package, Dictionary<int,int> parents,
                                     List<ProcessRow> bridges)
    {
        var all = ReadChain(package.Image, Query);
        parents.Clear();
        var snapshot = InspectAll(package.Image, all, row => {
            parents[row.Id] = row.Parent;
            return ReadToken(row, package);
        });
        // Show the intervening Electron utility only for a server linked by Inspect.
        // Its token must not change the original launcher's verdict.
        bridges.Clear();
        foreach (var root in snapshot.Rows.Where(r => r.Role == "desktop"))
        {
            var linked = snapshot.Rows.Where(r => r.Role is "app-server" or "exec-server")
                .Select(r => parents[r.Pid]).ToHashSet();
            foreach (var row in all.Where(r => r.Parent == root.Pid && linked.Contains(r.Id) &&
                                              Same(r.Image, package.Image) && ChildType(r) == "utility"))
            {
                parents[row.Id] = row.Parent;
                bridges.Add(new ProcessRow("utility", row.Id, ReadToken(row, package) switch {
                    Token.Elevated => true, Token.Standard => false, _ => null
                }));
            }
        }
        return snapshot;
    }

    internal static string Monitor(string python)
    {
        string root = CompatibilityMonitor.MonitorHome();
        string config = File.Exists(Path.Combine(root, "STOP")) ? "已暂停" :
            !CompatibilityMonitor.DefaultScope() ? "自定义目录 · 仅观察" :
            CompatibilityMonitor.Enabled(root, python) ? "已启用" : "未启用或缺少组件";
        var seen = new List<string>();
        string events = Path.Combine(root, "activity.jsonl");
        if (File.Exists(events) && (File.GetAttributes(events) & FileAttributes.ReparsePoint) == 0)
        {
            using var stream = File.Open(events, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = Math.Max(0, stream.Length - 32768);
            byte[] tail = new byte[32768];
            int bytes = stream.ReadAtLeast(tail, tail.Length, false);
            using var self = Process.GetCurrentProcess();
            var checkedRoles = new HashSet<string>();
            foreach (var line in System.Text.Encoding.UTF8.GetString(tail, 0, bytes).Split('\n').Reverse())
            {
                if (checkedRoles.Count == 2) break;
                try
                {
                    using var json = JsonDocument.Parse(line);
                    var row = json.RootElement;
                    string role = row.GetProperty("event").GetString();
                    if (role is not ("supervisor-started" or "window-started") || !checkedRoles.Add(role)) continue;
                    if (!row.GetProperty("pid").TryGetInt32(out int pid) || pid <= 0 ||
                        !row.GetProperty("utc").TryGetDateTimeOffset(out var stamp)) continue;
                    using var proc = Process.GetProcessById(pid);
                    if (proc.SessionId == self.SessionId && Same(proc.ProcessName, "pythonw") &&
                        Math.Abs((stamp.UtcDateTime - proc.StartTime.ToUniversalTime()).TotalSeconds) <= 60)
                        seen.Add((role == "supervisor-started" ? "守护 " : "监控 ") + pid);
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException
                    or KeyNotFoundException or System.ComponentModel.Win32Exception) { }
            }
        }
        return config + "  ·  " + (seen.Count == 0 ? "未观测到进程" : string.Join(" / ", seen));
    }
}

internal sealed class Inspection
{
    internal Result Result = new(Status.Unknown);
    internal UacSetting Policy;
    internal ReadOnlyCheck.Summary Summary;
    internal string Guard = "无法查询";
    internal DesktopPackage Package;
    internal bool Trusted;
    internal bool StandardShell;
    internal bool PythonAvailable;
    internal bool DefaultScope;
    internal string Profile;
    internal Dictionary<int,int> Parents = new();
    internal List<ProcessRow> Bridges = new();

    internal static Inspection Read()
    {
        var report = new Inspection();
        report.Policy = UacPolicy.Read();
        report.DefaultScope = CompatibilityMonitor.DefaultScope();
        try { report.Profile = CompatibilityMonitor.CodexHome(); } catch { }
        try { report.StandardShell = ProcessInspector.StandardShell(); } catch { }
        try
        {
            string python = CompatibilityMonitor.PythonWindow();
            report.PythonAvailable = python != null;
            report.Guard = ProcessInspector.Monitor(python);
        }
        catch { }
        try { using var file = TrustedLauncher.Open(); report.Trusted = true; } catch { }
        report.Result = ReadOnlyCheck.Sample(package => ProcessInspector.Capture(
            report.Package = package, report.Parents, report.Bridges));
        report.Summary = ReadOnlyCheck.Describe(report.Result, report.Policy, ReadOnlyCheck.IsElevated());
        return report;
    }
}
