using AIHub;

// Optional activity sampling belongs to the Pi detail window. It never runs in a headless probe.
internal sealed class PiActivity : CheckBox
{
    readonly System.Windows.Forms.Timer tick = new() { Interval = 3000 };
    CompressionMonitor? monitor;
    bool reading;

    public PiActivity()
    {
        Text = "监测 Pi 会话压缩（仅本窗口可见时）";
        Dock = DockStyle.Bottom;
        Height = 35;
        CheckedChanged += (_,_)=>UpdateState();
        VisibleChanged += (_,_)=>UpdateState();
        tick.Tick += (_,_)=>Poll();
    }

    void UpdateState()
    {
        tick.Stop();
        monitor?.Dispose();
        monitor = null;
        if (Disposing || IsDisposed) return;
        Text = "监测 Pi 会话压缩（仅本窗口可见时）";
        if (!Checked || !Visible) return;
        monitor = new CompressionMonitor(pi:true);
        tick.Start();
        Poll();
    }

    async void Poll()
    {
        if (monitor is not {} current || reading) return;
        reading = true;
        try
        {
            string status = await Task.Run(current.Poll);
            if (monitor == current) Text = "监测 Pi 会话压缩   ·   " + status;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (monitor == current) Text = "监测 Pi 会话压缩   ·   无法访问，等待复查";
        }
        finally { reading = false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tick.Dispose(); monitor?.Dispose(); monitor = null; }
        base.Dispose(disposing);
    }
}
