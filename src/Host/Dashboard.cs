using System.Drawing.Drawing2D;

internal sealed class Tile : Panel
{
    public readonly Slot Item;
    readonly HubButton detail,open;
    public Tile(Slot s,Action inspect,Action activate){
        Item=s;DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Bg;
        AccessibleName=s.Definition.Name;
        detail=new("详情");open=new(s.Definition.Open);
        detail.Click+=(_,_)=>inspect();open.Click+=(_,_)=>activate();
        Controls.AddRange([detail,open]);
    }
    protected override void OnResize(EventArgs e){
        base.OnResize(e);
        if(detail==null)return;
        int D(int n)=>(int)Math.Round(n*DeviceDpi/96.0);
        detail.SetBounds(Width-D(176),Height-D(43),D(55),D(31));
        open.SetBounds(Width-D(112),Height-D(43),D(94),D(31));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics; float z=DeviceDpi/96f;
        g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(z,z);
        float w=Width/z,h=Height/z;
        var d=Item.Definition;var v=Item.Last;
        bool stale=Item.Error!=null;
        string state=stale?"error":v?.state??"idle";
        var c=state switch{
            "ok"=>("107050","E6F6EF"),"busy"=>("225FB0","EAF2FF"),
            "warning"=>("9D5706","FFF1D6"),"error"=>("B34031","FDECE8"),_=>("5B6A77","EFF2F5")};
        Style.Box(g,Color.White,new(1,1,w-2,h-2),15,Item.Attention?Style.C("EBCBA1"):Style.Line);
        Style.Glyph(g,d.Id,20,16);
        Style.Text(g,d.Name,Style.Ink,new(69,15,w-196,38),18,true);
        string badge=stale?(Item.Incompatible?"待适配":v==null?"检查失败":"数据过期"):v?.title??"检查中";
        Style.Box(g,Style.C(c.Item2),new(w-111,21,91,27),13);
        using(var b=new SolidBrush(Style.C(c.Item1)))g.FillEllipse(b,w-100,31,7,7);
        Style.Text(g,badge,Style.C(c.Item1),new(w-93,20,70,28),13,true,true);
        float y=51+Math.Max(0,h-165)*0.32f;
        Style.Text(g,Item.Error??v?.primary??"正在读取本机状态…",stale?Style.C("9B382A"):Style.Ink,new(19,y,w-38,27),16,true);
        Style.Text(g,stale?(v==null?"可单独重试，其他模块可用":"上次成功  "+Item.Sampled?.ToString("HH:mm:ss")+"  ·  "+v.primary):v?.secondary??"",
            Style.Muted,new(19,y+27,w-38,24),14);
        using(var line=new Pen(Style.C("E9EFF2")))g.DrawLine(line,20,h-54,w-20,h-54);
        string time=Item.Paused&&!Item.Running?"已暂停  ·  "+Item.Checked?.ToString("HH:mm:ss"):Item.Running?"正在检查…":Item.Checked==null?"等待检查":$"{Item.Checked:HH:mm:ss}   ·   {Item.Elapsed} ms";
        Style.Text(g,time,Style.Muted,new(20,h-43,w-210,30),13);
    }
}

internal sealed class Dashboard : Form
{
    readonly List<Tile> tiles=[];
    readonly Panel grid=new(){AutoScroll=true,BackColor=Style.Bg};
    readonly Rail[] navigation=[new("权限概览","\uE9D9"),new("应用状态","\uE71D"),new("模型与服务","\uE7F8"),
        new("ChatGPT","\uE8BD"),new("进程权限","\uE72E")];
    readonly Rail settings=new("路径与端口","\uE713"),compat=new("适配信息","\uE946");
    readonly Workspace[] panes=[new("Strata"),new("ChatGPT"),new("Permissions")];
    readonly HubButton all=new("刷新本页",true),diagnose=new("只读诊断");
    readonly CheckBox auto=new(){Text="自动刷新",Checked=true,AutoSize=true,ForeColor=Style.Muted};
    readonly System.Windows.Forms.Timer activity=new(){Interval=40};
    readonly System.Windows.Forms.Timer tick=new(){Interval=1000};
    readonly Icon logo=Icon.ExtractAssociatedIcon(Application.ExecutablePath)??(Icon)SystemIcons.Application.Clone();
    readonly Dictionary<Slot,Form> windows=new();
    bool asked,approved,closing;
    int page;
    int D(int n)=>(int)Math.Round(n*DeviceDpi/96.0);
    const int Side=179;
    IEnumerable<Tile> Current=>tiles.Skip(page*6).Take(6);
    public Dashboard(){
        AutoScaleMode=AutoScaleMode.None;DoubleBuffered=true;ResizeRedraw=true;
        Text="Agent Access Hub";Icon=logo;BackColor=Style.Bg;StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",10);
        string[] order=["Permissions","Shell","ChatGPT","Cua","Orca","Pi","Claude","Agy","Dsh","Strata","Comfy","Omp"];
        Controls.Add(grid);
        foreach(var id in order){
            var d=Definition.All.Single(x=>x.Id==id);
            var item=new Slot(d,Program.ModuleDir);
            var tile=new Tile(item,()=>Inspect(item),()=>Go(item));
            tiles.Add(tile);grid.Controls.Add(tile);
        }
        for(int i=0;i<navigation.Length;i++){int n=i;navigation[i].Click+=(_,_)=>ShowPage(n);Controls.Add(navigation[i]);}
        foreach(var child in panes){child.Visible=false;Controls.Add(child);}
        all.Click+=(_,_)=>RefreshDue(true);
        auto.CheckedChanged+=(_,_)=>{if(auto.Checked)RefreshDue(false);else PauseEvents();Invalidate();};
        diagnose.Click+=(_,_)=>{using var dialog=new Diagnostics();dialog.ShowDialog(this);};
        settings.Click+=(_,_)=>{using var dialog=new Locations();dialog.ShowDialog(this);};
        compat.Click+=(_,_)=>{using var dialog=new Compatibility(tiles.Select(x=>x.Item));dialog.ShowDialog(this);};
        Controls.AddRange([auto,all,diagnose,settings,compat]);
        MinimumSize=new Size(D(763),D(555));ClientSize=new Size(D(1172),D(852));
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        if(Height>area.Height||Width>area.Width)WindowState=FormWindowState.Maximized;
        Resize+=(_,_)=>{if(WindowState==FormWindowState.Minimized){foreach(var t in tiles)if(t.Item.Definition.Id=="Shell")t.Item.Suspend();}Arrange();};
        DpiChanged+=(_,_)=>Arrange();
        tick.Tick+=(_,_)=>{if(auto.Checked&&Visible)RefreshDue(false);};
        activity.Tick+=(_,_)=>{
            if(page>1||WindowState==FormWindowState.Minimized||!Current.Any(t=>t.Item.Running))activity.Stop();
            Invalidate(new Rectangle(D(Side+22),D(76),Math.Max(1,ClientSize.Width-D(Side+47)),D(7)));
        };
        Shown+=(_,_)=>{ShowPage(0);tick.Start();};
        FormClosing+=OnLeaving;
        FormClosed+=(_,_)=>{tick.Dispose();activity.Dispose();logo.Dispose();};
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key){
        if(key==Keys.F5&&page<2){RefreshDue(true);return true;}
        if(key==(Keys.Control|Keys.Tab)){ShowPage((page+1)%navigation.Length);return true;}
        return base.ProcessCmdKey(ref msg,key);
    }
    void Go(Slot item){
        switch(item.Definition.Target){
            case "panel":ShowPage(2);break;
            case "launcher":ShowPage(3);break;
            case "monitor":ShowPage(4);break;
            case "details":if(!item.Running)Check(item,true);Inspect(item);break;
            case "info":compat.PerformClick();break;
            default: Inspect(item);break;
        }
    }
    async void OnLeaving(object? sender,FormClosingEventArgs e){
        if(approved||e.CloseReason==CloseReason.WindowsShutDown){
            closing=true;tick.Stop();foreach(var t in tiles)t.Item.Dispose();return;
        }
        e.Cancel=true;
        if(asked)return;
        asked=true;
        foreach(var p in panes){
            if(!await p.RequestClose()){
                asked=false;
                ShowPage(Array.IndexOf(panes,p)+2);
                MessageBox.Show(this,"此页面尚未同意关闭。请检查正在进行的操作。",Text);
                return;
            }
        }
        approved=true;BeginInvoke((Action)Close);
    }
    void PauseEvents(){
        foreach(var t in tiles)if(t.Item.Definition.Stream)t.Item.Suspend();
    }
    void ShowPage(int index){
        if(page!=index)grid.AutoScrollPosition=Point.Empty;
        page=index;
        for(int i=0;i<navigation.Length;i++)navigation[i].Active=i==page;
        Arrange();
        if(page>=2)panes[page-2].LoadPage();
        if(auto.Checked)RefreshDue(false);
        else foreach(var t in Current.Where(t=>t.Item.Checked==null))Check(t.Item);
    }
    void Arrange(){
        if(WindowState==FormWindowState.Minimized)return;
        SuspendLayout();
        int width=ClientSize.Width,height=ClientSize.Height;
        int gap=D(13),margin=D(23),start=D(89),left=D(Side)+margin;
        grid.Visible=page<2;
        grid.SuspendLayout();
        grid.SetBounds(left,start,Math.Max(1,width-left-margin),Math.Max(1,height-start-D(39)));
        int cols=grid.Width<D(755)?1:2;
        int rows=6/cols;
        int h=Math.Max(D(173),(grid.Height-(rows-1)*gap)/rows);
        int minH=h*rows+(rows-1)*gap;
        grid.AutoScrollMinSize=new(0,minH);
        int w=(grid.Width-(cols-1)*gap-(minH>grid.Height?SystemInformation.VerticalScrollBarWidth:0))/cols;

        for(int i=0;i<tiles.Count;i++){
            tiles[i].Visible=i/6==page;
            if(i/6==page)tiles[i].SetBounds((i%cols)*(w+gap)+grid.AutoScrollPosition.X,i%6/cols*(h+gap)+grid.AutoScrollPosition.Y,w,h);
        }
        grid.ResumeLayout();
        int step=height<D(574)?43:50;
        for(int i=0;i<navigation.Length;i++)navigation[i].SetBounds(D(12),D(117+i*step+(i>=2?49:0)),D(Side-24),D(step-5));
        settings.SetBounds(D(12),height-D(146),D(Side-24),D(44));compat.SetBounds(D(12),height-D(99),D(Side-24),D(44));
        all.SetBounds(width-margin-D(108),D(25),D(108),D(39));all.Visible=auto.Visible=page<2;
        auto.Location=new Point(all.Left-D(22)-auto.Width,all.Top+(all.Height-auto.Height)/2);
        for(int i=0;i<panes.Length;i++){
            panes[i].SetBounds(D(Side+8),D(76),width-D(Side+16),height-D(82));
            panes[i].Visible=i+2==page;
        }
        diagnose.SetBounds(width-margin-D(108),D(19),D(108),D(38));diagnose.Visible=page==2;
        ResumeLayout();Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e){
        float z=DeviceDpi/96f,w=ClientSize.Width/z,h=ClientSize.Height/z;
        var g=e.Graphics;g.ScaleTransform(z,z);g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var brush=new SolidBrush(Rail.Base))g.FillRectangle(brush,0,0,Side,h);
        g.DrawIcon(logo,new Rectangle(15,22,41,41));
        Style.Text(g,"Agent",Color.White,new(64,18,108,24),18,true);
        Style.Text(g,"Access Hub",Style.C("8BE2C5"),new(64,40,108,23),15,true);
        var dim=Style.C("91B3B9");
        Style.Text(g,"监测",dim,new(27,87,126,23),12,true);
        Style.Text(g,"工作区",dim,new(27,h<574?220:235,126,23),12,true);
        Style.Text(g,"v2.0    /    Windows",dim,new(27,h-42,145,23),12);
        int x=Side+24;
        string title=page switch{2=>"模型与服务",3=>"ChatGPT 管理",4=>"进程权限",_=>navigation[page].Text};
        Style.Text(g,title,Style.Ink,new(x,page<2?12:7,w-x-250,39),24,true);
        int seen=Current.Count(t=>t.Item.Checked!=null),warn=Current.Count(t=>t.Item.Attention);
        string desc=page switch{
            2=>"Strata   /   ComfyUI   /   OMP Studio",
            3=>"桌面与执行进程   /   权限检查   /   体检与修复",
            4=>"按进程令牌核对访问权限，选择进程查看具体路径",
            _=>$"已检查 {seen} / 6 项     ·     {warn} 项需关注     ·     只读监测"};
        Style.Text(g,desc,Style.Muted,new(x,page<2?49:41,w-x-240,25),13.5f);
        if(page>=2)return;
        var running=Current.Count(c=>c.Item.Running);
        if(running>0&&activity.Enabled){
            float range=w-x-25;
            float progress=(Environment.TickCount64%1400)/1400f;
            Style.Box(g,Style.C("DDECEB"),new(x,78,range,3),1.5f);
            Style.Box(g,Style.C("209681"),new(x+(range-76)*(.5f-.5f*MathF.Cos(2*MathF.PI*progress)),78,76,3),1.5f);
        }
        string hint=running>0?$"正在检查 {running} 项":auto.Checked?"按需刷新中":"自动刷新已暂停";
        using(var b=new SolidBrush(auto.Checked?Style.C("219777"):Style.Muted))g.FillEllipse(b,x+2,h-23,7,7);
        Style.Text(g,hint,Style.Muted,new(x+17,h-36,260,32),13);
        Style.Text(g,"F5  刷新本页      Ctrl + Tab  切换页面",Style.Muted,new(w-259,h-36,248,32),12.5f);
    }
    void RefreshDue(bool force){
        if(closing)return;
        bool minimized=WindowState==FormWindowState.Minimized;
        foreach(var t in tiles){
            var item=t.Item;
            if(item.Running||item.Paused)continue;
            bool visible=!minimized&&t.Visible;
            if(force&&!visible)continue;
            if(!visible&&item.Definition.Id!="Comfy"&&!(item.Definition.Id=="Shell"&&!minimized)&&
                (minimized||!windows.ContainsKey(item)))continue;
            if(force||Environment.TickCount64>=item.Due)Check(item);
        }
    }
    async void Check(Slot item,bool extended=false){
        if(closing||item.Running)return;
        var task=item.Update(extended);
        var card=tiles.First(t=>t.Item==item);
        if(card.Visible&&SystemInformation.IsMenuAnimationEnabled&&!SystemInformation.HighContrast&&!activity.Enabled)activity.Start();
        if(card.Visible){Invalidate(new Rectangle(D(Side),0,Width-D(Side),D(88)));card.Invalidate();}
        await task;
        if(closing)return;
        if(item.Definition.Stream&&(item.Paused||!auto.Checked||WindowState==FormWindowState.Minimized&&item.Definition.Id=="Shell"))item.Suspend();
        card.AccessibleDescription=item.Error??item.Last?.primary;
        if(card.Visible){card.Invalidate();Invalidate(new Rectangle(D(Side),0,Width-D(Side),D(88)));}
        Invalidate(new Rectangle(D(Side),ClientSize.Height-D(38),ClientSize.Width-D(Side),D(38)));
        if(windows.TryGetValue(item,out var window)&&window is Detail view)view.Render();
    }
    void Inspect(Slot item){
        if(windows.TryGetValue(item,out var existing)){existing.Activate();return;}
        var window=new Detail(item,()=>Check(item,item.Definition.Target=="details"),()=>{
            item.SetPaused(!item.Paused);
            tiles.First(t=>t.Item==item).Invalidate();
            if(!item.Paused&&auto.Checked)Check(item);
        });
        windows[item]=window;
        window.FormClosed+=(_,_)=>windows.Remove(item);
        window.Show(this);
    }
}

internal sealed class Detail : Form
{
    readonly Slot item;
    readonly TextBox text=new(){Multiline=true,ReadOnly=true,BorderStyle=BorderStyle.None,
        BackColor=Color.White,ForeColor=Style.Ink,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill};
    readonly HubButton check=new("单独刷新",true);
    readonly HubButton pause=new("暂停本项");
    public Detail(Slot slot, Action refresh,Action toggle){
        item=slot;Text=item.Definition.Name+" · 监测详情";Font=new Font("Microsoft YaHei UI",10.5f);
        BackColor=Color.White;StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;MinimizeBox=false;Size=new Size(690,510);MinimumSize=new Size(470,350);
        Padding=new Padding(20);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,Height=55,Padding=new Padding(0,10,0,0)};
        check.Size=new Size(125,38); check.Click+=(_,_)=>{refresh();Render();};
        pause.Size=check.Size;pause.Click+=(_,_)=>{toggle();Render();};
        if(item.Definition.Target=="details")check.Text="手动详细检查";
        actions.Controls.AddRange([check,pause]);Controls.Add(text);Controls.Add(actions);Render();
    }
    public void Render(){
        if(IsDisposed)return;
        check.Enabled=!item.Running;
        pause.Text=item.Paused?"恢复本项":"暂停本项";
        var last=item.Last;
        var lines=new List<string>{item.Definition.Name+"    /    "+(item.Error??last?.title??"检查中"),
            $"刷新间隔 {item.Definition.Interval} 秒    ·    超时 {item.Definition.Timeout} 秒    ·    最近耗时 {item.Elapsed} ms",""};
        lines.AddRange(["兼容性检查",Compatibility.Contract(item.Definition.Id),item.Incompatible?"当前格式未适配。仅供查看，等待模块更新。":"", ""]);
        if(last!=null) {
            if(item.Error!=null) lines.Add($"以下为 {item.Sampled:HH:mm:ss} 旧数据");
            lines.AddRange([last.primary,last.secondary,"",..last.details]);
        }
        lines.AddRange(["","本次打开以来的变化（最多 25 条）",..item.History.Reverse()]);
        string body=string.Join(Environment.NewLine,lines);
        if(!text.Focused || text.SelectionLength==0){
            int start=text.SelectionStart;
            text.Text=body;text.SelectionStart=Math.Min(start,text.TextLength);
        }
    }
}
