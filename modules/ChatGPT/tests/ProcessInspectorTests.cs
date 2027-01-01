using System;
using Entry = AdminLauncher.ProcessInspector.Entry;
using Token = AdminLauncher.ProcessInspector.Token;

namespace AdminLauncher
{
    internal static class ProcessInspectorTests
    {
        private const string Desktop = @"X:\Example\App\ChatGPT.exe";
        private const string Old = @"X:\Example\App\Codex.exe";
        private const string Backend = @"X:\Sample Runtime\codex.exe";

        private static Entry P(int id, int parent, string image, string args)
        {
            return new Entry {
                Id = id, Parent = parent, Name = System.IO.Path.GetFileName(image),
                Image = image, Created = id * 100L, Command = "\"" + image + "\" " + args
            };
        }

        private static void Assert(bool condition, string name)
        {
            if (!condition) throw new Exception("Process inspector test failed: " + name);
        }

        private static Snapshot Inspect(params Entry[] entries)
        {
            return ProcessInspector.Inspect(Desktop, entries, delegate { return Token.Elevated; });
        }

        public static void Run()
        {
            long reference = ProcessInspector.FileTime("20240229000000.123456+000");
            Assert(reference != 0 && reference == ProcessInspector.FileTime("20240229054500.123456+345")
                && reference == ProcessInspector.FileTime("20240229053000.123456+330")
                && reference == ProcessInspector.FileTime("20240228170000.123456-420"),
                "positive, negative and fractional-hour time zones");
            Assert(ProcessInspector.FileTime("20240229000000.123456+***") == 0, "unknown offset");
            Assert(ProcessInspector.ServerRole("\"x y.exe\" -c \"a=b c\" --config app-server exec-server") ==
                   "exec-server", "ignore config values");
            Assert(ProcessInspector.ServerRole("x.exe --config=exec-server -c=a=b app-server --flag") ==
                   "app-server", "inline config parameters");
            foreach (string invalid in new[] { null, "", "app-server", "x.exe --app-server",
                    "x.exe -c app-server", "x.exe exec app-server", "x.exe path/app-server", "x.exe --flag=app-server" })
                Assert(ProcessInspector.ServerRole(invalid) == null, "not a subcommand");

            Entry root = P(10, 1, Desktop, "--do-not-de-elevate");
            Entry utility = P(11, 10, Desktop, "--type=utility");
            Entry renderer = P(12, 10, Desktop, "--type=renderer");
            Entry app = P(20, 11, Backend, "-c key=true app-server");
            Entry exec = P(21, 10, Backend, "exec-server");
            Entry pwsh = P(30, 20, @"X:\Sample\pwsh.exe", "");
            Entry legacyShell = P(31, 21, @"X:\Sample\powershell.exe", "");
            Entry standalone = P(40, 1, Backend, "app-server");
            Snapshot s = Inspect(standalone);
            Assert(!s.Running && !s.Ambiguous && s.Rows.Count == 0, "standalone CLI");
            s = Inspect(root, utility, renderer, standalone);
            Assert(s.Running && !s.Ambiguous && s.Rows.Count == 1, "startup before server");
            s = Inspect(root, utility, renderer, app, exec, pwsh, legacyShell, standalone,
                        P(41, 40, @"X:\Sample\pwsh.exe", ""), P(42, 12, Backend, "app-server"));
            Assert(s.Running && !s.Ambiguous && s.Rows.Count == 5 && s.Rows[0].Role == "desktop" &&
                   s.Rows[1].Role == "app-server" && s.Rows[2].Role == "exec-server" &&
                   s.Rows[3].Role == "pwsh" && s.Rows[4].Role == "powershell", "desktop chain");
            Assert(Inspect(root, P(50, 10, Backend, "--app-server")).Ambiguous, "unknown direct child");
            Entry nested = P(21, 20, Backend, "exec-server");
            s = ProcessInspector.Inspect(Desktop, new[] { legacyShell, nested, app, utility, root },
                delegate(Entry p) { return p == nested ? Token.Standard : Token.Elevated; });
            Assert(s.Has("powershell") && s.Has("exec-server") && s.Standard && !s.Verified,
                "nested exec-server returned before its parent");
            Assert(Inspect(root, P(51, 1, Desktop, "")).Ambiguous, "multiple roots");
            var second = P(51, 1, Desktop, "");
            var secondApp = P(52, 51, Backend, "app-server");
            s = ProcessInspector.InspectAll(Desktop, new[] {root, utility, app, second, secondApp},
                delegate(Entry p) { return p == secondApp ? Token.Standard : Token.Elevated; });
            Assert(s.Rows.Count == 4 && s.Standard && !s.Verified, "mixed desktop chains");
            s = ProcessInspector.InspectAll(Desktop, new[] {root, utility, app, second},
                delegate { return Token.Elevated; });
            Assert(s.Ambiguous && !s.Verified, "second desktop still starting");
            Assert(Inspect(utility).Ambiguous, "orphan desktop child");
            Assert(Inspect(P(10, 1, Old, "")).Ambiguous, "old release still open");
            Assert(Inspect(P(10, 1, @"X:\Other\App\ChatGPT.exe", "")).Ambiguous, "other build");
            Entry unreadable = P(10, 1, Desktop, "");
            unreadable.Image = unreadable.Command = null;
            s = Inspect(unreadable);
            Assert(s.Running && s.Ambiguous && s.HiddenFields, "unreadable root");
            s = ProcessInspector.Inspect(Desktop, new[] {root}, delegate { return Token.AccessDenied; });
            Assert(s.AccessDenied && !s.Standard && !s.Verified, "observer denied access");
            s = ProcessInspector.Inspect(Old, new[] { P(10, 1, Old, ""), P(11, 10, Old, "--type=utility"),
                P(12, 10, Old, "--type=renderer"), app }, delegate { return Token.Elevated; });
            Assert(!s.Ambiguous && s.Rows.Count == 2 && s.Rows[1].Role == "app-server", "legacy desktop");
            s = ProcessInspector.Inspect(Desktop, new[] { root, utility, app, pwsh }, delegate(Entry p) {
                return p == pwsh ? Token.Gone : p == app ? Token.Standard : Token.Elevated;
            });
            Assert(!s.Ambiguous && s.Rows.Count == 2 && s.Rows[1].Elevated == false, "finished shell");
            s = ProcessInspector.Inspect(Desktop, new[] { root, exec }, delegate { return Token.Unknown; });
            Assert(s.Ambiguous && !s.Rows[0].Elevated.HasValue, "unknown token");
            pwsh.Created = app.Created - 1;
            Assert(Inspect(root, utility, app, pwsh).Rows.Count == 2, "shell predates backend");
            app.Created = utility.Created - 1;
            Assert(Inspect(root, utility, app).Rows.Count == 1, "backend predates utility");
            app.Command = null;
            app.Created = utility.Created + 1;
            Assert(Inspect(root, utility, app).Ambiguous, "unreadable server command");
        }
    }
}
