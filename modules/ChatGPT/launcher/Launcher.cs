#if HUB_READONLY
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Threading;

namespace AdminLauncher
{
    // Keep the window's single-instance lock alive during the short activation
    // transaction. Closing before dispatch also cancels pending work.
    internal sealed class LaunchSession
    {
        private readonly object gate = new object();
        private volatile bool closing;
        internal bool Closing { get { return closing; } }

        internal Status Dispatch(Func<Status> launch)
        {
            lock (gate) return closing ? Status.Cancelled : launch();
        }

        internal void Close()
        {
            closing = true;
            lock (gate) { } // Wait for any pending child to be released.
        }
    }

    // Keeping launch and observation separate makes every state testable without
    // elevating a test process, starting the desktop app, or closing any windows.
    internal sealed class Launcher
    {
        private readonly Func<Snapshot> inspect;
        private readonly Func<Status> start;
        private readonly Func<bool> sameUser;
        private readonly Action<int> delay;

        internal Launcher(Func<Snapshot> inspect, Func<Status> start, Func<bool> sameUser, Action<int> delay)
        {
            this.inspect = inspect;
            this.start = start;
            this.sameUser = sameUser;
            this.delay = delay;
        }

        internal Result Run(bool checkOnly, bool requireIdentity = false, bool packageLaunch = false)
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
                    Status requested = start();
                    if (packageLaunch) requireIdentity = true;
                    if (requested != Status.Verified) return new Result(requested, null, requireIdentity);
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
                if (state.Standard) return new Result(Status.Standard, state, requireIdentity);
                Snapshot previous = state;
                delay(state.Verified ? 300 : 650);
                state = inspect();
                if (state.SameServers(previous))
                {
                    if (state.Identity == DesktopIdentity.Mismatch ||
                        (requireIdentity && state.Identity == DesktopIdentity.None))
                        return new Result(Status.IdentityMismatch, state, requireIdentity);
                    if (!requireIdentity || state.Identity == DesktopIdentity.Verified)
                        return new Result(Status.Verified, state, requireIdentity);
                }
            }
            return new Result(state.Standard ? Status.Standard : Status.Unknown, state, requireIdentity);
        }

#if !HUB_READONLY
        internal static Result Execute(bool checkOnly, bool direct = false, bool requireIdentity = false,
                                       LaunchSession session = null)
        {
            try
            {
                if (!ProcessInspector.SameDesktopUser()) return new Result(Status.UserMismatch);
                DesktopPackage package = PackageLocator.FindVerifiedPackage();
                if (package == null) return new Result(Status.Missing);
                bool useAlias = package.HasAlias && !direct;
                if (session == null) session = new LaunchSession();
                Launcher launcher = new Launcher(
                    () => ProcessInspector.Capture(package),
                    () => session.Dispatch(() => StartDesktop(package, useAlias, session)),
                    ProcessInspector.SameDesktopUser,
                    Thread.Sleep);
                return launcher.Run(checkOnly, requireIdentity, useAlias);
            }
            catch (SecurityException) { return new Result(Status.Untrusted); }
            catch (InvalidOperationException) { return new Result(Status.Unsupported); }
            catch (Exception) { return new Result(Status.Unknown); }
        }

        internal const string Flag = "--do-not-de-elevate";

        private static Status StartDesktop(DesktopPackage package, bool useAlias, LaunchSession session)
        {
            if (useAlias) return PackageActivation.Activate(package, false, session);
            string image = package.Image;
            using (Process child = Process.Start(new ProcessStartInfo(image, Flag) {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(image)
            })) { }
            return Status.Verified;
        }
#endif
    }
}
