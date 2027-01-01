using System.Globalization;
using System.Text;

namespace StrataOps.Core;

public sealed partial class GpuLeaseArbiter
{
    /// <summary>
    /// The recovery drill: a child takes the fence, publishes a lease and kills itself without
    /// releasing anything; the parent then has to see WAIT_ABANDONED on its next acquisition and find
    /// no residual.
    /// </summary>
    /// <remarks>
    /// Three corrections to the obvious implementation, all found by running it:
    /// <list type="number">
    /// <item>WAIT_ABANDONED is not reproducible on this machine (see <see cref="GpuLeaseSession"/>), so
    /// the drill does NOT fail on that observation. It records what the fence reported and passes or
    /// fails on things that are deterministic: the stale record must be judged expired by evidence, the
    /// repair must remove it, and the kernel must reclaim the granted tree through KILL_ON_JOB_CLOSE.</item>
    /// <item>The child dies without releasing anything, so its exit is the event under test; the parent
    /// waits for that exit before it touches the fence or the record.</item>
    /// <item>A green drill that only says "passed" is worth little here, so the first line of the result
    /// is the fence observation itself, in plain words.</item>
    /// </list>
    /// </remarks>
    public GpuLeaseResult VerifyAbandonRecovery(int timeoutMs = 60000)
    {
        var result = new GpuLeaseResult();
        string exe = Environment.ProcessPath ?? "";
        if (string.IsNullOrWhiteSpace(exe))
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, "无法定位自身可执行文件");
        }

        var child = RunAbandonChild(exe, fenceOnly: false, timeoutMs);
        if (!child.ok)
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, $"弃养子进程失败：{child.output}");
        }

        result.Step("child", GpuLeaseStepStatus.Info, $"弃养子进程 pid={child.pid} 输出: {child.output.Trim()}");

        var record = _store.Read();
        if (record == null
            || !string.Equals(record.Holder, HolderComfy, StringComparison.Ordinal)
            || !string.Equals(record.LeaseUuid, child.leaseUuid, StringComparison.Ordinal))
        {
            return GpuLeaseResult.Fail(
                GpuLeaseExitCode.Error,
                "弃养后租约记录缺失或被改写：无法证明「进程死亡但没交还」这一现场",
                child.output);
        }

        result.Step("stale", GpuLeaseStepStatus.Ok, $"遗留租约 {record.Holder}/{record.LeaseUuid}（写入者 pid={record.Pid}）");

        bool expired = GpuLeaseStore.IsExpired(record, _settings.LeaseMaxAgeMinutes, _sys, out string reason);
        if (!expired)
        {
            return GpuLeaseResult.Fail(
                GpuLeaseExitCode.Error,
                "弃养后遗留租约没有被判为过期",
                $"pid={record.Pid} 仍被判定为存活；这是过期判定逻辑的问题。");
        }

        result.Step("stale", GpuLeaseStepStatus.Ok, $"遗留租约被判过期：{reason}");

        var observedFence = GpuLeaseSession.TryEnter(TimeSpan.FromSeconds(0), out var mutexResult);
        var session = observedFence?.AbandonedOnEntry == true
            ? observedFence
            : GpuLeaseSession.TryEnter(TimeSpan.FromSeconds(30), out mutexResult);
        if (session == null)
        {
            return GpuLeaseResult.Fail(GpuLeaseExitCode.Blocked, "弃养后无法取得围栏", "围栏可能被另一个活着的进程持有。");
        }

        try
        {
            if (mutexResult == GpuLeaseMutexResult.AcquiredAfterAbandon)
            {
                result.Step("fence", GpuLeaseStepStatus.Ok, "重新取得围栏时报 WAIT_ABANDONED（自恢复信号本机可见）");
            }
            else
            {
                result.Step(
                    "fence",
                    GpuLeaseStepStatus.Info,
                    $"重新取得围栏时报 {mutexResult}（本机未能复现 WAIT_ABANDONED；恢复依赖下方的过期判定与作业回收，不依赖该信号）");
            }

            var repair = new GpuLeaseResult();
            RepairStaleRecord(repair);
            foreach (var step in repair.Steps)
            {
                result.Steps.Add(step);
            }

            var after = _store.Read();
            if (after != null && string.Equals(after.LeaseUuid, record.LeaseUuid, StringComparison.Ordinal))
            {
                return GpuLeaseResult.Fail(GpuLeaseExitCode.Error, "过期租约没有被清理");
            }

            int strataPortPid = _sys.GetPortOwnerPid(_settings.StrataPort);
            int comfyPortPid = _sys.GetPortOwnerPid(_settings.ComfyPort);
            if (strataPortPid > 0
                || comfyPortPid > 0
                || _sys.IsProcessAlive(child.pid)
                || (child.targetPid > 0 && _sys.IsProcessAlive(child.targetPid)))
            {
                return GpuLeaseResult.Fail(
                    GpuLeaseExitCode.Error,
                    "弃养后仍有残留在跑",
                    $":{_settings.StrataPort} pid={strataPortPid}，:{_settings.ComfyPort} pid={comfyPortPid}，"
                    + $"弃养进程存活={_sys.IsProcessAlive(child.pid)}，被托管进程存活={_sys.IsProcessAlive(child.targetPid)}");
            }

            result.Step("residual", GpuLeaseStepStatus.Ok, "无残留：两个端口空闲，弃养进程与被托管进程都不在（KILL_ON_JOB_CLOSE 生效）");
            result.Ok = true;
            result.ExitCode = (int)GpuLeaseExitCode.Ok;
            result.Code = GpuLeaseExitCode.Ok;
            result.Message = mutexResult == GpuLeaseMutexResult.AcquiredAfterAbandon
                ? "弃养恢复演练通过（围栏报 WAIT_ABANDONED，记录清理与作业回收均成立）"
                : "弃养恢复演练通过（本机未复现 WAIT_ABANDONED：记录经 pid/启动时间判定过期并清理，作业回收无残留）";
            return result;
        }
        finally
        {
            session.Dispose();
        }
    }

    private (bool ok, int pid, string leaseUuid, int targetPid, string output) RunAbandonChild(string exe, bool fenceOnly, int timeoutMs)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        // The child must fence on the same names the parent does (a test run overrides them).
        psi.Environment["STRATAOPS_GPU_LEASE_FENCE"] = GpuLeaseSession.FenceName;
        psi.Environment["STRATAOPS_GPU_LEASE_LOCAL_FENCE"] = GpuLeaseSession.LocalFenceName;

        psi.ArgumentList.Add("gpu-lease");
        psi.ArgumentList.Add(GpuLeaseAbandonChild.Verb);
        psi.ArgumentList.Add("--root");
        psi.ArgumentList.Add(_paths.Root);
        if (fenceOnly)
        {
            psi.ArgumentList.Add("--fence-only");
        }

        using var child = System.Diagnostics.Process.Start(psi);
        if (child == null)
        {
            return (false, 0, "", 0, "无法启动子进程");
        }

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        child.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (stdout) { stdout.AppendLine(e.Data); } } };
        child.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (stderr) { stderr.AppendLine(e.Data); } } };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline && !child.HasExited)
        {
            lock (stdout)
            {
                string seen = stdout.ToString();
                if (seen.Contains("fence-only", StringComparison.Ordinal) || seen.Contains("lease_uuid=", StringComparison.Ordinal))
                {
                    break;
                }
            }

            Thread.Sleep(100);
        }

        if (!child.HasExited)
        {
            try
            {
                child.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // already gone
            }
        }

        child.WaitForExit(timeoutMs);
        string text;
        lock (stdout)
        {
            text = stdout.ToString();
        }

        lock (stderr)
        {
            text += stderr.ToString();
        }

        bool parsed = GpuLeaseAbandonChild.TryParseChildLine(text, out int pid, out string uuid, out int targetPid);
        if (!parsed)
        {
            pid = 0;
            uuid = "";
            targetPid = 0;
        }
        if (fenceOnly)
        {
            return (child.HasExited, pid, uuid, targetPid, text.Trim());
        }

        return (uuid.Length > 0, pid, uuid, targetPid, text.Trim());
    }

    private static string NormalizeHolder(string holder)
    {
        string h = (holder ?? "").Trim().ToLowerInvariant();
        return h switch
        {
            "strata" or "llm" or "engine" => HolderStrata,
            "comfyui" or "comfy" or "paint" => HolderComfy,
            _ => ""
        };
    }

    private static bool IsClass(ProcessSummary? proc, string cls, int portPid)
        => cls == HolderStrata ? GpuTargets.IsStrata(proc) : GpuTargets.IsComfyUi(proc, portPid);
}
