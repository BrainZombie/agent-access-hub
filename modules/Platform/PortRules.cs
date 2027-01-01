namespace StrataOps.Core;

/// <summary>
/// TCP port contract shared by the registry, profile_file and the UI.
/// Missing ports fall back to <see cref="Default"/>; explicitly written values
/// outside <see cref="Min"/>..<see cref="Max"/> are rejected instead of being clamped.
/// </summary>
public static class PortRules
{
    public const int Min = 1;
    public const int Max = 65535;
    public const int Default = 8080;

    public static bool IsValid(int port) => port >= Min && port <= Max;
}
