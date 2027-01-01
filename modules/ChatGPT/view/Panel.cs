using System.ComponentModel;
using System.Diagnostics;
using AdminLauncher;

namespace AIHub;

internal sealed partial class ChatGPTPanel
{
    static readonly Color Ink = Color.FromArgb(25, 45, 56);
    static readonly Color Muted = Color.FromArgb(75, 95, 111);
    static readonly Color Accent = Color.FromArgb(23, 107, 96);
    static readonly Color Warning = Color.FromArgb(156, 74, 16);
    static readonly Color Rule = Color.FromArgb(221, 229, 233);
    readonly Label summary, note, package, policy, guard, launchStatus, lastAction, healthNote, actionNote;
    readonly ListView chain = new();
    readonly Button refresh, health;
    Button recover;
    bool defaultScope;
    readonly List<Button> commands = new();
    bool checking, trusted, healthAvailable;
    Status outcome = Status.Unknown;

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
            ForeColor = bold ? Ink : Muted, BackColor = Color.White, AutoEllipsis = true,
            Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular)
        }, x, y, w, h, more);

    Button ActionButton(string text, int x, int y, int width, bool primary = false)
    {
        var b = Place(new Button {
            Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Ink
        }, x, y, width, 36);
        b.FlatAppearance.BorderColor = primary ? Accent : Rule;
        b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(17, 88, 79) : Color.FromArgb(230, 244, 242);
        b.EnabledChanged += (_,_) => {
            b.BackColor = b.Enabled ? (primary ? Accent : Color.White) : Color.FromArgb(238, 242, 246);
            b.FlatAppearance.BorderColor = b.Enabled && primary ? Accent : Rule;
            b.Cursor = b.Enabled ? Cursors.Hand : Cursors.Default;
        };
        return b;
    }

    Label Detail(string title, int y)
    {
        Place(new Panel { BackColor = Rule }, 24, y, 842, 1, AnchorStyles.Right);
        Caption(title, 24, y+1, 150, 38, true);
        return Caption("读取中…", 178, y+1, 688, 38, more: AnchorStyles.Right);
    }

    internal ChatGPTPanel()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
        Text = "ChatGPT 管理员启动助手";
        BackColor = Color.FromArgb(243, 246, 250);
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(890,620);
        var badge = Place(new PictureBox { Image = Artwork.Shield(88, Accent),
            SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White }, 24, 22, 44, 44);
        badge.Disposed += (_,_) => badge.Image?.Dispose();
        summary = Caption("正在检查 ChatGPT 权限", 78, 12, 624, 34, true, 15, AnchorStyles.Right);
        note = Caption("正在读取本机进程和商店包。", 79, 46, 624, 26, size: 9.5f, more: AnchorStyles.Right);
        refresh = ActionButton("重新检查（只读）", 715, 24, 151, true);
        refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        refresh.Click += async (_,_) => await CheckAsync();
        chain.View = View.Details;
        chain.FullRowSelect = true;
        chain.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        chain.MultiSelect = false;
        chain.BorderStyle = BorderStyle.FixedSingle;
        chain.ForeColor = Ink;
        chain.AccessibleName = "ChatGPT 进程链与令牌";
        chain.Columns.Add("关联进程", 220);
        chain.Columns.Add("PID", 112);
        chain.Columns.Add("父 PID", 112);
        chain.Columns.Add("当前权限", 134);
        chain.Columns.Add("诊断", 231);
        Place(chain, 24, 85, 842, 172, AnchorStyles.Right | AnchorStyles.Bottom);
        chain.Resize += (_,_) => {
            int used = chain.Columns.Cast<ColumnHeader>().Take(4).Sum(c => c.Width);
            chain.Columns[4].Width = Math.Max(LogicalToDeviceUnits(160), chain.ClientSize.Width - used - 4);
        };
        int fixedCount = Controls.Count;
        Caption("仅列出当前会话的桌面进程、关联后端和直属 PowerShell。中间进程 utility 只作参考，不参与判定。",
                24, 259, 842, 32, size: 9.5f, more: AnchorStyles.Right);
        package = Detail("桌面端 MSIX 身份", 294);
        policy = Detail("系统 UAC 策略", 334);
        guard = Detail("CUA 兼容监控", 374);
        launchStatus = Detail("随附启动助手", 414);
        Place(new Panel { BackColor = Rule }, 24, 454, 842, 1, AnchorStyles.Right);

        AddCommand("管理员启动助手", "--zh", 24, 148);
        AddCommand("直接启动", "--direct --zh", 180, 106);
        AddCommand("管理员检查", "--check", 294, 124);
        AddCommand("权限及 MSIX 检查", "--check-msix", 426, 161);
        AddCommand("恢复 CUA 监控", "--ensure-compat", 595, 140);
        health = ActionButton("体检与修复", 743, 469, 123);
        health.Enabled = false;
        commands.Add(health);
        health.Click += (_,_) => OpenHealth();
        actionNote = Caption("前两项会在 ChatGPT 未运行时启动它。检查按钮只核验已运行的应用。",
                24, 514, 842, 28, size: 9.5f, more: AnchorStyles.Right);
        healthNote = Caption("增强体检需要含 Tk 的 Python 3.11+，基础启动和权限检查可独立运行。",
                24, 541, 842, 27, size: 9.5f, more: AnchorStyles.Right);
        lastAction = Caption("尚未调用启动助手。", 24, 569, 842, 36, true, more: AnchorStyles.Right);
        foreach (Control c in Controls.Cast<Control>().Skip(fixedCount))
            c.Anchor = (c.Anchor & ~AnchorStyles.Top) | AnchorStyles.Bottom;
        refresh.BringToFront();
        Load += async (_,_) => await CheckAsync();
        ResumeLayout(true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        int inset = LogicalToDeviceUnits(10);
        int width = ClientSize.Width - 2 * inset;
        int top = LogicalToDeviceUnits(8);
        if (width <= 0) return;
        e.Graphics.FillRectangle(Brushes.White, inset, top, width, LogicalToDeviceUnits(69));
        int body = LogicalToDeviceUnits(85);
        int end = ClientSize.Height - LogicalToDeviceUnits(163);
        if (end > body) e.Graphics.FillRectangle(Brushes.White, inset, body, width, end - body);
        e.Graphics.FillRectangle(Brushes.White, inset, end + top, width, LogicalToDeviceUnits(147));
    }

    async Task CheckAsync()
    {
        if (checking || IsDisposed || Disposing) return;
        checking = true;
        refresh.Enabled = false;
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
                refresh.Enabled = true;
                foreach (var button in commands)
                    button.Enabled = trusted && button.Tag == null && (button != health || healthAvailable)
                        && (button != recover || defaultScope);
            }
        }
    }

    void Present(Inspection report)
    {
        var state = report.Result.State;
        var status = report.Result.Code;
        outcome = status;
        summary.Text = Describe((int)status);
        summary.ForeColor = status == Status.Verified ? Accent : Warning;
        note.Text = $"{DateTime.Now:HH:mm:ss}  ·  " + (status switch {
            Status.Verified => "桌面端和后端连续两次通过管理员检查，桌面包身份已匹配。",
            Status.Standard => "已有会话保持运行。若需提升权限，请保存工作并从托盘完全退出后再启动。",
            Status.Untrusted => "仅使用本地证书缓存，无法确认商店来源、路径或签名。可用启动助手复核。",
            Status.NotRunning => "本次只读检查未启动 ChatGPT。",
            Status.Unknown => "请等待 Codex 就绪后重新检查。权限不足或 WMI 不可用时可能无法确认。",
            _ => "当前只读检查不会启动应用、请求提权或干预已有会话。"
        });
        chain.BeginUpdate();
        try
        {
            chain.Items.Clear();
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
                    item.SubItems[3].ForeColor = row.Elevated == true ? Accent : Warning;
                    chain.Items.Add(item);
                }
            }
        }
        finally { chain.EndUpdate(); }
        package.Text = (state.Identity switch {
            DesktopIdentity.Verified => "包名及 !App 匹配", DesktopIdentity.None => "无包身份",
            DesktopIdentity.Mismatch => "身份不匹配", _ => "无法确认"
        }) + (report.Package == null ? "" : "  ·  " + report.Package.FullName);
        package.ForeColor = state.Identity == DesktopIdentity.Verified ? Accent : Warning;
        policy.Text = report.Policy switch {
            UacSetting.Disabled => "配置为关闭，管理员操作可能没有提示",
            UacSetting.SilentAdmins => "管理员提权免提示",
            UacSetting.PromptPolicy => "已配置提示策略", _ => "无法读取策略"
        };
        policy.ForeColor = report.Policy == UacSetting.PromptPolicy ? Muted : Warning;
        guard.Text = report.Guard;
        actionNote.Text = defaultScope ? "前两项会在 ChatGPT 未运行时启动它，并请求恢复已启用的监控。检查按钮只核验已运行的应用。" :
            "自定义或无效的 Codex / CUA 目录仅供观察，监控恢复和自动联动已禁用。请从本页直接打开体检。";
        actionNote.ForeColor = defaultScope ? Muted : Warning;
        healthNote.Text = !Directory.Exists(report.Profile) ? "无法确认本机 CODEX_HOME 目录，体检已禁用。请核对路径。" :
            !report.PythonAvailable ? "未找到 Python 3.11+。增强体检需含 Tk 的 Python，基础启动与权限检查不受影响。" :
            !report.StandardShell ? "未确认同账户普通权限桌面，无法打开增强体检。" :
            "增强体检需要含 Tk 的 Python 3.11+，运行时可能产生 CLI 缓存、日志和更新请求。";
        healthNote.ForeColor = healthAvailable ? Muted : Warning;
        launchStatus.Text = trusted ? "随包文件 SHA-256 已匹配  ·  " +
            (report.StandardShell ? "普通权限桌面已确认" : "无法确认普通权限桌面") : "随附助手缺失、路径异常或校验值不符，已禁用调用";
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
        var button = ActionButton(text, x, 469, width);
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
                if (!IsDisposed && !Disposing) { button.Tag = null; button.Enabled = trusted && !checking && (button != recover || defaultScope); }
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
