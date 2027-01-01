using StrataOps.Core;
using WinTimer = System.Windows.Forms.Timer;

namespace StrataPanel;

internal sealed partial class MainForm : Form
{
    private static readonly Color Bg = Color.FromArgb(243, 246, 250);
    private static readonly Color Card = Color.White;
    private static readonly Color Line = Color.FromArgb(214, 225, 230);
    private static readonly Color Txt = Color.FromArgb(25, 45, 56);
    private static readonly Color Dim = Color.FromArgb(81, 101, 113);
    private static readonly Color Ok = Color.FromArgb(17, 116, 80);
    private static readonly Color Bad = Color.FromArgb(167, 50, 53);
    private static readonly Color Accent = Color.FromArgb(23, 107, 96);
    private static readonly Color Danger = Color.FromArgb(255, 241, 240);
    private static readonly Color Warn = Color.FromArgb(149, 83, 8);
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
    private readonly MiniBar barRam = new() { Fill = Color.FromArgb(59, 130, 246) };
    private readonly MiniBar barVram = new() { Fill = Color.FromArgb(168, 85, 247) };

    // Header & controls
    private readonly Label lblTitle = new();
    private readonly Label lblState = new();
    private readonly Label lblProbeErr = new();
    private readonly Label lblPortSource = new();
    private readonly Panel stateDot = new();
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
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(Ui(880), Ui(742));
        MinimumSize = new Size(Ui(720), Ui(742));
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;

        // Header
        lblTitle.Text = "Strata · 本地服务";
        lblTitle.Font = MakeFont("Microsoft YaHei UI", 13F, FontStyle.Bold);
        lblTitle.ForeColor = Txt;
        lblTitle.BackColor = Bg;
        lblTitle.AutoSize = true;
        Controls.Add(lblTitle);

        stateDot.Size = new Size(10, 10);
        stateDot.BackColor = Dim;
        Controls.Add(stateDot);

        lblState.Text = "检测中…";
        lblState.ForeColor = Dim;
        lblState.BackColor = Bg;
        lblState.AutoSize = true;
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
        svcCard = MakeCard("服务");
        string[] svcLabels = { "Strata 引擎 :—", $"OMP Studio (桌面端) :{OmpController.DefaultPort}", $"ComfyUI :{ComfyController.DefaultPort}" };
        string[] svcIds = { "strata", "ompstudio", "comfyui" };

        for (int i = 0; i < ServiceCount; i++)
        {
            string svcId = svcIds[i];

            var dot = new Panel { Size = new Size(10, 10), BackColor = Bad };
            svcCard.Controls.Add(dot);
            rowDot[i] = dot;

            var name = new Label { Text = svcLabels[i], ForeColor = Txt, BackColor = Card, AutoSize = true };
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
        lblPortSource.AutoSize = true;
        lblPortSource.ForeColor = Dim;
        lblPortSource.BackColor = Card;
        lblPortSource.Font = MakeFont("Microsoft YaHei UI", 7.5F);
        lblPortSource.Visible = false;
        svcCard.Controls.Add(lblPortSource);

        // Card 2: Model & Resources
        resCard = MakeCard("模型与资源");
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
        actCard = MakeCard("切换与批量");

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
        logCard = MakeCard("进度与日志");
        log.Dock = DockStyle.Fill;
        log.BorderStyle = BorderStyle.None;
        log.BackColor = Card;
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
        foreach (var field in new[] { lblModel, lblCtx, lblPerf, lblCache, lblRam, lblVram }.Concat(rowMeta))
        {
            field.AutoEllipsis = true;
            field.UseMnemonic = false;
        }
        LayoutCards();
        Resize += (_, _) => LayoutCards();
        DpiChanged += (_, _) => LayoutCards();
        FontChanged += (_, _) => LayoutCards();

        timer.Interval = 3000;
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
            ClientSize = new Size(Ui(880), Ui(742));
            MinimumSize = new Size(Ui(720), Ui(742));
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
