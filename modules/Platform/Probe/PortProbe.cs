using System;

namespace StrataOps.Core;

/// <summary>
/// One definition of "this port is listening" (H5): the TCP table (IPv4 + IPv6) reports an owning
/// pid, or a loopback connect succeeds. Every port-liveness decision goes through here.
/// </summary>
public interface IPortProbe
{
    bool IsListening(int port, int connectTimeoutMs = 260);
}

public sealed class PortProbe : IPortProbe
{
    public static PortProbe Instance { get; } = new(Win32SystemOps.Instance, HttpProbeClient.Instance);

    private readonly ISystemOps _sys;
    private readonly IProbeClient _probe;

    public PortProbe(ISystemOps sys, IProbeClient probe)
    {
        _sys = sys ?? throw new ArgumentNullException(nameof(sys));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    public bool IsListening(int port, int connectTimeoutMs = 260)
    {
        if (port <= 0 || port > 65535)
        {
            return false;
        }

        try
        {
            if (_sys.GetListeningTcpPorts().ContainsKey(port))
            {
                return true;
            }
        }
        catch
        {
            // Port table unavailable: fall back to the loopback connect probe.
        }

        return _probe.IsPortOpen(port, connectTimeoutMs);
    }
}
