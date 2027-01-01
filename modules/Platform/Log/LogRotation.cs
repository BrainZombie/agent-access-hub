namespace StrataOps.Core;

internal static class LogRotation
{
    private static readonly string[] RotationPatterns =
    {
        "serve-*.out",
        "serve-*.err",
        "ready-*.json",
        "panel-*.log.old"
    };

    // 面板实时日志：没有数量窗口，只按显式年龄上限清理。
    private static readonly string[] PanelLogPatterns =
    {
        "panel-ui.log",
        "panel-error.log"
    };

    internal static int Delete(string logDir, int keepLatest, int maxAgeDays)
    {
        if (string.IsNullOrWhiteSpace(logDir) || !Directory.Exists(logDir))
        {
            return 0;
        }

        var dirInfo = new DirectoryInfo(logDir);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<FileInfo>();

        foreach (string pattern in RotationPatterns)
        {
            foreach (var fi in GetFilesSafe(dirInfo, pattern))
            {
                if (seen.Add(fi.FullName))
                {
                    candidates.Add(fi);
                }
            }
        }

        candidates.Sort((a, b) =>
        {
            int cmp = b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
            return cmp != 0 ? cmp : string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
        });

        DateTime cutoffUtc = DateTime.UtcNow.AddDays(-Math.Max(maxAgeDays, 0));
        int safeKeepLatest = Math.Max(keepLatest, 0);
        int deleted = 0;

        // 先无条件保留最新 keepLatest 个；窗口外的文件只有早于年龄上限时才删除。
        for (int i = safeKeepLatest; i < candidates.Count; i++)
        {
            if (candidates[i].LastWriteTimeUtc < cutoffUtc && TryDelete(candidates[i]))
            {
                deleted++;
            }
        }

        // 面板日志不受数量窗口约束：无写入超过 maxAgeDays 才算过期。
        foreach (string pattern in PanelLogPatterns)
        {
            foreach (var fi in GetFilesSafe(dirInfo, pattern))
            {
                if (fi.LastWriteTimeUtc < cutoffUtc && TryDelete(fi))
                {
                    deleted++;
                }
            }
        }

        return deleted;
    }

    private static FileInfo[] GetFilesSafe(DirectoryInfo dirInfo, string pattern)
    {
        try
        {
            return dirInfo.GetFiles(pattern, SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return Array.Empty<FileInfo>();
        }
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
