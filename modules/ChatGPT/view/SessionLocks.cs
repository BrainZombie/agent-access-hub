using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace AIHub;

// Called only by explicit instance management. No file bodies, processes or application settings are opened.
internal static class SessionLocks
{
    const int MaxFiles = 4096, MaxFolders = 4096, MaxDepth = 32;
    const uint MoreData = 234;
    const string Rm = "rstrtmgr.dll";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Affected
    {
        public int Pid;
        public FILETIME Start;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Application;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public uint Type, Status, SessionId, Restartable;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Metadata
    {
        public FileAttributes Attributes;
        public FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
    }

    [DllImport(Rm, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint RmStartSession(out uint handle, uint flags, [Out] StringBuilder key);

    [DllImport(Rm, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint RmRegisterResources(uint handle, uint count, [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] files,
        uint processCount, IntPtr processes, uint serviceCount, IntPtr services);

    [DllImport(Rm, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint RmGetList(uint handle, out uint needed, ref uint count, [Out] Affected[] result, out uint reasons);

    [DllImport(Rm, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint RmEndSession(uint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out Metadata info);

    static void Check(uint error)
    {
        if (error != 0) throw new InvalidOperationException($"Windows 未完成文件占用检查（错误 {error}）。");
    }

    static (uint Volume, uint High, uint Low) Identity(string path, bool directory)
    {
        // Desired access 0, OPEN_REPARSE_POINT and BACKUP_SEMANTICS. Never request file data.
        using var file = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0x00200000 | 0x02000000, IntPtr.Zero);
        if (file.IsInvalid || !GetFileInformationByHandle(file, out var data))
            throw new InvalidOperationException($"无法核实会话目录或文件（错误 {Marshal.GetLastWin32Error()}）。");
        if ((data.Attributes & FileAttributes.ReparsePoint) != 0 ||
            ((data.Attributes & FileAttributes.Directory) != 0) != directory || (!directory && data.Links != 1))
            throw new InvalidOperationException("会话路径包含链接或文件类型变化，无法安全检查。");
        return (data.Volume, data.IdHigh, data.IdLow);
    }

    static Dictionary<string, (uint, uint, uint)> Snapshot(string home)
    {
        if (string.IsNullOrWhiteSpace(home) || home.Length < 3 || !char.IsAsciiLetter(home[0]) ||
            home[1] != ':' || !Path.IsPathFullyQualified(home) || home.IndexOf(':', 2) >= 0 ||
            new DriveInfo(home[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new InvalidOperationException("请使用本机磁盘上的 Codex 目录。");
        string root = Path.GetFullPath(Path.Combine(home, "sessions"));
        string current = root[..3];
        foreach (string part in root[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            Identity(current, true);
        }
        var paths = new Dictionary<string, (uint, uint, uint)>(StringComparer.Ordinal);
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        int folders = 1, files = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false };
        while (pending.Count > 0)
        {
            var (folder, depth) = pending.Pop();
            Identity(folder, true);
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("会话目录含有链接，无法完整检查。");
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    if (++folders > MaxFolders || depth >= MaxDepth)
                        throw new InvalidOperationException("会话目录数量或层级超出检查上限。");
                    pending.Push((entry.FullName, depth + 1));
                    continue;
                }
                if (++files > MaxFiles) throw new InvalidOperationException("会话目录超过 4096 个文件，无法完整检查。");
                if (!entry.Name.StartsWith("rollout-", StringComparison.OrdinalIgnoreCase) ||
                    !entry.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.FullName.Length >= 260) throw new InvalidOperationException("会话文件路径过长，无法确认占用。");
                paths.Add(entry.FullName, Identity(entry.FullName, false));
            }
        }
        if (paths.Count == 0) throw new InvalidOperationException("未找到会话记录文件，无法确认占用。");
        return paths;
    }

    static HashSet<int> Query(uint session)
    {
        uint capacity = 16;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var rows = new Affected[capacity];
            uint count = capacity;
            uint error = RmGetList(session, out uint needed, ref count, rows, out _);
            if (error == MoreData && needed > capacity && needed <= 16384)
            {
                capacity = needed;
                continue;
            }
            Check(error);
            if (count > capacity || needed > count) throw new InvalidOperationException("文件占用列表不完整。");
            var owners = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                if (rows[i].Pid <= 0) throw new InvalidOperationException("无法识别文件占用者。");
                owners.Add(rows[i].Pid);
            }
            return owners;
        }
        throw new InvalidOperationException("文件占用列表正在变化，请稍后重试。");
    }

    internal static HashSet<int> Owners(string codexHome)
    {
        try
        {
            var snapshot = Snapshot(codexHome);
            Check(RmStartSession(out uint session, 0, new StringBuilder(33)));
            try
            {
                foreach (var group in snapshot.Keys.Chunk(256))
                    Check(RmRegisterResources(session, (uint)group.Length, group, 0, IntPtr.Zero, 0, IntPtr.Zero));
                var owners = Query(session);
                var after = Snapshot(codexHome);
                if (after.Count != snapshot.Count || snapshot.Any(p => !after.TryGetValue(p.Key, out var id) || id != p.Value))
                    throw new InvalidOperationException("会话文件已变化，请重新检查。");
                return owners;
            }
            finally { Check(RmEndSession(session)); }
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception)
        {
            // Keep OS path and account information out of status messages.
            throw new InvalidOperationException("无法完整检查本机会话文件，请确认目录、权限和 Windows 服务状态。");
        }
    }
}
