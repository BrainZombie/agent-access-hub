using System.Diagnostics;
using System.Globalization;
using StrataOps.Core;

namespace StrataPanel;

internal sealed partial class MainForm
{
    // ---------- Actions ----------

    private void RunService(string verb)
    {
        string profileId = SelectedProfileId();
        string verbCn = verb == "start" ? "启动" : verb == "stop" ? "停止" : "重启";
        RunBackgroundAction($"── Strata · {verbCn}", ct =>
        {
            ct.ThrowIfCancellationRequested();
            // Switch validates the target and competition before retiring the current engine.
            var result = verb == "stop" ? strata.Stop(strataPort, CancellableLog(ct))
                : strata.Switch(profileId, new SwitchOptions { Port = strataPort }, CancellableLog(ct));
            SafeAppend(FormatActionResult(result), result.Ok ? Ok : Bad);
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

    private static string PresetTool => Path.Combine(AppContext.BaseDirectory, "tools", "Strata", "llm.exe");

    private void RunComfy()
    {
        if (MessageBox.Show(this, "仅停止已确认空闲的受管 Strata，释放资源。不会自动启动 ComfyUI。", "让路 ComfyUI",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            InvokePreset("让路 ComfyUI", "comfy", "--port", strataPort.ToString(CultureInfo.InvariantCulture));
    }

    private void RunBatch(bool start)
    {
        string action = start ? "启动" : "停止";
        if (MessageBox.Show(this, $"将{action} Strata 和 OMP Studio。不会操作 ComfyUI 或其他智能体。",
            "组合" + action, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            InvokePreset("组合" + action, "preset", start ? "start" : "stop",
                strataPort.ToString(CultureInfo.InvariantCulture), start ? SelectedProfileId() : "-");
    }

    // Only the optional service CLI loads the participating controllers.
    private void InvokePreset(string label, params string[] args)
    {
        RunBackgroundAction("── " + label, ct =>
        {
            ct.ThrowIfCancellationRequested();
            var si = new ProcessStartInfo(PresetTool)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(PresetTool)!,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            foreach (string arg in args) si.ArgumentList.Add(arg);
            using var child = Process.Start(si) ?? throw new InvalidOperationException("组合工具未启动");
            var errors = child.StandardError.ReadToEndAsync();
            while (child.StandardOutput.ReadLine() is string line) SafeAppend(LogManager.SanitizeLine(line), Txt);
            child.WaitForExit();
            var reason = errors.GetAwaiter().GetResult();
            if (!string.IsNullOrWhiteSpace(reason)) SafeAppend(LogManager.SanitizeLine(reason.Trim()), Bad);
            SafeAppend(child.ExitCode == 0 ? label + "完成" : $"{label}未完成（退出码 {child.ExitCode}）",
                child.ExitCode == 0 ? Ok : Warn);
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
        bool engineIdle = engine is { PortOpen: false };
        bool engineManaged = engine?.CanControl == true;
        btnRefresh.Enabled = !busy;
        cbProfile.Enabled = chkCompare.Enabled = !busy && hasProfile;
        rowBtn[0, 0].Enabled = enabled && engineIdle && hasProfile;
        rowBtn[0, 1].Enabled = enabled && engineManaged;
        rowBtn[0, 2].Enabled = enabled && engineManaged && hasProfile;
        btnSwitch.Enabled = enabled && hasProfile && (engineIdle || engineManaged);
        bool presetReady = enabled && File.Exists(PresetTool) && (engineIdle || engineManaged);
        btnComfy.Enabled = presetReady && engineManaged;
        btnStartAll.Enabled = presetReady && hasProfile;
        btnStopAll.Enabled = presetReady;
    }

    private static string FormatActionResult(ActionResult res)
    {
        string head = res.Ok ? res.Message : $"[ERR {res.ExitCode}] {res.Message}";
        return string.IsNullOrWhiteSpace(res.Detail) ? head : $"{head} ({res.Detail})";
    }
}
