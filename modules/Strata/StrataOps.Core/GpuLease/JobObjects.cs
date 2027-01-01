using System.ComponentModel;
using System.Runtime.InteropServices;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

/// <summary>
/// Jobs that carry <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>.
/// </summary>
/// <remarks>
/// A job is the only handle in Win32 that reclaims a whole tree at once: closing the last handle to
/// the job kills every process still inside it, so a holder that crashes mid-operation (or is itself
/// killed) still leaves nothing behind. That is why the GPU lease grants VRAM to a job and never to
/// a single pid: "kill the pid I recorded" misses engine children, and it silently calls a reused pid
/// the same thing it killed.
///
/// Both the lease holder and the releaser must call <see cref="Assign"/> on the process they own
/// *before* that process runs anything: the launch is created suspended for exactly this window, and
/// an unsuspended process that starts before the assignment could already have touched the GPU.
/// </remarks>
public interface IGpuJobObjects
{
    /// <summary>Creates a kill-on-close job; an invalid handle means the job could not be created.</summary>
    nint CreateKillOnCloseJob();

    /// <summary>Puts <paramref name="pid"/> into the job. False when the assignment failed.</summary>
    bool Assign(nint jobHandle, int pid);

    /// <summary>Live process count inside the job; -1 when the job cannot be queried.</summary>
    int CountActiveProcesses(nint jobHandle);

    /// <summary>Kills every process in the job immediately.</summary>
    bool Terminate(nint jobHandle);

    void Close(nint jobHandle);
}

public sealed class Win32JobObjects : IGpuJobObjects
{
    public static Win32JobObjects Instance { get; } = new();

    public nint CreateKillOnCloseJob()
    {
        nint job = CreateJobObjectW(nint.Zero, null);
        if (job == nint.Zero)
        {
            return nint.Zero;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            if (!SetInformationJobObject(job, 9, buffer, (uint)size))
            {
                CloseHandle(job);
                return nint.Zero;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return job;
    }

    public bool Assign(nint jobHandle, int pid)
    {
        if (jobHandle == nint.Zero || pid <= 0)
        {
            return false;
        }

        nint proc = OpenProcess(ProcessSetQuota | ProcessTerminate | ProcessQueryLimitedInformation, false, (uint)pid);
        if (proc == nint.Zero)
        {
            return false;
        }

        try
        {
            return AssignProcessToJobObject(jobHandle, proc);
        }
        finally
        {
            CloseHandle(proc);
        }
    }

    public int CountActiveProcesses(nint jobHandle)
    {
        if (jobHandle == nint.Zero)
        {
            return -1;
        }

        int size = Marshal.SizeOf<JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>();
        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(jobHandle, JobObjectBasicAccountingInformationClass, buffer, (uint)size, out _))
            {
                return -1;
            }

            var info = Marshal.PtrToStructure<JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(buffer);
            return info.ActiveProcesses > int.MaxValue ? -1 : (int)info.ActiveProcesses;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public bool Terminate(nint jobHandle)
    {
        if (jobHandle == nint.Zero)
        {
            return false;
        }

        return TerminateJobObject(jobHandle, 1);
    }

    public void Close(nint jobHandle)
    {
        if (jobHandle != nint.Zero)
        {
            CloseHandle(jobHandle);
        }
    }
}

public sealed class JobObjectException : Exception
{
    public JobObjectException(string message, int win32Error) : base(message)
    {
        Win32Error = win32Error;
    }

    public int Win32Error { get; }
}
