using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

/// <summary>
/// Launch path used by the GPU lease: the process is created <c>CREATE_SUSPENDED</c>, put into the
/// lease's kill-on-close job, and only then resumed.
/// </summary>
/// <remarks>
/// The suspension window is the whole point. A process that is already running when the job is
/// assigned may have touched the GPU before the job existed, and a grant that cannot account for
/// every process holding the card is exactly the failure this lease is meant to prevent. The
/// environment block, cwd and stdio redirection match <see cref="Win32SystemOps.LaunchDetachedProcess"/>
/// so an engine started through the lease is the same engine with the same logs.
/// </remarks>
public sealed class JobLaunchRequest
{
    public string FileName { get; set; } = "";

    public string Arguments { get; set; } = "";

    public string WorkingDirectory { get; set; } = "";

    public string? StdoutPath { get; set; }

    public string? StderrPath { get; set; }

    public Dictionary<string, string?>? EnvironmentOverrides { get; set; }

    public bool CreateNoWindow { get; set; } = true;
}

public sealed class JobLaunchResult
{
    public int Pid { get; set; }

    public bool InJob { get; set; }

    /// <summary>Win32 error code when the job assignment failed; 0 otherwise.</summary>
    public int AssignError { get; set; }

    /// <summary>
    /// True when the child was refused because it already belongs to another job that forbids nesting.
    /// This environment (an agent host that owns the session's job) produces exactly that, so the caller
    /// must report it instead of pretending the lease owns a job it does not.
    /// </summary>
    public bool TargetAlreadyInJob { get; set; }

    public nint hProcess { get; set; }

    public nint hThread { get; set; }
}

public sealed partial class Win32SystemOps
{
    /// <summary>
    /// Starts <paramref name="req"/> suspended and assigns it to <paramref name="job"/> before it runs.
    /// On a failed assignment the suspended process is terminated: a launched-but-unassigned engine
    /// would sit on the card outside every job.
    /// </summary>
    public static JobLaunchResult LaunchInJob(JobLaunchRequest req, nint job)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (string.IsNullOrWhiteSpace(req.FileName))
        {
            throw new ArgumentException("FileName is required.", nameof(req));
        }

        string quotedExe = QuoteArgument(req.FileName);
        string commandLine = string.IsNullOrWhiteSpace(req.Arguments) ? quotedExe : $"{quotedExe} {req.Arguments}";
        string? appName = Path.IsPathRooted(req.FileName) ? req.FileName : null;
        string? cwd = string.IsNullOrWhiteSpace(req.WorkingDirectory) ? null : req.WorkingDirectory;

        byte[] envBytes = BuildUnicodeEnvironmentBlock(req.EnvironmentOverrides);
        GCHandle envHandle = GCHandle.Alloc(envBytes, GCHandleType.Pinned);

        nint hIn = InvalidHandleValue;
        nint hOut = InvalidHandleValue;
        nint hErr = InvalidHandleValue;
        bool sharedOutErr = false;
        bool redirectStd = !string.IsNullOrWhiteSpace(req.StdoutPath) || !string.IsNullOrWhiteSpace(req.StderrPath);

        PROCESS_INFORMATION pi = default;
        STARTUPINFOEX siEx = default;
        nint attributeList = nint.Zero;
        bool useHandleList = false;
        try
        {
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            if (req.CreateNoWindow)
            {
                si.dwFlags |= StartfUseShowWindow;
                si.wShowWindow = SwHide;
            }

            if (redirectStd)
            {
                hIn = OpenInheritableNull(forWrite: false);
                hOut = !string.IsNullOrWhiteSpace(req.StdoutPath)
                    ? OpenInheritableAppendFile(req.StdoutPath!)
                    : OpenInheritableNull(forWrite: true);

                if (!string.IsNullOrWhiteSpace(req.StderrPath))
                {
                    if (!string.IsNullOrWhiteSpace(req.StdoutPath) &&
                        string.Equals(Path.GetFullPath(req.StderrPath), Path.GetFullPath(req.StdoutPath), StringComparison.OrdinalIgnoreCase))
                    {
                        hErr = hOut;
                        sharedOutErr = true;
                    }
                    else
                    {
                        hErr = OpenInheritableAppendFile(req.StderrPath!);
                    }
                }
                else
                {
                    hErr = OpenInheritableNull(forWrite: true);
                }

                si.dwFlags |= StartfUseStdHandles;
                si.hStdInput = hIn;
                si.hStdOutput = hOut;
                si.hStdError = hErr;
            }

            // No breakaway: the child must stay inside the job this lease owns. CREATE_NO_WINDOW
            // plus DETACHED_PROCESS keeps the console behaviour identical to the plain launch path.
            uint flags = CreateUnicodeEnvironment | DetachedProcess | CreateNewProcessGroup | CreateNoWindow | CreateSuspended;

            if (redirectStd)
            {
                nint[] inheritedHandles = sharedOutErr ? new[] { hIn, hOut } : new[] { hIn, hOut, hErr };
                useHandleList = TryBuildStartupInfoEx(inheritedHandles, si, out siEx, out attributeList);
            }

            uint effectiveFlags = useHandleList ? flags | ExtendedStartupInfoPresent : flags;

            bool ok = CreateProcessCore(
                appName,
                commandLine,
                redirectStd,
                effectiveFlags,
                envHandle.AddrOfPinnedObject(),
                cwd,
                ref si,
                ref siEx,
                useHandleList,
                out pi);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"CreateProcessW failed for '{req.FileName}' (error {err}).");
            }

            var result = new JobLaunchResult
            {
                Pid = unchecked((int)pi.dwProcessId),
                hProcess = pi.hProcess,
                hThread = pi.hThread
            };

            nint jobHandle = job;
            result.InJob = jobHandle != nint.Zero && AssignProcessToJobObject(jobHandle, pi.hProcess);
            if (!result.InJob && jobHandle != nint.Zero)
            {
                // ERROR_ACCESS_DENIED here means "this process is already inside a job that does not allow
                // nested assignment" (a CI agent, a container, a launcher that owns the lease lane). That is
                // a different situation from a genuine failure, and the caller has to be told which one it is.
                bool selfInJob = false;
                IsProcessInJob(pi.hProcess, nint.Zero, out selfInJob);
                result.TargetAlreadyInJob = selfInJob;
            }

            if (!result.InJob)
            {
                result.AssignError = Marshal.GetLastWin32Error();
                // Never resume a process the lease does not own: terminate it while it is still frozen.
                CloseHandle(pi.hProcess);
                CloseHandle(pi.hThread);
                pi = default;
                throw new JobObjectException(
                    $"AssignProcessToJobObject failed for pid {result.Pid} (error {result.AssignError}); the suspended process was terminated.",
                    result.AssignError);
            }

            if (ResumeThread(pi.hThread) == uint.MaxValue)
            {
                int err = Marshal.GetLastWin32Error();
                TerminateJobObject(jobHandle, 2);
                CloseHandle(pi.hProcess);
                CloseHandle(pi.hThread);
                pi = default;
                throw new JobObjectException($"ResumeThread failed for pid {result.Pid} (error {err}).", err);
            }

            // Ownership of the handles passes to the caller; the finally block must not close them.
            return result;
        }
        finally
        {
            if (attributeList != nint.Zero)
            {
                DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
            }

            if (pi.hThread != nint.Zero)
            {
                CloseHandle(pi.hThread);
            }

            if (pi.hProcess != nint.Zero)
            {
                CloseHandle(pi.hProcess);
            }

            if (hIn != InvalidHandleValue && hIn != nint.Zero)
            {
                CloseHandle(hIn);
            }

            if (hOut != InvalidHandleValue && hOut != nint.Zero)
            {
                CloseHandle(hOut);
            }

            if (!sharedOutErr && hErr != InvalidHandleValue && hErr != nint.Zero)
            {
                CloseHandle(hErr);
            }

            if (envHandle.IsAllocated)
            {
                envHandle.Free();
            }
        }
    }

    /// <summary>
    /// Asks a console process group to stop cooperatively. ComfyUI is a python server from a console
    /// session; CTRL_BREAK is its graceful path. Returns false when the group is gone or cannot be
    /// signalled, which is the caller's cue to fall back to the job.
    /// </summary>
    public static bool TryRequestCooperativeStop(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return GenerateConsoleCtrlEvent(1, (uint)pid);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Closes the process/thread handles a finished <see cref="LaunchInJob"/> handed to its caller.
    /// </summary>
    public static void CloseHandles(nint process, nint thread)
    {
        if (thread != nint.Zero)
        {
            NativeMethods.CloseHandle(thread);
        }

        if (process != nint.Zero)
        {
            NativeMethods.CloseHandle(process);
        }
    }
}
