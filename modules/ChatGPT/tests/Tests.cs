using System;
using System.ComponentModel;

namespace AdminLauncher
{
    internal static class Tests
    {
        public static Snapshot Sample(bool elevated, int server = 2)
        {
            Snapshot state = new Snapshot { Running = true };
            state.Rows.Add(new ProcessRow("desktop", 1, true));
            state.Rows.Add(new ProcessRow("app-server", server, elevated));
            return state;
        }

        private static void Scenario(Status expected, bool check, int error, int starts, bool sameUser,
                                     params Snapshot[] states)
        {
            int i = 0, direct = 0;
            Launcher launcher = new Launcher(
                () => states[Math.Min(i++, states.Length - 1)],
                () => { ++direct; if (error != 0) throw new Win32Exception(error); return Status.Verified; },
                () => sameUser, delegate { });
            Result result = launcher.Run(check);
            if (result.Code != expected || direct != starts || (!sameUser && i != 0))
                throw new Exception(String.Format("Expected {0}/{1}, got {2}/{3}",
                    expected, starts, result.Code, direct));
        }

        private static void TestLauncher()
        {
            Snapshot idle = new Snapshot();
            Snapshot ok = Sample(true);
            Snapshot unknown = new Snapshot { Ambiguous = true };
            Snapshot pending = new Snapshot { Running = true };
            pending.Rows.Add(new ProcessRow("desktop", 1, true));
            Scenario(Status.NotRunning, true, 0, 0, true, idle);
            Scenario(Status.AlreadyRunning, false, 0, 0, true, ok);
            Scenario(Status.AlreadyRunning, false, 0, 0, true, Sample(false));
            Scenario(Status.Unknown, false, 0, 0, true, unknown);
            Scenario(Status.AlreadyRunning, false, 0, 0, true, pending);
            Scenario(Status.AlreadyRunning, false, 0, 0, true, idle, pending);
            Scenario(Status.Unknown, false, 0, 0, true, idle, unknown);
            Scenario(Status.Unknown, false, 0, 0, true, new Snapshot { HiddenFields = true });
            Scenario(Status.Unknown, false, 0, 0, true, new Snapshot { InventoryUnavailable = true });
            Scenario(Status.Unknown, false, 0, 1, true, idle);
            Scenario(Status.Verified, false, 0, 1, true, idle, idle, pending, ok, ok);
            Scenario(Status.UserMismatch, false, 0, 0, false, idle);
            Scenario(Status.UserMismatch, true, 0, 0, false, ok);
            Scenario(Status.AccessDenied, false, 5, 1, true, idle);
            Scenario(Status.Cancelled, false, 1223, 1, true, idle);
            Scenario(Status.LaunchFailed, false, 2, 1, true, idle);
            Scenario(Status.Unknown, true, 0, 0, true, ok, Sample(true, 3));
            Scenario(Status.Standard, true, 0, 0, true, ok, Sample(false));
            Snapshot extra = Sample(true);
            extra.Rows.Add(new ProcessRow("pwsh", 4, true));
            Scenario(Status.Verified, true, 0, 0, true, extra, ok);
            extra.Rows.Add(new ProcessRow("exec-server", 5, null));
            Scenario(Status.Unknown, true, 0, 0, true, extra);
            extra.Rows.Add(new ProcessRow("pwsh", 6, false));
            Scenario(Status.Standard, true, 0, 0, true, extra);
            var normal = new Snapshot { Running=true, Identity=DesktopIdentity.Verified };
            normal.Rows.Add(new ProcessRow("desktop",1,false,1,0,10));
            normal.Rows.Add(new ProcessRow("app-server",2,false,1,1,20));
            var recycled = new Snapshot { Running=true, Identity=DesktopIdentity.Verified };
            recycled.Rows.Add(new ProcessRow("desktop",1,false,1,0,10));
            recycled.Rows.Add(new ProcessRow("app-server",2,false,1,1,21));
            if (normal.StableDesktop(recycled)) throw new Exception("PID reuse");
            ok.Identity = DesktopIdentity.Verified;
            foreach (bool standard in new[]{true,false})
            foreach (Snapshot after in new[]{ok,normal})
            {
                int starts=0, reads=0;
                var launcher = new Launcher(() => reads++ < 2 ? idle : after,
                    () => { ++starts; return Status.Verified; }, () => true, delegate { });
                var status = launcher.Run(false,true,true,standard).Code;
                var expected = standard != (after == normal) ? Status.LevelMismatch :
                    standard ? Status.StandardVerified : Status.Verified;
                if (status != expected || starts != 1 || reads != 4) throw new Exception("Two-mode launch proof");
            }
            var unavailable = new Launcher(() => idle, () => Status.NoStandardDesktop, () => true, delegate { });
            if(unavailable.Run(false,true,false,true).Code != Status.NoStandardDesktop)
                throw new Exception("Ordinary desktop unavailable");
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 1 && args[0] == "--probe-msix")
                {
                    bool first;
                    using (var instance = new System.Threading.Mutex(false, Program.MutexName, out first))
                    {
                        if (!first) return (int)Status.Busy;
                        if (!ProcessInspector.SameDesktopUser()) return (int)Status.UserMismatch;
                        DesktopPackage package = PackageLocator.FindVerifiedPackage();
                        if (package == null) return (int)Status.Missing;
                        Status status = PackageActivation.Activate(package, true, new LaunchSession());
                        Console.WriteLine("Before app code runs: " + status);
                        return (int)status;
                    }
                }
                if (args.Length != 0) return (int)Status.InvalidArgs;
                PackageLocatorTests.Run();
                PackageActivationTests.Run();
                ProcessInspectorTests.Run();
                TestLauncher();
                TestUacPolicy();
                TestCompatibilityMonitor();
                Console.WriteLine("Package selection, identity, process checks, launch decisions, UAC and monitor checks passed.");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.Message);
                return 1;
            }
        }

        private static void TestCompatibilityMonitor()
        {
            string previous = Environment.GetEnvironmentVariable("AGENTHUB_CUA_HOME");
            string oldHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            try
            {
                string sandbox = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                Environment.SetEnvironmentVariable("AGENTHUB_CUA_HOME", sandbox);
                if (CompatibilityMonitor.MonitorHome() != sandbox || CompatibilityMonitor.DefaultScope())
                    throw new Exception("Custom CUA folder must be observation-only.");
                Environment.SetEnvironmentVariable("AGENTHUB_CUA_HOME", null);
                Environment.SetEnvironmentVariable("CODEX_HOME", sandbox);
                if (CompatibilityMonitor.CodexHome() != sandbox || CompatibilityMonitor.DefaultScope())
                    throw new Exception("Custom profile must not activate the default monitor.");
                Environment.SetEnvironmentVariable("CODEX_HOME", @"\\example\share");
                if (CompatibilityMonitor.DefaultScope()) throw new Exception("Unexpected remote profile.");
            }
            finally
            {
                Environment.SetEnvironmentVariable("AGENTHUB_CUA_HOME", previous);
                Environment.SetEnvironmentVariable("CODEX_HOME", oldHome);
            }
            int launches = 0;
            Action launch = () => ++launches;
            if (CompatibilityMonitor.Dispatch(() => false, () => true, launch) != 14 ||
                CompatibilityMonitor.Dispatch(() => true, () => false, launch) != 15 ||
                CompatibilityMonitor.Dispatch(() => true, () => true, launch) != 0 ||
                launches != 1 || ProcessInspector.StandardDesktop(IntPtr.Zero) ||
                ProcessInspector.StandardDesktop(new IntPtr(-1)))
                throw new Exception("Unexpected compatibility monitor dispatch.");
        }

        private static void TestUacPolicy()
        {
            if (UacPolicy.Classify(0, 0) != UacSetting.Disabled ||
                UacPolicy.Classify(0, null) != UacSetting.Disabled ||
                UacPolicy.Classify(1, 0) != UacSetting.SilentAdmins ||
                UacPolicy.Classify(null, 0) != UacSetting.Unknown ||
                UacPolicy.Classify("0", 5) != UacSetting.Unknown ||
                UacPolicy.Classify(1, "0") != UacSetting.Unknown ||
                UacPolicy.Classify(2, 0) != UacSetting.Unknown ||
                UacPolicy.Classify(1, null) != UacSetting.Unknown ||
                UacPolicy.Classify(1, -1) != UacSetting.Unknown ||
                UacPolicy.Classify(1, 6) != UacSetting.Unknown)
                throw new Exception("Unexpected UAC policy classification.");
            for (int value = 1; value <= 5; value++)
                if (UacPolicy.Classify(1, value) != UacSetting.PromptPolicy)
                    throw new Exception("Invalid admin prompt policy.");
        }
    }
}
