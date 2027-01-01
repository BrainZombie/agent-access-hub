using System.Drawing.Drawing2D;

internal sealed class Dashboard : Form
{
    readonly List<Tile> tiles=[];
    readonly SmoothGrid grid=new();
    readonly Banner banner=new();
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
    const int Side=188;
    IEnumerable<Tile> Current=>tiles.Skip(page*6).Take(6);
    public Dashboard(){
        AutoScaleMode=AutoScaleMode.None;DoubleBuffered=true;ResizeRedraw=true;
        Text="Agent Access Hub";Icon=logo;BackColor=Style.Bg;StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",10);
        string[] order=["Permissions","Shell","ChatGPT","Cua","Orca","Pi","Claude","Agy","Dsh","Strata","Comfy","Omp"];
        Controls.AddRange([grid,banner]);
        foreach(var id in order){
            var d=Definition.All.Single(x=>x.Id==id);
            var item=new Slot(d,Program.ModuleDir){VerifyLogin=LoginProbe.Check};
            var tile=new Tile(item,()=>Inspect(item),()=>Go(item),()=>Check(item));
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
        MinimumSize=new Size(D(763),D(555));ClientSize=new Size(D(1232),D(804));
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        if(Height>area.Height||Width>area.Width)WindowState=FormWindowState.Maximized;
        Resize+=(_,_)=>{if(WindowState==FormWindowState.Minimized){foreach(var t in tiles)if(t.Item.Definition.Id=="Shell")t.Item.Suspend();}Arrange();};
        DpiChanged+=(_,_)=>Arrange();
        tick.Tick+=(_,_)=>{if(auto.Checked&&Visible)RefreshDue(false);};
        activity.Tick+=(_,_)=>{
            if(page>1||WindowState==FormWindowState.Minimized||!Current.Any(t=>t.Item.Running))activity.Stop();
            Invalidate(new Rectangle(D(Side+22),grid.Top-D(6),Math.Max(1,grid.Width),D(5)));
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
        int gap=D(13),margin=D(22),left=D(Side)+margin;
        int hero=D(Math.Clamp(height*96/DeviceDpi/4,126,215));
        int start=D(82)+hero;
        banner.Visible=page<2;
        if(page<2)banner.SetBounds(left,D(16),Math.Max(1,width-left-margin),hero);
        grid.Visible=page<2;
        grid.SuspendLayout();
        grid.SetBounds(left,start,Math.Max(1,width-left-margin),Math.Max(1,height-start-D(39)));
        int cols=grid.Width>=D(940)?3:grid.Width>=D(622)?2:1;
        int rows=6/cols;
        int h=Math.Max(D(186),(grid.Height-(rows-1)*gap)/rows);
        int minH=h*rows+(rows-1)*gap;
        grid.AutoScrollMinSize=new(0,minH);
        int w=(grid.Width-(cols-1)*gap-(minH>grid.Height?SystemInformation.VerticalScrollBarWidth:0))/cols;

        for(int i=0;i<tiles.Count;i++){
            tiles[i].Visible=i/6==page;
            if(i/6==page)tiles[i].SetBounds((i%cols)*(w+gap)+grid.AutoScrollPosition.X,i%6/cols*(h+gap)+grid.AutoScrollPosition.Y,w,h);
        }
        grid.ResumeLayout();
        int step=height<D(605)?40:51;
        for(int i=0;i<navigation.Length;i++)navigation[i].SetBounds(D(13),D(108+i*step+(i>=2?44:0)),D(Side-26),D(step-4));
        settings.SetBounds(D(13),height-D(136),D(Side-26),D(43));compat.SetBounds(D(13),height-D(92),D(Side-26),D(43));
        all.SetBounds(width-margin-D(102),start-D(50),D(102),D(34));all.Visible=auto.Visible=page<2;
        auto.Location=new Point(all.Left-D(16)-auto.Width,all.Top+(all.Height-auto.Height)/2);
        for(int i=0;i<panes.Length;i++){
            if(i+2==page)panes[i].SetBounds(D(Side+8),D(66),width-D(Side+16),height-D(74));
            panes[i].Visible=i+2==page;
        }
        diagnose.SetBounds(width-margin-D(108),D(13),D(108),D(38));diagnose.Visible=page==2;
        ResumeLayout();Summary();Invalidate();
    }
    void Summary(){
        if(page>1)return;
        int seen=Current.Count(t=>t.Item.Checked!=null),warnings=Current.Count(t=>t.Item.Attention);
        if((banner.Page,banner.Seen,banner.Warnings)==(page,seen,warnings))return;
        banner.Page=page;banner.Seen=seen;banner.Warnings=warnings;banner.Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e){
        float z=DeviceDpi/96f,w=ClientSize.Width/z,h=ClientSize.Height/z;
        var g=e.Graphics;g.ScaleTransform(z,z);g.SmoothingMode=SmoothingMode.AntiAlias;
        if(e.ClipRectangle.Left<D(Side)){
            using(var brush=new SolidBrush(Rail.Base))g.FillRectangle(brush,0,0,Side,h);
            using(var star=new SolidBrush(Style.C("FFABC7")))g.FillPolygon(star,(PointF[])[new(34,19),new(39,34),new(53,39),new(39,44),new(34,60),new(29,44),new(15,39),new(29,34)]);
            using(var orbit=new Pen(Style.C("A7A4FF"),1.5f)){
                var save=g.Save();g.TranslateTransform(34,39);g.RotateTransform(-28);g.DrawEllipse(orbit,-22,-8,44,16);g.Restore(save);
            }
            Style.Text(g,"Agent",Color.White,new(63,14,108,25),20,true);
            Style.Text(g,"Access Hub",Style.C("B8B6FF"),new(64,37,110,23),15,true);
            var dim=Style.C("ACAFD4");
            Style.Text(g,"监测",dim,new(28,78,126,23),12,true);
            Style.Text(g,"工作区",dim,new(28,h<605?201:222,126,23),12,true);
            Style.Text(g,"v2.5.0  /    管理员",dim,new(28,h-40,145,23),12);
        }
        int x=Side+22;
        if(page>=2){
            string desc=page switch{2=>"Strata   /   ComfyUI   /   OMP Studio",3=>"ChatGPT  /  启动与权限",_=>"Windows   /   进程与执行链"};
            Style.Text(g,desc,Style.Ink,new(x,9,w-x-155,46),19,true);
            return;
        }
        float start=grid.Top/z;
        if(e.ClipRectangle.Top<grid.Top-D(8))
            Style.Text(g,page==0?"进程与执行链":"智能体与本地服务",Style.Ink,new(x,start-54,w-x-242,42),18,true);
        var running=Current.Count(c=>c.Item.Running);
        if(running>0&&activity.Enabled){
            float range=w-x-25;
            float progress=(Environment.TickCount64%1400)/1400f;
            Style.Box(g,Style.C("DCDCF6"),new(x,start-6,range,3),1.5f);
            Style.Box(g,Style.C("A395F1"),new(x+(range-76)*(.5f-.5f*MathF.Cos(2*MathF.PI*progress)),start-6,76,3),1.5f);
        }
        if(e.ClipRectangle.Bottom<ClientSize.Height-D(38))return;
        string hint=running>0?$"正在检查 {running} 项":auto.Checked?"按需刷新中":"自动刷新已暂停";
        using(var b=new SolidBrush(auto.Checked?Style.C("219777"):Style.Muted))g.FillEllipse(b,x+2,h-23,7,7);
        Style.Text(g,hint+"   ·   单次复查不改变目标权限",Style.Muted,new(x+17,h-36,w-x-265,32),12.5f);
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
        if(card.Visible){Invalidate(new Rectangle(grid.Left,grid.Top-D(6),grid.Width,D(6)));card.Invalidate();}
        await task;
        if(closing)return;
        if(item.Definition.Stream&&(item.Paused||!auto.Checked||WindowState==FormWindowState.Minimized&&item.Definition.Id=="Shell"))item.Suspend();
        card.AccessibleDescription=item.Error??(item.Last?.primary+
            (item.Last?.readiness is {} facts?" · "+string.Join(" · ",facts.Lines()):""));
        if(card.Visible){Summary();card.Invalidate();Invalidate(new Rectangle(grid.Left,grid.Top-D(6),grid.Width,D(6)));}
        Invalidate(new Rectangle(D(Side),ClientSize.Height-D(38),ClientSize.Width-D(Side),D(38)));
        if(windows.TryGetValue(item,out var window)&&window is Detail view)view.Render();
    }
    void Inspect(Slot item){
        if(windows.TryGetValue(item,out var existing)){existing.Activate();return;}
        var window=new Detail(item,()=>Check(item,item.Definition.HasDetails),()=>{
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
        ShowInTaskbar=false;MinimizeBox=false;Size=new Size(760,565);MinimumSize=new Size(500,350);
        Padding=new Padding(20);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,Height=55,Padding=new Padding(0,10,0,0)};
        check.Size=new Size(125,38); check.Click+=(_,_)=>{refresh();Render();};
        pause.Size=check.Size;pause.Click+=(_,_)=>{toggle();Render();};
        if(item.Definition.Target=="details")check.Text="手动详细检查";
        if(item.Definition.LoginCheck){check.Text="检查 CLI 登录";check.Width=138;}
        actions.Controls.AddRange([check,pause]);
        if(ReviewContract.Supports(item.Definition.Id)){
            var access=new HubButton("本项权限"){Size=pause.Size};
            access.Click+=(_,_)=>{using var viewer=new ReviewWindow(item.Definition,false);viewer.ShowDialog(this);};
            actions.Controls.Add(access);
        }
        Controls.Add(text);Controls.Add(actions);Render();
    }
    public void Render(){
        if(IsDisposed)return;
        check.Enabled=!item.Running;
        pause.Text=item.Paused?"恢复本项":"暂停本项";
        var last=item.Last;
        var lines=new List<string>{item.Definition.Name+"    /    "+(item.Error??last?.title??"检查中"),
            $"刷新间隔 {item.Definition.Interval} 秒    ·    超时 {item.Definition.Timeout} 秒    ·    最近耗时 {item.Elapsed} ms",""};
        if(item.Error==null && last?.readiness is {} readiness){
            lines.AddRange(readiness.Lines());
            if(item.Definition.LoginCheck)
                lines.Add("手动检查仅查询普通桌面账户的签名 CLI，下次常规刷新不复用结果。");
            lines.Add("");
        }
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
