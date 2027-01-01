using System.Collections;
using System.Text;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps
{
    private static byte[] BuildUnicodeEnvironmentBlock(Dictionary<string, string?>? overrides)
    {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && !string.IsNullOrEmpty(key))
            {
                env[key] = entry.Value?.ToString() ?? "";
            }
        }

        if (overrides != null)
        {
            foreach (var kv in overrides)
            {
                if (string.IsNullOrEmpty(kv.Key))
                {
                    continue;
                }

                if (kv.Value is null)
                {
                    env.Remove(kv.Key);
                }
                else
                {
                    env[kv.Key] = kv.Value;
                }
            }
        }

        var sb = new StringBuilder(4096);
        foreach (var kv in env)
        {
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        if (sb.Length == 0)
        {
            sb.Append('\0');
        }
        sb.Append('\0');
        return Encoding.Unicode.GetBytes(sb.ToString());
    }
}
