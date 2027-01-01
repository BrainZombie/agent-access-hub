internal sealed class Compatibility : Form
{
    public static string Contract(string id)=>id switch{
        "Permissions"=>"Windows 进程令牌、Authz 和文件 DACL。应用审批与远程权限另行确认。",
        "Shell"=>"Windows 进程快照、父进程和创建时间。短于采样间隔的进程可能漏报。",
        "ChatGPT"=>"桌面进程链与 MSIX 包身份。进程结构变化时请核对 PID，启动前校验助手摘要。",
        "Cua"=>"本地窗口状态和兼容监控记录。缺失时不安装、不启动守护进程。",
        "Orca"=>"手动查询 CLI 的 agent list 和 orchestration worker-list。仅读取本机摘要。",
        "Pi"=>"安装入口、设置及扩展文件。手动查询可选的本机 /v1/models 目录。",
        "Claude"=>"只读识别入口与用户设置中的权限规则。项目或组织策略需在客户端核实。",
        "Agy"=>"仅统计同一 Windows 会话中的进程名。不读取命令行、账户或内部协议。",
        "Dsh"=>"本机进程、ACL 回执、桥接登记。可选回环 /health，不检查授权接口。",
        "Strata"=>"回环 /health、/v1/status、模型与在途请求计数。状态不一致时限制操作。",
        "Comfy"=>"按进程和监听端口发现实例，检查本机队列。外部及多实例只读。",
        "Omp"=>"按本机接口确认运行状态与忙闲。进程身份或忙闲未知时限制操作。",
        _=>"未声明适配条件"
    };
    public Compatibility(IEnumerable<Slot> slots){
        Text="适配信息  ·  Agent Access Hub";BackColor=Style.Bg;Font=new("Microsoft YaHei UI",10);
        ClientSize=new Size(825,635);MinimumSize=new Size(550,380);StartPosition=FormStartPosition.CenterParent;
        var header=new Label{Text="按能力检查   /   接口 v1     ·     检查器与目标权限分别核实，结构变化时单项等待适配。\r\nCUA 向更高完整性的窗口输入可能受限。当前用户的普通计划任务通常无需提升权限。\r\n注册以最高权限运行的任务通常需要管理员授权。本程序不会自动注册任务或修改 UAC。",
            Dock=DockStyle.Top,Height=100,Padding=new Padding(20,0,10,0),TextAlign=ContentAlignment.MiddleLeft,ForeColor=Style.Ink};
        var rows=new Panel{Dock=DockStyle.Fill,BackColor=Color.White,AutoScroll=true};
        Controls.AddRange([rows,header]);
        foreach(var slot in slots.Reverse()){
            string state=slot.Error!=null?(slot.Incompatible?"待适配":"检查失败"):slot.Last?.title??"尚未检查";
            var row=new Panel{Dock=DockStyle.Top,Height=73,Width=780};
            var title=new Label{Text=slot.Definition.Name+"    ·    "+state,ForeColor=slot.Attention?Style.C("995308"):Style.Accent,
                Font=new Font(Font,FontStyle.Bold),AutoSize=true,Location=new Point(20,10)};
            var hint=new Label{Text=Contract(slot.Definition.Id),ForeColor=Style.Muted,Location=new Point(20,36),Size=new Size(748,35),
                Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right};
            row.Controls.AddRange([title,hint]);rows.Controls.Add(row);
        }
    }
}
