using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    /// <summary>
    /// 只保护独占句柄/标记内容的本地字段，不跨越 emit（用户回调可能重入 Stop/Switch）。
    /// </summary>
    private readonly object _switchLockGate = new();

    // 整个切换/停止生命周期持有的独占守卫句柄；DeleteOnClose 保证进程崩溃时系统也会删掉它。
    private FileStream? _switchLockGuard;
    private string? _switchLockMarker;

    // 同一实例内并发 Acquire 的仲裁：失败方立即返回，绝不接触胜方的句柄或标记。
    private int _switchLockAcquiring;
    private int _switchLockOwnerThreadId;
    private volatile bool _lockHeldBySelf;

    // 锁文件内容的分词分隔符；常量数组复用，避免每次解析都分配。
    private static readonly char[] LockTokenSeparators = { ' ', '\t', '\r', '\n', ';', ',' };

    private string SwitchLockGuardPath => _paths.LockPath + ".guard";

    private ActionResult? AcquireSwitchLock(SwitchOptions opt, Action<string, string> emit)
    {
        // Same-instance concurrent callers lose immediately: the winner keeps its handle and marker.
        // This runs before any directory/file side effect so a losing caller cannot throw its way
        // into ReleaseSwitchLock (which must never touch the winner's ownership).
        if (Interlocked.CompareExchange(ref _switchLockAcquiring, 1, 0) != 0)
        {
            var (busyPid, busyAge) = ReadSwitchLock();
            return LockHeldResult(busyPid, busyAge, sameInstance: true);
        }

        double staleMinutes = opt.LockStaleMinutes > 0 ? opt.LockStaleMinutes : 5.0;
        const int maxAttempts = 4;

        FileStream? guard = null;
        bool adopted = false;

        try
        {
            lock (_switchLockGate)
            {
                if (_lockHeldBySelf || _switchLockGuard != null)
                {
                    var (selfPid, selfAge) = ReadSwitchLock();
                    return LockHeldResult(selfPid, selfAge, sameInstance: true);
                }
            }

            Directory.CreateDirectory(_paths.StateDir);
            Directory.CreateDirectory(_paths.LogDir);

            try
            {
                // The sidecar is the real cross-process mutex: FileShare.None makes two switchers
                // mutually exclusive before either inspects, deletes or recreates the legacy marker.
                guard = new FileStream(
                    SwitchLockGuardPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.DeleteOnClose);
            }
            catch (UnauthorizedAccessException ex)
            {
                return ActionResult.Fail(
                    SwitchExitCode.Error,
                    $"无法创建切换锁 {_paths.LockPath}: {ex.Message}");
            }
            catch (IOException)
            {
                // Another process owns the guard. Its marker may not be written yet.
                var (pid, ageMinutes) = ReadSwitchLock();
                return LockHeldResult(pid, ageMinutes, sameInstance: false);
            }

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                string marker = BuildSwitchLockContent();
                bool created = false;

                try
                {
                    byte[] payload = Encoding.UTF8.GetBytes(marker);
                    using (var stream = new FileStream(
                               _paths.LockPath,
                               FileMode.CreateNew,
                               FileAccess.Write,
                               FileShare.None))
                    {
                        created = true;
                        stream.Write(payload, 0, payload.Length);
                        stream.Flush();
                    }

                    // Adopt only after the marker is fully written; a loser never reaches this point.
                    lock (_switchLockGate)
                    {
                        _switchLockGuard = guard!;
                        _switchLockMarker = marker;
                        _switchLockOwnerThreadId = Environment.CurrentManagedThreadId;
                        _lockHeldBySelf = true;
                        adopted = true;
                    }
                    return null;
                }
                catch (UnauthorizedAccessException ex)
                {
                    if (created)
                    {
                        TryDeleteSwitchLockMarker();
                    }
                    return ActionResult.Fail(
                        SwitchExitCode.Error,
                        $"无法创建切换锁 {_paths.LockPath}: {ex.Message}");
                }
                catch (IOException)
                {
                    if (created)
                    {
                        // The file was created by us but writing it failed: never leave a partial
                        // marker that we did not claim.
                        TryDeleteSwitchLockMarker();
                        return ActionResult.Fail(
                            SwitchExitCode.Error,
                            $"无法写入切换锁 {_paths.LockPath}");
                    }
                }

                // CreateNew lost to an existing marker (legacy owner or a marker that just appeared).
                // The guard handle is already ours, so inspection and takeover are now race-free
                // against other guard-aware switchers.
                var (pid, ageMinutes) = ReadSwitchLock();
                if (pid == 0 && !LockMarkerExists())
                {
                    continue; // vanished between CreateNew and the read; retry under the same guard
                }

                // Held while the recorded owner is alive; otherwise the stale window still protects a
                // lock whose pid field is unreadable or belongs to a crashed switcher that just exited.
                bool held = pid == Environment.ProcessId ||
                            (pid > 0 && _sys.IsProcessAlive(pid)) ||
                            ageMinutes < staleMinutes;

                if (held)
                {
                    return LockHeldResult(pid, ageMinutes, sameInstance: false);
                }

                emit(
                    "lock",
                    $"清理过期锁文件（pid={(pid > 0 ? pid.ToString(CultureInfo.InvariantCulture) : "?")}，" +
                    $"{ageMinutes.ToString("F1", CultureInfo.InvariantCulture)} 分钟前）");

                try
                {
                    File.Delete(_paths.LockPath);
                }
                catch (IOException)
                {
                    // Another switcher got there first; retry the atomic create below.
                }
                catch (UnauthorizedAccessException)
                {
                    // Same: the retry decides by re-reading the lock.
                }
            }

            return ActionResult.Fail(
                SwitchExitCode.LockHeld,
                $"无法接管切换锁 {_paths.LockPath}",
                "锁文件无法删除，请确认没有其它切换进程后手动删除。");
        }
        finally
        {
            if (!adopted)
            {
                try
                {
                    guard?.Dispose();
                }
                catch
                {
                    // best effort
                }
            }

            Volatile.Write(ref _switchLockAcquiring, 0);
        }
    }

    /// <summary>
    /// H2 heartbeat: keeps the lock fresh during long polling loops so a slow switch is not stolen.
    /// Only refreshes the marker this instance actually wrote.
    /// </summary>
    private void TouchSwitchLock()
    {
        string? marker;
        lock (_switchLockGate)
        {
            if (!_lockHeldBySelf ||
                _switchLockGuard == null ||
                _switchLockOwnerThreadId != Environment.CurrentManagedThreadId)
            {
                return;
            }

            marker = _switchLockMarker;
        }

        if (marker == null)
        {
            return;
        }

        try
        {
            if (SwitchLockMarkerMatches(marker))
            {
                File.SetLastWriteTimeUtc(_paths.LockPath, DateTime.UtcNow);
            }
        }
        catch
        {
            // best effort
        }
    }

    private void ReleaseSwitchLock()
    {
        FileStream? guard;
        string? marker;

        lock (_switchLockGate)
        {
            // A concurrent loser never sets these fields, and only the acquiring thread may release,
            // so a loser can never release the winner.
            if (!_lockHeldBySelf ||
                _switchLockGuard == null ||
                _switchLockOwnerThreadId != Environment.CurrentManagedThreadId)
            {
                return;
            }

            _lockHeldBySelf = false;
            _switchLockOwnerThreadId = 0;
            guard = _switchLockGuard;
            _switchLockGuard = null;
            marker = _switchLockMarker;
            _switchLockMarker = null;
        }

        try
        {
            // H2: only the exact marker this instance wrote may be deleted. Never touch another owner.
            if (marker != null && SwitchLockMarkerMatches(marker))
            {
                File.Delete(_paths.LockPath);
            }
        }
        catch
        {
            // best effort; the guard handle still keeps the next acquirer out until we dispose it
        }
        finally
        {
            try
            {
                guard.Dispose();
            }
            catch
            {
                // best effort
            }
        }
    }

    private ActionResult LockHeldResult(int pid, double ageMinutes, bool sameInstance)
    {
        string owner = pid > 0 ? pid.ToString(CultureInfo.InvariantCulture) : "?";
        string message = sameInstance
            ? $"本进程已有切换/停止操作正在持锁（{_paths.LockPath}）"
            : $"另一个切换正在进行（锁 {_paths.LockPath}，pid={owner}，" +
              $"{ageMinutes.ToString("F1", CultureInfo.InvariantCulture)} 分钟前）";

        return ActionResult.Fail(
            SwitchExitCode.LockHeld,
            message,
            "等待当前切换完成，或确认无切换进程后手动删除锁文件。");
    }

    private bool LockMarkerExists()
    {
        try
        {
            return File.Exists(_paths.LockPath);
        }
        catch
        {
            return false;
        }
    }

    private bool SwitchLockMarkerMatches(string expected)
    {
        try
        {
            return File.Exists(_paths.LockPath) &&
                   string.Equals(
                       File.ReadAllText(_paths.LockPath, Encoding.UTF8),
                       expected,
                       StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private void TryDeleteSwitchLockMarker()
    {
        try
        {
            File.Delete(_paths.LockPath);
        }
        catch
        {
            // best effort
        }
    }

    private static string BuildSwitchLockContent()
        => $"pid={Environment.ProcessId} at={DateTimeOffset.Now:O}\n";

    private (int Pid, double AgeMinutes) ReadSwitchLock()
    {
        double ageMinutes = 0;
        try
        {
            if (File.Exists(_paths.LockPath))
            {
                ageMinutes = Math.Max(0, (DateTime.UtcNow - File.GetLastWriteTimeUtc(_paths.LockPath)).TotalMinutes);
            }
        }
        catch
        {
            ageMinutes = 0;
        }

        int pid = 0;
        try
        {
            pid = ParseLockPid(File.ReadAllText(_paths.LockPath, Encoding.UTF8));
        }
        catch
        {
            pid = 0;
        }

        return (pid, ageMinutes);
    }

    private static int ParseLockPid(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return 0;
        }

        foreach (string token in content.Split(
                     LockTokenSeparators,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (!token.StartsWith("pid=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (int.TryParse(token.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid) && pid > 0)
            {
                return pid;
            }
        }

        return 0;
    }
}
