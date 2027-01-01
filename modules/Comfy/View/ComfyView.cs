using StrataOps.Core;

namespace AIHub;

public static class ComfyView
{
    public static Form Create() => new ComfyForm();
    public static string? CaptureIdle(Form view) => ((ComfyForm)view).CanUnload ? "" : null;
    public static bool CanClose(Form view, CloseReason reason) => ((ComfyForm)view).CanClose(reason);
    public static bool Close(Form view, CloseReason reason) => ((ComfyForm)view).CloseInHub(reason);
}

internal sealed partial class ComfyForm : Form
{
    private const int Port = ComfyController.DefaultPort;
    private readonly OpsPaths paths = OpsPaths.Default;
    private readonly ComfyController controller;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 5000 };
    private bool sampling, acting, closed;
    private int visibilityVersion;
    private CloseReason? hostReason;
    private Sample? current;
    private (int Pid, int Port)[] previous = [];

    private sealed record Sample(ComfyStatusInfo Status, string Started, bool Installed)
    {
        internal bool Vacant => !Status.Detected && !Status.PortOpen && Status.Pid == 0 && Status.Port == Port;
        internal bool CanStop => !Status.ReadOnly && Status.Remaining == 0 && Status.Pid > 4 &&
            Status.Instances[0] == (Status.Pid, Port) && Started.Length > 0 &&
            Status.Queues.Length == 1 && Status.Queues[0] == (Status.Pid, Port, 0);
    }

    internal ComfyForm()
    {
        controller = new ComfyController(paths);
        BuildLayout();
        SetCommands();
        instances.SelectedIndexChanged += (_, _) => SetCommands();
        refresh.Click += async (_, _) => await SampleAsync(force: true);
        preflight.Click += async (_, _) => await ExecuteAsync(preflight);
        start.Click += async (_, _) => await ExecuteAsync(start);
        restart.Click += async (_, _) => await ExecuteAsync(restart);
        stop.Click += async (_, _) => await ExecuteAsync(stop);
        timer.Tick += async (_, _) => await SampleAsync();
        VisibleChanged += async (_, _) =>
        {
            if (closed) return;
            ++visibilityVersion;
            current = null;
            SetCommands();
            timer.Stop();
            if (!Visible) return;
            timer.Start();
            await SampleAsync();
        };
    }

    private (int Pid, int Port)? Selection => instances.SelectedItems.Count == 1
        ? ((int, int))instances.SelectedItems[0].Tag! : null;

    private void SetCommands()
    {
        bool ready = !closed && Visible && !sampling && !acting;
        refresh.Enabled = preflight.Enabled = ready;
        start.Enabled = ready && current is { Vacant: true, Installed: true };
        stop.Enabled = ready && current is { CanStop: true } && Selection == (current.Status.Pid, Port);
        restart.Enabled = stop.Enabled && current!.Installed;
    }

    private Sample Observe(bool force)
    {
        var status = controller.GetStatus(force: force);
        return new Sample(status, status.IsManagedComfy ? ProcessStartTimes.Read(status.Pid) : "",
            File.Exists(paths.ComfyLauncherPath));
    }

    private async Task SampleAsync(bool force = false)
    {
        if (closed || !Visible || sampling || acting) return;
        int version = visibilityVersion;
        sampling = true;
        SetCommands();
        try
        {
            var result = await Task.Run(() => Observe(force));
            if (closed || !Visible || version != visibilityVersion) return;
            current = result;
            Render(result);
            timer.Interval = result.Vacant ? 8000 : 5000;
        }
        catch (Exception ex)
        {
            if (closed || !Visible || version != visibilityVersion) return;
            current = null;
            instances.Items.Clear();
            state.Text = "ComfyUI  ·  未确认";
            state.ForeColor = Bad;
            restriction.Text = "检测失败，已暂停管理操作。请核实进程和端口访问权限后刷新。";
            restriction.ForeColor = Warn;
            checkedAt.Text = "查询失败  ·  " + ex.GetType().Name;
            timer.Interval = 15000;
        }
        finally
        {
            sampling = false;
            if (!closed && Visible)
            {
                if (version == visibilityVersion) SetCommands();
                else _ = SampleAsync();
            }
        }
    }

    private void Render(Sample sample)
    {
        var s = sample.Status;
        foreach (var (pid, port) in s.Instances.Except(previous))
            Append($"发现 ComfyUI :{port} · PID {pid}", Accent);
        foreach (var (pid, port) in previous.Except(s.Instances))
            Append($"未再检测到 ComfyUI :{port} · PID {pid}", Dim);
        previous = s.Instances;

        var counts = s.Queues.ToDictionary(q => (q.Pid, q.Port), q => q.Remaining);
        bool known = s.Detected && s.Instances.All(key => counts.GetValueOrDefault(key) >= 0);
        string queue = known ? $"队列共 {s.Instances.Sum(key => (long)counts[key]!.Value)} 项" : "队列总数未知";
        state.Text = s.Detected ? $"ComfyUI  ·  {s.InstanceCount} 个实例  ·  {queue}" :
            sample.Vacant ? "ComfyUI  ·  未运行" : "ComfyUI  ·  端口归属未确认";
        state.ForeColor = sample.Vacant ? Dim : sample.CanStop ? Good : Warn;
        restriction.Text = sample.Vacant ? $"默认端口 :{Port}。仅管理由 Hub 启动并验证的实例。" :
            !s.Detected ? $"端口 :{s.Port} 的进程身份未确认，当前只读。" :
            s.InstanceCount > 1 ? "检测到多个实例，全部只读。不会自动停止其他实例。" :
            !known ? "尚未确认队列，当前只读。请检查接口版本或稍后刷新。" :
            s.Port != Port || !s.IsManagedComfy ? "临时端口或外部启动的实例仅供查看。" :
            s.Remaining > 0 ? "仍有运行或等待中的任务，队列清空后才能停止或重启。" :
            !sample.CanStop ? "无法验证进程身份，当前只读。" :
            "选中受管实例后可停止或重启。关闭页面不会停止服务。";
        restriction.ForeColor = sample.Vacant || sample.CanStop ? Dim : Warn;
        launcher.Text = (sample.Installed ? "启动脚本" : "未找到脚本，无法启动或重启") + "  ·  " + Safe(paths.ComfyLauncherPath);
        launcher.ForeColor = sample.Installed ? Dim : Warn;
        checkedAt.Text = $"检查于 {DateTime.Now:HH:mm:ss}    ·    预检仅检查启动条件";

        var selected = Selection;
        var rows = s.Detected ? s.Instances.OrderBy(k => k.Port).ToArray() : [(s.Pid, s.Port)];
        instances.BeginUpdate();
        try
        {
            // Keep the selection and scroll position stable during a passive refresh.
            if (!rows.SequenceEqual(instances.Items.Cast<ListViewItem>().Select(i => ((int, int))i.Tag!)))
            {
                instances.Items.Clear();
                foreach (var key in rows)
                {
                    var row = new ListViewItem(new[] { key.Port.ToString(), key.Pid > 0 ? key.Pid.ToString() : "—", "", "" }) { Tag = key };
                    instances.Items.Add(row);
                    row.Selected = key == selected || (s.InstanceCount == 1 && sample.CanStop);
                }
            }
            foreach (ListViewItem row in instances.Items)
            {
                int? count = counts.GetValueOrDefault(((int, int))row.Tag!);
                row.SubItems[2].Text = sample.Vacant ? "—" : count is >= 0 ? $"{count} 项" : "未知";
                row.SubItems[3].Text = sample.Vacant ? "未监听" : sample.CanStop ? "受管 · 空闲" :
                    s.InstanceCount > 1 ? "只读 · 多实例" : !s.Detected ? "只读 · 未确认" :
                    s.Port != Port ? "只读 · 临时端口" : !s.IsManagedComfy ? "只读 · 外部" :
                    count > 0 ? "受管 · 忙碌" : "只读 · 待复查";
            }
        }
        finally { instances.EndUpdate(); }
    }

    internal bool CanUnload => !Visible && !closed && !acting && !sampling && log.TextLength == 0 &&
        previous.Length == 0;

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
        if (disposing && !closed)
        {
            closed = true;
            timer.Dispose();
            heading.Dispose();
            body.Dispose();
        }
        base.Dispose(disposing);
    }
}
