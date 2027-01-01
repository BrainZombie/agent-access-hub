namespace AIHub;

internal sealed partial class ComfyForm
{
    private static readonly Color Ink = Color.FromArgb(34, 36, 68);
    private static readonly Color Dim = Color.FromArgb(91, 96, 129);
    private static readonly Color Accent = Color.FromArgb(88, 82, 201);
    private static readonly Color Good = Color.FromArgb(20, 130, 119);
    private static readonly Color Warn = Color.FromArgb(151, 84, 18);
    private static readonly Color Bad = Color.FromArgb(168, 46, 83);
    private readonly Font body = new("Microsoft YaHei UI", 9);
    private readonly Font heading = new("Microsoft YaHei UI", 10, FontStyle.Bold);
    private readonly Label state = Line("ComfyUI  ·  检测中…");
    private readonly Label restriction = Line("");
    private readonly Label launcher = Line("");
    private readonly Label checkedAt = Line("");
    private readonly Button refresh = Command("刷新状态");
    private readonly Button preflight = Command("只读预检");
    private readonly Button start = Command("启动", Accent, Color.White);
    private readonly Button restart = Command("重启");
    private readonly Button stop = Command("停止", Color.FromArgb(255, 240, 245), Bad);
    private readonly ListView instances = new()
    {
        Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        BorderStyle = BorderStyle.None, FullRowSelect = true, HideSelection = false, MultiSelect = false,
        ForeColor = Ink, AccessibleName = "本机 ComfyUI 实例"
    };
    private readonly RichTextBox log = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, WordWrap = true, DetectUrls = false,
        BackColor = Color.White, ForeColor = Ink, BorderStyle = BorderStyle.None,
        ScrollBars = RichTextBoxScrollBars.Vertical, AccessibleName = "ComfyUI 操作记录"
    };

    private static Label Line(string text) => new()
    {
        Text = text, UseMnemonic = false, AutoEllipsis = true, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft, ForeColor = Dim
    };

    private static Button Command(string text, Color? bg = null, Color? fg = null)
    {
        var button = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, Dock = DockStyle.Fill,
            BackColor = bg ?? Color.White, ForeColor = fg ?? Accent, Cursor = Cursors.Hand,
            Margin = new Padding(5, 3, 3, 3)
        };
        button.FlatAppearance.BorderColor = bg ?? Color.FromArgb(222, 224, 247);
        button.EnabledChanged += (_, _) =>
            button.BackColor = button.Enabled ? bg ?? Color.White : Color.FromArgb(246, 246, 252);
        return button;
    }

    private static TableLayoutPanel Rows(params int[] heights)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Color.White, ColumnCount = 1,
            RowCount = heights.Length, Padding = new Padding(12, 7, 12, 7), Margin = Padding.Empty
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in heights)
            table.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.Percent, -height));
        return table;
    }

    private static TableLayoutPanel WithCommands(Control title, params Button[] commands)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 1, ColumnCount = 1 + commands.Length
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.Controls.Add(title, 0, 0);
        for (int i = 0; i < commands.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            row.Controls.Add(commands[i], i + 1, 0);
        }
        return row;
    }

    private void BuildLayout()
    {
        SuspendLayout();
        Text = "ComfyUI";
        Font = body;
        BackColor = Color.FromArgb(244, 245, 255);
        ForeColor = Ink;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(880, 600);
        MinimumSize = new Size(680, 480);
        DoubleBuffered = true;

        var page = Rows(-65, -35);
        page.Padding = new Padding(12);
        page.BackColor = BackColor;
        state.Font = heading;
        state.ForeColor = Ink;
        var service = Rows(38, 25, -100, 27, 25, 38);
        service.Margin = new Padding(0, 0, 0, 10);
        service.Controls.Add(WithCommands(state, refresh, preflight));
        service.Controls.Add(Line("本机检测仅核对进程、端口和队列计数，不读取会话正文或工作流。"));
        foreach (string title in new[] { "端口", "PID", "队列（运行及等待）", "管理权限" })
            instances.Columns.Add(title);
        instances.ClientSizeChanged += (_, _) =>
        {
            int unit = Math.Max(1, (instances.ClientSize.Width - 2) / 10);
            for (int i = 0; i < 4; i++) instances.Columns[i].Width = unit * (i < 2 ? 2 : 3);
        };
        service.Controls.Add(instances);
        service.Controls.Add(restriction);
        service.Controls.Add(launcher);
        service.Controls.Add(WithCommands(checkedAt, start, restart, stop));
        page.Controls.Add(service);

        var history = Rows(38, -100);
        var titleLabel = Line("实例与操作记录");
        titleLabel.Font = heading;
        titleLabel.ForeColor = Ink;
        var clear = Command("清空显示");
        clear.Click += (_, _) => log.Clear();
        history.Controls.Add(WithCommands(titleLabel, clear));
        history.Controls.Add(log);
        page.Controls.Add(history);
        Controls.Add(page);
        ResumeLayout(true);
    }
}
