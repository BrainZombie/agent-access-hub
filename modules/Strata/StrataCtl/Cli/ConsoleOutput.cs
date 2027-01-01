using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private static readonly JsonSerializerOptions JsonOutOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static void WriteJson(object payload)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch
        {
            // stdout 被重定向到不接受编码切换的流时保持原编码。
        }

        Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOutOptions));
    }

    private static string F0(double value) => value.ToString("0", CultureInfo.InvariantCulture);

    private static string F1(double value) => value.ToString("F1", CultureInfo.InvariantCulture);

    private static string FN0(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static void PrintActionResult(ActionResult res)
    {
        string prefix = res.Ok ? "[OK]" : $"[ERR {res.ExitCode.ToString(CultureInfo.InvariantCulture)}]";
        if (!string.IsNullOrWhiteSpace(res.Message))
            Console.WriteLine($"{prefix} {res.Message}");
        if (!string.IsNullOrWhiteSpace(res.Detail))
            Console.WriteLine(res.Detail);
    }

    private static void PrintProfileTable(List<ResolvedProfile> items, string? activeId)
    {
        foreach (var r in items)
        {
            string mark = string.Equals(r.Entry.Id, activeId, StringComparison.OrdinalIgnoreCase) ? "*" : " ";
            string tier = IsDaily(r) ? "日常" : "对照";
            string state = r.Ready ? "READY  " : "MISSING";
            string aliases = r.Entry.Aliases.Count > 0 ? string.Join(",", r.Entry.Aliases) : "-";
            Console.WriteLine($" {mark}[{tier}] [{state}] {r.Entry.Id,-24} {FormatCtxShort(r.MaxContext),5}  别名: {aliases,-20}  {r.Entry.Label}");
        }
    }

    private static void PrintProfileListDetailed(List<ResolvedProfile> items, string defaultProfile)
    {
        if (items.Count == 0)
        {
            Console.WriteLine("  (无)");
            return;
        }

        foreach (var r in items)
        {
            string defTag = string.Equals(r.Entry.Id, defaultProfile, StringComparison.OrdinalIgnoreCase) ? " [默认]" : "";
            string state = r.Ready ? "READY  " : "MISSING";
            string aliases = r.Entry.Aliases.Count > 0 ? string.Join(", ", r.Entry.Aliases) : "-";
            string ctrlLeaf = GetLeafName(r.ControlDir);
            Console.WriteLine($"  [{state}] {r.Entry.Id}{defTag}");
            Console.WriteLine($"           标签: {r.Entry.Label}  |  ctx: {FormatCtxShort(r.MaxContext)} ({FN0(r.MaxContext)})  |  ctl: {ctrlLeaf}");
            Console.WriteLine($"           别名: {aliases}");
            if (!string.IsNullOrWhiteSpace(r.Entry.Purpose))
                Console.WriteLine($"           用途: {r.Entry.Purpose}");
            if (!r.Ready && !string.IsNullOrWhiteSpace(r.Reason))
                Console.WriteLine($"           缺失: {r.Reason}");
        }
    }

    private static string FormatCtxShort(int ctx)
    {
        if (ctx <= 0) return "—";
        if (ctx >= 1048576 && ctx % 1048576 == 0) return $"{(ctx / 1048576).ToString(CultureInfo.InvariantCulture)}M";
        if (ctx >= 1024 && ctx % 1024 == 0) return $"{(ctx / 1024).ToString(CultureInfo.InvariantCulture)}K";
        return ctx.ToString(CultureInfo.InvariantCulture);
    }

    private static string GetLeafName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "-";
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? trimmed : leaf;
    }

    private static bool IsDaily(ResolvedProfile r) =>
        !r.Entry.CompareOnly && string.Equals(r.Entry.Tier, "daily", StringComparison.OrdinalIgnoreCase);
}
