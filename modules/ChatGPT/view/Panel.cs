using System.Text.Json;
using AdminLauncher;

namespace AIHub;

internal sealed partial class ChatGPTPanel
{
    internal static readonly Color Ink = Color.FromArgb(34, 36, 68);
    internal static readonly Color Muted = Color.FromArgb(91, 95, 130);
    internal static readonly Color Accent = Color.FromArgb(88, 82, 201);
    internal static readonly Color Teal = Color.FromArgb(20, 130, 119);
    internal static readonly Color Warning = Color.FromArgb(155, 68, 48);
    internal static readonly Color Sky = Color.FromArgb(244, 245, 255);
    static readonly Color Rule = Color.FromArgb(222, 225, 247);
    readonly Label summary, note, package, policy, guard, launchStatus, lastAction, healthNote;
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

    readonly Button admin,standard;
    readonly Button[] tools;
    readonly Label processLabel,systemLabel,toolsLabel;
    readonly Label[] keys,values;
    readonly System.Windows.Forms.Timer poll=new(){Interval=30000};
    bool operating;
    DateTime sampled;
    const string LaunchHint="启动前会再次检查当前桌面，已有实例不会重复启动。";

    internal string CaptureIdle()
    {
        if(Visible || leaving || checking || operating || reviewing || manager!=null ||
            lastReview!=null || chain.SelectedIndices.Count!=0 || sampled==default)return null;
        // Only a display label crosses the private pipe. Never restore permissions,
        // process identities, eligibility for instance actions, or a cached diagnosis.
        if(lastAction.Text==LaunchHint)return "";
        return (lastAction.ForeColor==Teal?"T":lastAction.ForeColor==Warning?"W":"A")+lastAction.Text;
    }
    internal void RestoreIdle(string state)
    {
        if(state.Length is <2 or >512 || operating || lastAction.Text!=LaunchHint)return;
        lastAction.ForeColor=state[0] switch{'T'=>Teal,'W'=>Warning,_=>Accent};
        lastAction.Text=state[1..];
        hints.SetToolTip(lastAction,lastAction.Text);
    }

    Label Caption(string title,float size=9.5f,bool bold=false)
    {
        var label=new Label { Text=title, ForeColor=bold?Ink:Muted, BackColor=Color.Transparent,
            UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,
            Font=new Font(Font.FontFamily,size,bold?FontStyle.Bold:FontStyle.Regular) };
        Controls.Add(label);
        return label;
    }
    Button ButtonFor(string text,bool primary=false,string glyph=null)
    {
        var b=new CommandButton(text,primary,glyph);
        Controls.Add(b);
        return b;
    }
    Button Command(string text,DesktopAction action,bool primary=false,string glyph=null)
    {
        var b=ButtonFor(text,primary,glyph);
        b.Enabled=false;
        commands.Add(b);
        b.Click+=async (_,_)=>await ExecuteAsync(action);
        return b;
    }

    internal ChatGPTPanel()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Font = new Font("Microsoft YaHei UI", 10f);
        Text="ChatGPT 启动与管理";
        BackColor=Sky;
        FormBorderStyle=FormBorderStyle.None;
        ClientSize=new Size(1000,730);
        MinimumSize=new Size(520,650);
        observer=Caption("CHATGPT   /   CODEX     ·     正在读取",9,true);
        observer.ForeColor=Accent;
        summary=Caption("正在核对桌面权限",17,true);
        note=Caption("只读检查，不会启动或关闭应用。");
        admin=Command("管理员启动",DesktopAction.Admin,true,"\uEA18");
        standard=Command("普通权限启动",DesktopAction.Standard,false,"\uE77B");
        hints.SetToolTip(admin,"使用管理员权限启动商店版 ChatGPT。已有实例时只核对状态。");
        hints.SetToolTip(standard,"使用同一账户的普通桌面打开 ChatGPT。不会自动改用管理员权限。");
        lastAction=Caption(LaunchHint,9.5f,true);
        lastAction.ForeColor=Accent;
        processLabel=Caption("当前进程链",11.5f,true);
        count=Caption("正在读取…",9);
        refresh=ButtonFor("刷新状态");
        refresh.Click+=async (_,_)=>await CheckAsync();
        instances=ButtonFor("实例管理",true);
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
            if (operating || manager != null && !manager.CanDismiss) { e.Cancel = true; return; }
            leaving = true;
            poll.Stop();
            manager?.Close();
        };
        settle.Tick+=(_,_)=>{settle.Stop();Invalidate(heroBox,true);};
        Disposed += (_,_) => {manager?.Dispose();poll.Dispose();settle.Dispose();hints.Dispose();artwork?.Dispose();};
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
        chain.ShowItemToolTips=true;
        StyleChain();
        chain.HideSelection=false;
        chain.SmallImageList=new ImageList { ImageSize=new Size(1,D(26)) };
        var rowSize=chain.SmallImageList;
        Disposed+=(_,_)=>rowSize.Dispose();
        Controls.Add(chain);

        systemLabel=Caption("系统与组件",11.5f,true);
        keys=new[]{"MSIX 身份","UAC 策略","CUA 监控","启动组件"}.Select(k=>Caption(k,9)).ToArray();
        package=Caption("读取中…",9.5f,true);
        policy=Caption("读取中…",9.5f,true);
        guard=Caption("读取中…",9.5f,true);
        launchStatus=Caption("读取中…",9.5f,true);
        values=[package,policy,guard,launchStatus];

        reviewTitle=Caption("独立复查",10.5f,true);
        reviewText=Caption("额外采样一次，保留上方进程链和当前会话。",9);
        details=ButtonFor("查看详情");
        details.Enabled=false;
        details.Click+=(_,_)=>MessageBox.Show(this,lastReview,"管理员只读复查",MessageBoxButtons.OK,MessageBoxIcon.Information);
        recheck=ButtonFor("管理员只读复查",true);
        recheck.Enabled=ChatGPTView.Recheck!=null;
        recheck.Click+=async (_,_)=>await RecheckAsync();

        toolsLabel=Caption("检查与维护",11,true);
        healthNote=Caption("增强体检为可选功能。",9);
        var basic=Command("权限检查",DesktopAction.Check);
        var strict=Command("权限与 MSIX 检查",DesktopAction.Identity);
        var direct=Command("管理员兼容启动",DesktopAction.Direct);
        recover=Command("恢复 CUA 监控",DesktopAction.Recover);
        health=ButtonFor("体检与修复");
        health.Enabled=false;
        commands.Add(health);
        health.Click+=(_,_)=>OpenHealth();
        tools=[basic,strict,direct,recover,health];
        hints.SetToolTip(direct,"仅供包别名异常时手动尝试。直接启动可能没有 MSIX 身份。");
        hints.SetToolTip(recover,"仅恢复用户已经启用的 CUA 兼容监控。");
        hints.SetToolTip(chain,"仅展示桌面关联后端和直属终端，utility 为桌面中间进程。");
        layoutReady=true;
        Resize+=(_,_)=>FitPage();
        DpiChanged+=(_,_)=>FitPage();
        Load+=async (_,_)=>{ FitPage();poll.Start();await CheckAsync(); };
        VisibleChanged+=async (_,_)=>{
            if(Visible && IsHandleCreated && sampled!=default && !leaving)await CheckAsync();
        };
        poll.Tick+=async (_,_)=>{
            if(Visible && !leaving && manager==null && !operating && !reviewing &&
                (DateTime.UtcNow-sampled).TotalSeconds>=25)await CheckAsync();
        };
        ResumeLayout(false);
        FitPage();
    }

    async Task RecheckAsync()
    {
        var request = ChatGPTView.Recheck;
        if (request == null || reviewing) return;
        reviewing = true;
        recheck.Enabled = details.Enabled = false;
        reviewTitle.Text = "正在只读复查";
        reviewTitle.ForeColor = Accent;
        reviewText.Text = "正在读取独立快照，当前会话保持运行。";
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
        if (checking || operating || leaving || IsDisposed || Disposing) return;
        checking = true;
        refresh.Enabled = instances.Enabled = false;
        refresh.Text="检查中…";
        foreach(var button in commands)button.Enabled=false;
        try
        {
            var report = await Task.Run(Inspection.Read);
            if (IsDisposed || Disposing) return;
            trusted = report.Trusted;
            defaultScope = report.DefaultScope;
            healthAvailable = report.StandardShell && report.PythonAvailable && Directory.Exists(report.Profile);
            Present(report);
            sampled=DateTime.UtcNow;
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
                refresh.Text="刷新状态";
                refresh.Enabled = instances.Enabled = true;
                foreach (var button in commands)
                    button.Enabled = manager == null && trusted && (button != health || healthAvailable)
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
        summary.Text = status==Status.NotRunning ? "启动 ChatGPT" :
            status==Status.Verified ? "ChatGPT 正以管理员权限运行" : reading.Primary;
        hints.SetToolTip(summary,reading.Primary);
        summary.ForeColor = reading.State=="warning" ? Warning : Ink;
        observer.Text = $"桌面状态      /      {reading.Title}      ·      {DateTime.Now:HH:mm:ss}";
        note.Text = status==Status.NotRunning ? "选择本次启动权限。启动后会自动核对桌面和后端。" :
            state.Running ? "如需切换权限，请先保存工作并从托盘退出 ChatGPT。" : reading.Details[0];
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
                    item.ToolTipText=string.Join("  ·  ",item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(v=>v.Text));
                    chain.Items.Add(item);
                }
            }
        }
        finally { chain.EndUpdate(); }
        hints.SetToolTip(count,count.Text);
        package.Text = state.Identity switch {
            DesktopIdentity.Verified => state.HiddenFields ? "可见实例匹配" : "包名和应用 ID 匹配",
            DesktopIdentity.None => "缺少包身份", DesktopIdentity.Mismatch => "身份不匹配",
            _ => status==Status.NotRunning ? "商店包已校验" : "无法确认"
        };
        package.ForeColor=state.Identity==DesktopIdentity.Verified || status==Status.NotRunning ? Teal : Warning;
        policy.Text=report.Policy switch {
            UacSetting.Disabled=>"配置为关闭", UacSetting.SilentAdmins=>"管理员提升免提示",
            UacSetting.PromptPolicy=>"已配置提示策略", _=>"无法读取策略"
        };
        policy.ForeColor=report.Policy==UacSetting.PromptPolicy?Ink:Warning;
        guard.Text=report.Guard;
        launchStatus.Text=trusted ? (report.StandardShell?"校验通过 · 普通桌面可用":"校验通过 · 普通桌面未确认"):"校验失败，启动已禁用";
        launchStatus.ForeColor=trusted?Accent:Warning;
        foreach(var value in values)hints.SetToolTip(value,value.Text);
        hints.SetToolTip(package,package.Text+"  "+report.Package?.FullName);
        healthNote.Text=!trusted?"启动组件校验失败，请重新解压完整包。" :
            !defaultScope?"自定义目录仅供观察，已禁用 CUA 恢复。" :
            !Directory.Exists(report.Profile)?"无法确认 CODEX_HOME，增强体检不可用。" :
            !report.PythonAvailable?"增强体检需要 Python 3.11+ 和 Tk。" :
            !report.StandardShell?"无法核实普通桌面，增强体检不可用。" :
            "启动不会自动恢复监控。体检和修复需另行确认。";
        healthNote.ForeColor=trusted&&healthAvailable?Muted:Warning;
        hints.SetToolTip(healthNote,healthNote.Text);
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

    async Task ExecuteAsync(DesktopAction action)
    {
        if(operating || checking || manager!=null || !trusted || leaving)return;
        if(action==DesktopAction.Recover && (!defaultScope || !CompatibilityMonitor.DefaultScope()))return;
        string prompt=action switch{
            DesktopAction.Direct=>"此方式直接启动管理员桌面，可能缺少 MSIX 包身份。是否继续？",
            DesktopAction.Recover=>"只恢复已启用的监控。监控可能执行本机配置迁移或修复。是否继续？",
            _=>null
        };
        operating=true;
        try{
            if(prompt!=null && MessageBox.Show(this,prompt,"检查与维护",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            refresh.Enabled=instances.Enabled=false;
            foreach(var b in commands)b.Enabled=false;
            lastAction.ForeColor=Accent;
            lastAction.Text=action switch{
                DesktopAction.Admin or DesktopAction.Direct=>"正在检查现有实例并核对管理员启动结果…",
                DesktopAction.Standard=>"正在检查现有实例并核对普通权限启动结果…",
                _=>"正在处理，请稍候…"
            };
            Invalidate();
            var result=await DesktopCommands.Run(action);
            if(IsDisposed||Disposing)return;
            lastAction.Text=$"{DateTime.Now:HH:mm:ss}    {result.Text}";
            lastAction.ForeColor=result.Success?Teal:Warning;
            hints.SetToolTip(lastAction,lastAction.Text);
            Invalidate();
        }
        finally{operating=false;}
        await CheckAsync();
    }
}
