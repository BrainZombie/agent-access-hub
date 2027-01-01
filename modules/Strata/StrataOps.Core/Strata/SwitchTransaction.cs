using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace StrataOps.Core;

public sealed partial class StrataController
{
    /// <summary>
    /// Ordered stages of one switch attempt. The stage is tracked while the switch lock is held so a
    /// failure knows whether it still owes cleanup (launch happened) and whether the previous engine
    /// is really gone (rollback is safe to attempt).
    /// </summary>
    private enum SwitchStage
    {
        ReadActive = 0,
        PortCheck,
        Stop,
        Ram,
        Vram,
        Launch,
        Ready,
        Identity,
        Liveness,
        Finalize,
        Rollback
    }

    /// <summary>
    /// One explicit switch transaction: read the previous active record, stop only the managed
    /// listener on the target port, run the gates, launch one serve, verify it, and commit. Any
    /// post-launch failure (exception, timeout, identity/liveness/state IO) cleans up only the pid
    /// tree this invocation launched, revalidated through its unique --ready-file argument. The
    /// transaction never sweeps and never recurses into Switch.
    /// </summary>
    private sealed class SwitchTransaction
    {
        private readonly StrataController _owner;
        private readonly ProfileRegistry _registry;
        private readonly ProfileEntry _entry;
        private readonly ResolvedProfile _resolved;
        private readonly SwitchOptions _opt;
        private readonly int _port;
        private readonly int _timeoutSec;
        private readonly double _needRamGib;
        private readonly int _needVramMib;
        private readonly int _pollMs;
        private readonly Action<string, string> _emit;
        private readonly Action<string>? _userLog;
        private readonly Stopwatch _sw;

        private SwitchStage _stage = SwitchStage.ReadActive;
        private ActiveState? _previousActive;
        private bool _portObservedFree;
        private bool _stopMatchedPrevious;
        private int _stopTargetPid;
        private bool _previousActiveStopped;
        private bool _activeInvalidated;
        private string? _activeInvalidateWarning;
        private bool _launched;
        private int _launchedPid;
        private string _readyFile = "";
        private bool _committed;
        private ActionResult? _committedResult;
        private bool _finalized;
        private bool _cancelled;

        public SwitchTransaction(
            StrataController owner,
            ProfileRegistry registry,
            ProfileEntry entry,
            ResolvedProfile resolved,
            int port,
            int timeoutSec,
            double needRamGib,
            int needVramMib,
            SwitchOptions opt,
            int pollMs,
            Action<string>? userLog,
            Action<string, string> emit,
            Stopwatch sw)
        {
            _owner = owner;
            _registry = registry;
            _entry = entry;
            _resolved = resolved;
            _port = port;
            _timeoutSec = timeoutSec;
            _needRamGib = needRamGib;
            _needVramMib = needVramMib;
            _opt = opt;
            _pollMs = pollMs;
            _userLog = userLog;
            _emit = emit;
            _sw = sw;
        }

        public ActionResult Run()
        {
            try
            {
                var result = Execute();
                if (result.Ok)
                {
                    return result;
                }
                return FinishFailure(result);
            }
            catch (OperationCanceledException)
            {
                // The panel cancels by throwing from the log callback. Whatever stage that lands in,
                // the launched tree must still be reclaimed before the lock is released.
                if (_committed && _committedResult != null)
                {
                    return _committedResult;
                }

                _cancelled = true;
                try
                {
                    FinishFailure(ActionResult.Fail(
                        SwitchExitCode.Error,
                        "切换已取消",
                        "调用方的日志回调中止了切换；已释放切换锁"));
                }
                catch
                {
                    // Cleanup bookkeeping must never replace the caller's cancellation signal.
                }

                throw;
            }
            catch (Exception ex)
            {
                if (_committed && _committedResult != null)
                {
                    return _committedResult;
                }

                var failure = ActionResult.Fail(
                    SwitchExitCode.Error,
                    $"切换过程异常: {ex.Message}",
                    ex.GetType().Name);
                return FinishFailure(failure);
            }
        }

        private ActionResult Execute()
        {
            _stage = SwitchStage.ReadActive;
            _previousActive = ReadPreviousActive();
            var previousActive = _previousActive;
            if (previousActive != null && !string.IsNullOrWhiteSpace(previousActive.Profile))
            {
                Emit("state", $"active.json: {previousActive.Profile} pid={previousActive.Pid} :{previousActive.Port}");
            }

            _stage = SwitchStage.PortCheck;
            var conflict = LaunchGuard.CheckComfy(_owner._paths, _owner._sys, _owner._probe);
            if (conflict != null) return conflict;
            int ownerPid = _owner._sys.GetPortOwnerPid(_port);
            bool listening = _owner._ports.IsListening(_port);

            if (ownerPid <= 0 && listening)
            {
                return ActionResult.Fail(
                    SwitchExitCode.PortForeign,
                    $"端口 {_port} 正在监听，但无法从 TCP 表确定占用进程",
                    "拒绝盲杀。请用 netstat -ano 定位后手动处理。");
            }

            if (ownerPid > 0)
            {
                var listener = _owner._sys.GetProcessInfo(ownerPid);
                if (!_owner.IsManagedStrataProcess(listener, _registry))
                {
                    return ActionResult.Fail(
                        SwitchExitCode.PortForeign,
                        $"端口 {_port} 被外部进程占用 (pid={ownerPid}, name={listener?.Name ?? "?"})",
                        "该进程不属于本注册表管理的 strata.py serve，拒绝盲杀。");
                }

                var preflight = _owner.CheckLaunchSafety(_entry, _needRamGib, _needVramMib, _opt.SkipVram);
                if (preflight != null) return preflight;
                if (!_owner.CanStopListener(_port, ownerPid))
                    return ActionResult.Fail(SwitchExitCode.PortForeign, "无法确认受管引擎处于空闲状态，已取消切换。");
                bool matchesPrevious = MatchesPreviousActive(listener!, ownerPid);
                _stopTargetPid = ownerPid;
                _stopMatchedPrevious = matchesPrevious;

                Emit("stop", $"结束旧 serve 进程树 pid={ownerPid} ({listener!.Name}){(matchesPrevious ? "（上一 active）" : "")}");

                // The kill is multi-step (descendants first, root last); a throwing cancellation
                // callback must not leave it half done. The next Emit below still observes the
                // cancellation and unwinds through the transaction cleanup.
                if (!_owner.CanStopListener(_port, ownerPid))
                    return ActionResult.Fail(SwitchExitCode.PortForeign, "Strata 归属或忙闲状态已变化，未停止。");
                if (!TargetUnchanged())
                    return ActionResult.Fail(SwitchExitCode.BadProfile, "目标档位或启动文件已变化，未停止当前服务。");
                _owner._sys.KillProcessTree(ownerPid, NonThrowingLog());

                if (!_owner.WaitForPortClosed(_port, Math.Max(0, _opt.PortWaitSec) * 1000, _pollMs))
                {
                    int stillPid = _owner._sys.GetPortOwnerPid(_port);
                    string holder = stillPid > 0 ? $"pid={stillPid}" : "未知进程";
                    return ActionResult.Fail(
                        SwitchExitCode.PortForeign,
                        $"停止 pid={ownerPid} 后端口 {_port} 仍被 {holder} 占用",
                        "子进程可能尚未退出干净，请稍后重试或检查端口占用者。");
                }

                bool stopped = !_owner._sys.IsProcessAlive(ownerPid);
                if (matchesPrevious && stopped)
                {
                    _previousActiveStopped = true;
                }

                Emit("stop", $"端口 {_port} 已释放{(matchesPrevious ? "，上一 active 已停止" : "")}");

                // Never invalidate an active record that does not describe the listener just stopped:
                // a managed engine that was not the active one must leave active.json alone.
                if (matchesPrevious)
                {
                    InvalidateMatchingActive();
                }
            }
            else
            {
                _portObservedFree = true;
                Emit("stop", $"端口 {_port} 空闲，跳过停旧");
                InvalidateMatchingActive();
            }

            // A switch can stop its validated listener only. Leave unrelated jobs alone.
            _stage = SwitchStage.Ram;
            double bestGib = _owner.WaitForRam(_needRamGib, _pollMs, _opt.RamWaitSec);
            Emit("ram", $"可用 {bestGib:0.00} GiB，门槛 {_needRamGib:0.0} GiB");
            if (bestGib < _needRamGib)
            {
                return ActionResult.Fail(
                    SwitchExitCode.LowRam,
                    $"可用 RAM {bestGib:0.00} GiB < 门槛 {_needRamGib:0.0} GiB（目标 {_entry.Id}, ctx={_resolved.MaxContext}）",
                    "请先关闭占用大量内存的程序，或使用 --relax-ram / 更低内存需求的 profile。");
            }

            _stage = SwitchStage.Vram;
            if (_needVramMib > 0)
            {
                if (_opt.SkipVram)
                {
                    Emit("vram", $"已跳过显存门禁 (--skip-vram)，门槛 {_needVramMib} MiB");
                }
                else
                {
                    var vram = _owner.WaitForVram(_needVramMib, _pollMs);
                    if (vram == null)
                    {
                        // M6: an unverifiable gate is a failing gate; only --skip-vram may bypass it.
                        return ActionResult.Fail(
                            SwitchExitCode.LowVram,
                            $"nvidia-smi 不可用，无法验证显存门禁（门槛 {_needVramMib} MiB，目标 {_entry.Id}）",
                            "确认 NVIDIA 驱动与 nvidia-smi 可用，或用 --skip-vram 显式跳过显存门禁。");
                    }

                    Emit("vram", $"空闲 {vram.FreeMib:0} MiB / 总计 {vram.TotalMib:0} MiB，门槛 {_needVramMib} MiB");
                    if (vram.FreeMib < _needVramMib)
                    {
                        return ActionResult.Fail(
                            SwitchExitCode.LowVram,
                            $"空闲 VRAM {vram.FreeMib:0} MiB < 门槛 {_needVramMib} MiB（目标 {_entry.Id}）",
                            "请先释放显存（关闭其他推理/绘图程序或残留引擎进程）后再重试。");
                    }
                }
            }

            _stage = SwitchStage.Launch;
            var plan = _owner.PrepareServeLaunch(_resolved, _entry.ProfileFile, _entry.Id, _port);
            _readyFile = plan.ReadyFile;

            Emit("launch", $"启动 {_entry.Id} ({_resolved.ControlDir})");
            var finalCheck = _owner.CheckLaunchSafety(_entry, _needRamGib, _needVramMib, _opt.SkipVram);
            if (finalCheck != null) return finalCheck;
            if (!TargetUnchanged())
                return ActionResult.Fail(SwitchExitCode.BadProfile, "目标档位或启动文件已变化，未启动。");
            if (_owner._ports.IsListening(_port))
                return ActionResult.Fail(SwitchExitCode.PortForeign, "启动前端口已被占用，未执行启动。");
            int launchedPid;
            _launched = true;
            _launchedPid = 0;
            try
            {
                launchedPid = _owner.LaunchServeProcess(_resolved, plan.Args, plan.OutFile, plan.ErrFile, plan.ReadyFile);
            }
            catch (Exception ex)
            {
                return ActionResult.Fail(
                    SwitchExitCode.StartTimeout,
                    $"拉起 serve 进程失败: {ex.Message}",
                    $"cmd={_resolved.ControlPythonPath} {plan.Args}");
            }

            _launchedPid = launchedPid;
            Emit("launch", $"已脱离启动 pid={launchedPid}，日志: {plan.OutFile}");

            _stage = SwitchStage.Ready;
            var poll = _owner.PollServeReady(
                _port,
                launchedPid,
                plan.ReadyFile,
                _timeoutSec,
                _pollMs,
                message => Emit("ready", message));

            if (poll.ChildExited)
            {
                return ActionResult.Fail(
                    SwitchExitCode.StartTimeout,
                    $"启动进程 pid={launchedPid} 提前退出，服务未就绪",
                    StrataController.BuildLogTail(plan.ErrFile, plan.OutFile));
            }

            if (!poll.Ready)
            {
                string detail = StrataController.BuildLogTail(plan.ErrFile, plan.OutFile);
                if (poll.ReadyFileSeen)
                {
                    detail += $"\n引擎已落盘 {Path.GetFileName(plan.ReadyFile)}，但端口 {_port} 的 HTTP 探测未确认就绪";
                }
                return ActionResult.Fail(
                    SwitchExitCode.StartTimeout,
                    $"{_timeoutSec} 秒内服务未就绪（/health 与 /v1/models 均未响应就绪）",
                    detail);
            }

            Emit("ready", "服务已响应就绪");

            _stage = SwitchStage.Identity;
            var (actualModel, observedCtx) = DeriveActualIdentity(poll.ModelId, poll.Health, poll.Status);
            int expectedCtx = _resolved.MaxContext > 0 ? _resolved.MaxContext : 0;
            string expectedText = FormatContextExpectation(expectedCtx);

            if (!string.Equals(actualModel, _resolved.ModelName, StringComparison.Ordinal))
            {
                return ActionResult.Fail(
                    SwitchExitCode.NameMismatch,
                    $"模型名不符: 实际 '{actualModel}' / 期望 '{_resolved.ModelName}'",
                    "可能是旧实例未释放端口或 profile 配置与引擎输出不一致。");
            }

            if (expectedCtx > 0 && observedCtx.HasValue && observedCtx.Value != expectedCtx)
            {
                return ActionResult.Fail(
                    SwitchExitCode.NameMismatch,
                    $"上下文长度不符: 实际 {observedCtx.Value} / 期望 {expectedCtx}（model={actualModel}）",
                    "同名模型不同上下文配置必须严格匹配。");
            }

            // A missing native context is not an invented success: the model may still be ready,
            // but ctx stays unverified and active.json records Ctx=0 / observed=null / verified=false.
            bool contextVerified = expectedCtx > 0 && observedCtx.HasValue;
            Emit("identity", observedCtx.HasValue
                ? $"model={actualModel}  ctx={observedCtx.Value}{(contextVerified ? "  OK" : "（无期望上下文）")}"
                : $"model={actualModel}  ctx=未验证（引擎未返回上下文长度，期望 {expectedText}）");

            _stage = SwitchStage.Liveness;
            if (!_opt.SkipLiveness)
            {
                // The engine serves one request at a time; another client can hit :8080 as soon as it is
                // ready. A queued "ping" behind a long external request is not an engine failure, so do
                // not let it kill a healthy switch. Wait for idle in a future revision; here skip the
                // serial probe when the engine is already actively serving, and re-check on timeout.
                var preStatus = _owner._probe.GetStatus(_port, 1500);
                if (preStatus?.InFlight is > 0)
                {
                    Emit("liveness", $"跳过串行探针：服务正被外部请求占用（in_flight={preStatus.InFlight}，model/ctx 已验证）");
                }
                else
                {
                    var live = _owner._probe.SendLivenessPrompt(_port, actualModel, "switch-" + plan.Stamp, 120000);
                    if (!live.Ok)
                    {
                        var afterStatus = _owner._probe.GetStatus(_port, 1500);
                        if (afterStatus?.InFlight is > 0)
                        {
                            Emit("liveness", $"探活排队期间服务被外部请求占用（in_flight={afterStatus.InFlight}），未判定失败");
                        }
                        else
                        {
                            return ActionResult.Fail(
                                SwitchExitCode.LivenessFail,
                                $"探活失败: {live.Error ?? "未返回有效生成结果"}",
                                StrataController.BuildLogTail(plan.ErrFile, plan.OutFile));
                        }
                    }
                    else
                    {
                        Emit("liveness", $"{live.PredictedN} tok / {live.PredictedMs:0} ms = {live.DecodeTokPerSec:F1} tok/s, prompt {live.PromptMs:0} ms");
                    }
                }

            }
            else
            {
                Emit("liveness", "已跳过 (--skip-liveness)");
            }

            StrataMetricsInfo? metrics = null;
            try { metrics = _owner._probe.GetMetrics(_port); }
            catch { }
            if (metrics != null)
            {
                var mParts = new List<string>(3);
                if (!string.IsNullOrWhiteSpace(metrics.Kv)) mParts.Add($"kv={metrics.Kv}");
                if (metrics.ExpertSlots.HasValue) mParts.Add($"expert_slots={metrics.ExpertSlots.Value}");
                if (metrics.VramFreeMib.HasValue) mParts.Add($"vram_free={metrics.VramFreeMib.Value} MiB");
                if (mParts.Count > 0)
                    Emit("metrics", string.Join("  ", mParts));
            }

            _stage = SwitchStage.Finalize;
            int finalOwner = _owner._sys.GetPortOwnerPid(_port);
            bool finalListening = _owner._ports.IsListening(_port);

            if (finalOwner > 0)
            {
                if (FindOwnProcessPid(finalOwner, _launchedPid, _readyFile) <= 0)
                {
                    return ActionResult.Fail(
                        SwitchExitCode.PortForeign,
                        $"端口 {_port} 的最终监听者不是本次启动的进程 (pid={finalOwner})",
                        "拒绝把外来监听者记为本次切换成功。");
                }
            }
            else if (!finalListening)
            {
                return ActionResult.Fail(
                    SwitchExitCode.StartTimeout,
                    $"服务就绪后端口 {_port} 不再监听",
                    StrataController.BuildLogTail(plan.ErrFile, plan.OutFile));
            }
            else if (FindOwnProcessPid(_launchedPid, _launchedPid, _readyFile) <= 0)
            {
                return ActionResult.Fail(
                    SwitchExitCode.PortForeign,
                    $"端口 {_port} 正在监听，但无法确认监听者是本次启动的进程",
                    "拒绝把未知监听者记为本次切换成功。");
            }

            int listeningPid = finalOwner > 0 ? finalOwner : _launchedPid;
            double elapsedS = Math.Round(_sw.Elapsed.TotalSeconds, 1);
            string ctxText = observedCtx.HasValue
                ? $"ctx={observedCtx.Value}" + (contextVerified ? "" : "（未验证）")
                : $"ctx=未验证（期望 {expectedText}）";

            var active = new ActiveState
            {
                Profile = _entry.Id,
                ProfileFile = _entry.ProfileFile,
                ModelName = actualModel,
                ExpectedContext = expectedCtx,
                ObservedContext = observedCtx,
                ContextVerified = contextVerified,
                Ctx = observedCtx ?? 0,
                Pid = listeningPid,
                Port = _port,
                ControlDir = _resolved.ControlDir,
                SwitchedAt = DateTimeOffset.Now.ToString("O"),
                ElapsedS = elapsedS
            };

            var success = ActionResult.Success(
                $"已切换到 {_entry.Id} ({actualModel}, {ctxText}, pid={listeningPid}, :{_port}, {elapsedS:F1}s)");

            try
            {
                _owner._store.WriteActiveState(active);
            }
            catch (Exception ex)
            {
                // The engine is up but the commit failed. The failure path below reclaims exactly the
                // process tree this invocation launched; no last-success/active state is invented.
                return ActionResult.Fail(
                    SwitchExitCode.Error,
                    $"写入 active.json 失败: {ex.Message}",
                    "切换未提交，本次启动的进程会按本次 ready-file 回收。");
            }

            _committed = true;
            _committedResult = success;

            try { LogManager.RotateLogs(_owner._paths.LogDir); }
            catch { }

            // Once active.json is committed, a failing caller callback must not tear the engine down.
            try
            {
                Emit("done", $"{_entry.Id} -> {actualModel}  {ctxText}  pid={listeningPid}  ({elapsedS:F1}s)");
            }
            catch
            {
            }

            return success;
        }

        private ActionResult FinishFailure(ActionResult failure)
        {
            if (_finalized)
            {
                return failure;
            }
            _finalized = true;

            var notes = new List<string>(5);
            if (_stage != SwitchStage.ReadActive)
            {
                notes.Add($"阶段: {StageName(_stage)}");
            }

            if (_launched && !_committed)
            {
                string cleanup = CleanupOwnLaunchedTree();
                if (!string.IsNullOrWhiteSpace(cleanup))
                {
                    notes.Add(cleanup);
                }
            }

            ReconcileStoppedPrevious();
            EnsurePreviousActiveInvalidated();
            if (!string.IsNullOrWhiteSpace(_activeInvalidateWarning))
            {
                notes.Add(_activeInvalidateWarning!);
            }

            string? rollback = null;
            if (_cancelled)
            {
                if (_previousActiveStopped)
                {
                    rollback = "已取消，未回滚";
                }
            }
            else if (!_committed && _opt.RollbackOnFailure)
            {
                if (_previousActiveStopped && _previousActive != null)
                {
                    try
                    {
                        rollback = RollbackPrevious();
                    }
                    catch (Exception ex)
                    {
                        rollback = $"回滚异常: {ex.Message}";
                    }
                }
                else
                {
                    rollback = "未回滚：本次未停止任何正在运行的先前配置";
                }
            }
            else if (!_committed && _previousActiveStopped)
            {
                notes.Add("上一配置档已停止，未请求回滚");
            }

            if (!string.IsNullOrWhiteSpace(rollback))
            {
                notes.Add(rollback!);
            }

            if (notes.Count > 0)
            {
                failure.Detail = MergeDetail(failure.Detail, string.Join("；", notes));
            }

            // Persist the original failure code/message; rollback is a separate field so its outcome
            // can never replace what actually went wrong.
            try
            {
                _owner._store.WriteSwitchFailure(_entry.Id, _port, failure, rollback);
            }
            catch (Exception ex)
            {
                failure.Detail = MergeDetail(failure.Detail, $"last-failure.json 写入失败: {ex.Message}");
            }

            return failure;
        }

        private bool TargetUnchanged()
        {
            var entry = _owner._store.FindEntry(_owner._store.LoadRegistry(), _entry.Id);
            if (entry == null) return false;
            var current = _owner._store.Resolve(entry);
            return current.Ready && Directory.Exists(ResolveLaunchCwd(current)) &&
                System.Text.Json.JsonSerializer.Serialize(current) == System.Text.Json.JsonSerializer.Serialize(_resolved);
        }

        private ActiveState? ReadPreviousActive()
        {
            try { return _owner._store.ReadActiveState(); }
            catch { return null; }
        }

        /// <summary>
        /// True only when the port owner is exactly the previous active record: same port, same pid
        /// and a managed profile path that matches profile_file. This is the only case where the
        /// stopped process may be rolled back (or its active record invalidated).
        /// </summary>
        private bool MatchesPreviousActive(ProcessSummary listener, int ownerPid)
        {
            var active = _previousActive;
            if (active == null)
            {
                return false;
            }

            if (active.Port != _port || active.Pid <= 0 || active.Pid != ownerPid)
            {
                return false;
            }

            if (!_owner._sys.IsProcessAlive(ownerPid))
            {
                return false;
            }

            string profileFile = active.ProfileFile;
            if (string.IsNullOrWhiteSpace(profileFile))
            {
                profileFile = _owner._store.FindEntry(_registry, active.Profile)?.ProfileFile ?? "";
            }
            if (string.IsNullOrWhiteSpace(profileFile))
            {
                return false;
            }

            string commandLine = listener.CommandLine ?? "";
            return StrataController.ContainsPathPrefix(
                commandLine.Replace('/', '\\'),
                profileFile.Replace('/', '\\'));
        }

        private void InvalidateMatchingActive()
        {
            var active = _previousActive;
            if (active == null || active.Port != _port || _activeInvalidated)
            {
                return;
            }

            try
            {
                _owner._store.InvalidateActive(_port);
                _activeInvalidated = true;
                _activeInvalidateWarning = null;
            }
            catch (Exception ex)
            {
                _activeInvalidateWarning = $"清理 active.json 失败: {ex.Message}";
            }
        }

        /// <summary>
        /// A failure may land between "kill was issued" and "port closed was observed" (including a
        /// cancellation thrown from the log callback). Only promote to "stopped" once the target pid
        /// is gone and the port is free, so a rollback can never double-launch next to a survivor.
        /// </summary>
        private void ReconcileStoppedPrevious()
        {
            if (_previousActiveStopped || !_stopMatchedPrevious || _stopTargetPid <= 0)
            {
                return;
            }

            try
            {
                if (_owner._sys.IsProcessAlive(_stopTargetPid))
                {
                    return;
                }

                if (_owner._sys.GetPortOwnerPid(_port) > 0 || _owner._ports.IsListening(_port))
                {
                    return;
                }
            }
            catch
            {
                return;
            }

            _previousActiveStopped = true;
        }

        private void EnsurePreviousActiveInvalidated()
        {
            var active = _previousActive;
            if (_activeInvalidated || active == null || active.Port != _port)
            {
                return;
            }

            if (!_portObservedFree && !_previousActiveStopped)
            {
                return;
            }

            try
            {
                if (_owner._sys.GetPortOwnerPid(_port) > 0 || _owner._ports.IsListening(_port))
                {
                    return;
                }
            }
            catch
            {
                return;
            }

            InvalidateMatchingActive();
        }

        /// <summary>
        /// Reclaims the pid tree this invocation launched. Ownership is proven through the unique
        /// --ready-file path, the launched root pid, or a parent link to that root; a foreign process
        /// that merely took the port is never touched. No name/cmdline sweep is used.
        /// </summary>
        private string CleanupOwnLaunchedTree()
        {
            if (_owner._ports.IsListening(_port) && !_owner.CanStopListener(_port, _owner._sys.GetPortOwnerPid(_port)))
                return "当前监听者归属或忙闲无法确认，未清理进程。";
            var victims = new List<int>(2);
            try
            {
                AddVictim(victims, FindOwnProcessPid(_launchedPid, _launchedPid, _readyFile));
                AddVictim(victims, FindOwnProcessPid(_owner._sys.GetPortOwnerPid(_port), _launchedPid, _readyFile));

                // The python launcher can be gone while an engine child survives; a parent link back
                // to the launched pid is the remaining proof. Only managed processes are considered.
                if (victims.Count == 0 && _launchedPid > 0)
                {
                    foreach (var proc in _owner._sys.ListProcesses())
                    {
                        if (proc.Pid <= 0 || !HasAncestor(proc.Pid, _launchedPid))
                        {
                            continue;
                        }
                        if (_owner.IsManagedStrataProcess(_owner._sys.GetProcessInfo(proc.Pid), _registry))
                        {
                            AddVictim(victims, proc.Pid);
                        }
                    }
                }
            }
            catch
            {
                // An unreadable process table means ownership cannot be proven, so nothing is killed.
            }

            if (victims.Count == 0)
            {
                string pidText = _launchedPid > 0
                    ? _launchedPid.ToString(CultureInfo.InvariantCulture)
                    : "?";
                return $"本次启动的进程 pid={pidText} 已退出，未发现可安全清理的进程树";
            }

            // Killing an ancestor's tree covers its descendants; do not also report a covered child
            // as an independent kill (or as a failure when the first kill already removed it).
            var roots = new List<int>(victims.Count);
            foreach (int pid in victims)
            {
                bool covered = false;
                foreach (int other in victims)
                {
                    if (other != pid && HasAncestor(pid, other))
                    {
                        covered = true;
                        break;
                    }
                }
                if (!covered)
                {
                    roots.Add(pid);
                }
            }

            var killed = new List<int>(roots.Count);
            var failed = new List<int>(roots.Count);
            foreach (int pid in roots)
            {
                try
                {
                    var result = _owner._sys.KillProcessTree(pid, null);
                    if (result.Count > 0)
                    {
                        killed.Add(pid);
                    }
                    else
                    {
                        failed.Add(pid);
                    }
                }
                catch
                {
                    failed.Add(pid);
                }
            }

            try { _owner.WaitForPortClosed(_port, 5000, 200); }
            catch { }

            if (killed.Count > 0 && failed.Count == 0)
            {
                return $"已清理本次启动的进程树 pid={string.Join(",", killed)}";
            }
            if (killed.Count > 0)
            {
                return $"已清理 pid={string.Join(",", killed)}，未能结束 pid={string.Join(",", failed)}";
            }
            return $"本次启动的进程树无法结束 pid={string.Join(",", failed)}；端口可能仍被占用";
        }

        private void CleanupRollbackTree(int pid, string readyFile)
        {
            if (_owner._ports.IsListening(_port) &&
                !_owner.CanStopListener(_port, _owner._sys.GetPortOwnerPid(_port))) return;
            int victim = 0;
            try { victim = FindOwnProcessPid(pid, pid, readyFile); }
            catch { }
            if (victim <= 0)
            {
                try { victim = FindOwnProcessPid(_owner._sys.GetPortOwnerPid(_port), pid, readyFile); }
                catch { }
            }

            if (victim > 0)
            {
                try { _owner._sys.KillProcessTree(victim, null); }
                catch { }
            }

            try { _owner.WaitForPortClosed(_port, 5000, 200); }
            catch { }
        }

        /// <summary>
        /// Relaunches the previous profile only when this invocation actually stopped the matching
        /// running previous engine, the port is now free, and the lock is still held. No sweep, no
        /// force and no recursive Switch call.
        /// </summary>
        private string RollbackPrevious()
        {
            var active = _previousActive;
            if (active == null)
            {
                return "未回滚：缺少上一 active 记录";
            }

            int ownerPid;
            bool listening;
            try
            {
                ownerPid = _owner._sys.GetPortOwnerPid(_port);
                listening = _owner._ports.IsListening(_port);
            }
            catch (Exception ex)
            {
                return $"未回滚：无法确认端口 {_port} 状态 ({ex.Message})";
            }

            if (ownerPid > 0 || listening)
            {
                return $"未回滚：端口 {_port} 仍被占用";
            }

            var previousEntry = FindPreviousEntry(active);
            if (previousEntry == null)
            {
                return $"未回滚：上一配置档 '{active.Profile}' 不在注册表";
            }

            ResolvedProfile previousResolved;
            try
            {
                previousResolved = _owner._store.Resolve(previousEntry);
            }
            catch (Exception ex)
            {
                return $"未回滚：解析上一配置档失败 ({ex.Message})";
            }

            if (!previousResolved.Ready)
            {
                return $"未回滚：上一配置档 '{previousEntry.Id}' 未就绪: {previousResolved.Reason}";
            }

            _stage = SwitchStage.Rollback;
            int rollbackTimeoutSec = previousEntry.TimeoutSec > 0
                ? Math.Max(_timeoutSec, previousEntry.TimeoutSec)
                : _timeoutSec;
            var plan = _owner.PrepareServeLaunch(previousResolved, previousEntry.ProfileFile, previousEntry.Id, _port);
            var check = _owner.CheckLaunchSafety(previousEntry, previousEntry.MinRamGib, previousEntry.MinFreeVramMib, false);
            if (check != null) return $"未回滚：{check.Message}";
            int pid;
            try
            {
                pid = _owner.LaunchServeProcess(previousResolved, plan.Args, plan.OutFile, plan.ErrFile, plan.ReadyFile);
            }
            catch (Exception ex)
            {
                return $"回滚启动失败: {ex.Message}";
            }

            var poll = _owner.PollServeReady(_port, pid, plan.ReadyFile, rollbackTimeoutSec, _pollMs, null);
            if (!poll.Ready)
            {
                CleanupRollbackTree(pid, plan.ReadyFile);
                return poll.ChildExited
                    ? "回滚失败：上一配置档进程提前退出"
                    : $"回滚失败：上一配置档未在 {rollbackTimeoutSec} 秒内就绪";
            }

            var (actualModel, observedCtx) = DeriveActualIdentity(poll.ModelId, poll.Health, poll.Status);
            int expectedCtx = previousResolved.MaxContext > 0 ? previousResolved.MaxContext : 0;
            if (!string.Equals(actualModel, previousResolved.ModelName, StringComparison.Ordinal))
            {
                CleanupRollbackTree(pid, plan.ReadyFile);
                return $"回滚失败：模型名不符 (实际 '{actualModel}' / 期望 '{previousResolved.ModelName}')";
            }
            if (expectedCtx > 0 && observedCtx.HasValue && observedCtx.Value != expectedCtx)
            {
                CleanupRollbackTree(pid, plan.ReadyFile);
                return $"回滚失败：上下文长度不符 (实际 {observedCtx.Value} / 期望 {expectedCtx})";
            }

            int listeningPid = _owner._sys.GetPortOwnerPid(_port);
            if (listeningPid > 0 && FindOwnProcessPid(listeningPid, pid, plan.ReadyFile) <= 0)
            {
                CleanupRollbackTree(pid, plan.ReadyFile);
                return "回滚失败：最终监听者不是回滚启动的进程";
            }
            if (listeningPid <= 0)
            {
                if (!_owner._ports.IsListening(_port))
                {
                    CleanupRollbackTree(pid, plan.ReadyFile);
                    return "回滚失败：回滚进程就绪后端口不再监听";
                }
                if (FindOwnProcessPid(pid, pid, plan.ReadyFile) <= 0)
                {
                    CleanupRollbackTree(pid, plan.ReadyFile);
                    return "回滚失败：无法确认回滚进程仍在监听";
                }
                listeningPid = pid;
            }

            bool contextVerified = expectedCtx > 0 && observedCtx.HasValue;
            string expectedText = FormatContextExpectation(expectedCtx);
            string ctxText = observedCtx.HasValue
                ? $"ctx={observedCtx.Value}" + (contextVerified ? "" : "（未验证）")
                : $"ctx=未验证（期望 {expectedText}）";

            var rollbackState = new ActiveState
            {
                Profile = previousEntry.Id,
                ProfileFile = previousEntry.ProfileFile,
                ModelName = actualModel,
                ExpectedContext = expectedCtx,
                ObservedContext = observedCtx,
                ContextVerified = contextVerified,
                Ctx = observedCtx ?? 0,
                Pid = listeningPid,
                Port = _port,
                ControlDir = previousResolved.ControlDir,
                SwitchedAt = DateTimeOffset.Now.ToString("O"),
                ElapsedS = Math.Round(_sw.Elapsed.TotalSeconds, 1)
            };

            try
            {
                _owner._store.WriteActiveState(rollbackState);
            }
            catch (Exception ex)
            {
                return $"回滚已拉起 pid={listeningPid}，但写 active.json 失败: {ex.Message}";
            }

            return $"回滚成功：{previousEntry.Id} pid={listeningPid} (:{_port}, {ctxText})";
        }

        private ProfileEntry? FindPreviousEntry(ActiveState active)
        {
            if (!string.IsNullOrWhiteSpace(active.ProfileFile))
            {
                string target = active.ProfileFile.Replace('/', '\\');
                foreach (var entry in _registry.Profiles)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.ProfileFile))
                    {
                        continue;
                    }
                    if (string.Equals(entry.ProfileFile.Replace('/', '\\'), target, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry;
                    }
                }
                return null;
            }

            if (!string.IsNullOrWhiteSpace(active.Profile))
            {
                return _owner._store.FindEntry(_registry, active.Profile);
            }

            return null;
        }

        /// <summary>
        /// Resolves a pid to this invocation's tree: the unique ready-file argument, the managed
        /// launched root pid itself, or a parent link to that root. Returns 0 when ownership cannot
        /// be proven; a bare pid match is never enough.
        /// </summary>
        private int FindOwnProcessPid(int pid, int rootPid, string readyFile)
        {
            if (pid <= 0)
            {
                return 0;
            }

            ProcessSummary? proc;
            try { proc = _owner._sys.GetProcessInfo(pid); }
            catch { return 0; }

            // A just-created detached process can be briefly absent from the snapshot; one short
            // retry keeps that race from turning into "already exited, nothing to clean up".
            if (proc == null && pid == rootPid)
            {
                Thread.Sleep(100);
                try { proc = _owner._sys.GetProcessInfo(pid); }
                catch { return 0; }
            }

            if (proc == null)
            {
                return 0;
            }

            if (HasReadyFileArgument(proc.CommandLine, readyFile) &&
                _owner.IsManagedStrataProcess(proc, _registry))
            {
                return pid;
            }

            if (pid == rootPid && _owner.IsManagedStrataProcess(proc, _registry))
            {
                return pid;
            }

            if (rootPid > 0 && HasAncestor(pid, rootPid))
            {
                return pid;
            }

            return 0;
        }

        private bool HasAncestor(int pid, int ancestorPid)
        {
            if (pid <= 0 || ancestorPid <= 0)
            {
                return false;
            }

            int cursor = pid;
            for (int depth = 0; depth < 8 && cursor > 0; depth++)
            {
                ProcessSummary? proc;
                try { proc = _owner._sys.GetProcessInfo(cursor); }
                catch { return false; }

                if (proc == null)
                {
                    return false;
                }

                cursor = proc.ParentPid;
                if (cursor == ancestorPid)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasReadyFileArgument(string? commandLine, string readyFile)
        {
            if (string.IsNullOrWhiteSpace(commandLine) || string.IsNullOrWhiteSpace(readyFile))
            {
                return false;
            }

            return StrataController.ContainsPathPrefix(
                commandLine.Replace('/', '\\'),
                readyFile.Replace('/', '\\'));
        }

        private static void AddVictim(List<int> victims, int pid)
        {
            if (pid > 0 && !victims.Contains(pid))
            {
                victims.Add(pid);
            }
        }

        private static (string Model, int? Context) DeriveActualIdentity(
            string? modelId,
            StrataHealth? health,
            StrataStatusInfo? status)
        {
            string model = modelId ?? "";
            if (string.IsNullOrWhiteSpace(model))
            {
                model = health?.Model ?? "";
            }
            if (string.IsNullOrWhiteSpace(model))
            {
                model = status?.Model ?? "";
            }

            int? statusCtx = status?.NativeContext;
            int? healthCtx = health?.MaxContext;
            int? context = statusCtx is > 0
                ? statusCtx.Value
                : healthCtx is > 0
                    ? healthCtx.Value
                    : null;

            return (model, context);
        }

        private static string FormatContextExpectation(int expectedCtx)
            => expectedCtx > 0
                ? expectedCtx.ToString(CultureInfo.InvariantCulture)
                : "未设定";

        private static string MergeDetail(string? detail, string extra)
            => string.IsNullOrWhiteSpace(detail) ? extra : detail + "\n" + extra;

        private static string StageName(SwitchStage stage) => stage switch
        {
            SwitchStage.ReadActive => "读取 active",
            SwitchStage.PortCheck => "端口检查",
            SwitchStage.Stop => "停止旧进程",
            SwitchStage.Ram => "RAM 门禁",
            SwitchStage.Vram => "VRAM 门禁",
            SwitchStage.Launch => "启动",
            SwitchStage.Ready => "等待就绪",
            SwitchStage.Identity => "身份校验",
            SwitchStage.Liveness => "探活",
            SwitchStage.Finalize => "提交状态",
            SwitchStage.Rollback => "回滚",
            _ => stage.ToString()
        };

        private void Emit(string stage, string message) => _emit(stage, message);

        /// <summary>
        /// The stop's kill log callback. Cancellation is observed at the Emit boundaries, not in the
        /// middle of a process-tree kill that would otherwise leave a half-stopped engine behind.
        /// </summary>
        private Action<string>? NonThrowingLog()
        {
            if (_userLog == null)
            {
                return null;
            }

            return message =>
            {
                try
                {
                    _userLog(message);
                }
                catch
                {
                    // Deliberately swallowed: see the call site in the stop stage.
                }
            };
        }
    }
}
