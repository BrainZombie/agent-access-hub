using StrataOps.Core;

namespace AIHub;

internal sealed partial class ComfyForm
{
    private async Task ExecuteAsync(Button command)
    {
        if (closed || !Visible || !command.Enabled || sampling || acting) return;
        var target = current;
        var selected = Selection;
        int version = visibilityVersion;
        acting = true;
        SetCommands();
        string verb = command.Text;
        try
        {
            if (command == preflight)
            {
                checkedAt.Text = $"正在检查 :{Port} 启动条件…";
                var result = await Task.Run(() => controller.Preflight());
                if (!closed) Append($"只读预检 · {Describe(result)}", result.Ok ? Good : Warn);
                return;
            }

            if (target == null) return;
            bool starting = command == start, stopping = command == stop;
            string detail = starting ? $"启动脚本：{Safe(paths.ComfyLauncherPath)}" :
                $"将结束受管进程 PID {target.Status.Pid}。" + (stopping ? "" : "重启失败时服务可能保持停止。");
            if (MessageBox.Show(this, $"确认{verb} ComfyUI :{Port}？\r\n{detail}", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            if (closed || !Visible || version != visibilityVersion || Selection != selected) return;
            checkedAt.Text = "正在复查端口、进程和队列…";
            var fresh = await Task.Run(() => Observe(force: true));
            if (closed) return;
            if (!Visible || version != visibilityVersion || Selection != selected ||
                (starting ? !fresh.Vacant || !fresh.Installed :
                    !fresh.CanStop || selected != (fresh.Status.Pid, Port) ||
                    fresh.Started != target.Started || (!stopping && !fresh.Installed)))
            {
                Append($"页面、实例或启动条件已变化，已取消{verb}。", Warn);
                return;
            }
            instances.Enabled = false;
            checkedAt.Text = $"正在{verb} ComfyUI :{Port}…";
            var progress = new Progress<(string Text, Color Color)>(entry =>
            {
                if (!closed) Append(entry.Text, entry.Color);
            });
            await Task.Run(() => Maintain(verb, starting, stopping, fresh, progress));
        }
        catch (Exception ex)
        {
            if (!closed) Append($"{verb}异常 · {ex.GetType().Name}", Bad);
        }
        finally
        {
            acting = false;
            if (!closed)
            {
                instances.Enabled = true;
                if (Visible) await SampleAsync();
            }
        }
    }

    private void Maintain(string verb, bool starting, bool stopping, Sample target,
        IProgress<(string Text, Color Color)> progress)
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AgentAccessHub", "comfy", "logs", "panel-ui.log");
        bool write = true;
        void Record(string text, Color color)
        {
            string line = Safe(text);
            progress.Report((line, color));
            if (!write) return;
            try { LogManager.AppendLine(file, line); }
            catch (Exception)
            {
                write = false;
                progress.Report(("无法写入 ComfyUI 日志，记录仅在本页显示。", Warn));
            }
        }

        void Report(string message) => Record(message, Ink);
        Record($"ComfyUI :{Port} · {verb}", Accent);
        var before = stopping ? Resources.Read() : null;
        if (before != null) Record("停止前 · " + before.Summary(), Dim);
        var result = starting ? controller.Start(Report) :
            stopping ? controller.Stop(Report, expectedPid: target.Status.Pid, expectedStarted: target.Started) :
            controller.Restart(Report, expectedPid: target.Status.Pid, expectedStarted: target.Started);
        Record(Describe(result), result.Ok ? Good : Bad);
        if (before != null)
            Record((result.Ok ? "停止后" : "操作后") + " · " + Resources.Read().Summary(before), Dim);
    }

    private sealed record Resources(MemoryInfo? Ram, VramInfo? Vram)
    {
        internal static Resources Read()
        {
            MemoryInfo? ram = null;
            VramInfo? vram = null;
            try { ram = Win32SystemOps.Instance.GetMemoryInfo(); } catch (Exception) { }
            try { vram = HttpProbeClient.Instance.QueryNvidiaSmiVram(2500); } catch (Exception) { }
            return new Resources(ram, vram);
        }

        internal string Summary(Resources? before = null)
        {
            string ram = Ram == null ? "未知" : $"{Ram.AvailableGib:F1} / {Ram.TotalGib:F1} GiB";
            string vram = Vram == null ? "未知" : $"{Vram.FreeMib:0} / {Vram.TotalMib:0} MiB";
            if (Ram != null && before?.Ram != null)
                ram += $" ({Ram.AvailableGib - before.Ram.AvailableGib:+0.0;-0.0;0.0} GiB)";
            if (Vram != null && before?.Vram != null && Vram.GpuName == before.Vram.GpuName)
                vram += $" ({Vram.FreeMib - before.Vram.FreeMib:+0;-0;0} MiB)";
            return $"可用 RAM {ram}，空闲 VRAM {vram}";
        }
    }

    private static string Describe(ActionResult result) =>
        (result.Ok ? "" : $"[ERR {result.ExitCode}] ") + result.Message +
        (string.IsNullOrWhiteSpace(result.Detail) ? "" : "  " + result.Detail);

    private static string Safe(string text) => LogManager.SanitizeLine(LogManager.MaskSecrets(text));

    private void Append(string text, Color color)
    {
        int lines = log.GetLineFromCharIndex(log.TextLength);
        if (lines >= 2000)
        {
            log.Select(0, log.GetFirstCharIndexFromLine(lines - 1999));
            log.SelectedText = "";
        }
        log.Select(log.TextLength, 0);
        log.SelectionColor = Dim;
        log.AppendText($"{DateTime.Now:HH:mm:ss}  ");
        log.SelectionColor = color;
        log.AppendText(Safe(text) + Environment.NewLine);
        log.ScrollToCaret();
    }
}
