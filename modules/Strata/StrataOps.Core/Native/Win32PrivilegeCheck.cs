using System;
using System.Runtime.InteropServices;

namespace StrataOps.Core;

public static class Win32PrivilegeCheck
{
    private const uint TokenQuery = 0x0008;
    private const int TokenPrivilegesClass = 3;
    private const uint SePrivilegeEnabledByDefault = 0x00000001;
    private const uint SePrivilegeEnabled = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out Luid lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        nint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    public static bool HasPrivilege(string privilegeName, out bool enabled)
    {
        enabled = false;
        if (!LookupPrivilegeValueW(null, privilegeName, out Luid target))
        {
            return false;
        }

        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out nint token))
        {
            return false;
        }

        nint buf = nint.Zero;
        try
        {
            GetTokenInformation(token, TokenPrivilegesClass, nint.Zero, 0, out uint needed);
            if (needed < 4)
            {
                return false;
            }

            buf = Marshal.AllocHGlobal((int)needed);
            if (!GetTokenInformation(token, TokenPrivilegesClass, buf, needed, out _))
            {
                return false;
            }

            int count = Marshal.ReadInt32(buf);
            // TOKEN_PRIVILEGES: DWORD PrivilegeCount (4 bytes) + count * LUID_AND_ATTRIBUTES (12 bytes each)
            for (int i = 0; i < count; i++)
            {
                int offset = 4 + i * 12;
                if (offset + 12 > (int)needed)
                {
                    break;
                }

                uint low = unchecked((uint)Marshal.ReadInt32(buf, offset));
                int high = Marshal.ReadInt32(buf, offset + 4);
                uint attrs = unchecked((uint)Marshal.ReadInt32(buf, offset + 8));

                if (low == target.LowPart && high == target.HighPart)
                {
                    enabled = (attrs & (SePrivilegeEnabled | SePrivilegeEnabledByDefault)) != 0;
                    return true;
                }
            }

            return false;
        }
        finally
        {
            if (buf != nint.Zero)
            {
                Marshal.FreeHGlobal(buf);
            }
            CloseHandle(token);
        }
    }
}
