using System.Globalization;

namespace StrataPanel;

internal sealed partial class MainForm
{
    private void ShowProbeError(string message, Color color)
    {
        if (IsDisposed) return;
        lblProbeErr.ForeColor = color;
        lblProbeErr.Text = message;
        lblProbeErr.Visible = true;
    }

    private void ClearProbeError()
    {
        if (IsDisposed || !lblProbeErr.Visible) return;
        lblProbeErr.Text = "";
        lblProbeErr.Visible = false;
    }

    private void ApplyProbeErrors(StatusPayload payload)
    {
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(payload.StrataError))
            errors.Add("Strata 探针失败：" + payload.StrataError);
        if (!string.IsNullOrWhiteSpace(payload.OmpError))
            errors.Add("OMP 探针失败：" + payload.OmpError);
        if (!string.IsNullOrWhiteSpace(payload.ComfyError))
            errors.Add("ComfyUI 探针失败：" + payload.ComfyError);
        if (!string.IsNullOrWhiteSpace(payload.VramError))
            errors.Add("显存探针失败：" + payload.VramError);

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
        if (IsDisposed || closing || !refresh.IsCurrent(generation)) return;
        SetControlsEnabled(false);
        ShowProbeError(message, Bad);
    }

    private (int Pid, int Port)[] lastComfy = [];

    private void ApplyStatus(StatusPayload payload)
    {
        if (IsDisposed || closing || !refresh.IsCurrent(payload.Generation)) return;

        var snap = payload.Strata;
        var ompSt = payload.Omp;
        var comfySt = payload.Comfy;
        lblCache.Text = payload.Cache.Text;
        lblCache.ForeColor = payload.Cache.Warning ? Warn : Dim;

        // Port comes from state\active.json read on the refresh thread; painting only uses the cached value.
        strataPort = payload.Port;
        strataPortSource = payload.PortSource;
        rowName[0].Text = $"Strata 引擎 :{strataPort}";
        lblPortSource.Text = " · " + strataPortSource;
        lblPortSource.Location = new Point(
            rowName[0].Right + Ui(2),
            rowName[0].Top + Math.Max(0, (rowName[0].Height - lblPortSource.Height) / 2));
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
                    tag = "接口未确认 · 只读";
                else if (snap.IsElevationMismatch)
                    tag = "高权限进程(需提权控制)";
                else if (!snap.IsManagedStrata)
                    tag = "外部进程";
                else if (snap.Health?.Loaded == false)
                    tag = "加载中";
                else if (snap.Status?.InFlight is > 0)
                    tag = "推理中";
                else if (!snap.CanControl)
                    tag = "状态不完整 · 只读";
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
            rowMeta[0].Text = "未验证（探针失败）";
            rowMeta[0].ForeColor = Warn;
        }

        // Row 1: OMP Studio
        if (ompSt != null)
        {
            if (ompSt.PortOpen)
            {
                bool confirmed = !string.IsNullOrWhiteSpace(ompSt.RuntimeStatus);
                string rt = confirmed ? ompSt.RuntimeStatus! : "端口占用 · 未确认";
                string busyTag = confirmed ? " · " + ompSt.Activity : "";
                rowDot[1].BackColor = !ompSt.CanControl ? Warn : Ok;
                rowMeta[1].Text = ompSt.Pid > 0
                    ? $"PID {ompSt.Pid}  ·  {rt}{busyTag}"
                    : $"{rt}{busyTag}";
                rowMeta[1].ForeColor = !ompSt.CanControl ? Warn : Ok;
            }
            else
            {
                rowDot[1].BackColor = rowMeta[1].ForeColor = Dim;
                rowMeta[1].Text = File.Exists(paths.OmpDesktopExe) ? "未运行" : "未找到桌面端";
            }
        }
        else
        {
            rowDot[1].BackColor = Warn;
            rowMeta[1].Text = "未验证（探针失败）";
            rowMeta[1].ForeColor = Warn;
        }

        // Row 2: ComfyUI (on-demand; Dim when stopped)
        if (comfySt != null)
        {
            foreach (var (pid, port) in comfySt.Instances.Except(lastComfy))
                Append($"发现 ComfyUI :{port} · PID {pid}", Accent);
            foreach (var (pid, port) in lastComfy.Except(comfySt.Instances))
                Append($"未再检测到 ComfyUI :{port} · PID {pid}", Dim);
            lastComfy = comfySt.Instances;
            bool present = comfySt.PortOpen || comfySt.Pid > 0;
            string access = present && comfySt.ReadOnly ? " · 只读" : "";
            string instances = comfySt.InstanceCount > 1 ? $" ×{comfySt.InstanceCount}" : "";
            rowName[2].Text = $"ComfyUI{instances} :{comfySt.Port}{access}";
            rowMeta[2].Text = !present && !File.Exists(paths.ComfyLauncherPath) ? "仅自动发现" : comfySt.Pid > 0 ? $"PID {comfySt.Pid}  ·  {comfySt.Summary}" : comfySt.Summary;
            rowMeta[2].ForeColor = rowDot[2].BackColor = !present ? Dim : comfySt.Remaining == 0 ? Ok : Warn;
        }
        else
        {
            rowDot[2].BackColor = Warn;
            rowMeta[2].Text = "未验证（探针失败）";
            rowMeta[2].ForeColor = Warn;
        }

        // Header summary needs both probes; a listener without a live health/status answer is
        // reported as unverified instead of keeping a previous success-colored headline.
        if (snap != null && ompSt != null)
        {
            bool strataPortOpen = snap.PortOpen;
            bool strataManaged = snap.IsManagedStrata;
            bool strataProbeOk = snap.Health != null || snap.Status != null;
            bool ompUp = ompSt.PortOpen && !string.IsNullOrWhiteSpace(ompSt.RuntimeStatus);

            if (strataPortOpen && !strataManaged && !strataProbeOk)
            {
                lblState.Text = $"Strata 端口 :{strataPort} 被外部进程占用";
                lblState.ForeColor = Warn;
                stateDot.BackColor = Warn;
            }
            else if (strataPortOpen && strataProbeOk && ompUp)
            {
                lblState.Text = "Strata 与 OMP Studio 均在运行";
                lblState.ForeColor = Ok;
                stateDot.BackColor = Ok;
            }
            else if (strataPortOpen && !strataProbeOk)
            {
                lblState.Text = ompUp
                    ? "OMP Studio 运行中；Strata 探针未响应"
                    : "Strata 端口在监听（探针未响应）";
                lblState.ForeColor = Warn;
                stateDot.BackColor = Warn;
            }
            else if (strataPortOpen || ompUp)
            {
                lblState.Text = strataPortOpen ? "仅 Strata 在运行" : "仅 OMP Studio 在运行";
                lblState.ForeColor = Accent;
                stateDot.BackColor = Accent;
            }
            else
            {
                lblState.Text = "全部未运行";
                lblState.ForeColor = Dim;
                stateDot.BackColor = Dim;
            }
        }
        else
        {
            lblState.Text = "状态未验证（探针未响应）";
            lblState.ForeColor = Warn;
            stateDot.BackColor = Warn;
        }

        if (comfySt is { Detected: true })
        {
            string prefix = lblState.Text == "全部未运行" ? "" : lblState.Text.Replace("仅 ", "") + "  ·  ";
            lblState.Text = prefix + "ComfyUI " + comfySt.Summary;
            if (prefix.Length == 0) stateDot.BackColor = lblState.ForeColor = rowDot[2].BackColor;
        }

        if (ompSt is { PortOpen: true } && (!ompSt.BusyKnown || string.IsNullOrWhiteSpace(ompSt.RuntimeStatus)))
        {
            lblState.Text = "OMP 接口未确认，当前只读";
            stateDot.BackColor = lblState.ForeColor = Warn;
        }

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
                lblModel.Text = snap.IsManagedStrata
                    ? "模型：未验证（探针未响应）"
                    : $"模型：{strataPort} 端口被外部进程占用";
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
                string? ompRuntime = ompSt is { PortOpen: true } && !string.IsNullOrWhiteSpace(ompSt.RuntimeStatus)
                    ? $"{ompSt.RuntimeStatus ?? "running"}{(ompSt.Busy ? "（忙碌）" : "")}"
                    : null;
                lblCtx.Text = ompRuntime != null
                    ? $"OMP Studio Runtime：{ompRuntime}"
                    : registry.Profiles.Count == 0 ? "请先配置 profiles.json，其他服务和资源监测仍可使用" : "选择配置档后点击“切换/启动”以拉起 Strata 引擎";
                lblCtx.ForeColor = Dim;

                lblPerf.Text = comfySt switch
                {
                    { Remaining: > 0 } => "ComfyUI 有未完成任务，建议队列清空后再加载模型",
                    { Remaining: 0 } => "ComfyUI 队列空闲，模型可能仍占用显存，请核对下方余量",
                    { Pid: > 0 } => "ComfyUI 状态待确认，请核对进程与显存余量",
                    _ => "加载模型前请核对可用内存与显存，其他程序也可能占用 GPU"
                };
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
                barRam.Set(ramPct, ramPct >= 90 ? Bad : ramPct >= 75 ? Warn : Color.FromArgb(59, 130, 246));
            }
            else
            {
                lblRam.Text = "内存：—";
                barRam.Set(0);
            }

            // VRAM: from /v1/status when running, else async-safe cached FallbackVram, else "—"
            if (snap.Status?.VramUsedMib is double vu && snap.Status?.VramTotalMib is double vt && vt > 0)
            {
                double vf = Math.Max(0, vt - vu);
                double vPct = vu / vt * 100.0;
                lblVram.Text = $"显存：{vu:0} / {vt:0} MiB  （空闲 {vf:0} MiB · {vPct:0}%）";
                barVram.Set(vPct, vPct >= 92 ? Bad : Color.FromArgb(168, 85, 247));
            }
            else if (payload.FallbackVram is { TotalMib: > 0 } vram)
            {
                double vPct = vram.UsedMib / vram.TotalMib * 100.0;
                string gpu = !string.IsNullOrWhiteSpace(vram.GpuName) ? $"  [{vram.GpuName}]" : "";
                lblVram.Text = $"显存：{vram.UsedMib:0} / {vram.TotalMib:0} MiB  （空闲 {vram.FreeMib:0} MiB · {vPct:0}%）{gpu}";
                barVram.Set(vPct, vPct >= 92 ? Bad : Color.FromArgb(168, 85, 247));
            }
            else
            {
                lblVram.Text = "显存：—";
                barVram.Set(0);
            }
        }
        else
        {
            lblModel.Text = "模型：未验证（探针失败）";
            lblModel.ForeColor = Warn;
            lblCtx.Text = "上下文：未验证";
            lblCtx.ForeColor = Dim;
            lblRam.Text = "内存：—";
            barRam.Set(0);
            lblVram.Text = "显存：—";
            barVram.Set(0);
        }

        // Visible error line instead of silently keeping stale values.
        SetControlsEnabled(!busy, payload);
        ApplyProbeErrors(payload);
    }
}
