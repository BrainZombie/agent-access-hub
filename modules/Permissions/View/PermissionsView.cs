using System.Diagnostics;
using System.Text.Json;
using System.Text;
using System.Runtime.InteropServices;
using AgentPermissions;
namespace AIHub;

public static class PermissionsView
{
    public static Form Create()=>new Inspector();
}
internal record Entry(int Pid,string Role,string Chain,string Level,string State,bool? Elevated,bool? Restricted,bool? Container,
    string? Exe,string? ShellKind,string? ShellMode,string Note,string[] Checks,int Denied,int Unchecked,string BornUtc)
{
    public bool Issue=>State is "unknown" or "mismatch"||Denied+Unchecked>0;
}
internal record Report(int Schema,Entry[] Processes,int Warnings,int Unknown,int Denied,int Unchecked);
internal sealed class Inspector:Form
{
    static readonly Color Accent=Color.FromArgb(23,107,96),Ink=Color.FromArgb(25,45,56);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SHObjectProperties(IntPtr owner,uint objectType,string name,string? page);
    string workspace=Workspace.Initial();
    readonly Label location=new(){Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,AccessibleName="本页检测目录"};
    readonly Button choose=Secondary("切换工作区"),properties=Secondary("目录属性");
    static Button Secondary(string caption){
        var button=new Button{Text=caption,Size=new Size(112,35),Margin=new Padding(8,2,0,2),FlatStyle=FlatStyle.Flat,BackColor=Color.White,ForeColor=Accent};
        button.FlatAppearance.BorderColor=Color.FromArgb(193,210,214);
        button.EnabledChanged+=(_,_)=>button.BackColor=button.Enabled?Color.White:Color.FromArgb(228,235,240);
        return button;
    }
    readonly Label status=new(){AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill,Text="正在检查进程权限…"};
    readonly TextBox search=new(){PlaceholderText="查角色、进程号或上级",AccessibleName="搜索进程",Width=205,Margin=new Padding(0,6,12,6)};
    readonly ComboBox filters=new(){DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="筛选进程",Width=165,Margin=new Padding(0,6,12,6)};
    readonly Button refresh=new(){Text="重新检查",FlatStyle=FlatStyle.Flat,BackColor=Accent,ForeColor=Color.White,Size=new Size(112,37),Margin=new Padding(0,1,0,1)};
    readonly ListView list=new(){View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,BorderStyle=BorderStyle.None,HeaderStyle=ColumnHeaderStyle.Nonclickable,Dock=DockStyle.Fill,ForeColor=Ink,AccessibleName="进程权限"};
    readonly TextBox details=new(){ReadOnly=true,Multiline=true,BorderStyle=BorderStyle.None,BackColor=Color.White,ForeColor=Ink,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,AccessibleName="执行链与权限详情"};
    readonly CheckBox auto=new(){Text="每 25 秒更新",Checked=true,AutoSize=true,Margin=new Padding(0,8,14,6)};
    readonly System.Windows.Forms.Timer tick=new(){Interval=25000};
    Entry[] rows=[];
    bool busy;
    public Inspector(){
        SuspendLayout();
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        Text="权限与执行链";
        Font=new Font("Microsoft YaHei UI",10f);BackColor=Color.FromArgb(243,246,250);ForeColor=Ink;
        ClientSize=new Size(1000,710);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16,12,16,8),ColumnCount=2,RowCount=5};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,56));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,44));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,36));
        var toolbar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,Margin=Padding.Empty};
        var title=new Label{Text="进程权限与能力",Font=new Font(Font.FontFamily,16,FontStyle.Bold),AutoSize=true,Margin=new Padding(0,3,25,0)};
        refresh.FlatAppearance.BorderSize=0;
        refresh.EnabledChanged+=(_,_)=>{
            refresh.BackColor=refresh.Enabled?Accent:Color.FromArgb(216,227,233);
            refresh.Text=refresh.Enabled?"重新检查":"正在检查";
        };
        filters.Items.AddRange(["全部进程","只看需核对","执行壳与运行时","ChatGPT / Codex","Orca / Pi","Claude Code","DSH"]);
        filters.SelectedIndex=0;
        toolbar.Controls.AddRange([title,search,filters,auto,refresh]);
        layout.Controls.Add(toolbar,0,0);layout.SetColumnSpan(toolbar,2);
        var bar=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,RowCount=1,ColumnCount=3};
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(location,0,0);bar.Controls.Add(choose,1,0);bar.Controls.Add(properties,2,0);
        layout.Controls.Add(bar,0,1);layout.SetColumnSpan(bar,2);
        layout.Controls.Add(status,0,2);layout.SetColumnSpan(status,2);
        list.SmallImageList=new ImageList{ImageSize=new Size(1,29)};
        list.Columns.Add("角色",182);list.Columns.Add("PID",76);list.Columns.Add("权限",89);list.Columns.Add("检查结果",105);
        list.Resize+=(_,_)=>list.Columns[0].Width=Math.Max(LogicalToDeviceUnits(145),
            list.ClientSize.Width-list.Columns.Cast<ColumnHeader>().Skip(1).Sum(x=>x.Width)-SystemInformation.VerticalScrollBarWidth);
        var table=new Panel{Dock=DockStyle.Fill,Padding=new Padding(10),BackColor=Color.White,Margin=new Padding(0,0,7,0)};
        table.Controls.Add(list);
        var panel=new Panel{Dock=DockStyle.Fill,Padding=new Padding(16),BackColor=Color.White,Margin=new Padding(7,0,0,0)};
        panel.Controls.Add(details);
        layout.Controls.Add(table,0,3);layout.Controls.Add(panel,1,3);
        var footer=new Label{Text="切换目录仅影响本页本次检查及后续刷新。目录属性由 Windows 打开，面板不会修改权限。",ForeColor=Color.FromArgb(76,98,110),
            Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
        layout.Controls.Add(footer,0,4);layout.SetColumnSpan(footer,2);
        Controls.Add(layout);
        ResumeLayout(true);
        search.TextChanged+=(_,_)=>Render();filters.SelectedIndexChanged+=(_,_)=>Render();
        list.SelectedIndexChanged+=(_,_)=>Describe();
        refresh.Click+=async(_,_)=>await Scan();
        choose.Click+=async(_,_)=>await ChangeWorkspace();
        properties.Click+=(_,_)=>ShowProperties();
        UpdateWorkspace();
        tick.Tick+=async(_,_)=>{if(Visible&&auto.Checked&&(TopLevelControl as Form)?.WindowState!=FormWindowState.Minimized)await Scan();};
        VisibleChanged+=async(_,_)=>{if(Visible){tick.Start();await Scan();}else tick.Stop();};
        Disposed+=(_,_)=>{tick.Dispose();list.SmallImageList?.Dispose();};
    }
    void UpdateWorkspace(){
        bool valid=Workspace.DirectoryOnly(workspace,out string folder);
        location.Text=valid?"本页工作区    "+folder:"工作区不可用，请选择本机目录";
        location.ForeColor=valid?Ink:Color.Firebrick;
        properties.Enabled=valid&&!busy;
        choose.Enabled=!busy;
    }
    async Task ChangeWorkspace(){
        using var picker=new FolderBrowserDialog{Description="选择要检查的本机目录，仅用于本次页面",UseDescriptionForTitle=true,ShowNewFolderButton=false};
        if(Workspace.DirectoryOnly(workspace,out string current))picker.InitialDirectory=current;
        tick.Stop();
        try{
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            if(!Workspace.DirectoryOnly(picker.SelectedPath,out string next)){
                MessageBox.Show(this,"请选择可访问的本机目录。网络路径、目录链接和文件不能作为工作区。","工作区不可用");
                return;
            }
            workspace=next;rows=[];Render();
            status.Text="正在检查新工作区…";details.Clear();
            await Scan();
        }finally{if(!IsDisposed&&Visible)tick.Start();}
    }
    void ShowProperties(){
        const uint FilePath=2;
        // The target is local state chosen by the user, never a path returned by a probe.
        if(!Workspace.DirectoryOnly(workspace,out string folder)){UpdateWorkspace();return;}
        try{
            if(SHObjectProperties(Handle,FilePath,folder,null))return;
        }catch(EntryPointNotFoundException){}
        MessageBox.Show(this,"Windows 无法打开目录属性。请在文件资源管理器中选择该工作区并按 Alt+Enter。","目录属性");
    }
    static IEnumerable<string> Advice(Entry row){
        foreach(var check in row.Checks){
            var parts=check.Split(" · ",3);
            if(parts.Length<2 || parts[1]!="拒绝")continue;
            yield return parts[0] switch{
                "列工作区目录"=>"无法列出目录。请在“目录属性 → 安全”核对当前账户的“列出文件夹内容”权限。",
                "在工作区新建文件"=>"无法创建文件。请切换到可写的项目目录，或在“目录属性 → 安全”核对创建文件权限。",
                "主目录新建文件"=>"请核对应用主目录的创建文件权限。切换工作区不会改变应用主目录。",
                "执行当前程序" or "执行 Orca CLI"=>"请在下方对应程序的文件属性中核对“读取和执行”权限，并检查应用控制策略。",
                _=>"请核对下方“"+parts[0]+"”对应文件的读取权限。"
            };
        }
        if(row.State=="mismatch")yield return row.Role.StartsWith("CUA Guard")?
            "兼容监控应以普通权限运行。请核对其启动方式。":
            "请对照上级和当前进程的完整性级别。先确认是否为预期的沙箱隔离，再核对两者的启动方式。";
        if(row.State=="unknown")yield return "当前进程或上级令牌未确认。请在相关程序运行时刷新，并核对所属用户和会话。";
        if(row.Unchecked>0)yield return "有访问规则未确认。请检查下方目标是否存在、路径是否正确，以及当前账户能否查看其安全属性。";
        if(row.Container==true||row.Restricted==true)yield return "进程受到令牌或容器限制。请同时检查应用的目录授权和沙箱策略。";
    }
    static string Flag(bool? x)=>x switch{true=>"是",false=>"否",null=>"未确认"};
    void Describe(){
        if(list.SelectedItems.Count==0){details.Text=rows.Length==0?"本次未识别到可检查的进程。":"没有匹配的进程，请调整筛选条件。";return;}
        var row=(Entry)list.SelectedItems[0].Tag!;
        var parts=new List<string>{"执行链",row.Chain,"",row.Note};
        var advice=Advice(row).ToArray();
        if(advice.Length>0){
            parts.AddRange(["","处理建议"]);
            parts.AddRange(advice.Select(x=>"• "+x));
        }
        if(row.ShellKind!=null)parts.AddRange(["",row.ShellKind+" · "+row.ShellMode,row.Exe??"无法读取程序路径"]);
        parts.AddRange(["","令牌",row.Level+" · 已提升 "+Flag(row.Elevated),
            "受限 SID "+Flag(row.Restricted)+"  ·  AppContainer "+Flag(row.Container),"","文件与目录规则"]);
        if(row.Checks.Length==0)parts.Add("令牌或目标未确认。");
        foreach(string item in row.Checks)parts.Add(item);
        parts.AddRange(["","检查边界","DACL 允许仍可能受完整性级别、应用沙箱或审批策略限制。没有测试写入、联网或账号授权。"]);
        details.Text=string.Join(Environment.NewLine,parts);
        details.SelectionStart=0;details.SelectionLength=0;
    }
    void Render(){
        var old=list.SelectedItems.Count>0?list.SelectedItems[0].Tag as Entry:null;
        string q=search.Text.Trim();
        list.BeginUpdate();
        try{
            list.Items.Clear();
            foreach(var row in rows.OrderByDescending(r=>r.Issue).ThenByDescending(r=>r.ShellKind!=null)){
                if(!row.Chain.Contains(q,StringComparison.OrdinalIgnoreCase))continue;
                if(!(filters.SelectedIndex switch{
                    1=>row.Issue,2=>row.ShellKind!=null,3=>row.Chain.Contains("Codex")||row.Chain.Contains("ChatGPT")||row.Role.StartsWith("CUA"),
                    4=>row.Chain.Contains("Orca")||row.Chain.Contains("Pi #"),5=>row.Chain.Contains("Claude Code"),6=>row.Chain.Contains("DSH")||row.Chain.Contains("DeepSeek"),_=>true}))continue;
                string label=row.Denied>0?"规则拒绝":row.Unchecked>0||row.State=="unknown"?"待确认":row.State=="mismatch"?"权限差异":row.State=="expected"?"符合设计":row.Checks.Length>0?"已核对":"已识别";
                var item=new ListViewItem([row.Role,row.Pid.ToString(),row.Level,label]){Tag=row};
                if(row.Issue)item.ForeColor=Color.DarkRed;else if(list.Items.Count%2==1)item.BackColor=Color.FromArgb(246,249,251);
                list.Items.Add(item);
                if(old?.Pid==row.Pid&&old.BornUtc==row.BornUtc)item.Selected=true;
            }
            if(list.Items.Count>0&&list.SelectedItems.Count==0)list.Items[0].Selected=true;
        }finally{list.EndUpdate();}
        if(list.SelectedItems.Count>0)list.SelectedItems[0].EnsureVisible();
        Describe();
    }
    async Task Scan(){
        if(busy||IsDisposed)return;
        busy=true;refresh.Enabled=false;
        UpdateWorkspace();
        try{
            var exe=Path.Combine(AppContext.BaseDirectory,@"tools\Permissions\AgentPermissions.exe");
            var info=new ProcessStartInfo(exe,"--json"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)!,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8};
            info.Environment[Workspace.Key]=workspace;
            using var p=Process.Start(info)??throw new InvalidOperationException();
            using var limit=new CancellationTokenSource(8000);
            Report report;
            try{
                var text=new StringBuilder();char[] chunk=new char[4096];int size;
                while((size=await p.StandardOutput.ReadAsync(chunk.AsMemory(),limit.Token))>0){
                    if(text.Length+size>1048576)throw new InvalidDataException();text.Append(chunk,0,size);
                }
                await p.WaitForExitAsync(limit.Token);
                if(p.ExitCode is not(0 or 2 or 3))throw new InvalidDataException();
                report=JsonSerializer.Deserialize<Report>(text.ToString())??throw new InvalidDataException();
                if(report.Schema!=1||report.Processes.Any(r=>r.Chain==null||r.Checks==null))throw new InvalidDataException();
            }finally{if(!p.HasExited)p.Kill();}
            if(IsDisposed)return;
            rows=report.Processes;Render();
            status.ForeColor=rows.Length==0||rows.Any(r=>r.Issue)?Color.FromArgb(141,74,14):Accent;
            status.Text=$"{DateTime.Now:HH:mm:ss}     {rows.Length} 个进程    ·    {rows.Count(r=>r.ShellKind!=null)} 个执行进程    ·    {report.Warnings} 处差异    ·    {report.Denied} 项拒绝    ·    {report.Unknown+report.Unchecked} 项未确认";
        }catch(Exception e){if(!IsDisposed){status.ForeColor=Color.Firebrick;status.Text="本轮检查失败，已有数据过期 · "+e.GetType().Name;}}
        finally{busy=false;if(!IsDisposed){refresh.Enabled=true;UpdateWorkspace();}}
    }
}
