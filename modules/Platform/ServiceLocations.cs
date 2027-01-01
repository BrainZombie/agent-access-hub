using System.Text.Json;

namespace StrataOps.Core;

// CLI clients use the same portable locations as the GUI. Load only service
// keys, into this process. Explicit environment values keep precedence.
public static class ServiceLocations
{
    public static bool Load()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AgentAccessHub", "paths.json");
            using var data = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (data.Length > 65536) return false;
            var values = JsonSerializer.Deserialize<Dictionary<string,string>>(data);
            if (values == null) return false;
            foreach (var key in new[]{"STRATA_HOME","STRATA_CLI_HOME","STRATA_PORT","COMFY_HOME","OMP_HOME"})
            {
                string variable = "AGENTHUB_" + key;
                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)) ||
                    !values.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value)) continue;
                if (value.Contains('\0')) return false;
                Environment.SetEnvironmentVariable(variable,value);
            }
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }
}
