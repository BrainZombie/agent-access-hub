using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class OmpController
{
    private bool IsLocalStudio(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            string? name = Path.GetFileNameWithoutExtension(_sys.ListProcesses().FirstOrDefault(p => p.Pid == pid)?.Name);
            if (!string.Equals(name, "node", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(name, "OMP Studio", StringComparison.OrdinalIgnoreCase)) return false;
            using var owner = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            return owner.SessionId == self.SessionId && TryGetProcessImagePath(pid) is string path &&
                IsStudioImagePath(path) && !owner.HasExited;
        }
        catch { return false; }
    }

    private bool IsStudioImagePath(string imagePath)
    {
        // A configured directory may contain unrelated applications. Only match
        // the desktop executable and the bundled host, never a directory tree.
        return string.Equals(imagePath, _paths.OmpDesktopExe, StringComparison.OrdinalIgnoreCase)
            || (_paths.OmpHostInstalled && string.Equals(imagePath,
                Path.Combine(_paths.OmpStudioDir, "node", "node.exe"), StringComparison.OrdinalIgnoreCase));
    }

    private static string? TryGetProcessImagePath(int pid)
    {
        if (pid <= 0)
            return null;

        string native = TryQueryFullProcessImageName(pid);
        if (native.Length > 0)
            return native;

        // 回退：仅当本机架构一致且权限足够时 MainModule 才可用，异常一律吞掉。
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.MainModule?.FileName;
        }
        catch
        {
            // 受保护或已退出的进程读不到镜像路径时，宁可不匹配，也不退回按名字猜。
            return null;
        }
    }

    // 失败（进程已退出、拒绝访问、缓冲区不足）返回空串，绝不抛出。
    private static string TryQueryFullProcessImageName(int pid)
    {
        nint handle = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation,
            bInheritHandle: false,
            (uint)pid);
        if (handle == 0)
            return "";

        try
        {
            var buffer = new StringBuilder((int)QueryImagePathBufferChars);
            uint size = QueryImagePathBufferChars;
            if (!NativeMethods.QueryFullProcessImageNameW(handle, 0, buffer, ref size))
                return "";

            return size == 0 || size > QueryImagePathBufferChars ? "" : buffer.ToString(0, (int)size);
        }
        catch
        {
            return "";
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private bool AnyProcessAlive(List<int> pids)
    {
        foreach (int pid in pids)
        {
            if (_sys.IsProcessAlive(pid))
                return true;
        }

        return false;
    }

    // host 把「命名管道名 + token」写在 AppData 里；测试可注入临时路径。
    private string HostEndpointPath
        => _hostEndpointPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "omp-studio",
            "web",
            "host-endpoint.json");

    // 独占打开成功 = 没有进程持有该文件。文件不存在同样视为已释放。
    private static bool TryOpenExclusive(string path)
    {
        if (!File.Exists(path))
            return true;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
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

    private bool IsHostEndpointReleased() => TryOpenExclusive(HostEndpointPath);

    private DateTime HostEndpointWriteTimeUtc()
    {
        string path = HostEndpointPath;
        return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
    }

    // Never evict other instances, retry forcefully or modify their endpoint files.
    private bool DrainStoppedProcesses(List<int> stoppedPids)
    {
        for (int waited = 0; waited < RestartDrainBudgetMs; waited += RestartDrainStepMs)
        {
            if (!AnyProcessAlive(stoppedPids) && IsHostEndpointReleased()) return true;
            Thread.Sleep(RestartDrainStepMs);
        }
        return false;
    }
}
