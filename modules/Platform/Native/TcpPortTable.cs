using System.Buffers;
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

    private static unsafe void Read(int ipVersion, Dictionary<int, int> result)
    {
        // Most listener tables fit on the first call. Keep the original three
        // retries if a large table needs more space or grows between reads.
        int size = 8192;
        for (int attempt = 0; attempt <= 3; attempt++)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                size = buffer.Length;
                uint ret;
                fixed (byte* data = buffer)
                    ret = GetExtendedTcpTable((nint)data, ref size, false, ipVersion, TcpTableOwnerPidListener, 0);
                if (ret == 0)
                {
                    if ((uint)size <= (uint)buffer.Length)
                        AddRows(ipVersion, buffer.AsSpan(0, size), result);
                    return;
                }
                if (ret != ErrorInsufficientBuffer || size <= 0) return;
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
    }

    internal static void AddRows(int ipVersion, ReadOnlySpan<byte> buffer, Dictionary<int, int> result)
    {
        if (buffer.Length < sizeof(int)) return;
        int count = MemoryMarshal.Read<int>(buffer);
        var data = buffer[sizeof(int)..];
        int stride = ipVersion == AfInet ? Marshal.SizeOf<MIB_TCPROW_OWNER_PID>() : Marshal.SizeOf<MIB_TCP6ROW_OWNER_PID>();
        if (count <= 0 || count > data.Length / stride) return;
        result.EnsureCapacity(Math.Min(ushort.MaxValue, count));

        if (ipVersion == AfInet)
        {
            foreach (ref readonly var row in MemoryMarshal.Cast<byte, MIB_TCPROW_OWNER_PID>(data)[..count])
                Add(row.dwLocalPort, row.dwOwningPid);
        }
        else
        {
            foreach (ref readonly var row in MemoryMarshal.Cast<byte, MIB_TCP6ROW_OWNER_PID>(data)[..count])
                Add(row.dwLocalPort, row.dwOwningPid);
        }

        void Add(uint rawPort, uint rawPid)
        {
            int port = (ushort)IPAddress.NetworkToHostOrder((short)(rawPort & 0xFFFF));
            int pid = unchecked((int)rawPid);
            if (port > 0 && pid > 0) result.TryAdd(port, pid);
        }
    }
}
