using System.Globalization;
using StrataOps.Core;

namespace AIHub.Coordination;

public static partial class ResourcePlanner
{
    // Resolve per field, preserving the launcher's or the selected profile's minimum
    // even if somebody requests less in the preview. Invalid inputs must stay JSON-safe.
    internal static PlanBudget Budget(Observation o, ProfileEntry? entry, double? scriptRam, double? scriptVram,
        double? ramGiB, double? commitGiB, double? vramMiB, Func<string, string?> env)
    {
        Threshold Config(double? n, string source)
        {
            if (n == null || n == 0) return new(null, "未设置");
            if (n > 0 && double.IsFinite(n.Value)) return new(n, source);
            o.Invalid.Add($"{source} 的门槛无效。");
            return new(null, source);
        }
        Threshold EnvironmentOr(Threshold fallback, params string[] keys)
        {
            foreach (var key in keys)
            {
                if (env(key) is not { } raw) continue;
                return Config(double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    && n > 0 ? n : double.NaN, key);
            }
            return fallback;
        }
        Threshold Requested(Threshold floor, double? request, string unit)
        {
            if (request == null) return floor;
            if (request <= 0 || !double.IsFinite(request.Value))
            {
                o.Invalid.Add($"自定义{unit}门槛必须为有限正数。");
                return floor;
            }
            if (request < floor.Value)
            {
                o.Notes.Add($"自定义{unit}低于启动门槛，沿用较高的 {floor.Source} 要求。");
                return floor;
            }
            return new(request, "本次指定");
        }
        Threshold ram, commit, vram;
        if (o.Target == "comfy")
        {
            var fallbackRam = scriptRam != null ? Config(scriptRam, "便携启动器")
                : Config(o.Resources.TotalRamGiB * 0.1, "物理内存的 10%");
            var fallbackVram = scriptVram != null ? Config(scriptVram, "便携启动器")
                : Config(o.Resources.Devices is [var device] ? device.TotalMiB * 0.1 : null, "显存的 10%");
            ram = EnvironmentOr(fallbackRam, "AGENTHUB_COMFY_MIN_RAM_GIB", "COMFY_MIN_FREE_RAM_GIB");
            commit = EnvironmentOr(new(ram.Value, "沿用启动 RAM 门槛"), "AGENTHUB_COMFY_MIN_COMMIT_GIB");
            vram = EnvironmentOr(fallbackVram, "AGENTHUB_COMFY_MIN_VRAM_MIB", "COMFY_MIN_FREE_VRAM_MIB");
        }
        else
        {
            ram = Config(entry?.MinRamGib, "档位 min_ram_gib");
            commit = entry?.MinCommitAvailableGib is double n ? Config(n, "档位 min_commit_available_gib")
                : new(ram.Value, "沿用档位 RAM 门槛");
            vram = Config(entry?.MinFreeVramMib, "档位 min_free_vram_mib");
        }
        return new(Requested(ram, ramGiB, "内存"), Requested(commit, commitGiB, "提交"), Requested(vram, vramMiB, "显存"));
    }
}
