#if HUB_ELEVATED_CHECK
using System;
using System.Linq;

namespace AdminLauncher
{
    internal static class ReadOnlyCheckTests
    {
        static void Require(bool value)
        {
            if (!value) throw new Exception("Read-only check contract failed");
        }
        public static void Main(string[] args)
        {
            Snapshot unknown = new Snapshot { Running = true, Ambiguous = true, HiddenFields = true };
            Require(ReadOnlyCheck.Describe(new Result(Status.Unknown, unknown), UacSetting.Unknown, false).ObserverLimited);
            Require(!ReadOnlyCheck.Describe(new Result(Status.Unknown, unknown), UacSetting.Unknown, true).ObserverLimited);
            Require(!ReadOnlyCheck.Describe(new Result(Status.Unsupported), UacSetting.Unknown, false).ObserverLimited);
            var standard = ReadOnlyCheck.Describe(new Result(Status.Standard, new Snapshot()), UacSetting.Disabled, false);
            Require(standard.State == "ok" && !standard.ObserverLimited && standard.Title == "普通权限");
            const string app = @"X:\Example\app\ChatGPT.exe";
            var visible = new ProcessInspector.Entry { Name = "ChatGPT.exe", Id = 222, Created = 3, Image = app, Command = "ChatGPT.exe" };
            var hidden = new ProcessInspector.Entry { Name = "ChatGPT.exe", Id = 111, Created = 1 };
            foreach (var missing in new[] { "image", "command", "owner" })
            {
                hidden.Image = missing == "image" ? null : app;
                hidden.Command = missing == "command" ? null : "ChatGPT.exe";
                var partial = ProcessInspector.InspectAll(app, new[] { visible, hidden }, delegate(ProcessInspector.Entry row) {
                    return row == visible ? ProcessInspector.Token.Standard : ProcessInspector.Token.AccessDenied;
                });
                var limited = ReadOnlyCheck.Describe(new Result(Status.Standard, partial), UacSetting.Unknown, false);
                Require(limited.ObserverLimited && limited.State == "warning" && limited.Title == "可见性受限" &&
                    limited.Details.Any(s => s.Contains("未核实桌面候选 PID 111")) &&
                    limited.Details.Any(s => s.Contains("222  ·  普通权限")));
            }
            var cli = new ProcessInspector.Entry { Name = "codex.exe", Id = 333, Parent = 30, Created = 10 };
            var isolated = ProcessInspector.InspectAll(app, new[] { cli }, row => ProcessInspector.Token.AccessDenied);
            Require(isolated.Ambiguous && isolated.HiddenFields && isolated.HiddenCandidates.Count == 0);
            var legacy = ProcessInspector.InspectAll(@"X:\Example\app\Codex.exe", new[] { cli }, row => ProcessInspector.Token.AccessDenied);
            Require(legacy.HiddenCandidates.Contains(333));
            var mixed = new Snapshot();
            mixed.Rows.Add(new ProcessRow("desktop", 100, true, 100, 1));
            mixed.Rows.Add(new ProcessRow("app-server", 102, true, 100, 101));
            mixed.Rows.Add(new ProcessRow("desktop", 200, false, 200, 2));
            mixed.Rows.Add(new ProcessRow("app-server", 201, false, 200, 200));
            var result = ReadOnlyCheck.Describe(new Result(Status.Standard, mixed), UacSetting.Unknown, true);
            Require(result.Title == "权限混合" && result.Details.Any(s => s.Contains("100  ·  管理员"))
                && result.Details.Any(s => s.Contains("200  ·  普通权限"))
                && result.Details.Any(s => s.Contains("101 → app-server 102")));
            var tree = new[] {
                new ProcessInspector.Entry { Name = "AGY.exe", Id = 11 },
                new ProcessInspector.Entry { Name = "node.exe", Id = 12, Parent = 11 },
                new ProcessInspector.Entry { Name = "codex.exe", Id = 13, Parent = 12 },
                new ProcessInspector.Entry { Name = "ChatGPT.exe", Id = 20 },
                new ProcessInspector.Entry { Name = "pwsh.exe", Id = 21, Parent = 20 }
            };
            Require(ProcessInspector.Excluded(tree.Reverse().ToList()).SetEquals(new[] { 11, 12, 13 }));
            Console.WriteLine("Readonly classifier, ancestry and restricted observer tests passed.");
            if (args.Length == 1 && args[0] == "--sample")
            {
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
                Console.WriteLine(ReadOnlyCheck.Json());
            }
        }
    }
}
#endif
