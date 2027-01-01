using System.Net;
using System.Runtime.InteropServices;
using static StrataOps.Core.NativeMethods;

namespace StrataOps.Core;

internal static class TcpPortTable
{
    internal static Dictionary<int, int> ReadAll()
    {
        var result = new Dictionary<int, int>();
        Read(AfInet, result);
        Read(AfInet6, result);
        return result;
    }

    internal static unsafe void Read(int ipVersion, Dictionary<int, int> result)
    {
        int size = 0;
        uint ret = GetExtendedTcpTable(nint.Zero, ref size, false, ipVersion, TcpTableOwnerPidListener, 0);
        if (ret != ErrorInsufficientBuffer && ret != 0)
        {
            return;
        }
        if (size <= 4)
        {
            return;
        }

        nint buffer = nint.Zero;
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (buffer != nint.Zero)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = nint.Zero;
                }

                buffer = Marshal.AllocHGlobal(size);
                ret = GetExtendedTcpTable(buffer, ref size, false, ipVersion, TcpTableOwnerPidListener, 0);
                if (ret == 0)
                {
                    break;
                }
                if (ret != ErrorInsufficientBuffer)
                {
                    return;
                }
            }

            if (ret != 0)
            {
                return;
            }

            int count = Marshal.ReadInt32(buffer);
            byte* rowBase = (byte*)buffer + sizeof(uint);

            if (ipVersion == AfInet)
            {
                var rows = (MIB_TCPROW_OWNER_PID*)rowBase;
                for (int i = 0; i < count; i++)
                {
                    int port = (ushort)IPAddress.NetworkToHostOrder((short)(rows[i].dwLocalPort & 0xFFFF));
                    int pid = unchecked((int)rows[i].dwOwningPid);
                    if (port > 0 && pid > 0)
                    {
                        result.TryAdd(port, pid);
                    }
                }
            }
            else
            {
                var rows = (MIB_TCP6ROW_OWNER_PID*)rowBase;
                for (int i = 0; i < count; i++)
                {
                    int port = (ushort)IPAddress.NetworkToHostOrder((short)(rows[i].dwLocalPort & 0xFFFF));
                    int pid = unchecked((int)rows[i].dwOwningPid);
                    if (port > 0 && pid > 0)
                    {
                        result.TryAdd(port, pid);
                    }
                }
            }
        }
        finally
        {
            if (buffer != nint.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
