using StrataOps.Core;

namespace AIHub;

public static class OmpView
{
    public static Form Create() => new OmpForm();
    public static string? CaptureIdle(Form view) => ((OmpForm)view).CanUnload ? "" : null;
    public static bool CanClose(Form view, CloseReason reason) => ((OmpForm)view).CanClose(reason);
    public static bool Close(Form view, CloseReason reason) => ((OmpForm)view).CloseInHub(reason);
}

internal sealed partial class OmpForm : Form
{
    private readonly OpsPaths paths = OpsPaths.Default;
    private readonly OmpController controller;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 5000 };
    private CompressionMonitor? sessions;
    private bool sampling, acting, polling, closed;
    private int visibilityVersion;
    private CloseReason? hostReason;

    internal OmpForm()
    {
        controller = new OmpController(paths);
        BuildLayout();
        DisableCommands();
        refresh.Click += async (_, _) => await SampleAsync();
        start.Click += async (_, _) => await ExecuteAsync(start, report => controller.Start(report));
        stop.Click += async (_, _) => await ExecuteAsync(stop, report => controller.Stop(report));
        restart.Click += async (_, _) => await ExecuteAsync(restart, report => controller.Restart(report));
        monitor.CheckedChanged += (_, _) => UpdateMonitor();
        timer.Tick += async (_, _) =>
        {
            _ = PollSessionsAsync();
            await SampleAsync();
        };
        VisibleChanged += async (_, _) =>
        {
            if (closed) return;
            ++visibilityVersion;
            DisableCommands();
            UpdateMonitor();
            if (!Visible) { timer.Stop(); return; }
            timer.Start();
            await SampleAsync();
        };
    }

    private void DisableCommands() => start.Enabled = stop.Enabled = restart.Enabled = refresh.Enabled = false;

    private async Task SampleAsync()
    {
        if (closed || !Visible || sampling || acting) return;
        sampling = true;
        int version = visibilityVersion;
        DisableCommands();
        try
        {
            var sample = await Task.Run(() =>
                (Status: controller.GetStatus(), Desktop: File.Exists(paths.OmpDesktopExe), Host: paths.OmpHostInstalled));
            if (closed || !Visible || version != visibilityVersion) return;
            Render(sample.Status, sample.Desktop, sample.Host);
        }
        catch (Exception ex)
        {
            if (closed || !Visible || version != visibilityVersion) return;
            state.Text = "OMP Studio  ·  未确认";
            state.ForeColor = Bad;
            runtime.Text = "状态查询失败  ·  " + ex.GetType().Name;
            restriction.Text = "无法确认主机状态，已限制管理操作。请检查权限后刷新。";
            restriction.ForeColor = Warn;
            installation.Text = "安装状态待复查";
            timer.Interval = 15000;
        }
        finally
        {
            sampling = false;
            if (!closed && Visible)
            {
                if (version == visibilityVersion) refresh.Enabled = true;
                else _ = SampleAsync(); // Reopened while a previous sample was still in flight.
            }
        }
    }

    private void Render(OmpStatusInfo s, bool desktop, bool host)
    {
        bool known = !string.IsNullOrWhiteSpace(s.RuntimeStatus) && s.Pid > 0;
        string label = !s.PortOpen ? "未运行" : !known ? "身份或运行时未确认" :
            !s.BusyKnown ? "忙闲未知 · 待适配" : s.Activity;
        state.Text = $"OMP Studio  ·  {label}";
        state.ForeColor = !s.PortOpen ? Dim : s.CanControl ? Good : Warn;
        string listener = s.Pid > 0 ? $"PID {s.Pid}" : s.PortOpen ? "PID 未确认" : "未监听";
        string status = known ? LogManager.MaskSecrets(s.RuntimeStatus!) : "—";
        runtime.Text = $"端口 {OmpController.DefaultPort}    ·    {listener}    ·    运行时 {status}    ·    检查于 {DateTime.Now:HH:mm:ss}";
        restriction.Text = !s.PortOpen ? (!desktop ? "未找到桌面端，无法启动。" :
            host ? "可启动桌面端。" : "可启动桌面端，缺少主机入口，启动后无法确认运行时。") :
            !known ? "只读。请检查端口归属、主机目录、访问权限和接口版本。" :
            !s.BusyKnown ? "只读。未收到有效的 busy 字段，请核对主机版本。" :
            !string.IsNullOrWhiteSpace(s.RestartBlocker) ? "主机报告重启阻止项，已禁用停止和重启。" :
            s.Busy ? "主机正在处理任务，等待空闲后再操作。" :
            !s.CanControl ? "运行时未就绪或接口待适配，已禁用停止和重启。" :
            !desktop || !host ? "桌面端或主机入口缺失，无法重启。" : "主机空闲，未报告重启限制。";
        restriction.ForeColor = (s.PortOpen && !s.CanControl) || !desktop || !host ? Warn : Dim;
        installation.Text = $"启动设置    ·    桌面端{(desktop ? "已找到" : "未找到")}    ·    主机入口{(host ? "已找到" : "未找到")}    ·    AGENTHUB_OMP_HOME";
        timer.Interval = s.PortOpen ? 5000 : 8000;
        start.Enabled = !s.PortOpen && desktop;
        stop.Enabled = s.CanControl;
        restart.Enabled = s.CanControl && desktop && host;
    }

    private void UpdateMonitor()
    {
        sessions?.Dispose();
        sessions = Visible && monitor.Checked ? new CompressionMonitor() : null;
        compaction.Text = sessions == null ? "会话监测关闭" : "正在检查压缩事件…";
        _ = PollSessionsAsync();
    }

    private async Task PollSessionsAsync()
    {
        if (closed || !Visible || polling || sessions is not { } current) return;
        polling = true;
        string message;
        try { message = await Task.Run(current.Poll); }
        catch (Exception) { message = "压缩监测受限"; }
        finally { polling = false; }
        if (closed || !Visible) return;
        if (sessions == current) compaction.Text = message;
        else _ = PollSessionsAsync();
    }

    private async Task ExecuteAsync(Button command, Func<Action<string>, ActionResult> perform)
    {
        if (closed || !Visible || !command.Enabled || sampling || acting) return;
        acting = true;
        DisableCommands();
        string verb = command.Text;
        state.Text = $"OMP Studio  ·  正在{verb}…";
        state.ForeColor = Accent;
        restriction.Text = "操作完成后将重新检查状态。";
        var progress = new Progress<(string Text, Color Color)>(item =>
        {
            if (!closed) Append(item.Text, item.Color);
        });
        try
        {
            await Task.Run(() => Run(verb, perform, progress));
        }
        catch (Exception ex)
        {
            if (!closed) Append("操作异常  ·  " + ex.GetType().Name, Bad);
        }
        finally
        {
            acting = false;
            if (!closed && Visible) await SampleAsync();
        }
    }

    private static void Run(string verb, Func<Action<string>, ActionResult> perform,
        IProgress<(string Text, Color Color)> progress)
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AgentAccessHub", "omp", "logs", "panel-ui.log");
        bool write = true;
        void Record(string text, Color color)
        {
            string line = LogManager.SanitizeLine(LogManager.MaskSecrets(text));
            progress.Report((line, color));
            if (!write) return;
            try { LogManager.AppendLine(file, line); }
            catch (Exception)
            {
                write = false;
                progress.Report(("无法写入 OMP 日志，记录仅在本页显示。", Warn));
            }
        }

        Record($"OMP Studio  ·  {verb}", Accent);
        var result = perform(line => Record(line, Ink));
        string output = result.Ok ? result.Message : $"[ERR {result.ExitCode}] {result.Message}";
        if (!string.IsNullOrWhiteSpace(result.Detail)) output += $" ({result.Detail})";
        Record(output, result.Ok ? Good : Bad);
    }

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
        log.AppendText(text + Environment.NewLine);
        log.ScrollToCaret();
    }

    internal bool CanUnload => !Visible && !closed && !acting && !sampling && !polling &&
        !monitor.Checked && log.TextLength == 0;

    internal bool CanClose(CloseReason reason) => !acting || closed ||
        reason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing;

    internal bool CloseInHub(CloseReason reason)
    {
        if (IsDisposed) return true;
        hostReason = reason;
        try { Close(); return IsDisposed; }
        finally { hostReason = null; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || CanClose(hostReason ?? e.CloseReason)) return;
        e.Cancel = true;
        MessageBox.Show(this, "请等待当前操作完成后再关闭面板。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    protected override void Dispose(bool disposing)
    {
        bool release = disposing && !closed;
        if (release)
        {
            closed = true;
            timer.Dispose();
            sessions?.Dispose();
        }
        base.Dispose(disposing);
        if (release)
        {
            heading.Dispose();
            body.Dispose();
        }
    }
}
