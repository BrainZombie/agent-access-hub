#nullable enable
using System.IO;
using System.Security;
using System.Security.Cryptography;

namespace AdminLauncher;

internal static class TrustedLauncher
{
    // Only the EXE directory determines package layout. Never use the current
    // working directory, PATH, a user registry key or an adjacent hash file.
    internal static string PathInPackage()
    {
        string process = Environment.ProcessPath ?? throw new SecurityException();
        if (!Path.IsPathFullyQualified(process) || process.StartsWith(@"\\", StringComparison.Ordinal))
            throw new SecurityException();
        var dir = new FileInfo(process).Directory ?? throw new SecurityException();
#if HUB_CHATGPT_PROBE
        if (!dir.Name.Equals("modules", StringComparison.OrdinalIgnoreCase)) throw new SecurityException();
        dir = dir.Parent ?? throw new SecurityException();
#endif
        if (!File.Exists(Path.Combine(dir.FullName, "AgentHub.exe"))) throw new SecurityException();
        return Path.Combine(dir.FullName, "tools", "ChatGPT", "ChatGPTAdminLauncher.exe");
    }

    internal static FileStream Open()
    {
        string path = PathInPackage();
        for (FileSystemInfo? p = new FileInfo(path); p != null;
             p = p is FileInfo file ? file.Directory : ((DirectoryInfo)p).Parent)
            if ((p.Attributes & FileAttributes.ReparsePoint) != 0) throw new SecurityException();

        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream),
                    Convert.FromHexString(ChatGPTDigest.Value)))
                throw new SecurityException();
            stream.Position = 0;
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }
}
