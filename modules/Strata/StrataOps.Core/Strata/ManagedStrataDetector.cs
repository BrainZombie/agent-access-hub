using System;
using System.IO;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    public bool IsManagedStrataProcess(ProcessSummary? proc, ProfileRegistry reg)
    {
        if (proc == null || string.IsNullOrWhiteSpace(proc.CommandLine))
            return false;

        string cmd = proc.CommandLine;
        if (!cmd.Contains("strata.py", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!ServeWordRegex.IsMatch(cmd))
            return false;

        string normalizedCmd = cmd.Replace('/', '\\');

        if (reg?.Profiles != null)
        {
            foreach (var entry in reg.Profiles)
            {
                if (string.IsNullOrWhiteSpace(entry.ProfileFile))
                    continue;
                string normalizedFile = entry.ProfileFile.Replace('/', '\\');
                if (normalizedCmd.Contains(normalizedFile, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(_paths.ProfilesDir))
        {
            string normalizedDir = _paths.ProfilesDir.Replace('/', '\\').TrimEnd('\\');
            if (ContainsPathPrefix(normalizedCmd, normalizedDir))
                return true;
        }

        return false;
    }

    /// <summary>
    /// M12: a positive registry-profile match — the command line names a profile file registered in
    /// this registry, or the engine exe that this registry's profile file resolves to. Anything else
    /// is not considered managed, so it is never killed by a sweep.
    /// </summary>
    private bool MatchesRegistryProfile(string? commandLine, ProfileRegistry? reg)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || reg?.Profiles == null)
        {
            return false;
        }

        string normalizedCmd = commandLine!.Replace('/', '\\');

        foreach (var entry in reg.Profiles)
        {
            if (entry == null)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(entry.ProfileFile) &&
                ContainsPathPrefix(normalizedCmd, entry.ProfileFile.Replace('/', '\\')))
            {
                return true;
            }

            string? exe = _store.Resolve(entry).Config?.Exe;
            if (!string.IsNullOrWhiteSpace(exe) &&
                ContainsPathPrefix(normalizedCmd, exe!.Replace('/', '\\')))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Process names that can carry a Strata serve/engine: the control python plus the engine exes.
    /// </summary>
    private static bool IsStrataServeProcessName(string? name)
    {
        string baseName = Path.GetFileNameWithoutExtension(name ?? "");
        return string.Equals(baseName, "strata", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(baseName, "python", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(baseName, "python3", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(baseName, "pythonw", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool LooksLikeElevationMismatch(ProcessSummary? proc, ActiveState? active)
    {
        return proc != null &&
               proc.Pid > 0 &&
               string.IsNullOrWhiteSpace(proc.CommandLine) &&
               IsStrataServeProcessName(proc.Name) &&
               active != null &&
               active.Pid == proc.Pid;
    }

    private static bool ContainsPathPrefix(string normalizedCmd, string normalizedDir)
    {
        if (string.IsNullOrEmpty(normalizedDir))
            return false;

        int start = 0;
        while (start < normalizedCmd.Length)
        {
            int idx = normalizedCmd.IndexOf(normalizedDir, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            int end = idx + normalizedDir.Length;
            if (end >= normalizedCmd.Length)
                return true;

            char next = normalizedCmd[end];
            if (next == '\\' || next == '"' || next == '\'' || char.IsWhiteSpace(next))
                return true;

            start = idx + 1;
        }

        return false;
    }
}
