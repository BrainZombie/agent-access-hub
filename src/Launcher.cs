using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Threading;

namespace AdminLauncher
{
    // Keeping launch and observation separate makes every state testable without
    // elevating a test process, starting the desktop app, or closing any windows.
    internal sealed class Launcher
    {
        private readonly Func<Snapshot> inspect;
        private readonly Action start;
        private readonly Func<bool> sameUser;
        private readonly Action<int> delay;

        internal Launcher(Func<Snapshot> inspect, Action start, Func<bool> sameUser, Action<int> delay)
        {
            this.inspect = inspect;
            this.start = start;
            this.sameUser = sameUser;
            this.delay = delay;
        }

        internal Result Run(bool checkOnly)
        {
            if (!sameUser()) return new Result(Status.UserMismatch);
            Snapshot state = inspect();
            bool startRequested = false;
            if (!state.Running && !state.Ambiguous)
            {
                if (checkOnly) return new Result(Status.NotRunning);
                try
                {
                    startRequested = true;
                    start();
                }
                catch (Win32Exception error)
                {
                    if (error.NativeErrorCode == 5) return new Result(Status.AccessDenied);
                    return new Result(error.NativeErrorCode == 1223 ? Status.Cancelled : Status.LaunchFailed);
                }
                catch (SecurityException) { return new Result(Status.Untrusted); }
                catch (Exception) { return new Result(Status.LaunchFailed); }
            }

            int retries = startRequested ? 24 : checkOnly ? 1 : 4;
            for (int i = 0; i < retries; ++i)
            {
                if (state.Standard) return new Result(Status.Standard, state);
                Snapshot previous = state;
                delay(state.Verified ? 300 : 650);
                state = inspect();
                if (state.SameServers(previous)) return new Result(Status.Verified, state);
            }
            return new Result(state.Standard ? Status.Standard : Status.Unknown, state);
        }

        internal static Result Execute(bool checkOnly)
        {
            try
            {
                if (!ProcessInspector.SameDesktopUser()) return new Result(Status.UserMismatch);
                string image = PackageLocator.FindVerifiedExecutable();
                if (image == null) return new Result(Status.Missing);
                Launcher launcher = new Launcher(
                    () => ProcessInspector.Capture(image),
                    () => StartDesktop(image),
                    ProcessInspector.SameDesktopUser,
                    Thread.Sleep);
                return launcher.Run(checkOnly);
            }
            catch (SecurityException) { return new Result(Status.Untrusted); }
            catch (InvalidOperationException) { return new Result(Status.Unsupported); }
            catch (Exception) { return new Result(Status.Unknown); }
        }

        private const string Flag = "--do-not-de-elevate";

        private static void StartDesktop(string image)
        {
            using (Process child = Process.Start(new ProcessStartInfo(image, Flag) {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(image)
            })) { }
        }
    }
}
