using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.Json;
using AdminLauncher;

namespace AIHub;

internal sealed partial class ChatGPTPanel
{
    internal static readonly Color Ink = Color.FromArgb(34, 36, 68);
    internal static readonly Color Muted = Color.FromArgb(91, 95, 130);
    internal static readonly Color Accent = Color.FromArgb(88, 82, 201);
    static readonly Color Pink = Color.FromArgb(237, 117, 158);
    internal static readonly Color Teal = Color.FromArgb(20, 130, 119);
    internal static readonly Color Warning = Color.FromArgb(155, 68, 48);
    internal static readonly Color Sky = Color.FromArgb(244, 245, 255);
    static readonly Color Rule = Color.FromArgb(222, 225, 247);
    readonly Label summary, note, package, policy, guard, launchStatus, lastAction, healthNote, actionNote;
    readonly Label observer, reviewTitle, reviewText, count;
    readonly ListView chain = new();
    readonly Button refresh, health, recheck, details, instances;
    readonly ToolTip hints = new() { AutoPopDelay = 18000 };
    Button recover;
    InstanceDialog manager;
    bool leaving;
    bool defaultScope, reviewing;
    readonly List<Button> commands = new();
    bool checking, trusted, healthAvailable;
    Status outcome = Status.Unknown;
    string lastReview;

    T Place<T>(T c, int x, int y, int w, int h, AnchorStyles more = AnchorStyles.None) where T : Control
    {
        c.SetBounds(x,y,w,h);
        c.Anchor = AnchorStyles.Top | AnchorStyles.Left | more;
        Controls.Add(c);
        return c;
    }

    Label Caption(string text, int x, int y, int w, int h, bool bold = false, float size = 10,
                  AnchorStyles more = AnchorStyles.None) =>
        Place(new Label {
            Text = text, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
            ForeColor = bold ? Ink : Muted, BackColor = Color.Transparent, AutoEllipsis = true,
            Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular)
        }, x, y, w, h, more);

    Button ActionButton(string text, int x, int y, int width, bool primary = false)
    {
        var b = Place(new Button {
            Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            Font = new Font(Font.FontFamily, 9.5f, primary ? FontStyle.Bold : FontStyle.Regular),
            BackColor = primary ? Accent : Sky, ForeColor = primary ? Color.White : Ink
        }, x, y, width, 36);
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(68, 63, 173) : Color.FromArgb(228, 229, 255);
        b.EnabledChanged += (_,_) => {
            b.BackColor = b.Enabled ? (primary ? Accent : Sky) : Color.FromArgb(239, 240, 248);
            b.Cursor = b.Enabled ? Cursors.Hand : Cursors.Default;
        };
        return b;
    }

    Label Detail(string title, int y)
    {
        Caption(title, 574, y, 284, 20, size: 9);
        return Caption("读取中…", 574, y+19, 282, 25, true, 9.5f);
    }

    internal ChatGPTPanel()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Font = new Font("Microsoft YaHei UI", 10f);
        Text = "ChatGPT 管理员启动助手";
        BackColor = Sky;
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(890,620);
        MinimumSize = ClientSize;

        var badge = Place(new PictureBox { Image = Artwork.Shield(110, Accent),
            SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent }, 32, 37, 50, 50);
        badge.Disposed += (_,_) => { badge.Image?.Dispose(); hints.Dispose(); };
        observer = Caption("CHATGPT  /  CODEX     ·     正在读取", 103, 22, 444, 21, true, 9);
        observer.ForeColor = Accent;
        summary = Caption("正在核对本机权限", 102, 43, 446, 33, true, 15);
        note = Caption("仅观察当前会话，不会启动或关闭应用。", 103, 78, 447, 24, size: 9);
        refresh = ActionButton("刷新状态", 566, 33, 114);
        refresh.Click += async (_,_) => await CheckAsync();
        recheck = ActionButton("管理员只读复查", 690, 33, 166, true);
        recheck.Enabled = ChatGPTView.Recheck != null;
        recheck.Click += async (_,_) => await RecheckAsync();
        Caption("复查仅提升检查器权限，不会重启 ChatGPT。", 566, 75, 294, 24, size: 9);

        Caption("当前进程链", 32, 132, 102, 30, true, 11);
        count = Caption("载入中", 138, 132, 251, 30, size: 9);
        count.TextAlign = ContentAlignment.MiddleRight;
        instances = ActionButton("实例管理", 404, 130, 120, true);
        instances.Height = 30;
        // The embedded page and dashboard live in different processes. A modal child
        // would disable the dashboard even if the worker stopped unexpectedly.
        instances.Click += (_,_) =>
        {
            if (manager != null) { manager.Activate(); return; }
            var dialog = new InstanceDialog();
            manager = dialog;
            foreach (var button in commands) button.Enabled = false;
            instances.Text = "查看实例窗口";
            dialog.FormClosed += async (_,_) =>
            {
                manager = null;
                if (leaving || IsDisposed || Disposing) return;
                instances.Text = "实例管理";
                await CheckAsync();
            };
            dialog.Show();
        };
        FormClosing += (_, e) =>
        {
            if (manager != null && !manager.CanDismiss) { e.Cancel = true; return; }
            leaving = true;
            manager?.Close();
        };
        Disposed += (_,_) => manager?.Dispose();
        chain.View = View.Details;
        chain.FullRowSelect = true;
        chain.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        chain.MultiSelect = false;
        chain.BorderStyle = BorderStyle.None;
        chain.ForeColor = Ink;
        chain.Font = new Font(Font.FontFamily, 9.5f);
        chain.AccessibleName = "ChatGPT 进程链与令牌";
        chain.Columns.Add("关联进程", 121);
        chain.Columns.Add("PID", 66);
        chain.Columns.Add("父 PID", 68);
        chain.Columns.Add("当前权限", 93);
        chain.Columns.Add("角色", 120);
        Place(chain, 30, 169, 497, 167);
        Caption("仅显示关联后端与直属终端。utility 负责连接桌面与后端。", 32, 339, 496, 24, size: 9);
        Caption("系统与组件", 574, 132, 280, 30, true, 11);
        package = Detail("桌面端 MSIX 身份", 168);
        policy = Detail("系统 UAC 策略", 216);
        guard = Detail("CUA 兼容监控", 264);
        launchStatus = Detail("随附启动助手", 312);

        reviewTitle = Caption("管理员复查", 50, 390, 660, 26, true, 10.5f);
        reviewText = Caption(recheck.Enabled ? "复查结果单独显示，保留上方的常规检查记录。" :
            "当前宿主未提供复查接口，可使用下方的管理员检查。", 50, 417, 670, 27, size: 9.5f);
        details = ActionButton("查看详情", 731, 400, 125);
        details.Enabled = false;
        details.Click += (_,_) => MessageBox.Show(this, lastReview, "管理员只读复查", MessageBoxButtons.OK, MessageBoxIcon.Information);

        Caption("管理操作", 32, 469, 110, 29, true, 11);
        actionNote = Caption("操作前会说明影响，并请你确认。", 150, 469, 704, 29, size: 9);
        AddCommand("管理员启动助手", "--zh", 32, 142);
        AddCommand("直接启动", "--direct --zh", 181, 103);
        AddCommand("管理员检查", "--check", 291, 115);
        AddCommand("权限及 MSIX 检查", "--check-msix", 413, 164);
        AddCommand("恢复 CUA 监控", "--ensure-compat", 584, 142);
        health = ActionButton("体检与修复", 733, 505, 123);
        health.Enabled = false;
        commands.Add(health);
        health.Click += (_,_) => OpenHealth();
        healthNote = Caption("增强体检为可选功能。", 32, 547, 824, 23, size: 9);
        lastAction = Caption("尚未调用启动助手。", 32, 574, 824, 25, true, 9.5f);
        Load += async (_,_) => await CheckAsync();
        ResumeLayout(true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
        using var border = new Pen(Rule);
        using var blue = new SolidBrush(Accent);
        using var rose = new SolidBrush(Pink);
        void Card(int x,int y,int w,int h)
        {
            using var path = new GraphicsPath();
            path.AddArc(x,y,30,30,180,90);
            path.AddArc(x+w-30,y,30,30,270,90);
            path.AddArc(x+w-30,y+h-30,30,30,0,90);
            path.AddArc(x,y+h-30,30,30,90,90);
            path.CloseFigure();
            g.FillPath(Brushes.White,path);
            g.DrawPath(border,path);
        }
        Card(12,10,866,102);
        Card(12,123,532,247);
        Card(555,123,323,247);
        Card(12,381,866,71);
        Card(12,463,866,146);
        g.FillEllipse(blue,30,405,9,9);
        g.FillEllipse(rose,30,420,5,5);
        g.DrawLine(border,551,30,551,94);
        g.DrawLine(border,32,165,518,165);
        g.DrawLine(border,574,165,856,165);
        g.DrawLine(border,32,572,853,572);
        g.FillPolygon(rose, new Point[]{ new(82,24), new(85,32), new(93,35), new(85,38), new(82,46),
            new(79,38), new(71,35), new(79,32) });
        g.FillEllipse(blue,31,25,5,5);
        g.Restore(state);
    }

    async Task RecheckAsync()
    {
        var request = ChatGPTView.Recheck;
        if (request == null || reviewing) return;
        reviewing = true;
        recheck.Enabled = details.Enabled = false;
        reviewTitle.Text = "正在只读复查";
        reviewTitle.ForeColor = Accent;
        reviewText.Text = "等待 Windows 授权及检查结果，ChatGPT 会话保持运行。";
        try
        {
            string json = await request("");
            if (IsDisposed || Disposing) return;
            var value = JsonSerializer.Deserialize<ReadOnlyCheck.Summary>(json);
            if (value == null || value.State is not ("ok" or "idle" or "warning") ||
                value.Details == null || string.IsNullOrWhiteSpace(value.Primary)) throw new JsonException();
            reviewTitle.Text = $"{DateTime.Now:HH:mm:ss}  ·  {(value.Elevated ? "管理员复查" : "普通权限复查")}  ·  {value.Primary}";
            reviewTitle.ForeColor = value.State == "ok" ? Teal : value.State == "idle" ? Muted : Warning;
            reviewText.Text = value.Secondary + "  ·  " + value.Details.FirstOrDefault();
            lastReview = string.Join(Environment.NewLine, new[] {reviewTitle.Text, value.Secondary, ""}.Concat(value.Details));
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            reviewTitle.Text = "复查未完成";
            reviewTitle.ForeColor = Warning;
            lastReview = reviewText.Text = ex is JsonException ? "未识别检查器返回的结果，请核对组件版本。" : ex.Message;
        }
        finally
        {
            reviewing = false;
            if (!IsDisposed && !Disposing) recheck.Enabled = details.Enabled = true;
        }
    }

    async Task CheckAsync()
    {
        if (checking || IsDisposed || Disposing) return;
        checking = true;
        refresh.Enabled = instances.Enabled = false;
        summary.Text = "正在检查 ChatGPT 权限";
        summary.ForeColor = Ink;
        note.Text = "只读检查进行中，结果完成后更新。";
        try
        {
            var report = await Task.Run(Inspection.Read);
            if (IsDisposed || Disposing) return;
            trusted = report.Trusted;
            defaultScope = report.DefaultScope;
            healthAvailable = report.StandardShell && report.PythonAvailable && Directory.Exists(report.Profile);
            Present(report);
        }
        catch (Exception)
        {
            if (IsDisposed || Disposing) return;
            trusted = false;
            summary.Text = "读取未完成";
            note.Text = "请稍后重试，下方保留上一次结果。";
        }
        finally
        {
            checking = false;
            if (!IsDisposed && !Disposing)
            {
                refresh.Enabled = instances.Enabled = true;
                foreach (var button in commands)
                    button.Enabled = manager == null && trusted && button.Tag == null && (button != health || healthAvailable)
                        && (button != recover || defaultScope);
            }
        }
    }

    void Present(Inspection report)
    {
        var state = report.Result.State;
        var status = report.Result.Code;
        outcome = status;
        var reading = report.Summary;
        summary.Text = reading.Primary;
        summary.ForeColor = reading.State == "ok" ? Teal : reading.State == "idle" ? Muted : Warning;
        observer.Text = $"检查器{(reading.Elevated ? "已提权" : "为普通权限")}    /    {DateTime.Now:HH:mm:ss}    /    {reading.Title}";
        note.Text = reading.Details[0];
        hints.SetToolTip(note, string.Join(Environment.NewLine, reading.Details));
        int desktops = state.Rows.Count(r => r.Role == "desktop");
        count.Text = desktops + " 个桌面实例    ·    " + (state.Rows.Count + report.Bridges.Count) + " 个关联进程";
        if (reading.ObserverLimited) count.Text = "部分进程不可见，建议只读复查";
        chain.BeginUpdate();
        try
        {
            chain.Items.Clear();
            foreach (int id in state.HiddenCandidates.OrderBy(id => id))
                if (!state.Rows.Any(row => row.Pid == id))
                    chain.Items.Add(new ListViewItem(new[] { "桌面候选", id.ToString(), "—", "未核实", "可见性受限" }) { ForeColor = Warning });
            foreach (string role in new[] { "desktop", "utility", "app-server", "exec-server", "pwsh" })
            {
                var rows = state.Rows.Concat(report.Bridges).Where(r => r.Role == role || role == "pwsh" && r.Role == "powershell").ToArray();
                if (role == "utility" && rows.Length == 0) continue;
                string name = role == "desktop" ? "ChatGPT 桌面端" : role == "pwsh" ? "PowerShell / pwsh" : role;
                if (rows.Length == 0)
                    chain.Items.Add(new ListViewItem(new[] { name, "—", "—", "—",
                        report.Package == null || state.Ambiguous && state.Rows.Count == 0 ? "无法确认" : "未观测到" }) { ForeColor = Muted });
                foreach (var row in rows)
                {
                    var item = new ListViewItem(new[] {
                        role == "pwsh" ? row.Role + ".exe" : name,
                        row.Pid.ToString(), report.Parents[row.Pid].ToString(),
                        row.Elevated switch { true => "管理员", false => "普通权限", _ => "无法确认" },
                        role switch { "desktop" => Path.GetFileName(report.Package.Image),
                            "utility" => "桌面中间进程", "pwsh" => "后端直属终端", _ => "桌面关联后端" }
                    }) { UseItemStyleForSubItems = false };
                    item.SubItems[3].ForeColor = row.Elevated == true ? Teal : Warning;
                    chain.Items.Add(item);
                }
            }
        }
        finally { chain.EndUpdate(); }
        package.Text = (state.Identity switch {
            DesktopIdentity.Verified => state.HiddenFields ? "仅可见实例匹配" : "包名及 !App 匹配", DesktopIdentity.None => "无包身份",
            DesktopIdentity.Mismatch => "身份不匹配", _ => "无法确认"
        }) + (report.Package == null ? "" : "  ·  " + report.Package.FullName);
        hints.SetToolTip(package, package.Text);
        package.ForeColor = state.Identity == DesktopIdentity.Verified ? Accent : Warning;
        policy.Text = report.Policy switch {
            UacSetting.Disabled => "配置为关闭，管理员操作可能没有提示",
            UacSetting.SilentAdmins => "管理员提权免提示",
            UacSetting.PromptPolicy => "已配置提示策略", _ => "无法读取策略"
        };
        policy.ForeColor = report.Policy == UacSetting.PromptPolicy ? Muted : Warning;
        guard.Text = report.Guard;
        hints.SetToolTip(guard, guard.Text);
        actionNote.Text = defaultScope ? "前两项可能启动 ChatGPT 并请求恢复监控。检查按钮只核验当前会话。" :
            "自定义目录仅供观察，监控联动已禁用。请从本页打开体检。";
        actionNote.ForeColor = defaultScope ? Muted : Warning;
        healthNote.Text = !Directory.Exists(report.Profile) ? "无法确认本机 CODEX_HOME 目录，体检已禁用。请核对路径。" :
            !report.PythonAvailable ? "未找到 Python 3.11+。增强体检需含 Tk 的 Python，基础启动与权限检查不受影响。" :
            !report.StandardShell ? "未确认同账户普通权限桌面，无法打开增强体检。" :
            "增强体检需要含 Tk 的 Python 3.11+，运行时可能产生 CLI 缓存、日志和更新请求。";
        healthNote.ForeColor = healthAvailable ? Muted : Warning;
        launchStatus.Text = trusted ? "校验通过  ·  " +
            (report.StandardShell ? "普通权限桌面已确认" : "无法确认普通权限桌面") : "校验失败，已禁用管理操作";
        launchStatus.ForeColor = trusted ? Accent : Warning;
    }

    void OpenHealth()
    {
        string home;
        try { home = CompatibilityMonitor.CodexHome(); }
        catch { lastAction.Text = "无法确认 CODEX_HOME，本次体检已取消。"; return; }
        string explanation = "使用同账户普通权限桌面体检以下目录。\n" + home + "\n\n" +
            "它会检查当前用户的 Codex 配置和历史索引，运行 CLI 诊断，可能写入日志、缓存并联网检查更新。" +
            "修复操作请在原体检窗口中另行选择。\n\n是否打开体检与修复？";
        if (MessageBox.Show(this, explanation, "体检与修复", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            using var file = TrustedLauncher.Open();
            if (home == CompatibilityMonitor.CodexHome() && ProcessInspector.StandardShell()
                && CompatibilityMonitor.OpenHealth(true, outcome, file.Name))
            {
                lastAction.Text = "体检请求已交给普通权限桌面，请在体检窗口查看结果。";
                return;
            }
            lastAction.Text = "未发送体检请求，请检查同账户普通权限桌面与含 Tk 的 Python 3.11+。";
        }
        catch { lastAction.Text = "无法确认体检请求结果，请核对随附助手和普通权限桌面。"; }
    }

    void AddCommand(string text, string flags, int x, int width)
    {
        var button = ActionButton(text, x, 505, width);
        if (flags == "--ensure-compat") recover = button;
        commands.Add(button);
        button.Enabled = false;
        button.Click += async (_,_) =>
        {
            bool restricted = !defaultScope || !CompatibilityMonitor.DefaultScope();
            if (restricted && flags == "--ensure-compat") return;
            string args = restricted && flags.EndsWith("--zh", StringComparison.Ordinal) ? flags + " --no-compat" : flags;
            string detail = flags switch {
                "--check" => "仅检查当前权限，不启动 ChatGPT 或恢复监控。",
                "--check-msix" => "检查权限与包身份，不启动 ChatGPT 或恢复监控。",
                "--ensure-compat" => "请求同账户普通权限桌面恢复已启用的监控。监控会执行自身检查和修复。",
                "--direct --zh" => "若未运行，将直接启动 ChatGPT，可能缺少包身份。",
                _ => "若未运行，将启动 ChatGPT。"
            };
            if (flags.EndsWith("--zh", StringComparison.Ordinal))
                detail += restricted ? "已禁用自动联动，体检请从主面板直接打开。" : "助手还会请求恢复已启用的监控。";
            if (MessageBox.Show(this, detail + "\n\n是否以管理员权限调用已校验的 ChatGPTAdminLauncher.exe " + args + "？",
                text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            button.Enabled = false;
            button.Tag = true;
            try
            {
                Process process;
                using (var file = TrustedLauncher.Open())
                    process = Process.Start(new ProcessStartInfo(file.Name, args) {
                        UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file.Name)
                    });
                if (process == null) throw new InvalidOperationException();
                using (process)
                {
                    lastAction.Text = text + "已交给启动助手，等待退出结果。";
                    await process.WaitForExitAsync();
                    if (IsDisposed || Disposing) return;
                    int code = process.ExitCode;
                    string result = flags == "--ensure-compat" && code == 0
                        ? "已交给桌面外壳，监控健康状态需另行确认" : Describe(code);
                    lastAction.Text = $"{text}  ·  {result}（退出码 {code}）";
                }
                await CheckAsync();
            }
            catch (Win32Exception ex)
            {
                if (!IsDisposed) lastAction.Text = ex.NativeErrorCode == 1223 ? "已取消管理员请求。" : $"Windows 未完成请求（错误 {ex.NativeErrorCode}）。";
            }
            catch
            {
                if (!IsDisposed) lastAction.Text = "未能确认助手调用结果，请重新检查安装文件与权限。";
            }
            finally
            {
                if (!IsDisposed && !Disposing) { button.Tag = null; button.Enabled = manager == null && trusted && !checking && (button != recover || defaultScope); }
            }
        };
    }

    static string Describe(int code) => code switch {
        0 => "已确认管理员权限", 1 => "检测到普通权限", 2 => "暂时无法确认权限",
        3 => "未检测到桌面应用", 4 => "启动助手没有管理员权限", 5 => "启动助手已在运行",
        6 => "未找到商店版 ChatGPT", 7 => "未能验证商店包", 8 => "安装包不可用或正在更新",
        9 => "启动失败", 10 => "无法确认桌面账户一致", 11 => "Windows 拒绝启动",
        12 => "桌面端包身份缺失或不匹配", 13 => "无法安全使用包专用别名",
        14 => "监控未启用、缺少组件或已暂停", 15 => "无法确认普通权限桌面",
        16 => "监控请求失败或超时", 64 => "启动助手参数无效", 1223 => "已取消",
        _ => "未识别的助手结果"
    };
}
