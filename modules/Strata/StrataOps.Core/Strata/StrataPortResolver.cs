using System.Text.Json;

namespace StrataOps.Core;

/// <summary>Resolved Strata port plus the label describing which source supplied it.</summary>
public readonly record struct PortResolution(int Port, string Source);

/// <summary>
/// Single port resolution shared by the panel and the headless CLI: an explicitly requested
/// --port wins, then state\active.json .port (PortRules.Min..Max), then 默认 PortRules.Default.
/// </summary>
public static class StrataPortResolver
{
    public const string SourceFlag = "--port";
    public const string SourceActiveJson = "active.json";
    public const string SourceDefault = "默认";

    // Kept for the headless CLI; the range itself lives in StrataOps.Core.PortRules.
    public static bool IsValidPort(int port) => PortRules.IsValid(port);

    public static PortResolution Resolve(OpsPaths paths, int? requestedPort = null)
    {
        if (requestedPort is int requested && PortRules.IsValid(requested))
            return new PortResolution(requested, SourceFlag);

        return ReadActiveJsonPort(paths) is int port
            ? new PortResolution(port, SourceActiveJson)
            : new PortResolution(PortRules.Default, SourceDefault);
    }

    // 可用 port：文件不存在、字段缺失、值越界、读取/解析失败都视为不可用。
    // ActiveState.Port 的缺省值就是 PortRules.Default，必须回看原文，否则缺字段会被当成 active.json 提供的端口。
    private static int? ReadActiveJsonPort(OpsPaths paths)
    {
        try
        {
            // active.json is replaced atomically (write temp + move); share read/delete so an
            // open read never blocks the replacement or leaves a delete-pending file behind.
            using FileStream stream = File.Open(
                paths.ActiveStatePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            using JsonDocument doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("port", out JsonElement portEl)
                || !portEl.TryGetInt32(out int port)
                || !PortRules.IsValid(port))
            {
                return null;
            }

            return port;
        }
        catch
        {
            return null;
        }
    }
}
