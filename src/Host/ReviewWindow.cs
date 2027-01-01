using System.Text.Json;

internal sealed class ReviewWindow : Form
{
    readonly Definition module;
    readonly Label status=new(){Dock=DockStyle.Top,Height=58,TextAlign=ContentAlignment.MiddleLeft,ForeColor=Style.Accent};
    readonly Label note=new(){Dock=DockStyle.Top,Height=57,ForeColor=Style.Muted};
    readonly TextBox body=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,BorderStyle=BorderStyle.None,
        ScrollBars=ScrollBars.Vertical,ForeColor=Style.Ink,BackColor=Color.White,AccessibleName="复查证据"};
    readonly HubButton close=new("关闭",true);
    public ReviewWindow(Definition definition,bool request=true){
        module=definition;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        Text=definition.Name+(request?"   /   单次只读复查":"   /   本项权限");
        ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
        Font=new Font("Microsoft YaHei UI",10);BackColor=Style.Bg;Padding=new Padding(22,0,22,14);
        ClientSize=new Size(780,620);MinimumSize=new Size(540,410);
        status.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
        status.Text="正在读取常规结果…";
        note.Text="只为此模块启动一次只读检查器。不会改变目标权限、控制服务或创建计划任务。\r\n"+
            "面板当前为"+Review.Observer+"。应用审批、网络授权及沙箱策略需另行核实。";
        if(!request)note.Text="检查器沿用面板权限，不会请求提升。令牌和访问规则只说明 Windows 本机状态。";
        var content=new Panel{Dock=DockStyle.Fill,BackColor=Color.White,Padding=new Padding(16)};
        content.Controls.Add(body);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=54,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(0,10,0,0)};
        close.Size=new Size(100,36);close.Click+=(_,_)=>Close();CancelButton=close;
        buttons.Controls.Add(close);Controls.AddRange([content,note,status,buttons]);
        Shown+=async(_,_)=>await Run(request);
    }
    async Task Run(bool request){
        try{
            using var first=JsonDocument.Parse(await Review.Fetch(module.Id,"",false));
            if(IsDisposed||!Visible)return;
            var baseline=first.RootElement;
            body.Lines=Describe(baseline,null).ToArray();
            if(!request){
                status.Text=module.Name+"   /   检查器为"+Review.Observer;
                return;
            }
            status.Text=Review.Elevated?"正在独立复核…":"正在请求 Windows 管理员复查…";
            using var second=JsonDocument.Parse(await Review.Fetch(module.Id));
            if(IsDisposed||!Visible)return;
            var result=second.RootElement;
            status.Text=$"{module.Name}   /   复查完成    ·    面板仍为{Review.Observer}";
            string[] lines=["管理员复查    ·    "+DateTime.Now.ToString("HH:mm:ss"),"",
                ..Describe(result,baseline),"","────────────","","常规检查    ·    "+Review.Observer,"",..Describe(baseline,null)];
            body.Lines=lines;body.SelectionStart=0;body.ScrollToCaret();
        }catch(Exception ex){
            if(IsDisposed||!Visible)return;
            status.Text="本次复查未完成";status.ForeColor=Style.C("9D4C32");
            note.Text=ex.Message+"  目标进程权限未改变。";
        }
    }
    static string Key(JsonElement row)=>row.GetProperty("Pid").ToString()+"/"+row.GetProperty("BornUtc").GetString();
    static bool Limited(JsonElement row)=>row.GetProperty("ObserverLimited").GetBoolean();
    static string Token(JsonElement row)=>row.GetProperty("TokenState").GetString() switch{
        "standard"=>"普通权限","elevated"=>"管理员",_=>"令牌未知"
    };
    IEnumerable<string> Describe(JsonElement report,JsonElement? baseline){
        if(module.Id=="ChatGPT"){
            foreach(string field in new[]{"Title","Primary","Secondary"})yield return report.GetProperty(field).GetString()!;
            foreach(var line in report.GetProperty("Details").EnumerateArray())yield return line.GetString()!;
            yield break;
        }
        var rows=report.GetProperty("Processes").EnumerateArray().ToArray();
        yield return $"进程 {rows.Length}    ·    观察受限 {report.GetProperty("ObserverLimited")}    ·    目标规则拒绝 {report.GetProperty("Denied")} 项    ·    规则待确认 {report.GetProperty("Unchecked")} 项";
        yield return "规则按目标令牌和文件 DACL 估算。普通权限、完整性差异都不能单独证明操作受阻。";
        if(module.Id=="Cua")yield return "跨完整性窗口输入可能受到 UIPI 限制。核对目标窗口、桌面会话和应用授权。";
        if(rows.Length==0)yield return "未识别到此范围的进程。可能尚未运行、当前不可见或入口结构已变化。";
        var old=baseline?.GetProperty("Processes").EnumerateArray().ToDictionary(Key)??[];
        if(baseline!=null){
            int matches=rows.Count(r=>old.ContainsKey(Key(r)));
            int recovered=rows.Count(r=>old.TryGetValue(Key(r),out var earlier)&&Limited(earlier)&&!Limited(r)&&Token(r)!="令牌未知");
            yield return $"按 PID 与创建时间配对 {matches} 个，观察受限转为可读 {recovered} 个。未配对的进程不参与比较。";
        }
        foreach(var row in rows.OrderByDescending(x=>x.GetProperty("Denied").GetInt32()).ThenByDescending(Limited)){
            yield return "";
            var token=Token(row);
            if(old.TryGetValue(Key(row),out var prior))token=(Limited(prior)?"观察受限":Token(prior))+" → "+token;
            yield return $"{row.GetProperty("Role")}   #{row.GetProperty("Pid")}    ·    {token}   /   {row.GetProperty("Level")}";
            yield return "    "+row.GetProperty("Chain");
            yield return "    "+row.GetProperty("Note")+"    "+row.GetProperty("ElevationAdvice");
            foreach(var check in row.GetProperty("Checks").EnumerateArray()) yield return "    "+check.GetString();
        }
    }
}
