using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace StrataOps.Core;

/// <summary>
/// Parses Strata engine startup/runtime health signals (Expert Arena, pinned slices,
/// expert cache slots, ADAPT_FETCH, large pages, HC_Q8) safely from the latest engine run
/// in appended log files.
/// </summary>
public static class StrataArenaHealthParser
{
    private const string EngineStartMarker = "engine started:";
    private const int InitialTailBytes = 256 * 1024;
    private const int MaxTailBytes = 4 * 1024 * 1024;
    private const int MaxLatestRunBytes = 128 * 1024;

    private static readonly Regex LoadedGibRegex = new(
        @"expert arena[^\r\n]*[\r\n]+[^\r\n]*loaded ([0-9.]+) GiB|loaded ([0-9.]+) GiB at [0-9.]+ GiB/s",
        RegexOptions.Compiled);

    private static readonly Regex PinnedSlicesRegex = new(
        @"(\d+) slices pinned \((?:([0-9.]+) GiB)\)",
        RegexOptions.Compiled);

    private static readonly Regex ExpertSlotsRegex = new(
        @"expert cache (\d+) slots",
        RegexOptions.Compiled);

    private static readonly Regex AdaptFetchRegex = new(
        @"strata serve:\s*STRATA_ADAPT_FETCH=(\d+)",
        RegexOptions.Compiled);

    private static readonly Regex PageSizeRegex = new(
        @"expert arena:[^\r\n]*large pages \((\d+) B(?:,\s*\d+\s*pieces?)?\)", RegexOptions.Compiled);

    private static readonly Regex PageErrorRegex = new(
        @"large pages refused[^\r\n]*VirtualAlloc error (\d+)", RegexOptions.Compiled);

    private static readonly Regex EmbeddingRegex = new(
        @"token embedding ([A-Za-z0-9_]+) in mapped host memory", RegexOptions.Compiled);

    private static readonly Regex KvModeRegex = new(
        @"--kv\s+([A-Za-z0-9_]+)",
        RegexOptions.Compiled);

    private static readonly Regex KvStreamingRegex = new(
        @"KV streaming:\s*(\d+)\s+of\s+\d+\s+cells",
        RegexOptions.Compiled);

    private static readonly Regex PromptChunkRegex = new(
        @"prompt chunk auto:\s*(\d+)\s+tokens",
        RegexOptions.Compiled);

    private static readonly Regex NcxExpertsRegex = new(
        @"\[ncx\] experts:\s*POOL\s+(\d+)\s+exact-size hot slots[^\r\n]*pinned RAM\s+([0-9.]+)\s+GiB,\s*pageable RAM\s+([0-9.]+)\s+GiB",
        RegexOptions.Compiled);

    private static readonly Regex NcxKvRegex = new(
        @"\[ncx\] streamed DSA KV ON[^\r\n]*\+\s*(\d+)\s+VRAM hot-page cells[^\r\n]*kv=([A-Za-z0-9_]+)",
        RegexOptions.Compiled);

    public static StrataArenaHealth? ReadFromLog(string? logPath)
    {
        if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath))
        {
            return null;
        }

        string text;
        try
        {
            text = ReadLatestRunSlice(logPath);
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return ParseText(text, logPath);
    }

    public static StrataArenaHealth ParseText(string text, string? logPath = null)
    {
        int markerIdx = text.LastIndexOf(EngineStartMarker, StringComparison.Ordinal);
        string scope = markerIdx >= 0 ? text[markerIdx..] : text;
        if (scope.Length > MaxLatestRunBytes)
        {
            scope = scope[..MaxLatestRunBytes];
        }

        bool mmapFallback = scope.Contains("experts via mmap", StringComparison.OrdinalIgnoreCase)
            || scope.Contains("this run reads the experts from the file", StringComparison.OrdinalIgnoreCase)
            || scope.Contains("FileExpertSource:", StringComparison.Ordinal);
        bool arenaDegraded = scope.Contains("not enough RAM for the expert arena", StringComparison.OrdinalIgnoreCase)
            || mmapFallback;

        double? loadedGib = null;
        var loadedMatch = LoadedGibRegex.Match(scope);
        if (loadedMatch.Success)
        {
            string raw = !string.IsNullOrEmpty(loadedMatch.Groups[1].Value)
                ? loadedMatch.Groups[1].Value
                : loadedMatch.Groups[2].Value;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                loadedGib = val;
            }
        }

        int? pinnedSlices = null;
        double? pinnedGib = null;
        var pinnedMatch = PinnedSlicesRegex.Match(scope);
        if (pinnedMatch.Success)
        {
            if (int.TryParse(pinnedMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slices))
            {
                pinnedSlices = slices;
            }
            if (double.TryParse(pinnedMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pgib))
            {
                pinnedGib = pgib;
            }
        }

        int? expertSlots = null;
        var slotsMatch = ExpertSlotsRegex.Match(scope);
        if (slotsMatch.Success &&
            int.TryParse(slotsMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slots))
        {
            expertSlots = slots;
        }

        int? adaptFetch = null;
        var adaptMatch = AdaptFetchRegex.Match(scope);
        if (adaptMatch.Success &&
            int.TryParse(adaptMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int af))
        {
            adaptFetch = af;
        }

        bool largePagesRefused = scope.Contains("large pages refused", StringComparison.OrdinalIgnoreCase);
        int? pageSize = scope.Contains("using 4 KB pages", StringComparison.OrdinalIgnoreCase)
            ? 4096
            : int.TryParse(PageSizeRegex.Match(scope).Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int size) ? size : null;
        int? pageError = int.TryParse(PageErrorRegex.Match(scope).Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int code)
            ? code : null;
        Match embedding = EmbeddingRegex.Match(scope);
        bool hcQ8 = scope.Contains("STRATA_HC_Q8=1", StringComparison.OrdinalIgnoreCase)
                    || scope.Contains("gr_up_q8", StringComparison.OrdinalIgnoreCase);
        bool pinnedAll = scope.Contains("cudaHostRegister PORTABLE ok", StringComparison.OrdinalIgnoreCase);
        if (pinnedAll && pinnedGib == null && loadedGib is double lgVal)
        {
            pinnedGib = lgVal;
        }

        bool pleInRam = scope.Contains("PLE table locked in RAM", StringComparison.OrdinalIgnoreCase);
        // The launch arguments describe intent. Prefer the engine's runtime confirmation.
        string? draftMode = scope.Contains("DFlash2 drafter on", StringComparison.OrdinalIgnoreCase)
            || scope.Contains("dflash2: loaded", StringComparison.OrdinalIgnoreCase)
            ? "DFlash2"
            : scope.Contains("strata mtp: draft layer loaded", StringComparison.OrdinalIgnoreCase) ? "MTP"
            : scope.Contains("loop adapter loaded", StringComparison.OrdinalIgnoreCase) ? "Loop"
            : scope.Contains("strata dflash2: selector codebooks:", StringComparison.OrdinalIgnoreCase) ? "DFlash2"
            : scope.Contains("[ncx] DMTP-5 loaded:", StringComparison.OrdinalIgnoreCase) ? "DMTP-5" : null;

        string? kvMode = null;
        var kvModeMatch = KvModeRegex.Match(scope);
        if (kvModeMatch.Success)
        {
            kvMode = kvModeMatch.Groups[1].Value;
        }

        int? kvStreamingCells = null;
        var kvStreamMatch = KvStreamingRegex.Match(scope);
        if (kvStreamMatch.Success &&
            int.TryParse(kvStreamMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ksc))
        {
            kvStreamingCells = ksc;
        }

        var ncxExpertsMatch = NcxExpertsRegex.Match(scope);
        if (ncxExpertsMatch.Success)
        {
            if (expertSlots == null &&
                int.TryParse(ncxExpertsMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ncxSlots))
            {
                expertSlots = ncxSlots;
            }
            if (double.TryParse(ncxExpertsMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double ncxPinned) &&
                double.TryParse(ncxExpertsMatch.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double ncxPageable))
            {
                if (pinnedGib == null && ncxPinned > 0)
                {
                    pinnedGib = ncxPinned;
                }
                if (loadedGib == null && (ncxPinned + ncxPageable) > 0)
                {
                    loadedGib = ncxPinned + ncxPageable;
                }
                if (ncxPinned > 0 && ncxPageable == 0.0)
                {
                    pinnedAll = true;
                }
            }
        }

        var ncxKvMatch = NcxKvRegex.Match(scope);
        if (ncxKvMatch.Success)
        {
            if (kvStreamingCells == null &&
                int.TryParse(ncxKvMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ncxCells))
            {
                kvStreamingCells = ncxCells;
            }
            if (kvMode == null)
            {
                kvMode = ncxKvMatch.Groups[2].Value;
            }
        }

        int? promptChunkTokens = null;
        var chunkMatches = PromptChunkRegex.Matches(scope);
        if (chunkMatches.Count > 0 &&
            int.TryParse(chunkMatches[^1].Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
        {
            promptChunkTokens = pct;
        }
        bool promptChunkThrottled = Regex.IsMatch(scope, @"prompt chunks stay at \d+", RegexOptions.IgnoreCase);
        bool expertCacheShrunk = scope.Contains("shrinking the expert cache", StringComparison.OrdinalIgnoreCase);

        bool arenaOk = !arenaDegraded && (loadedGib is > 0 || pinnedSlices is > 0 || pinnedAll);

        return new StrataArenaHealth
        {
            LogPath = logPath,
            ArenaOk = arenaOk,
            ArenaDegraded = arenaDegraded,
            ArenaLoadedGib = loadedGib,
            PinnedSlices = pinnedSlices,
            PinnedGib = pinnedGib,
            PinnedAll = pinnedAll,
            PleInRam = pleInRam,
            DraftMode = draftMode,
            KvMode = kvMode,
            KvStreamingCells = kvStreamingCells,
            ExpertSlots = expertSlots,
            AdaptFetch = adaptFetch,
            LargePagesRefused = largePagesRefused,
            PageSizeBytes = pageSize,
            LargePageError = pageError,
            TokenEmbedding = embedding.Success ? embedding.Groups[1].Value : null,
            HcQ8Enabled = hcQ8,
            MmapFallback = mmapFallback,
            PromptChunkTokens = promptChunkTokens,
            PromptChunkThrottled = promptChunkThrottled,
            ExpertCacheShrunk = expertCacheShrunk
        };
    }

    private static string ReadLatestRunSlice(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long len = fs.Length;
        if (len == 0)
        {
            return "";
        }

        int window = (int)Math.Min(len, InitialTailBytes);
        while (true)
        {
            long offset = Math.Max(0, len - window);
            int toRead = (int)(len - offset);
            fs.Seek(offset, SeekOrigin.Begin);

            byte[] buf = new byte[toRead];
            int total = 0;
            while (total < toRead)
            {
                int n = fs.Read(buf, total, toRead - total);
                if (n <= 0) break;
                total += n;
            }

            string chunk = Encoding.UTF8.GetString(buf, 0, total);
            int idx = chunk.LastIndexOf(EngineStartMarker, StringComparison.Ordinal);
            if (idx >= 0)
            {
                string tailFromRun = chunk[idx..];
                return tailFromRun.Length > MaxLatestRunBytes ? tailFromRun[..MaxLatestRunBytes] : tailFromRun;
            }

            if (offset == 0 || window >= MaxTailBytes)
            {
                return chunk.Length > MaxLatestRunBytes ? chunk[^MaxLatestRunBytes..] : chunk;
            }

            window = (int)Math.Min(len, Math.Min(MaxTailBytes, window * 2L));
        }
    }
}
