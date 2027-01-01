using System.Globalization;
using static AIHub.ChatGPTPanel;

namespace AIHub;

internal sealed class InstanceDialog : Form
{
    const string SelectionHint = "请按 PID 和启动时间核对实例。刷新后需重新选择，不会自动关闭任何实例。";
    readonly InstanceGuard guard = new();
    readonly ListView list;
    readonly TextBox evidence, feedback;
    readonly Label summary, selection;
    readonly Button refresh, review, close, end, done;
    bool busy, canReview, confirming;
    internal bool CanDismiss => done.Enabled && !confirming;

    internal InstanceDialog()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        Text = "ChatGPT 实例管理";
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        BackColor = Sky;
        AutoScroll = true;
        ClientSize = new Size(856, 568);

        var header = Card(12, 74);
        Caption(header, "ChatGPT 实例管理", 18, 9, 462, 32, Ink, 14, true);
        Caption(header, "管理员复查只读取证据，关闭操作始终使用面板当前权限。", 19, 41, 520, 24, Muted);
        refresh = Command(header, "刷新列表", 548, 19, 110);
        review = Command(header, "管理员只读复查", 668, 19, 146, Accent);
        refresh.Click += async (_, _) => await ScanAsync(false);
        review.Click += async (_, _) => await ScanAsync(true);

        var inventory = Card(96, 185);
        summary = Caption(inventory, "正在读取当前会话…", 18, 6, 796, 31, Accent, 10, true);
        list = Put(inventory, new ListView {
            View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None,
            ForeColor = Ink, ShowItemToolTips = true, AccessibleName = "ChatGPT 桌面实例列表"
        }, 17, 41, 798, 134);
        foreach (var column in new[] { "桌面 PID", "权限", "来源", "启动时间（本地）", "状态" })
            list.Columns.Add(column);
        list.SelectedIndexChanged += (_, _) => ShowSelection();
        list.HandleCreated += (_, _) => FitColumns();
        list.SizeChanged += (_, _) => FitColumns();

        var detail = Card(291, 153);
        selection = Caption(detail, "实例详情", 18, 9, 465, 35, Ink, 10.5f, true);
        close = Command(detail, "请求正常关闭", 673, 10, 141, Accent);
        end = Command(detail, "强制结束根进程", 506, 10, 157, Warning);
        close.Click += async (_, _) => await RequestCloseAsync(false);
        end.Click += async (_, _) => await RequestCloseAsync(true);
        evidence = Reader(detail, "所选实例的进程链与保护原因", 18, 55, 796, 90);
        feedback = Reader(this, "最近一次操作结果", 19, 454, 697, 52);
        feedback.ForeColor = Muted;
        feedback.Text = SelectionHint;
        done = Command(this, "返回面板", 730, 458, 114, Accent);
        done.Click += (_, _) => Close();
        CancelButton = done;
        Caption(this, "消息提醒", 20, 518, 85, 28, Teal, 9.5f, true);
        Caption(this, "点击系统通知可能打开新实例。建议从已打开的 ChatGPT 窗口查看消息。这里不会关闭或修改通知。",
            106, 518, 738, 28, Muted, 9);
        ShowSelection();
        review.Enabled = false;
        Shown += async (_, _) => await ScanAsync(false);
        ResumeLayout(true);
    }

    void FitColumns()
    {
        int width = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4;
        if (width <= 0) return;
        int[] shares = { 12, 15, 26, 24, 23 };
        for (int i = 0; i < shares.Length; i++)
            list.Columns[i].Width = width * shares[i] / 100;
    }

    static string Started(InstanceRow row)
    {
        if (row.Born <= 0) return "未核实";
        try { return DateTime.FromFileTimeUtc(row.Born).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
        catch (ArgumentOutOfRangeException) { return "未核实"; }
    }

    InstanceRow SelectedRow => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as InstanceRow : null;

    void ShowSelection()
    {
        var row = busy ? null : SelectedRow;
        close.Enabled = row?.CanClose == true;
        end.Visible = end.Enabled = row?.CanEnd == true;
        if (row == null)
        {
            selection.Text = "实例详情";
            evidence.ForeColor = Muted;
            evidence.Text = busy ? "正在核对，请稍候…" : list.Items.Count == 0
                ? "当前没有可展示的实例。" : "请在上方选择一个实例，查看权限、来源、子进程链和操作限制。";
            return;
        }

        string action = row.CanEnd ? "正常退出超时，可另行确认结束" :
            row.CanClose ? "可请求正常关闭" : "仅可查看";
        selection.Text = $"PID {row.Pid}    ·    {action}";
        evidence.ForeColor = Ink;
        evidence.Text = string.Join(Environment.NewLine, new[] {
            $"{row.Token}    ·    启动于 {Started(row)}    ·    来源  {row.Source}",
            $"状态  {row.State}    /    子进程链  {row.Chain}"
        }.Concat(row.Details ?? Array.Empty<string>()));
    }

    void SetBusy(bool value)
    {
        busy = value;
        if (busy) list.SelectedIndices.Clear();
        list.Enabled = refresh.Enabled = !busy;
        review.Enabled = !busy && canReview;
        ShowSelection();
    }

    async Task ScanAsync(bool requestAdmin, string result = null, bool failed = false)
    {
        if (busy || (requestAdmin && !canReview)) return;
        SetBusy(true);
        list.Items.Clear();
        summary.Text = requestAdmin ? "正在请求管理员只读复查…" : "正在读取当前会话…";
        summary.ForeColor = Accent;
        feedback.ForeColor = failed ? Warning : result == null ? Muted : Ink;
        feedback.Text = result ?? SelectionHint;
        try
        {
            var scan = await guard.InspectAsync(requestAdmin);
            if (IsDisposed || Disposing) return;
            canReview = scan.CanReview;
            summary.Text = scan.Summary;
            if (result == null && scan.History.Length > 0)
                feedback.Text = scan.History + Environment.NewLine + SelectionHint;
            list.BeginUpdate();
            try
            {
                foreach (var row in scan.Rows)
                {
                    var item = new ListViewItem(new[] {
                        row.Pid.ToString(CultureInfo.InvariantCulture), row.Token, row.Source, Started(row), row.State
                    }) {
                        Tag = row, UseItemStyleForSubItems = false, ToolTipText = $"{row.Source} · {row.State}",
                        BackColor = list.Items.Count % 2 == 0 ? Color.White : Sky
                    };
                    item.SubItems[4].ForeColor = row.CanEnd ? Warning : row.CanClose ? Accent : Muted;
                    list.Items.Add(item);
                }
            }
            finally { list.EndUpdate(); }
            list.SelectedIndices.Clear();
            FitColumns();
            if (result != null && scan.Rows.Any(row => row.CanEnd))
                feedback.AppendText(Environment.NewLine + "如需强制结束，请重新选择已超时的实例并核对 PID。");
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            list.Items.Clear();
            summary.ForeColor = Warning;
            summary.Text = requestAdmin ? "管理员复查未完成，可刷新列表重试。" : "未能读取列表，请稍后刷新。";
            feedback.ForeColor = Warning;
            feedback.Text = (result == null ? "" : result + Environment.NewLine) + summary.Text + " " + ex.Message;
        }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                SetBusy(false);
                refresh.Focus();
            }
        }
    }

    async Task RequestCloseAsync(bool force)
    {
        var row = SelectedRow;
        if (busy || row == null || !(force ? row.CanEnd : row.CanClose)) return;
        confirming = true;
        try
        {
            if (force)
            {
                if (!ConfirmEnd(row)) return;
            }
            else
            {
                string question = $"请求正常关闭 ChatGPT 实例 PID {row.Pid}？\n\n" +
                $"启动时间  {Started(row)}\n权限  {row.Token}\n来源  {row.Source}\n\n" +
                "仅针对通知后台副本。请确认该实例没有未保存的输入、远程任务或编排工作。\n如果退出超时，面板不会自动强制结束进程。";
                if (MessageBox.Show(this, question, "确认请求正常关闭", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
        }
        finally { confirming = false; }
        if (busy || !ReferenceEquals(row, SelectedRow)) return;

        SetBusy(true);
        done.Enabled = false;
        feedback.ForeColor = Accent;
        feedback.Text = $"正在等待 PID {row.Pid} 的操作结果…";
        string result;
        bool failed = false;
        try { result = await guard.CloseAsync(row, force); }
        catch (Exception ex) { failed = true; result = "操作未完成。 " + ex.Message; }
        if (IsDisposed || Disposing) return;
        done.Enabled = true;
        busy = false;
        await ScanAsync(false, $"PID {row.Pid}    ·    {result}", failed);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !CanDismiss) e.Cancel = true;
        base.OnFormClosing(e);
    }

    bool ConfirmEnd(InstanceRow row)
    {
        string pid = row.Pid.ToString(CultureInfo.InvariantCulture);
        using var prompt = new Form();
        prompt.SuspendLayout();
        prompt.AutoScaleDimensions = new SizeF(96, 96);
        prompt.AutoScaleMode = AutoScaleMode.Dpi;
        prompt.Font = Font;
        prompt.BackColor = Color.White;
        prompt.Text = "再次确认 · 强制结束根进程";
        prompt.FormBorderStyle = FormBorderStyle.FixedDialog;
        prompt.StartPosition = FormStartPosition.CenterParent;
        prompt.MinimizeBox = prompt.MaximizeBox = prompt.ShowInTaskbar = false;
        prompt.AutoScroll = true;
        prompt.ClientSize = new Size(490, 259);
        Caption(prompt, $"强制结束 ChatGPT 根进程 PID {pid}？", 22, 14, 449, 34, Warning, 12, true);
        Caption(prompt, $"普通实例  ·  启动于 {Started(row)}", 23, 51, 444, 24, Ink);
        Caption(prompt, "正常退出已超时。强制结束可能导致未保存的工作丢失，并中断该实例的相关窗口或任务。", 23, 81, 443, 49, Warning);
        Caption(prompt, $"输入 PID {pid} 核对目标", 23, 141, 256, 32, Ink, 10, true);
        var input = Put(prompt, new TextBox { AccessibleName = "输入目标 PID", MaxLength = 10 },
            283, 144, 182, 30);
        var cancel = Command(prompt, "取消", 190, 198, 99);
        var confirm = Command(prompt, "确认强制结束", 300, 198, 165, Warning);
        confirm.Enabled = false;
        input.TextChanged += (_, _) => confirm.Enabled = input.Text == pid;
        confirm.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        prompt.CancelButton = cancel;
        prompt.ActiveControl = input;
        prompt.ResumeLayout(true);
        return prompt.ShowDialog(this) == DialogResult.OK && input.Text == pid;
    }

    Panel Card(int y, int height) =>
        Put(this, new Panel { BackColor = Color.White }, 12, y, 832, height);

    static T Put<T>(Control owner, T control, int x, int y, int width, int height) where T : Control
    {
        control.SetBounds(x, y, width, height);
        owner.Controls.Add(control);
        return control;
    }

    static Label Caption(Control owner, string text, int x, int y, int width, int height, Color color,
                         float size = 9.5f, bool bold = false) =>
        Put(owner, new Label {
            Text = text, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = color, Font = new Font(owner.Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular)
        }, x, y, width, height);

    static TextBox Reader(Control owner, string name, int x, int y, int width, int height) =>
        Put(owner, new TextBox {
            AccessibleName = name, BackColor = owner.BackColor, BorderStyle = BorderStyle.None,
            ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true
        }, x, y, width, height);

    static Button Command(Control owner, string text, int x, int y, int width, Color? fill = null)
    {
        var b = Put(owner, new Button {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = fill ?? Sky, Cursor = Cursors.Hand,
            ForeColor = fill.HasValue ? Color.White : Ink
        }, x, y, width, 36);
        b.FlatAppearance.BorderSize = 0;
        b.EnabledChanged += (_, _) => {
            b.BackColor = b.Enabled ? fill ?? Sky : Color.FromArgb(239, 240, 248);
            b.Cursor = b.Enabled ? Cursors.Hand : Cursors.Default;
        };
        return b;
    }
}
