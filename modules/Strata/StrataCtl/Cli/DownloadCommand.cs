using System.Globalization;
using StrataOps.Core.Download;

namespace StrataCtl;

internal static partial class Program
{
    private static int RunDownload(string[] args)
    {
        string? url = null;
        string? hfSpec = null;
        string? hfRev = null;
        bool mirror = false;
        string? outPath = null;
        string? sha256 = null;
        long? size = null;
        int conns = 16;
        string proxy = "auto";
        bool force = false;
        bool json = false;

        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--url"))
            {
                if (!TryReadValue(args, ref i, name, inline, out url, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--hf"))
            {
                if (!TryReadValue(args, ref i, name, inline, out hfSpec, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--rev"))
            {
                if (!TryReadValue(args, ref i, name, inline, out hfRev, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--mirror"))
            {
                if (inline != null)
                {
                    Console.Error.WriteLine(NoValueError(name));
                    return 2;
                }
                mirror = true;
            }
            else if (IsFlag(name, "--out", "-o"))
            {
                if (!TryReadValue(args, ref i, name, inline, out outPath, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--sha256"))
            {
                if (!TryReadValue(args, ref i, name, inline, out sha256, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--size"))
            {
                if (!TryReadValue(args, ref i, name, inline, out string sizeRaw, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
                if (!long.TryParse(sizeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedSize) || parsedSize < 0)
                {
                    Console.Error.WriteLine($"参数 {name} 需要非负整数（收到 \"{sizeRaw}\"）。");
                    return 2;
                }
                size = parsedSize;
            }
            else if (IsFlag(name, "--conns"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, 1, 32, out conns, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--proxy"))
            {
                if (!TryReadValue(args, ref i, name, inline, out proxy, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
            }
            else if (IsFlag(name, "--force"))
            {
                if (inline != null)
                {
                    Console.Error.WriteLine(NoValueError(name));
                    return 2;
                }
                force = true;
            }
            else if (IsFlag(name, "--json", "-json"))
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
                PrintDownloadUsage();
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(hfSpec))
        {
            url = ParallelDownloader.BuildHuggingFaceUrl(hfSpec, hfRev, mirror);
        }

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(outPath))
        {
            Console.Error.WriteLine("必须同时指定 (--url 或 --hf) 与 --out。");
            PrintDownloadUsage();
            return 2;
        }

        var result = ParallelDownloader.DownloadAsync(new DownloadRequest
        {
            Url = url,
            DestinationPath = outPath,
            ExpectedSha256 = sha256,
            ExpectedSize = size,
            Connections = conns,
            ProxyMode = proxy,
            Force = force
        }).GetAwaiter().GetResult();

        if (json)
        {
            WriteJson(result);
        }
        else if (result.Status == "VERIFIED_SKIP")
        {
            Console.WriteLine($"[SKIP] 已通过校验，跳过覆盖: {result.DestinationPath} ({result.Bytes:N0} B, sha256={result.Sha256[..16]}...)");
        }
        else
        {
            Console.WriteLine(
                $"[OK] {result.DestinationPath}: {result.Bytes:N0} B  |  {result.ConnectionsUsed}路并发 ({result.ChunksResumed}/{result.ChunksTotal}续传)  |  {result.ElapsedSeconds:0.00}s ({result.MegabytesPerSecond:0.0} MiB/s)  |  proxy={result.ProxyUsed}  |  sha256={result.Sha256[..16]}...");
        }

        return 0;
    }

    private static void PrintDownloadUsage()
    {
        Console.Error.WriteLine("用法: llm download (--url <URL> | --hf <owner/repo>:<path> [--rev R] [--mirror]) --out <PATH> [--sha256 HEX] [--size N] [--conns 16] [--proxy auto|direct|URL] [--force] [--json]");
    }
}
