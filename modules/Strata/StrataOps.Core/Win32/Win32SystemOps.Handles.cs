using System.ComponentModel;
using System.Runtime.InteropServices;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps
{
    private static unsafe bool TryBuildStartupInfoEx(
        nint[] handles,
        STARTUPINFO si,
        out STARTUPINFOEX siEx,
        out nint attributeList)
    {
        siEx = default;
        attributeList = nint.Zero;

        nint size = nint.Zero;
        // Fails by design with ERROR_INSUFFICIENT_BUFFER and reports the required size.
        InitializeProcThreadAttributeList(nint.Zero, 1, 0, ref size);
        if (size == nint.Zero)
        {
            return false;
        }

        nint list = Marshal.AllocHGlobal(size);
        if (!InitializeProcThreadAttributeList(list, 1, 0, ref size))
        {
            Marshal.FreeHGlobal(list);
            return false;
        }

        fixed (nint* pHandles = handles)
        {
            if (!UpdateProcThreadAttribute(
                    list,
                    0,
                    ProcThreadAttributeHandleList,
                    (nint)pHandles,
                    (nuint)(handles.Length * nint.Size),
                    nint.Zero,
                    nint.Zero))
            {
                DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(list);
                return false;
            }
        }

        si.cb = Marshal.SizeOf<STARTUPINFOEX>();
        siEx = new STARTUPINFOEX { StartupInfo = si, lpAttributeList = list };
        attributeList = list;
        return true;
    }

    private static nint OpenInheritableAppendFile(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var sa = new SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
            bInheritHandle = 1
        };

        nint handle = CreateFileW(
            path,
            FileAppendData | Synchronize,
            FileShareRead | FileShareWrite | FileShareDelete,
            ref sa,
            OpenAlways,
            FileAttributeNormal,
            nint.Zero);

        if (handle == InvalidHandleValue)
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"CreateFileW failed for '{path}' (error {err}).");
        }

        return handle;
    }

    private static nint OpenInheritableNull(bool forWrite)
    {
        var sa = new SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
            bInheritHandle = 1
        };

        nint handle = CreateFileW(
            "NUL",
            forWrite ? GenericWrite : GenericRead,
            FileShareRead | FileShareWrite,
            ref sa,
            OpenExisting,
            FileAttributeNormal,
            nint.Zero);

        if (handle == InvalidHandleValue)
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"CreateFileW failed for NUL (error {err}).");
        }

        return handle;
    }
}
