using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private static int PrintComfyCheck(OpsPaths paths, string[] args)
    {
        if (args.Length != 0) return 2;
        var result = new ComfyController(paths).Preflight();
        PrintActionResult(result);
        return result.ExitCode;
    }

    // Explicit composition only. Neither single-service page loads the other controller.
    private static int RunPreset(string[] args, StrataController engine, ProfileStore store, OmpController studio)
    {
        if (args is not ["start" or "stop", var value, var profile] ||
            !int.TryParse(value, out int port) || !PortRules.IsValid(port))
        {
            Console.Error.WriteLine("llm preset start <port> <profile> | llm preset stop <port> -");
            return 2;
        }
        bool start = args[0] == "start";
        if (start)
        {
            var entry = store.FindEntry(store.LoadRegistry(), profile);
            if (entry == null || !store.Resolve(entry).Ready || !File.Exists(OpsPaths.Default.OmpDesktopExe))
            {
                Console.Error.WriteLine("目标档位或 OMP Studio 不可用，未启动组合。");
                return 2;
            }
        }
        var omp = studio.GetStatus();
        var snapshot = engine.GetSnapshot(port);
        if ((omp.PortOpen && !omp.CanControl) || (snapshot.PortOpen && !snapshot.CanControl)
            || !string.IsNullOrEmpty(snapshot.SnapshotError))
        {
            Console.Error.WriteLine("Strata 或 OMP Studio 运行状态不明、忙碌或受限，未执行组合。");
            return 3;
        }
        Console.WriteLine("组合成员  Strata + OMP Studio");
        var result = snapshot.PortOpen == start ? ActionResult.Success("已处于目标状态，跳过") :
            start ? engine.Switch(profile, new SwitchOptions { Port = port }, Console.WriteLine)
                  : engine.Stop(port, Console.WriteLine);
        Console.Write("Strata  ");
        PrintActionResult(result);
        if (!result.Ok) { Console.WriteLine("OMP Studio  已跳过"); return result.ExitCode; }
        var next = omp.PortOpen == start ? ActionResult.Success("已处于目标状态，跳过") :
            start ? studio.Start(Console.WriteLine) : studio.Stop(Console.WriteLine);
        Console.Write("OMP Studio  ");
        PrintActionResult(next);
        return next.ExitCode;
    }
}
