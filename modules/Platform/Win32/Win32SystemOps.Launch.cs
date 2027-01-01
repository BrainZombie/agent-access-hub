using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps
{
    public int LaunchDetachedProcess(DetachedLaunchRequest req)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (string.IsNullOrWhiteSpace(req.FileName))
        {
            throw new ArgumentException("FileName is required.", nameof(req));
        }

        string quotedExe = QuoteArgument(req.FileName);
        string commandLine = string.IsNullOrWhiteSpace(req.Arguments)
            ? quotedExe
            : $"{quotedExe} {req.Arguments}";
        string? appName = Path.IsPathRooted(req.FileName) ? req.FileName : null;
        string? cwd = string.IsNullOrWhiteSpace(req.WorkingDirectory) ? null : req.WorkingDirectory;

        byte[] envBytes = BuildUnicodeEnvironmentBlock(req.EnvironmentOverrides);
        GCHandle envHandle = GCHandle.Alloc(envBytes, GCHandleType.Pinned);

        nint hIn = InvalidHandleValue;
        nint hOut = InvalidHandleValue;
        nint hErr = InvalidHandleValue;
        bool sharedOutErr = false;
        bool redirectStd = req.NullStandardHandles || !string.IsNullOrWhiteSpace(req.StdoutPath) || !string.IsNullOrWhiteSpace(req.StderrPath);

        PROCESS_INFORMATION pi = default;
        STARTUPINFOEX siEx = default;
        nint attributeList = nint.Zero;
        bool useHandleList = false;
        try
        {
            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>()
            };

            if (!req.UseShellWindow && req.CreateNoWindow)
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

            // DETACHED_PROCESS 下 CREATE_NO_WINDOW 被忽略；两者同传为保持脱离式语义，勿改。
            uint flags = req.UseShellWindow
                ? CreateUnicodeEnvironment | CreateNewProcessGroup | (req.BreakawayFromJob ? CreateBreakawayFromJob : 0u)
                : CreateUnicodeEnvironment | DetachedProcess | CreateNewProcessGroup
                  | (req.CreateNoWindow ? CreateNoWindow : 0u)
                  | (req.BreakawayFromJob ? CreateBreakawayFromJob : 0u);

            // M17: inherit only the redirected std handles instead of the whole handle table.
            if (redirectStd)
            {
                nint[] inheritedHandles = sharedOutErr
                    ? new[] { hIn, hOut }
                    : new[] { hIn, hOut, hErr };
                useHandleList = TryBuildStartupInfoEx(inheritedHandles, si, out siEx, out attributeList);
            }

            // EXTENDED_STARTUPINFO_PRESENT is required for CreateProcessW to honor the attribute list.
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
                if (req.BreakawayFromJob && err == ErrorAccessDenied)
                {
                    uint retryFlags = effectiveFlags & ~CreateBreakawayFromJob;
                    ok = CreateProcessCore(
                        appName,
                        commandLine,
                        redirectStd,
                        retryFlags,
                        envHandle.AddrOfPinnedObject(),
                        cwd,
                        ref si,
                        ref siEx,
                        useHandleList,
                        out pi);
                    if (!ok)
                    {
                        err = Marshal.GetLastWin32Error();
                        throw new Win32Exception(err, $"CreateProcessW failed for '{req.FileName}' (error {err}).");
                    }
                }
                else
                {
                    throw new Win32Exception(err, $"CreateProcessW failed for '{req.FileName}' (error {err}).");
                }
            }

            return unchecked((int)pi.dwProcessId);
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

    private static bool CreateProcessCore(
        string? appName,
        string commandLine,
        bool inheritHandles,
        uint flags,
        nint environment,
        string? cwd,
        ref STARTUPINFO si,
        ref STARTUPINFOEX siEx,
        bool useHandleList,
        out PROCESS_INFORMATION pi)
    {
        var cmd = new StringBuilder(commandLine);
        if (useHandleList)
        {
            // The attribute list narrows inheritance to exactly the listed handles, but
            // bInheritHandles must stay TRUE here or CreateProcess fails with ERROR_INVALID_PARAMETER.
            return CreateProcessExW(appName, cmd, nint.Zero, nint.Zero, true, flags, environment, cwd, ref siEx, out pi);
        }

        return CreateProcessW(appName, cmd, nint.Zero, nint.Zero, inheritHandles, flags, environment, cwd, ref si, out pi);
    }
}
