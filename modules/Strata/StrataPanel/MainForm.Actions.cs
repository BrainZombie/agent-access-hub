using System.Diagnostics;
using System.Globalization;
using StrataOps.Core;

namespace StrataPanel;

internal sealed partial class MainForm
{
    // ---------- Actions ----------

    private void RunService(string id, string verb)
    {
        string label = id switch
        {
            "strata" => "Strata 引擎",
            "comfyui" => "ComfyUI",
            _ => "OMP Studio"
        };
        string verbCn = verb == "start" ? "启动" : verb == "stop" ? "停止" : "重启";
        string profileId = SelectedProfileId();

        RunBackgroundAction($"── {label} · {verbCn}", ct =>
        {
            ActionResult res;
            if (id == "strata")
            {
                if (verb == "restart")
                {
                    var entry = store.FindEntry(store.LoadRegistry(), profileId);
                    if (entry == null || !store.Resolve(entry).Ready)
                    {
                        SafeAppend("目标档位不可用，已取消重启。", Warn);
                        return;
                    }
                }
                if (verb == "start")
                {
                    ct.ThrowIfCancellationRequested();
                    res = strata.Switch(profileId, new SwitchOptions { RelaxRam = false, Port = strataPort }, CancellableLog(ct));
                }
                else if (verb == "stop")
                {
                    ct.ThrowIfCancellationRequested();
                    res = strata.Stop(strataPort, CancellableLog(ct));
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                    var stopRes = strata.Stop(strataPort, CancellableLog(ct));
                    if (!stopRes.Ok)
                    {
                        // Never start on a half-stopped service: surface the stop failure (LogHeld,
                        // foreign port owner, still listening) and abort instead of starting.
                        res = stopRes;
                    }
                    else
                    {
                        ct.ThrowIfCancellationRequested();
                        res = strata.Switch(profileId, new SwitchOptions { RelaxRam = false, Port = strataPort }, CancellableLog(ct));
                    }
                }
            }
            else if (id == "comfyui")
            {
                if (verb == "stop")
                {
                    ct.ThrowIfCancellationRequested();
                    var memBefore = sys.GetMemoryInfo();
                    var vramBefore = probe.QueryNvidiaSmiVram(2500);
                    SafeAppend($"停止前：可用 RAM {memBefore.AvailableGib.ToString("F1", CultureInfo.InvariantCulture)} / {memBefore.TotalGib.ToString("F1", CultureInfo.InvariantCulture)} GiB"
                        + (vramBefore != null ? $"，空闲 VRAM {vramBefore.FreeMib:0} / {vramBefore.TotalMib:0} MiB" : ""), Dim);

                    ct.ThrowIfCancellationRequested();
                    res = comfy.Stop(CancellableLog(ct));

                    var memAfter = sys.GetMemoryInfo();
                    var vramAfter = probe.QueryNvidiaSmiVram(2500);
                    lock (vramCacheLock)
                    {
                        cachedVram = vramAfter;
                        lastVramProbeUtc = DateTime.UtcNow;
                    }

                    double ramDelta = memAfter.AvailableGib - memBefore.AvailableGib;
                    string ramSign = ramDelta >= 0 ? "+" : "";
                    string vramText = "";
                    if (vramAfter != null)
                    {
                        string vd = vramBefore != null
                            ? $" ({(vramAfter.FreeMib - vramBefore.FreeMib >= 0 ? "+" : "")}{vramAfter.FreeMib - vramBefore.FreeMib:0} MiB)"
                            : "";
                        vramText = $"，空闲 VRAM {vramAfter.FreeMib:0} / {vramAfter.TotalMib:0} MiB{vd}";
                    }

                    SafeAppend($"停止后：可用 RAM {memAfter.AvailableGib.ToString("F1", CultureInfo.InvariantCulture)} / {memAfter.TotalGib.ToString("F1", CultureInfo.InvariantCulture)} GiB ({ramSign}{ramDelta.ToString("F1", CultureInfo.InvariantCulture)} GiB){vramText}", res.Ok ? Ok : Warn);
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                    res = verb == "start"
                        ? comfy.Start(CancellableLog(ct))
                        : comfy.Restart(CancellableLog(ct));

                    var vramAfter = probe.QueryNvidiaSmiVram(2500);
                    lock (vramCacheLock)
                    {
                        cachedVram = vramAfter;
                        lastVramProbeUtc = DateTime.UtcNow;
                    }
                }
            }
            else if (verb == "restart")
            {
                ct.ThrowIfCancellationRequested();
                // 必须走 Restart：它包含等 omp 进程真正退出的排空循环，且停止失败时不会启动。
                res = omp.Restart(CancellableLog(ct));
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                res = verb == "start" ? omp.Start(CancellableLog(ct)) : omp.Stop(CancellableLog(ct));
            }

            SafeAppend(FormatActionResult(res), res.Ok ? Ok : Bad);
        });
    }

    private void RunSwitch()
    {
        string profileId = SelectedProfileId();
        string display = cbProfile.SelectedItem?.ToString() ?? profileId;

        RunBackgroundAction($"── 切换/启动 Strata · {display}", ct =>
        {
            ct.ThrowIfCancellationRequested();
            var res = strata.Switch(profileId, new SwitchOptions { RelaxRam = false, Port = strataPort }, CancellableLog(ct));
            SafeAppend(FormatActionResult(res), res.Ok ? Ok : Bad);
        });
    }

    private void RunComfy()
    {
        RunBackgroundAction("── 让路 ComfyUI（停止 Strata 释放内存/显存）", ct =>
        {
            ct.ThrowIfCancellationRequested();
            var memBefore = sys.GetMemoryInfo();
            var vramBefore = probe.QueryNvidiaSmiVram(2500);
            SafeAppend($"停止前：可用 RAM {memBefore.AvailableGib.ToString("F1", CultureInfo.InvariantCulture)} / {memBefore.TotalGib.ToString("F1", CultureInfo.InvariantCulture)} GiB"
                + (vramBefore != null ? $"，空闲 VRAM {vramBefore.FreeMib:0} / {vramBefore.TotalMib:0} MiB" : ""), Dim);

            ct.ThrowIfCancellationRequested();
            var res = strata.Stop(strataPort, CancellableLog(ct));

            var memAfter = sys.GetMemoryInfo();
            var vramAfter = probe.QueryNvidiaSmiVram(2500);
            lock (vramCacheLock)
            {
                cachedVram = vramAfter;
                lastVramProbeUtc = DateTime.UtcNow;
            }

            double ramDelta = memAfter.AvailableGib - memBefore.AvailableGib;
            string ramSign = ramDelta >= 0 ? "+" : "";
            string vramText = "";
            if (vramAfter != null)
            {
                string vd = vramBefore != null
                    ? $" ({(vramAfter.FreeMib - vramBefore.FreeMib >= 0 ? "+" : "")}{vramAfter.FreeMib - vramBefore.FreeMib:0} MiB)"
                    : "";
                vramText = $"，空闲 VRAM {vramAfter.FreeMib:0} / {vramAfter.TotalMib:0} MiB{vd}";
            }

            SafeAppend($"停止后：可用 RAM {memAfter.AvailableGib.ToString("F1", CultureInfo.InvariantCulture)} / {memAfter.TotalGib.ToString("F1", CultureInfo.InvariantCulture)} GiB ({ramSign}{ramDelta.ToString("F1", CultureInfo.InvariantCulture)} GiB){vramText}", res.Ok ? Ok : Warn);
            SafeAppend(FormatActionResult(res), res.Ok ? Ok : Bad);
        });
    }

    private void RunBatch(bool start)
    {
        string profileId = SelectedProfileId();

        RunBackgroundAction(start ? "── 全部启动" : "── 全部停止", ct =>
        {
            var sw = Stopwatch.StartNew();
            var failures = new List<string>(2);
            if (start)
            {
                ct.ThrowIfCancellationRequested();
                if (probe.IsPortOpen(strataPort))
                {
                    SafeAppend($"Strata 引擎 (:{strataPort}) 端口已监听，跳过启动", Dim);
                }
                else
                {
                    SafeAppend($"正在启动 Strata 引擎 ({profileId})…", Txt);
                    var rStrata = strata.Switch(profileId, new SwitchOptions { RelaxRam = false, Port = strataPort }, CancellableLog(ct));
                    SafeAppend(FormatActionResult(rStrata), rStrata.Ok ? Ok : Bad);
                    if (!rStrata.Ok) failures.Add("Strata 引擎");
                }

                ct.ThrowIfCancellationRequested();
                if (probe.IsPortOpen(OmpController.DefaultPort))
                {
                    SafeAppend($"OMP Studio (:{OmpController.DefaultPort}) 端口已监听，跳过启动", Dim);
                }
                else
                {
                    SafeAppend("正在启动 OMP Studio…", Txt);
                    var rOmp = omp.Start(CancellableLog(ct));
                    SafeAppend(FormatActionResult(rOmp), rOmp.Ok ? Ok : Bad);
                    if (!rOmp.Ok) failures.Add("OMP Studio");
                }
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                var rStrata = strata.Stop(strataPort, CancellableLog(ct));
                SafeAppend(FormatActionResult(rStrata), rStrata.Ok ? Ok : Bad);
                if (!rStrata.Ok) failures.Add("Strata 引擎");

                ct.ThrowIfCancellationRequested();
                var rOmp = omp.Stop(CancellableLog(ct));
                SafeAppend(FormatActionResult(rOmp), rOmp.Ok ? Ok : Bad);
                if (!rOmp.Ok) failures.Add("OMP Studio");
            }

            string verb = start ? "全部启动" : "全部停止";
            string elapsed = sw.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
            if (failures.Count == 0)
                SafeAppend($"{verb}完成，用时 {elapsed} 秒", Ok);
            else
                SafeAppend($"{verb}未全部成功：{string.Join("、", failures)} 失败，用时 {elapsed} 秒", Bad);
        });
    }

    private void RunBackgroundAction(string header, Action<CancellationToken> work)
    {
        if (closing)
        {
            Append("面板正在关闭，已取消该操作。", Warn);
            return;
        }

        CancellationToken token;
        try
        {
            token = lifetimeCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            Append("面板正在关闭，已取消该操作。", Warn);
            return;
        }

        // Single in-flight service operation; a second click is rejected instead of queueing.
        if (!refresh.TryBeginAction())
        {
            Append("上一个操作还没结束，请稍候…", Warn);
            return;
        }

        busy = true;
        SetControlsEnabled(false);
        Append(header, Accent);
        Cursor = Cursors.WaitCursor;

        Task.Run(() =>
        {
            try
            {
                work(token);
            }
            catch (OperationCanceledException)
            {
                SafeAppend("操作已取消（面板关闭）。", Warn);
            }
            catch (Exception ex)
            {
                SafeAppend($"操作异常: {ex.Message}", Bad);
            }
            finally
            {
                bool posted = false;
                if (!closing && !IsDisposed && !Disposing && IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke((Action)CompleteBackgroundAction);
                        posted = true;
                    }
                    catch (InvalidOperationException)
                    {
                        // Form went away between the check and the marshal.
                    }
                }

                if (!posted)
                {
                    refresh.CompleteAction();
                    busy = false;
                }
            }
        });
    }

    /// <summary>
    /// Runs on the UI thread. The completion generation is newer than anything probed during the
    /// action, so only a fresh post-action probe may repaint the rows.
    /// </summary>
    private void CompleteBackgroundAction()
    {
        refresh.CompleteAction();
        busy = false;
        if (closing || IsDisposed || Disposing) return;

        // Keep the action buttons disabled until a current probe confirms ownership again.
        SetControlsEnabled(false);
        Cursor = Cursors.Default;
        TriggerRefreshStatus();
    }

    /// <summary>Controller log callback that aborts the operation once the form starts closing.</summary>
    private Action<string> CancellableLog(CancellationToken token) => text =>
    {
        // Throwing here unwinds the controller through its own finally/cleanup (switch lock release)
        // instead of the process being torn down mid-switch and leaving a stale lock behind.
        token.ThrowIfCancellationRequested();
        SafeAppend(text, Txt);
    };

    private void SetControlsEnabled(bool enabled, StatusPayload? payload = null)
    {
        bool hasProfile = cbProfile.SelectedItem is ProfileItem;
        var engine = payload?.Strata;
        var studio = payload?.Omp;
        var comfyStatus = payload?.Comfy;
        bool engineIdle = engine is { PortOpen: false };
        bool engineManaged = engine?.CanControl == true;
        bool studioInstalled = payload?.OmpInstalled == true;
        bool studioIdle = studio is { PortOpen: false };
        bool studioReady = studio?.CanControl == true;
        bool canStopComfy = comfyStatus is { PortOpen: true, ReadOnly: false, Remaining: 0 };
        bool launcher = payload?.ComfyInstalled == true;
        btnRefresh.Enabled = !busy;
        cbProfile.Enabled = chkCompare.Enabled = !busy && hasProfile;
        rowBtn[0, 0].Enabled = enabled && engineIdle && hasProfile;
        rowBtn[0, 1].Enabled = enabled && engineManaged;
        rowBtn[0, 2].Enabled = enabled && engineManaged && hasProfile;
        rowBtn[1, 0].Enabled = enabled && studioIdle && studioInstalled;
        rowBtn[1, 1].Enabled = enabled && studioReady;
        rowBtn[1, 2].Enabled = enabled && studioReady && studioInstalled;
        rowBtn[2, 0].Enabled = enabled && launcher && comfyStatus is { PortOpen: false, Pid: 0 };
        rowBtn[2, 1].Enabled = enabled && canStopComfy;
        rowBtn[2, 2].Enabled = enabled && canStopComfy && launcher;
        btnSwitch.Enabled = enabled && hasProfile && (engineIdle || engineManaged);
        btnComfy.Enabled = enabled && engineManaged;
        btnStartAll.Enabled = enabled && hasProfile && studioInstalled &&
            (engineIdle || engineManaged) && (studioIdle || studioReady) && (engineIdle || studioIdle);
        btnStopAll.Enabled = enabled && (engineManaged || studioReady) &&
            (engineIdle || engineManaged) && (studioIdle || studioReady);
    }

    private static string FormatActionResult(ActionResult res)
    {
        string head = res.Ok ? res.Message : $"[ERR {res.ExitCode}] {res.Message}";
        return string.IsNullOrWhiteSpace(res.Detail) ? head : $"{head} ({res.Detail})";
    }
}
