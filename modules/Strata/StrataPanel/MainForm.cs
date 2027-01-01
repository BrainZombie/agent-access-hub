using StrataOps.Core;
using WinTimer = System.Windows.Forms.Timer;

namespace StrataPanel;

internal sealed partial class MainForm : Form
{
    private static readonly Color Bg = Color.FromArgb(244, 245, 255);
    private static readonly Color Card = Color.White;
    private static readonly Color Line = Color.FromArgb(222, 224, 247);
    private static readonly Color Txt = Color.FromArgb(34, 36, 68);
    private static readonly Color Dim = Color.FromArgb(91, 96, 129);
    private static readonly Color Ok = Color.FromArgb(20, 130, 119);
    private static readonly Color Bad = Color.FromArgb(168, 46, 83);
    private static readonly Color Accent = Color.FromArgb(88, 82, 201);
    private static readonly Color Pink = Color.FromArgb(237, 117, 158);
    private static readonly Color Danger = Color.FromArgb(255, 240, 245);
    private static readonly Color Warn = Color.FromArgb(151, 84, 18);
    private static readonly Color AccentFg = Color.White;

    // Core controllers
    private readonly OpsPaths paths;
    private readonly Win32SystemOps sys;
    private readonly HttpProbeClient probe;
    private readonly ProfileStore store;
    private readonly StrataController strata;
    private readonly OmpController omp;
    private readonly ComfyController comfy;
    private readonly string uiLogPath;

    // Service rows: 0 = Strata, 1 = OMP Studio, 2 = ComfyUI
    private const int ServiceCount = 3;
    private readonly Panel[] rowDot = new Panel[ServiceCount];
    private readonly Label[] rowName = new Label[ServiceCount];
    private readonly Label[] rowMeta = new Label[ServiceCount];
    private readonly Button[,] rowBtn = new Button[ServiceCount, 3];

    // Resource labels & bars
    private readonly Label lblModel = new();
    private readonly Label lblCtx = new();
    private readonly Label lblPerf = new();
    private readonly Label lblCache = new() { AutoEllipsis = true };
    private readonly CacheEvents cacheEvents = new();
    private readonly Label lblRam = new();
    private readonly Label lblVram = new();
    private readonly MiniBar barRam = new() { Fill = Accent };
    private readonly MiniBar barVram = new() { Fill = Pink };

    // Header & controls
    private readonly CheckBox chkSessions = new();
    private readonly Label lblObserver = new();
    private readonly Label lblSessionInfo = new();
    private readonly Label lblBatchInfo = new();
    private readonly Button btnRefresh;
    private readonly ToolTip tips = new() { AutoPopDelay = 18000, InitialDelay = 350, ReshowDelay = 100 };
    private int observationVersion;
    private volatile bool pageVisible;
    private readonly Label lblState = new();
    private readonly Label lblProbeErr = new();
    private readonly Label lblPortSource = new();
    private readonly Panel stateDot = new SignalDot(Bg);
    private readonly RichTextBox log = new();
    private readonly ComboBox cbProfile = new();
    private readonly CheckBox chkCompare = new();
    private readonly Button btnSwitch;
    private readonly Button btnComfy;
    private readonly Button btnStartAll;
    private readonly Button btnStopAll;
    private readonly WinTimer timer = new();

    private readonly Panel svcCard;
    private readonly Panel resCard;
    private readonly Panel actCard;
    private readonly Panel logCard;
    private readonly Panel logHost;

    // L13: every Font this form constructs is tracked here and disposed with the form.
    private readonly List<Font> ownedFonts = new();

    private ProfileRegistry registry = new();
    private readonly RefreshCoordinator refresh = new();
    private volatile bool busy;
    private volatile bool closing;
    private readonly CancellationTokenSource lifetimeCts = new();
    private bool initialSizeApplied;
    private readonly object vramCacheLock = new();
    private DateTime lastVramProbeUtc = DateTime.MinValue;
    private VramInfo? cachedVram;

    public MainForm()
    {
        paths = OpsPaths.Default;
        sys = Win32SystemOps.Instance;
        probe = HttpProbeClient.Instance;
        store = new ProfileStore(paths);
        strata = new StrataController(paths, sys, probe);
        omp = new OmpController(paths, sys, probe);
        comfy = new ComfyController(paths, sys, probe);
        uiLogPath = Path.Combine(paths.LogDir, "panel-ui.log");

        Text = "Strata · 本地服务";
        BackColor = Bg;
        ForeColor = Txt;
        Font = MakeFont("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(Ui(880), Ui(650));
        MinimumSize = new Size(Ui(740), Ui(570));
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;

        // The host supplies the page title.
        btnRefresh = MakeSmallButton(this, "刷新状态", Card, Accent, (_, _) => TriggerRefreshStatus());
        lblObserver.Text = "普通权限下可能无法确认进程身份，此时仅显示状态";
        lblObserver.TextAlign = ContentAlignment.MiddleRight;
        lblObserver.ForeColor = Dim;
        Controls.Add(lblObserver);

        stateDot.Size = new Size(10, 10);
        stateDot.BackColor = Dim;
        Controls.Add(stateDot);

        lblState.Text = "检测中…";
        lblState.ForeColor = Dim;
        lblState.BackColor = Bg;
        lblState.Font = MakeFont("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
        lblState.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(lblState);

        lblProbeErr.Text = "";
        lblProbeErr.ForeColor = Bad;
        lblProbeErr.BackColor = Bg;
        lblProbeErr.AutoSize = false;
        lblProbeErr.AutoEllipsis = true;
        lblProbeErr.UseMnemonic = false;
        lblProbeErr.TextAlign = ContentAlignment.MiddleRight;
        lblProbeErr.Visible = false;
        Controls.Add(lblProbeErr);

        // Card 1: Services (3 compact rows)
        svcCard = MakeCard("服务状态", Accent);
        string[] svcLabels = { "Strata 引擎 :—", $"OMP Studio :{OmpController.DefaultPort}", $"ComfyUI :{ComfyController.DefaultPort}" };
        string[] svcIds = { "strata", "ompstudio", "comfyui" };

        for (int i = 0; i < ServiceCount; i++)
        {
            string svcId = svcIds[i];

            var dot = new SignalDot(Card) { BackColor = Dim };
            svcCard.Controls.Add(dot);
            rowDot[i] = dot;

            var name = new Label { Text = svcLabels[i], ForeColor = Txt, BackColor = Card, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Font = MakeFont("Microsoft YaHei UI", 9F, FontStyle.Bold) };
            svcCard.Controls.Add(name);
            rowName[i] = name;

            var meta = new Label
            {
                Text = "检测中…",
                ForeColor = Dim,
                BackColor = Card,
                AutoSize = false,
                Height = 20,
                TextAlign = ContentAlignment.MiddleRight
            };
            svcCard.Controls.Add(meta);
            rowMeta[i] = meta;

            rowBtn[i, 0] = MakeSmallButton(svcCard, "启动", Accent, AccentFg, (_, _) => RunService(svcId, "start"));
            rowBtn[i, 1] = MakeSmallButton(svcCard, "停止", Danger, Bad, (_, _) => RunService(svcId, "stop"));
            rowBtn[i, 2] = MakeSmallButton(svcCard, "重启", Card, Txt, (_, _) => RunService(svcId, "restart"));
        }

        // Strata port source (active.json / 默认), appended after the resolved port in small Dim text.
        lblPortSource.TextAlign = ContentAlignment.MiddleLeft;
        lblPortSource.ForeColor = Dim;
        lblPortSource.BackColor = Card;
        lblPortSource.Font = MakeFont("Microsoft YaHei UI", 8.5F);
        lblPortSource.Visible = false;
        svcCard.Controls.Add(lblPortSource);

        // Card 2: Model & Resources
        resCard = MakeCard("模型与资源", Ok);
        chkSessions.Text = "监测 Pi / OMP 会话压缩";
        chkSessions.AutoSize = true;
        chkSessions.BackColor = Card;
        chkSessions.ForeColor = Accent;
        chkSessions.CheckedChanged += (_, _) =>
        {
            UpdateSessionMonitoring();
            TriggerRefreshStatus();
        };
        resCard.Controls.Add(chkSessions);
        lblSessionInfo.Text = "开启后读取变动的会话日志末尾，仅在本页可见时监测";
        lblSessionInfo.ForeColor = Dim;
        lblSessionInfo.TextAlign = ContentAlignment.MiddleRight;
        resCard.Controls.Add(lblSessionInfo);
        tips.SetToolTip(chkSessions, "默认关闭。勾选后监听 Pi 和 OMP 的 sessions 目录，读取变动日志末尾最多 64 KiB，仅显示新压缩事件时间。取消勾选或离开本页会释放监听。");
        lblModel.Text = "模型：读取中…";
        lblModel.ForeColor = Txt;
        lblModel.BackColor = Card;
        lblModel.AutoSize = false;
        lblModel.Height = 20;
        resCard.Controls.Add(lblModel);

        lblCtx.Text = "";
        lblCtx.ForeColor = Dim;
        lblCtx.BackColor = Card;
        lblCtx.AutoSize = false;
        lblCtx.Height = 20;
        resCard.Controls.Add(lblCtx);

        lblPerf.Text = "";
        lblPerf.ForeColor = Dim;
        lblPerf.BackColor = Card;
        lblPerf.AutoSize = false;
        lblPerf.Height = 20;
        resCard.Controls.Add(lblPerf);
        lblCache.BackColor = Card;
        lblCache.ForeColor = Dim;
        resCard.Controls.Add(lblCache);

        lblRam.Text = "内存：—";
        lblRam.ForeColor = Dim;
        lblRam.BackColor = Card;
        lblRam.AutoSize = false;
        lblRam.Height = 18;
        resCard.Controls.Add(lblRam);

        barRam.Height = 10;
        resCard.Controls.Add(barRam);

        lblVram.Text = "显存：—";
        lblVram.ForeColor = Dim;
        lblVram.BackColor = Card;
        lblVram.AutoSize = false;
        lblVram.Height = 18;
        resCard.Controls.Add(lblVram);

        barVram.Height = 10;
        resCard.Controls.Add(barVram);

        // Card 3: Switch & Batch
        actCard = MakeCard("模型切换", Pink);
        lblBatchInfo.Text = "批量操作仅包含 Strata 与 OMP Studio";
        lblBatchInfo.ForeColor = Dim;
        lblBatchInfo.TextAlign = ContentAlignment.MiddleRight;
        actCard.Controls.Add(lblBatchInfo);
        cbProfile.AccessibleName = "选择 Strata 模型配置";

        cbProfile.DropDownStyle = ComboBoxStyle.DropDownList;
        cbProfile.BackColor = Card;
        cbProfile.ForeColor = Txt;
        cbProfile.FlatStyle = FlatStyle.Flat;
        actCard.Controls.Add(cbProfile);

        chkCompare.Text = "含对照档";
        chkCompare.ForeColor = Dim;
        chkCompare.BackColor = Card;
        chkCompare.AutoSize = true;
        chkCompare.CheckedChanged += (_, _) => PopulateProfiles(preserveSelection: true);
        actCard.Controls.Add(chkCompare);

        btnSwitch = MakeActionButton(actCard, "切换/启动", Accent, AccentFg, (_, _) => RunSwitch());
        btnComfy = MakeActionButton(actCard, "让路 ComfyUI", Card, Txt, (_, _) => RunComfy());
        btnStartAll = MakeActionButton(actCard, "全部启动", Card, Txt, (_, _) => RunBatch(start: true));
        btnStopAll = MakeActionButton(actCard, "全部停止", Danger, Bad, (_, _) =>
        {
            if (MessageBox.Show(
                    $"将停止 Strata 引擎 (:{strataPort}) 和 OMP Studio (:{OmpController.DefaultPort})，确认继续？",
                    "全部停止",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning) != DialogResult.OK)
                return;
            RunBatch(start: false);
        });

        // Card 4: Progress & Logs
        logCard = MakeCard("操作记录", Accent);
        log.Dock = DockStyle.Fill;
        log.BorderStyle = BorderStyle.None;
        log.BackColor = Card;
        log.AccessibleName = "进度与日志";
        log.ForeColor = Txt;
        log.Font = MakeFont("Microsoft YaHei UI", 9F);
        log.ReadOnly = true;
        log.DetectUrls = false;
        log.WordWrap = false;
        log.ScrollBars = RichTextBoxScrollBars.Both;

        logHost = new Panel { BackColor = Card };
        logHost.Controls.Add(log);
        logCard.Controls.Add(logHost);

        LoadProfilesFromDisk();
        SetControlsEnabled(false);
        foreach (var field in new[] { lblModel, lblCtx, lblPerf, lblCache, lblRam, lblVram, lblPortSource, lblState, lblObserver, lblSessionInfo, lblBatchInfo }.Concat(rowMeta).Concat(rowName))
        {
            field.AutoEllipsis = true;
            field.UseMnemonic = false;
        }
        LayoutCards();
        btnRefresh.TabIndex = 0;
        svcCard.TabIndex = 1;
        actCard.TabIndex = 2;
        resCard.TabIndex = 3;
        logCard.TabIndex = 4;
        tips.SetToolTip(btnComfy, "仅停止受管且空闲的 Strata 引擎，释放内存和显存。不会启动 ComfyUI。");
        tips.SetToolTip(btnRefresh, "立即检查本地服务。页面隐藏时暂停自动检查。");
        Resize += (_, _) => LayoutCards();
        DpiChanged += (_, _) => LayoutCards();
        FontChanged += (_, _) => LayoutCards();

        timer.Interval = 5000;
        timer.Tick += (_, _) => TriggerRefreshStatus();
        VisibleChanged += OnHubVisibilityChanged;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        // DeviceDpi is only trustworthy once the handle exists; size the window from font metrics then.
        if (!initialSizeApplied)
        {
            initialSizeApplied = true;
            ClientSize = new Size(Ui(880), Ui(650));
            MinimumSize = new Size(Ui(740), Ui(570));
        }

        LayoutCards();
    }

    private void CheckHubClosing(FormClosingEventArgs e)
    {
        if (busy && e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing))
        {
            e.Cancel = true;
            MessageBox.Show(
                this,
                "正在执行操作，暂时无法关闭。\n请等待当前操作完成后再关闭面板。",
                "Strata 控制面板",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

    }

    private void StopHubResources()
    {
        if (closing) return;
        // Real close: stop scheduling first (no new probes or payloads may touch the form), then
        // cancel in-flight work so the action runner unwinds instead of being torn down mid-operation.
        closing = true;
        refresh.Close();
        lifetimeCts.Cancel();
        timer.Stop();
        timer.Dispose();
        cacheEvents.Dispose();
        tips.Dispose();
        StopLogWriter();
    }

    /// <summary>Creates a font owned by this form; every created font is disposed with the form.</summary>
    private Font MakeFont(string family, float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font(family, size, style);
        ownedFonts.Add(font);
        return font;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) StopHubResources();
        base.Dispose(disposing);

        if (!disposing)
            return;

        // Clearing the list makes a second Dispose (or a Closing-then-Dispose pair) harmless.
        foreach (var font in ownedFonts)
            font.Dispose();
        ownedFonts.Clear();
    }
}
