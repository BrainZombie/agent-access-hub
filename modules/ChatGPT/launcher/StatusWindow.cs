using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace AdminLauncher
{
    internal sealed class StatusWindow : Form
    {
        private static readonly Color Ink = Color.FromArgb(25, 45, 56);
        private static readonly Color Muted = Color.FromArgb(75, 95, 111);
        private static readonly Color Accent = Color.FromArgb(23, 107, 96);
        private static readonly Color Warning = Color.FromArgb(156, 74, 16);
        private static readonly Color Rule = Color.FromArgb(221, 229, 233);
        private readonly bool zh;
        private readonly float scale;
        private readonly Label headline, explanation;
        private readonly PictureBox badge;
        private readonly Label[] states = new Label[4];
        private readonly Label identity;
        private readonly Label policy;
        private const int FooterY = 457;
        private readonly Button refresh;
        internal Status Outcome = Status.Cancelled;
        internal bool Direct { get; set; }
        internal bool NoCompat { get; set; }
        private bool requireIdentity;
        private readonly LaunchSession session = new LaunchSession();

        private string T(string chinese, string english) { return zh ? chinese : english; }
        private int Px(int n) { return (int)Math.Round(n * scale); }

        private void Place(Control control, int x, int y, int w, int h)
        {
            control.SetBounds(Px(x), Px(y), Px(w), Px(h));
            Controls.Add(control);
        }

        private Label Caption(string text, int x, int y, int w, int h, float size, bool bold, Color color)
        {
            Label label = new Label {
                Text = text, ForeColor = color, TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular),
                UseMnemonic = false
            };
            Place(label, x, y, w, h);
            return label;
        }

        private Label StatusRow(int index, string title)
        {
            int y = 158 + index * 46;
            Place(new Panel { BackColor = Rule }, 26, y, 456, 1);
            Caption(title, 26, y + 2, 248, 42, 10, false, Ink);
            Label value = Caption("", 276, y + 2, 206, 42, 10, true, Muted);
            value.TextAlign = ContentAlignment.MiddleRight;
            return value;
        }

        private Button ActionButton(string text, int x, bool primary)
        {
            Button button = new Button {
                Text = text, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Ink,
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Rule;
            Place(button, x, FooterY, 132, 38);
            return button;
        }

        internal StatusWindow(bool chinese)
        {
            zh = chinese;
            AutoScaleMode = AutoScaleMode.None;
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            Text = T("ChatGPT 管理员启动助手", "ChatGPT Admin Launcher");
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font(zh ? "Microsoft YaHei UI" : "Segoe UI", 10);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            AutoScroll = true;
            ClientSize = new Size(Px(508), Px(FooterY + 61));
            badge = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = Text };
            Place(badge, 22, 23, 51, 51);
            Caption("CHATGPT   /   CODEX", 87, 20, 396, 20, 9, true, Muted);
            headline = Caption("", 85, 39, 401, 40, 16, true, Ink);
            explanation = Caption("", 25, 86, 458, 61, 10, false, Muted);

            string[] roles = { T("ChatGPT 桌面端", "ChatGPT desktop"), "app-server", "exec-server",
                               "PowerShell  /  pwsh" };
            for (int i = 0; i < roles.Length; ++i)
                states[i] = StatusRow(i, roles[i]);
            identity = StatusRow(roles.Length, T("桌面端 MSIX 身份", "Desktop MSIX identity"));
            policy = StatusRow(roles.Length + 1, T("系统 UAC 策略", "System UAC policy"));
            policy.Name = "UacPolicyValue";
            Place(new Panel { BackColor = Rule }, 26, FooterY - 23, 456, 1);
            Version build = typeof(StatusWindow).Assembly.GetName().Version;
            Caption("v" + build.ToString(build.Revision > 0 ? 4 : 3),
                    26, FooterY, 68, 38, 9, false, Muted);
            Button health = ActionButton(T("体检与修复", "Health"), 96, false);
            health.Width = Px(104);
            health.Name = "Health";
            health.Click += delegate {
                if (NoCompat)
                {
                    MessageBox.Show(this, T("已禁用自动联动。请从主面板直接打开体检，以保留选定的配置目录。",
                        "Automatic monitor requests are disabled. Open Health from the hub to retain the selected profile."), Text);
                    return;
                }
                try
                {
                    if (CompatibilityMonitor.OpenHealth(zh, Outcome, Application.ExecutablePath)) return;
                }
                catch (Exception) { }
                MessageBox.Show(this, T("请确认同账户的普通权限桌面正在运行，并安装含 Tk 的 Python 3.11 或更高版本。",
                    "Use a standard desktop shell for the same account and install Python 3.11+ with Tk."), Text);
            };
            refresh = ActionButton(T("重新检查", "Check again"), 208, false);
            refresh.Click += delegate { Check(true); };
            Button close = ActionButton(T("关闭", "Close"), 350, true);
            close.Click += delegate { Close(); };
            CancelButton = close;
            FormClosing += delegate { session.Close(); };
            FormClosed += delegate {
                if (badge.Image != null) badge.Image.Dispose();
            };
            ShowResult(null);
        }

        internal void Check(bool checkOnly)
        {
            ShowResult(null);
            Thread worker = new Thread(new ThreadStart(delegate {
                if (!checkOnly && !NoCompat) CompatibilityMonitor.Ensure();
                Result result = Launcher.Execute(checkOnly, Direct, requireIdentity, session);
                UacSetting setting = UacPolicy.Read();
                try { BeginInvoke((Action)(() => ShowResult(result, setting))); }
                catch (InvalidOperationException) { } // The window already closed.
            }));
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        internal void ShowResult(Result result, UacSetting setting = UacSetting.Unknown)
        {
            refresh.Enabled = result != null;
            Controls["Health"].Enabled = result != null;
            Outcome = result == null ? Status.Cancelled : result.Code;
            if (result != null && result.RequireIdentity) requireIdentity = true;
            bool ok = Outcome == Status.Verified;
            if (badge.Image != null) badge.Image.Dispose();
            badge.Image = Artwork.Shield(Px(51), ok || result == null ? Accent : Warning);
            if (result == null)
            {
                headline.Text = T("正在检查权限", "Checking permissions");
                explanation.Text = T("正在核验应用签名、桌面端包身份和进程权限。已有会话会保持运行。",
                    "Checking the app signature, package identity and process permissions. Existing sessions will stay open.");
            }
            else Describe(result);
            for (int i = 0; i < states.Length; ++i)
                SetRow(i, result == null ? null : result.State);
            SetIdentity(result == null ? null : result.State);
            SetPolicy(result == null, setting);
        }

        private void SetPolicy(bool checking, UacSetting setting)
        {
            policy.ForeColor = Muted;
            if (checking) { policy.Text = T("检查中", "Checking"); return; }
            switch (setting)
            {
                case UacSetting.Disabled:
                    policy.Text = T("配置为关闭", "Set to disabled");
                    policy.ForeColor = Warning;
                    break;
                case UacSetting.SilentAdmins:
                    policy.Text = T("管理员提权免提示", "Silent admin elevation");
                    policy.ForeColor = Warning;
                    break;
                case UacSetting.PromptPolicy:
                    policy.Text = T("已配置提示策略", "Prompt policy set");
                    break;
                default:
                    policy.Text = T("无法确认", "Unverified");
                    break;
            }
        }

        private void SetIdentity(Snapshot snapshot)
        {
            identity.ForeColor = Muted;
            if (snapshot == null) { identity.Text = T("检查中", "Checking"); return; }
            switch (snapshot.Identity)
            {
                case DesktopIdentity.Verified:
                    identity.Text = T("已匹配", "Matched");
                    identity.ForeColor = Accent;
                    break;
                case DesktopIdentity.None:
                    identity.Text = T("无包身份", "No package identity");
                    break;
                case DesktopIdentity.Mismatch:
                    identity.Text = T("不匹配", "Mismatch");
                    identity.ForeColor = Warning;
                    break;
                case DesktopIdentity.Unknown:
                default:
                    identity.Text = snapshot.Running || snapshot.Ambiguous ? T("无法确认", "Unverified") : "—";
                    break;
            }
        }

        private void SetRow(int index, Snapshot snapshot)
        {
            string[] names = { "desktop", "app-server", "exec-server", "pwsh" };
            Label label = states[index];
            label.ForeColor = Muted;
            if (snapshot == null) { label.Text = T("检查中", "Checking"); return; }
            var rows = snapshot.Rows.Where(row => row.Role == names[index] ||
                (index == 3 && row.Role == "powershell")).ToList();
            if (rows.Count == 0)
            {
                label.Text = snapshot.Rows.Count == 0 ? "—" : T("未观测到", "Not observed");
                return;
            }
            if (rows.Any(row => row.Elevated == false))
            {
                label.Text = T("存在普通权限", "Standard detected");
                label.ForeColor = Warning;
            }
            else if (rows.Any(row => !row.Elevated.HasValue))
            {
                label.Text = T("无法确认", "Unverified");
                label.ForeColor = Warning;
            }
            else
            {
                label.Text = T("管理员", "Administrator");
                label.ForeColor = Accent;
            }
        }

        private void Describe(Result result)
        {
            switch (result.Code)
            {
                case Status.Verified:
                    headline.Text = T("已确认管理员权限", "Administrator verified");
                    explanation.Text = result.State.Identity == DesktopIdentity.None
                        ? T("当前会话可继续使用。如需包身份，请保存工作，从系统托盘退出 ChatGPT，再双击启动助手。",
                            "You can keep working. For package identity, save your work, quit ChatGPT from the system tray and run this launcher again.")
                        : T("桌面端和 app-server 已连续两次通过管理员权限检查。",
                            "The desktop app and app-server passed two consecutive administrator checks.");
                    break;
                case Status.IdentityMismatch:
                    headline.Text = T("未能保留桌面端包身份", "Package identity not verified");
                    explanation.Text = T("未取得预期的包名和应用 ID。请检查商店安装。已打开的会话可以继续使用。",
                        "The expected package and app ID were not found. Check the Store installation. Existing sessions can stay open.");
                    break;
                case Status.AliasUnavailable:
                    headline.Text = T("无法安全使用包专用别名", "Package alias unavailable");
                    explanation.Text = T("请检查 Microsoft Store 中的 ChatGPT 安装。如需直接启动，可在命令行运行启动助手并加上 --direct 参数。",
                        "The alias could not be used safely. Check the Microsoft Store installation or run this launcher with --direct to launch directly.");
                    break;
                case Status.Standard:
                    headline.Text = T("检测到普通权限", "Standard access detected");
                    explanation.Text = T("请先保存工作，从系统托盘完全退出 ChatGPT，\n再双击启动助手。当前会话仍在运行。",
                        "Save your work, quit ChatGPT from the system tray, then run this launcher again. No sessions were closed.");
                    break;
                case Status.NotRunning:
                    headline.Text = T("未检测到桌面应用", "Desktop app is not running");
                    explanation.Text = T("“重新检查”不会启动应用。要启动 ChatGPT，请关闭此窗口，再次双击启动助手。",
                        "Check again won't start ChatGPT. Close this window and run the launcher again to start ChatGPT.");
                    break;
                case Status.Missing:
                    headline.Text = T("未找到支持的版本", "Supported app not found");
                    explanation.Text = T("请为当前 Windows 用户安装包含 Codex 的 Microsoft Store 版 ChatGPT。",
                        "Install the Microsoft Store desktop app with Codex for the current Windows user.");
                    break;
                case Status.UserMismatch:
                    headline.Text = T("无法确认桌面账户", "Windows account mismatch");
                    explanation.Text = T("请使用同一管理员账户登录 Windows 并批准启动。无法确认账户一致时，启动助手会停止。",
                        "Sign in to Windows and approve elevation with the same administrator account. The desktop owner must be verifiable.");
                    break;
                case Status.AccessDenied:
                    headline.Text = T("Windows 拒绝启动", "Windows denied access");
                    explanation.Text = T("系统拒绝启动商店应用（错误 5）。请检查应用安装和设备策略。启动助手不会自动重试。",
                        "Windows blocked the Store app launch (error 5). Check the installation and device policy. No retry was made.");
                    break;
                case Status.Untrusted:
                    headline.Text = T("应用验证未通过", "App verification failed");
                    explanation.Text = T("无法确认商店来源、安装路径或 OpenAI 签名。请检查网络和商店安装状态。已停止启动。",
                        "Store origin, location or OpenAI signature could not be verified. Check connectivity and the Store installation.");
                    break;
                case Status.Unsupported:
                    headline.Text = T("安装包不可用", "Unsupported installation");
                    explanation.Text = T("当前安装的应用结构无法识别，或正在更新。请在商店更新完成后重试。",
                        "The app layout is unsupported or an update is in progress. Let the Store finish updating and try again.");
                    break;
                case Status.LaunchFailed:
                case Status.Cancelled:
                    headline.Text = T("启动未完成", "Launch did not complete");
                    explanation.Text = T("Windows 未完成启动请求。请确认商店版应用可以正常打开，再重新运行启动助手。",
                        "Windows did not complete the launch. Check that the Store app opens normally before trying again.");
                    break;
                default:
                    headline.Text = T("暂时无法确认权限", "Could not verify permissions");
                    explanation.Text = T("请等待应用加载并打开 Codex，再点“重新检查”。若仍无法确认，请检查版本和 Windows 管理服务。",
                        "Let the app load, open Codex and click Check again. If this persists, check the app version and Windows WMI service.");
                    break;
            }
        }
    }
}
