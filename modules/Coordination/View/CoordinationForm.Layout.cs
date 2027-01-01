namespace AIHub;

internal sealed partial class CoordinationForm
{
    private static readonly Color Ink = Color.FromArgb(34, 36, 68);
    private static readonly Color Dim = Color.FromArgb(91, 96, 129);
    private static readonly Color Accent = Color.FromArgb(88, 82, 201);
    private static readonly Color Good = Color.FromArgb(20, 130, 119);
    private static readonly Color Warn = Color.FromArgb(151, 84, 18);
    private static readonly Color Bad = Color.FromArgb(168, 46, 83);
    private readonly Font body = new("Microsoft YaHei UI", 9);
    private readonly Font heading = new("Microsoft YaHei UI", 10, FontStyle.Bold);
    private readonly ComboBox profiles = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right,
        AccessibleName = "Strata 档位", DropDownWidth = 430
    };
    private readonly Button reload = Command("读取档位");
    private readonly Button planStrata = Command("预演 Strata");
    private readonly Button planComfy = Command("预演 ComfyUI");
    private readonly Label decision = Line("选择预演方向，查看启动门槛、资源余量和等待原因。");
    private readonly RichTextBox report = Output("只读预演详情");
    private readonly Label state = Line("专用协作  ·  待检查");
    private readonly Label owner = Line("");
    private readonly Label ports = Line("");
    private readonly RichTextBox events = Output("协作状态、原因与记录");
    private readonly Button refresh = Command("刷新状态");
    private readonly NumericUpDown vram = new()
    {
        Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "专用 ComfyUI 工作流显存峰值预算 MiB",
        Minimum = 1, Maximum = 1000000, Increment = 256, Value = 5120, TextAlign = HorizontalAlignment.Right
    };
    private readonly NumericUpDown strataVram = new()
    {
        Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "Strata 显存预算 MiB，0 沿用档位",
        Minimum = 0, Maximum = 1000000, Increment = 256, TextAlign = HorizontalAlignment.Right
    };
    private readonly Button start = Command("启动专用实例", Accent, Color.White);
    private readonly Button strata = Command("切到 Strata");
    private readonly Button comfy = Command("切到 ComfyUI");
    private readonly Button release = Command("释放模型");
    private readonly Button restore = Command("恢复上次持有者");
    private readonly Button cancel = Command("取消等待");
    private readonly Button pin = Command("固定驻留");
    private readonly Button pause = Command("暂停调度");
    private readonly Button shutdown = Command("退出专用实例", Color.FromArgb(255, 240, 245), Bad);

    private static Label Line(string text) => new()
    {
        Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Dim, AutoEllipsis = true, UseMnemonic = false
    };

    private static RichTextBox Output(string name) => new()
    {
        AccessibleName = name, Dock = DockStyle.Fill, ReadOnly = true, WordWrap = true,
        ScrollBars = RichTextBoxScrollBars.Vertical, BorderStyle = BorderStyle.None,
        BackColor = Color.White, ForeColor = Ink, DetectUrls = false
    };

    private static Button Command(string text, Color? background = null, Color? foreground = null)
    {
        var button = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, Dock = DockStyle.Fill,
            BackColor = background ?? Color.White, ForeColor = foreground ?? Accent,
            Cursor = Cursors.Hand, Margin = new Padding(3)
        };
        button.FlatAppearance.BorderColor = background ?? Color.FromArgb(222, 224, 247);
        button.EnabledChanged += (_, _) => button.BackColor = button.Enabled
            ? background ?? Color.White : Color.FromArgb(246, 246, 252);
        return button;
    }

    private static TableLayoutPanel Card(params int[] heights)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, RowCount = heights.Length, ColumnCount = 1,
            BackColor = Color.White, Padding = new Padding(12, 7, 12, 7), Margin = Padding.Empty
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int h in heights)
            table.RowStyles.Add(h > 0 ? new RowStyle(SizeType.Absolute, h) : new RowStyle(SizeType.Percent, -h));
        return table;
    }

    private static TableLayoutPanel Row(params (Control Control, int Width)[] cells)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 1, ColumnCount = cells.Length
        };
        foreach (var (control, width) in cells)
        {
            row.ColumnStyles.Add(width > 0 ? new ColumnStyle(SizeType.Absolute, width)
                : new ColumnStyle(SizeType.Percent, 1));
            row.Controls.Add(control);
        }
        return row;
    }

    private void BuildLayout()
    {
        SuspendLayout();
        Text = "资源调度";
        Font = body;
        BackColor = Color.FromArgb(244, 245, 255);
        ForeColor = Ink;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(880, 650);
        MinimumSize = new Size(750, 550);
        DoubleBuffered = true;
        AutoScroll = true;
        var page = Card(-41, -59);
        page.BackColor = BackColor;
        page.Padding = new Padding(12);
        page.MinimumSize = new Size(720, 520);
        var preview = Card(27, 38, 27, -100);
        preview.Margin = new Padding(0, 0, 0, 10);
        var title = Line("双向预演  ·  只读");
        title.Font = state.Font = heading;
        title.ForeColor = state.ForeColor = Ink;
        preview.Controls.Add(Row((title, 165), (Line("常规端口与外部实例仅观察。预演不会加载、卸载模型或提交任务。"), 0)));
        profiles.Items.Add("默认档位（仅预演）");
        profiles.SelectedIndex = 0;
        preview.Controls.Add(Row((Line("Strata 档位"), 84), (profiles, 0), (reload, 96), (planStrata, 108), (planComfy, 118)));
        preview.Controls.Add(decision);
        preview.Controls.Add(report);
        page.Controls.Add(preview);

        var session = Card(38, 38, 24, 24, -100, 38, 38);
        session.Controls.Add(Row((state, 0), (Line("默认不常驻，关闭页面不会停服。"), 218), (refresh, 102)));
        session.Controls.Add(Row((Line("显存 MiB   ·   ComfyUI"), 148), (vram, 90),
            (Line("Strata"), 54), (strataVram, 90), (Line("0 沿用档位门槛"), 0), (start, 127)));
        owner.ForeColor = Ink;
        session.Controls.Add(owner);
        session.Controls.Add(ports);
        session.Controls.Add(events);
        session.Controls.Add(Row((strata, 0), (comfy, 0), (release, 0), (restore, 0)));
        session.Controls.Add(Row((cancel, 0), (pin, 0), (pause, 0), (shutdown, 0)));
        page.Controls.Add(session);
        Controls.Add(page);
        ResumeLayout(true);
    }
}
