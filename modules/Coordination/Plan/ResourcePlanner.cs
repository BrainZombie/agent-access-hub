using StrataOps.Core;

namespace AIHub.Coordination;

public static partial class ResourcePlanner
{
    public static string[] Profiles()
    {
        try
        {
            if (!ServiceLocations.Load()) return [];
            return new ProfileStore(OpsPaths.Default).LoadRegistry().Profiles
                .Select(p => p.Id).Where(id => Display(id) == id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
    }

    public static PlanReport Observe(string target, string? profile = null, double? ramGiB = null,
        double? commitGiB = null, double? vramMiB = null)
    {
        if (target is not ("strata" or "comfy")) throw new ArgumentOutOfRangeException(nameof(target));
        bool locations = ServiceLocations.Load();
        var paths = OpsPaths.Default;
        var o = new Observation(target, Measure());
        if (!locations) o.Missing.Add("服务路径设置不可读，请检查格式和读取权限。");
        var store = new ProfileStore(paths);
        var comfy = new ComfyController(paths);
        ProfileRegistry? registry = null;
        ResolvedProfile? selected = null;
        double? scriptRam = null, scriptVram = null;
        ObservePart("Strata 档位清单", () =>
        {
            if (Exists(paths.ProfilesConfigPath)) registry = store.LoadRegistry();
            else if (target == "strata") o.Invalid.Add("未配置 Strata 档位清单 profiles.json。");
        });
        ObservePart("目标配置", () =>
        {
            if (target == "comfy")
            {
                o.Port = ComfyController.DefaultPort;
                var check = comfy.CheckLauncher(out scriptRam, out scriptVram);
                if (!check.Ok)
                {
                    if (Exists(paths.ComfyLauncherPath)) CheckRead(paths.ComfyLauncherPath);
                    o.Invalid.Add("ComfyUI 启动脚本、便携入口或启动参数无效，请先检查安装配置。");
                }
                else o.Notes.Add("权限 · ComfyUI 启动脚本可读，未执行脚本。");
                return;
            }
            if (registry == null) return;
            bool useDefault = string.IsNullOrWhiteSpace(profile);
            string id = useDefault ? registry.DefaultProfile : profile!;
            if (string.IsNullOrWhiteSpace(id))
            {
                o.Missing.Add("未设置默认档位，请先选择要预演的 Strata 档位。");
                return;
            }
            var entry = store.FindEntry(registry, id);
            if (entry == null || Display(entry.Id) != entry.Id)
            {
                o.Invalid.Add("指定的 Strata 档位不存在或标识无效。");
                return;
            }
            o.Profile = entry.Id;
            selected = store.Resolve(entry);
            o.Port = selected.EffectivePort;
            o.Notes.Add($"Strata {(useDefault ? "默认" : "指定")}档位 · {o.Profile} · {Display(selected.ModelName)} · 上下文 {selected.MaxContext} · 端口 {o.Port}");
            if (!selected.Ready || selected.MaxContext <= 0 ||
                !Directory.Exists(string.IsNullOrWhiteSpace(selected.Config?.Cwd) ? selected.ControlDir : selected.Config.Cwd))
            {
                o.Invalid.Add("Strata 档位未就绪，请核对控制程序、引擎、分词器、模型配置、端口和工作目录。");
                return;
            }
            CheckRead(selected.ControlPythonPath);
            CheckRead(selected.ControlScriptPath);
            CheckRead(selected.Config!.Exe);
            o.Notes.Add("权限 · Strata 档位与程序可读，未启动引擎或加载模型。");
        });
        ObservePart("ComfyUI 实例", () => ObserveComfy(o, comfy));
        ObservePart("Strata 实例", () => ObserveStrata(o, paths, registry, store, selected));
        ObservePart("切换和外部占用状态", () => CheckReservations(o, paths));
        o.Notes.Add("权限范围 · 仅观察，不写配置、不申请租约、不验证写入或控制权限。");
        if (DateTimeOffset.UtcNow - o.ObservedAt > TimeSpan.FromSeconds(10))
            o.Missing.Add("采样时间过长，早期读数可能已失效，请重新预演。");
        return Decide(o, Budget(o, selected?.Entry, scriptRam, scriptVram, ramGiB, commitGiB, vramMiB,
            Environment.GetEnvironmentVariable));

        void ObservePart(string label, Action read)
        {
            try { read(); }
            catch (UnauthorizedAccessException) { o.Missing.Add($"{label}读取权限不足。"); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                o.Missing.Add($"{label}无法核实（{ex.GetType().Name}），请检查配置或重试。");
            }
        }
    }

    private static void CheckRead(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    // File.Exists also returns false on access denial. A hidden lock or lease is
    // not proof that no one owns the device.
    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static void CheckReservations(Observation o, OpsPaths paths)
    {
        if (ExternalReservation.Inspect(paths) is { } reservation)
            (reservation.Unknown ? o.Missing : o.Waiting).Add(reservation.Reason);
    }
}
