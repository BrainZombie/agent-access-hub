using System.Globalization;

namespace StrataPanel;

internal sealed partial class MainForm
{
    private void ShowProbeError(string message, Color color)
    {
        if (IsDisposed) return;
        lblProbeErr.ForeColor = color;
        lblProbeErr.Text = message;
        lblObserver.Visible = false;
        lblProbeErr.Visible = true;
    }

    private void ClearProbeError()
    {
        if (IsDisposed || !lblProbeErr.Visible) return;
        lblProbeErr.Text = "";
        lblProbeErr.Visible = false;
        lblObserver.Visible = true;
    }

    private void ApplyProbeErrors(StatusPayload payload)
    {
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(payload.StrataError))
            errors.Add("Strata 探针失败：" + payload.StrataError);

        // Core reports partial failures (health/status unanswered) through SnapshotError.
        string snapshotError = payload.Strata?.SnapshotError ?? "";

        if (errors.Count > 0)
        {
            string text = string.Join("  ·  ", errors);
            if (!string.IsNullOrWhiteSpace(snapshotError))
                text += "  ·  " + snapshotError;
            ShowProbeError(text + "（本次探测未验证）", Bad);
            return;
        }

        if (!string.IsNullOrWhiteSpace(snapshotError))
        {
            ShowProbeError("引擎探针未就绪：" + snapshotError, Warn);
            return;
        }

        ClearProbeError();
    }

    private void ShowRefreshError(int generation, string message)
    {
        if (IsDisposed || closing || !Visible || !refresh.IsCurrent(generation)) return;
        lblState.Text = "状态检查失败 · 只读";
        stateDot.BackColor = lblState.ForeColor = Warn;
        SetControlsEnabled(false);
        ShowProbeError(message, Bad);
    }

    private void ApplyStatus(StatusPayload payload)
    {
        if (IsDisposed || closing || !Visible || !refresh.IsCurrent(payload.Generation)) return;
        var snap = payload.Strata;
        lblCache.Text = payload.Cache.Text;
        lblCache.ForeColor = payload.Cache.Warning ? Warn : Dim;

        // Port comes from state\active.json read on the refresh thread; painting only uses the cached value.
        strataPort = payload.Port;
        strataPortSource = payload.PortSource;
        rowName[0].Text = $"Strata 引擎 :{strataPort}";
        lblPortSource.Text = " · " + strataPortSource;
        lblPortSource.Visible = true;

        // Row 0: Strata. Only probes that answered this refresh count as verified state.
        if (snap != null)
        {
            int strataPid = snap.Listener?.Pid ?? snap.Status?.EnginePid ?? 0;
            if (snap.PortOpen)
            {
                bool liveProbe = snap.Health != null || snap.Status != null;
                bool ready = snap.CanControl;
                rowDot[0].BackColor = ready ? Ok : Warn;
                string tag;
                if (!liveProbe)
                    tag = "只读 · 身份未确认或接口待适配";
                else if (snap.IsElevationMismatch)
                    tag = "只读 · 普通权限无法确认身份";
                else if (!snap.IsManagedStrata)
                    tag = "只读 · 未确认受管身份";
                else if (snap.Health?.Loaded == false)
                    tag = "只读 · 加载中";
                else if (snap.Status?.InFlight is > 0)
                    tag = "只读 · 推理中";
                else if (!snap.CanControl)
                    tag = "只读 · 状态不完整或待适配";
                else
                    tag = "运行中";
                rowMeta[0].Text = strataPid > 0 ? $"PID {strataPid}  ·  {tag}" : tag;
                rowMeta[0].ForeColor = ready ? Ok : Warn;
            }
            else
            {
                rowDot[0].BackColor = rowMeta[0].ForeColor = Dim;
                rowMeta[0].Text = registry.Profiles.Count == 0 ? "尚未配置模型" : "未运行";
            }
        }
        else
        {
            rowDot[0].BackColor = Warn;
            rowMeta[0].Text = "只读 · 状态检查失败";
            rowMeta[0].ForeColor = Warn;
        }

        bool unknown = snap == null || (snap.PortOpen && snap.Health == null && snap.Status == null);
        lblState.Text = unknown ? "Strata · 待确认" : snap!.PortOpen ?
            snap.CanControl ? "Strata 在线" : "Strata 在线 · 只读" : "Strata 未运行";
        stateDot.BackColor = lblState.ForeColor = unknown ? Warn :
            snap!.PortOpen ? (snap.CanControl ? Ok : Warn) : Dim;
        int interval = snap?.PortOpen == true ? 5000 : 8000;
        if (timer.Interval != interval) timer.Interval = interval;

        // Model & Context: only values returned by the live /health or /v1/status probes.
        // state\active.json holds the expected model/context and must never stand in for a probe.
        if (snap != null)
        {
            bool strataUp = snap.PortOpen;
            bool liveProbe = snap.Status != null || snap.Health != null;
            string? liveModel = !string.IsNullOrWhiteSpace(snap.Status?.Model)
                ? snap.Status!.Model
                : !string.IsNullOrWhiteSpace(snap.Health?.Model) ? snap.Health!.Model : null;

            if (strataUp && liveProbe)
            {
                string modelName = liveModel ?? "未知";
                string badge = "";
                if (snap.MatchedProfile != null)
                {
                    string tier = IsDaily(snap.MatchedProfile) ? "日常" : "仅对照";
                    string alias = snap.MatchedProfile.Aliases.Count > 0 ? snap.MatchedProfile.Aliases[0] : snap.MatchedProfile.Id;
                    badge = $"  [{alias} · {tier}]";
                }
                lblModel.Text = $"模型：{modelName}{badge}";
                lblModel.ForeColor = Txt;

                var ctxParts = new List<string>(3);
                int? ctx = snap.Status?.NativeContext is > 0
                    ? snap.Status?.NativeContext
                    : snap.Health?.MaxContext is > 0 ? snap.Health?.MaxContext : null;
                ctxParts.Add(ctx.HasValue ? $"上下文：{ctx.Value:N0} tokens" : "上下文：未知");
                if (!string.IsNullOrWhiteSpace(snap.Status?.EngineVersion))
                    ctxParts.Add($"引擎：{snap.Status!.EngineVersion}");
                if (snap.Health != null)
                    ctxParts.Add(snap.Health.Loaded ? "已就绪" : "加载中");
                lblCtx.Text = string.Join("   ·   ", ctxParts);
                lblCtx.ForeColor = Dim;

                var ah = snap.ArenaHealth;
                var st = snap.Status;
                if (ah?.ArenaDegraded == true)
                {
                    lblPerf.Text = ah.MmapFallback == true
                        ? "⚠ Arena 降级模式：可用内存不足，已回退 mmap/盘读！"
                        : "⚠ Arena 降级模式：可用内存不足，已回退慢速盘读！";
                    lblPerf.ForeColor = Bad;
                }
                else
                {
                    var perfParts = new List<string>(8);
                    if (ah?.ArenaOk == true)
                    {
                        string pinStr = ah.PinnedGib is double pg ? $"Arena {pg:0}G 锁页" : "Arena 正常";
                        if (ah.ExpertSlots is int slots)
                        {
                            pinStr += $" · {slots:N0} slots";
                        }
                        if (ah.ExpertCacheShrunk) pinStr += "（收缩）";
                        perfParts.Add(pinStr);
                        if (ah.PleInRam) perfParts.Add("PLE=RAM");
                        if (!string.IsNullOrEmpty(ah.KvMode))
                        {
                            perfParts.Add(ah.KvStreamingCells is int c ? $"KV {ah.KvMode}({c / 1024}K)" : $"KV {ah.KvMode}");
                        }
                        if (!string.IsNullOrEmpty(ah.DraftMode)) perfParts.Add(ah.DraftMode);
                        if (ah.TokenEmbedding is string embedding) perfParts.Add($"嵌入 {embedding}");
                        if (ah.PromptChunkTokens is int chunk) perfParts.Add(ah.PromptChunkThrottled ? $"chunk {chunk / 1024.0:0.#}K(受限)" : $"chunk {chunk / 1024.0:0.#}K");
                        perfParts.Add(ah.PageStatus);
                    }
                    if (st?.LastDecodeTokS is > 0)
                    {
                        string tStr = $"末次 Decode {st.LastDecodeTokS.Value:0.0}";
                        if (st.LastPrefillTokS is > 0)
                        {
                            tStr += $" / Prefill {st.LastPrefillTokS.Value:0}";
                        }
                        tStr += " t/s";
                        perfParts.Add(tStr);
                    }
                    if (st?.GpuTempC != null || st?.GpuPowerW != null)
                    {
                        string gpuStr = "GPU ";
                        if (st.GpuTempC != null) gpuStr += $"{st.GpuTempC.Value:0}°C";
                        if (st.GpuTempC != null && st.GpuPowerW != null) gpuStr += " / ";
                        if (st.GpuPowerW != null) gpuStr += $"{st.GpuPowerW.Value:0}W";
                        perfParts.Add(gpuStr);
                    }

                    lblPerf.Text = perfParts.Count > 0 ? string.Join("   ·   ", perfParts) : "性能：等待请求采样";
                    lblPerf.ForeColor = ah?.PromptChunkThrottled == true ? Warn : ah?.ArenaOk == true ? Ok : Dim;
                }
            }
            else if (strataUp)
            {
                lblPerf.Text = "性能数据暂不可用";
                lblPerf.ForeColor = Dim;
                lblModel.Text = snap.IsManagedStrata
                    ? "模型：未验证（探针未响应）"
                    : $"模型：端口 {strataPort} 的进程身份尚未确认";
                lblModel.ForeColor = Warn;
                lblCtx.Text = snap.Listener != null
                    ? $"进程：{snap.Listener.Name} (PID {snap.Listener.Pid})   ·   上下文：未验证"
                    : "上下文：未验证";
                lblCtx.ForeColor = Dim;
            }
            else
            {
                lblModel.Text = registry.Profiles.Count == 0 ? "模型：尚未配置" : "模型：未运行";
                lblModel.ForeColor = Dim;
                lblCtx.Text = registry.Profiles.Count == 0 ? "请先配置 profiles.json，其他模块仍可独立使用" : "选择档位后点击“切换/启动”";
                lblCtx.ForeColor = Dim;
                lblPerf.Text = "启动前将复核资源余量和冲突服务，已运行的工作流优先。";
                lblPerf.ForeColor = Dim;
            }

            // RAM: ALWAYS populated (from /v1/status when running, or Win32SystemOps.GetMemoryInfo() when stopped)
            double ramUsed = snap.Status?.RamUsedGib ?? snap.Memory.UsedGib;
            double ramTotal = snap.Status?.RamTotalGib ?? snap.Memory.TotalGib;
            double ramAvail = snap.Memory.AvailableGib > 0 ? snap.Memory.AvailableGib : Math.Max(0, ramTotal - ramUsed);
            if (ramTotal > 0)
            {
                double ramPct = ramUsed / ramTotal * 100.0;
                lblRam.Text = $"内存：{ramUsed.ToString("F1", CultureInfo.InvariantCulture)} / {ramTotal.ToString("F1", CultureInfo.InvariantCulture)} GiB  （可用 {ramAvail.ToString("F1", CultureInfo.InvariantCulture)} GiB · {ramPct:0}%）";
                barRam.Set(ramPct, ramPct >= 90 ? Bad : ramPct >= 75 ? Warn : Accent);
            }
            else
            {
                lblRam.Text = "内存：—";
                barRam.Set(0);
            }

            // VRAM: from /v1/status when running, else cached service snapshot, else "—"
            if (snap.Status?.VramUsedMib is double vu && snap.Status?.VramTotalMib is double vt && vt > 0)
            {
                double vf = Math.Max(0, vt - vu);
                double vPct = vu / vt * 100.0;
                lblVram.Text = $"显存：{vu:0} / {vt:0} MiB  （空闲 {vf:0} MiB · {vPct:0}%）";
                barVram.Set(vPct, vPct >= 92 ? Bad : Pink);
            }
            else if (snap.Vram is { TotalMib: > 0 } vram)
            {
                double vPct = vram.UsedMib / vram.TotalMib * 100.0;
                string gpu = !string.IsNullOrWhiteSpace(vram.GpuName) ? $"  [{vram.GpuName}]" : "";
                lblVram.Text = $"显存：{vram.UsedMib:0} / {vram.TotalMib:0} MiB  （空闲 {vram.FreeMib:0} MiB · {vPct:0}%）{gpu}";
                barVram.Set(vPct, vPct >= 92 ? Bad : Pink);
            }
            else
            {
                lblVram.Text = "显存：暂无读数";
                barVram.Set(0);
            }
        }
        else
        {
            lblPerf.Text = "性能数据暂不可用";
            lblPerf.ForeColor = Dim;
            lblModel.Text = "模型：只读 · 状态检查失败";
            lblModel.ForeColor = Warn;
            lblCtx.Text = "上下文：未验证";
            lblCtx.ForeColor = Dim;
            lblRam.Text = "内存：—";
            barRam.Set(0);
            lblVram.Text = "显存：暂无读数";
            barVram.Set(0);
        }

        // Visible error line instead of silently keeping stale values.
        SetControlsEnabled(!busy, payload);
        ApplyProbeErrors(payload);
    }
}
