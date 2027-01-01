using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private static int RunList(string[] args, ProfileStore store)
    {
        bool json = false;
        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--json", "-json"))
            {
                if (inline != null)
                {
                    Console.Error.WriteLine(NoValueError(name));
                    return 2;
                }
                json = true;
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                Console.Error.WriteLine("用法: llm list [--json]");
                return 2;
            }
        }

        ProfileRegistry reg;
        try { reg = store.LoadRegistry(); }
        catch (FileNotFoundException)
        {
            Console.WriteLine(json ? "[]" : "尚未配置 Strata 档位。运行 llm paths 查看 profiles.json 的位置。");
            return 0;
        }
        var resolved = store.ResolveAll(reg);

        if (json)
        {
            var items = resolved.Select(r => new
            {
                id = r.Entry.Id,
                label = r.Entry.Label,
                tier = r.Entry.Tier,
                compare_only = r.Entry.CompareOnly,
                aliases = r.Entry.Aliases,
                max_context = r.MaxContext,
                port = r.EffectivePort,
                control_dir = r.ControlDir,
                profile_file = r.Entry.ProfileFile,
                ready = r.Ready,
                reason = r.Reason
            }).ToList();

            WriteJson(items);
            return 0;
        }

        var daily = resolved.Where(IsDaily).ToList();
        var compare = resolved.Where(r => !IsDaily(r)).ToList();

        Console.WriteLine($"注册表: {reg.Schema}  默认档: {reg.DefaultProfile}  共 {resolved.Count} 档");
        Console.WriteLine();
        Console.WriteLine($"--- 日常档 ({daily.Count}) ---");
        PrintProfileListDetailed(daily, reg.DefaultProfile);

        Console.WriteLine();
        Console.WriteLine($"--- 对照档 ({compare.Count}) ---");
        PrintProfileListDetailed(compare, reg.DefaultProfile);

        return 0;
    }
}
