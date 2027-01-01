namespace AIHub;

internal sealed partial class OmpForm
{
    private static readonly Color Ink = Color.FromArgb(34, 36, 68);
    private static readonly Color Dim = Color.FromArgb(91, 96, 129);
    private static readonly Color Accent = Color.FromArgb(88, 82, 201);
    private static readonly Color Good = Color.FromArgb(20, 130, 119);
    private static readonly Color Warn = Color.FromArgb(151, 84, 18);
    private static readonly Color Bad = Color.FromArgb(168, 46, 83);
    private readonly Font body = new("Microsoft YaHei UI", 9);
    private readonly Font heading = new("Microsoft YaHei UI", 10, FontStyle.Bold);
    private readonly Label state = Line("OMP Studio  ·  检测中…");
    private readonly Label runtime = Line("");
    private readonly Label restriction = Line("");
    private readonly Label installation = Line("");
    private readonly Label compaction = Line("会话监测关闭");
    private readonly CheckBox monitor = new()
    {
        Text = "监测 OMP 会话压缩", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Accent
    };
    private readonly Button refresh = Command("刷新状态");
    private readonly Button start = Command("启动", Accent, Color.White);
    private readonly Button stop = Command("停止", Color.FromArgb(255, 240, 245), Bad);
    private readonly Button restart = Command("重启");
    private readonly RichTextBox log = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, DetectUrls = false,
        BackColor = Color.White, ForeColor = Ink, BorderStyle = BorderStyle.None,
        ScrollBars = RichTextBoxScrollBars.Both, AccessibleName = "OMP 操作记录"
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
            RowCount = heights.Length, Padding = new Padding(12, 7, 12, 7), Margin = new Padding(0, 0, 0, 10)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in heights)
            table.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.Percent, 100));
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
        Text = "OMP Studio";
        Font = body;
        BackColor = Color.FromArgb(244, 245, 255);
        ForeColor = Ink;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(880, 600);
        MinimumSize = new Size(680, 480);
        DoubleBuffered = true;

        var page = Rows(158, 162, 0);
        page.Padding = new Padding(12);
        page.BackColor = BackColor;
        state.Font = heading;
        var service = Rows(38, 27, 28, 38);
        service.Controls.Add(WithCommands(state, refresh));
        service.Controls.Add(runtime);
        service.Controls.Add(restriction);
        service.Controls.Add(WithCommands(Line("执行前复查主机状态。关闭页面不会停止服务。"), start, stop, restart));
        page.Controls.Add(service);

        var settings = Rows(27, 25, 25, 32, 27);
        installation.ForeColor = Ink;
        settings.Controls.Add(installation);
        settings.Controls.Add(Line("桌面入口  ·  " + paths.OmpDesktopExe));
        settings.Controls.Add(Line("主机目录  ·  " + paths.OmpStudioDir));
        var events = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        events.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        events.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        events.Controls.Add(monitor);
        events.Controls.Add(compaction);
        settings.Controls.Add(events);
        settings.Controls.Add(Line("仅在本页可见时监测，读取变动日志的末尾最多 64 KiB，只显示新压缩事件的时间。"));
        page.Controls.Add(settings);

        var history = Rows(38, 0);
        history.Margin = Padding.Empty;
        var title = Line("操作记录");
        title.Font = heading;
        title.ForeColor = Ink;
        var clear = Command("清空显示");
        clear.Click += (_, _) => log.Clear();
        history.Controls.Add(WithCommands(title, clear));
        history.Controls.Add(log);
        page.Controls.Add(history);
        Controls.Add(page);
        ResumeLayout(true);
    }
}
