using System.Drawing.Drawing2D;

internal sealed class Dashboard : Form
{
    readonly List<Tile> tiles=[];
    readonly SmoothGrid grid=new();
    readonly Banner banner=new();
    readonly Rail[] navigation=[new("权限概览","\uE9D9"),new("应用状态","\uE71D"),
        ..PageCatalog.All.Select(p=>new Rail(p.Title,p.Icon))];
    readonly Rail settings=new("路径与端口","\uE713"),compat=new("适配信息","\uE946");
    readonly Workspace[] panes=PageCatalog.All.Select(p=>new Workspace(p.Id)).ToArray();
    readonly HubButton all=new("刷新本页",true),diagnose=new("只读诊断");
    readonly CheckBox auto=new AutoRefresh();
    readonly ToolTip tips=new(){InitialDelay=430,ReshowDelay=150,ShowAlways=true};
    readonly HubButton attention=new("查看提醒");
    int nextAlert;
    bool dragging;
    readonly System.Windows.Forms.Timer layoutFrame=new(){Interval=16};
    readonly string observer=Review.Observer;
    readonly System.Windows.Forms.Timer activity=new(){Interval=16};
    readonly System.Windows.Forms.Timer tick=new(){Interval=1000};
    readonly Icon logo=Icon.ExtractAssociatedIcon(Application.ExecutablePath)??(Icon)SystemIcons.Application.Clone();
    readonly Dictionary<Slot,Form> windows=new();
    readonly HashSet<Slot> queued=new();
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
        all.AccessibleDescription="刷新当前页的六个模块 (F5)";
        tips.SetToolTip(all,"刷新本页   F5");
        tips.SetToolTip(auto,"关闭后可手动刷新，不会停止服务");
        for(int i=0;i<navigation.Length;i++)tips.SetToolTip(navigation[i],navigation[i].Text+"   Ctrl + "+(i+1));
        attention.Click+=(_,_)=>InspectNext();
        Controls.Add(attention);
        all.Click+=(_,_)=>RefreshDue(true);
        auto.CheckedChanged+=(_,_)=>{if(auto.Checked)RefreshDue(false);else PauseEvents();Invalidate();};
        diagnose.Click+=(_,_)=>{using var dialog=new Diagnostics();dialog.ShowDialog(this);};
        settings.Click+=(_,_)=>{using var dialog=new Locations();dialog.ShowDialog(this);};
        compat.Click+=(_,_)=>{using var dialog=new Compatibility(tiles.Select(x=>x.Item));dialog.ShowDialog(this);};
        Controls.AddRange([auto,all,diagnose,settings,compat]);
        MinimumSize=new Size(D(763),D(555));ClientSize=new Size(D(1232),D(804));
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        if(Height>area.Height||Width>area.Width)WindowState=FormWindowState.Maximized;
        // Collapse repeated native size notifications into one layout per UI tick.
        layoutFrame.Tick+=(_,_)=>{layoutFrame.Stop();Arrange();};
        ResizeBegin+=(_,_)=>dragging=true;
        ResizeEnd+=(_,_)=>{dragging=false;layoutFrame.Stop();Arrange();};
        Resize+=(_,_)=>{
            if(dragging&&WindowState==FormWindowState.Normal){layoutFrame.Start();return;}
            if(WindowState==FormWindowState.Minimized){
                foreach(var t in tiles)if(t.Item.Definition.Id=="Shell")t.Item.Suspend();
            }
            Arrange();
            if(!asked&&page>=2)panes[page-2].Wake();
        };
        DpiChanged+=(_,_)=>Arrange();
        tick.Tick+=(_,_)=>{if(auto.Checked&&Visible)RefreshDue(false);};
        activity.Tick+=(_,_)=>{
            if(page>1||WindowState==FormWindowState.Minimized||!Current.Any(t=>t.Item.Running))activity.Stop();
            Invalidate(new Rectangle(D(Side+22),grid.Top-D(6),Math.Max(1,grid.Width),D(5)));
        };
        Shown+=(_,_)=>{ShowPage(0);tick.Start();};
        FormClosing+=OnLeaving;
        FormClosed+=(_,_)=>{tick.Dispose();activity.Dispose();layoutFrame.Dispose();logo.Dispose();tips.Dispose();Style.ReleaseDrawingResources();};
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key){
        if((key&Keys.Modifiers)==Keys.Control){
            int n=(int)(key&Keys.KeyCode)-(int)Keys.D1;
            if(n>=0&&n<navigation.Length){ShowPage(n);return true;}
        }
        if(key==(Keys.Control|Keys.Shift|Keys.Tab)){ShowPage((page+navigation.Length-1)%navigation.Length);return true;}
        if(key==Keys.F5&&page<2){RefreshDue(true);return true;}
        if(key==(Keys.Control|Keys.Tab)){ShowPage((page+1)%navigation.Length);return true;}
        return base.ProcessCmdKey(ref msg,key);
    }
    void Go(Slot item){
        switch(item.Definition.Target){
            case "panel":
            case "launcher":
            case "monitor":
                int index=PageCatalog.IndexFor(item.Definition);
                if(index<0)Inspect(item);else ShowPage(index+2);
                break;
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
    void InspectNext(){
        var alerts=Current.Where(t=>t.Item.Attention).ToArray();
        if(alerts.Length==0)return;
        var tile=alerts[nextAlert++%alerts.Length];
        grid.ScrollControlIntoView(tile);
        Inspect(tile.Item);
    }
    void ShowPage(int index){
        if(page!=index){grid.AutoScrollPosition=Point.Empty;nextAlert=0;}
        page=index;
        for(int i=0;i<navigation.Length;i++)navigation[i].Active=i==page;
        Arrange();
        if(page>=2)panes[page-2].LoadPage();
        if(auto.Checked)RefreshDue(false);
        else foreach(var t in Current.Where(t=>t.Item.Checked==null))Check(t.Item);
    }
    int NavigationStep(float height)=>Math.Clamp((int)(height-294)/navigation.Length,26,51);
    void Arrange(){
        if(WindowState==FormWindowState.Minimized)return;
        SuspendLayout();
        int width=ClientSize.Width,height=ClientSize.Height;
        int gap=D(13),margin=D(22),left=D(Side)+margin;
        int hero=D(Math.Clamp((int)((height*96.0/DeviceDpi-510)*.36+113),126,234));
        int start=D(82)+hero;
        banner.Visible=page<2;
        if(page<2)banner.SetBounds(left,D(16),Math.Max(1,width-left-margin),hero);
        grid.Visible=page<2;
        if(page<2){
            grid.SuspendLayout();
            grid.SetBounds(left,start,Math.Max(1,width-left-margin),Math.Max(1,height-start-D(39)));
            int cols=grid.Width>=D(940)?3:grid.Width>=D(622)?2:1;
            int rows=6/cols;
            int h=Math.Max(D(190),(grid.Height-(rows-1)*gap)/rows);
            int minH=h*rows+(rows-1)*gap;
            if(grid.AutoScrollMinSize.Height!=minH)grid.AutoScrollMinSize=new(0,minH);
            int w=(grid.Width-(cols-1)*gap-(minH>grid.Height?SystemInformation.VerticalScrollBarWidth:0))/cols;

            for(int i=0;i<tiles.Count;i++){
                tiles[i].Visible=i/6==page;
                if(i/6==page)tiles[i].SetBounds((i%cols)*(w+gap)+grid.AutoScrollPosition.X,i%6/cols*(h+gap)+grid.AutoScrollPosition.Y,w,h);
            }
            grid.ResumeLayout();
        }
        int step=NavigationStep(height*96/DeviceDpi);
        for(int i=0;i<navigation.Length;i++)navigation[i].SetBounds(D(13),D(108+i*step+(i>=2?44:0)),D(Side-26),D(step-4));
        settings.SetBounds(D(13),height-D(136),D(Side-26),D(43));compat.SetBounds(D(13),height-D(92),D(Side-26),D(43));
        all.SetBounds(width-margin-D(102),start-D(50),D(102),D(34));all.Visible=auto.Visible=page<2;
        auto.SetBounds(all.Left-D(118),all.Top,D(104),all.Height);
        attention.SetBounds(auto.Left-D(118),all.Top,D(103),all.Height);
        for(int i=0;i<panes.Length;i++){
            if(i+2==page)panes[i].SetBounds(D(Side+8),D(66),width-D(Side+16),height-D(74));
            panes[i].Visible=i+2==page;
        }
        diagnose.SetBounds(width-margin-D(108),D(13),D(108),D(38));diagnose.Visible=page>=2 && PageCatalog.All[page-2].Id=="Strata";
        ResumeLayout();Summary();Invalidate();
    }
    void Summary(){
        if(page>1){attention.Visible=false;return;}
        int seen=Current.Count(t=>t.Item.Checked!=null),warnings=Current.Count(t=>t.Item.Attention);
        attention.Visible=warnings>0 && grid.Width>=D(505);
        string label=$"需关注  {warnings}  ›";
        if(attention.Text!=label){attention.Text=label;tips.SetToolTip(attention,"逐项查看本页需要关注的模块");}
        if((banner.Page,banner.Seen,banner.Warnings)==(page,seen,warnings))return;
        banner.Page=page;banner.Seen=seen;banner.Warnings=warnings;banner.Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e){
        float z=DeviceDpi/96f,w=ClientSize.Width/z,h=ClientSize.Height/z;
        var g=e.Graphics;g.ScaleTransform(z,z);g.SmoothingMode=SmoothingMode.AntiAlias;
        if(e.ClipRectangle.Left<D(Side)){
            using(var brush=new SolidBrush(Rail.Base))g.FillRectangle(brush,0,0,Side,h);
            using(var orbit=new Pen(Style.C("9BAFE7"),1.25f)){
                var save=g.Save();g.TranslateTransform(37,39);g.RotateTransform(-31);
                g.DrawEllipse(orbit,-24,-9,48,18);g.DrawEllipse(orbit,-16,-16,32,32);g.Restore(save);
            }
            Style.Star(g,37,39,22,Style.Gold);
            Style.Star(g,54,24,5,Color.White);
            Style.Text(g,"Agent",Color.White,new(65,12,108,28),21,true);
            Style.Text(g,"Access Hub",Style.Gold,new(66,37,110,23),15,true);
            var dim=Style.C("AEB9E6");
            void Section(string title,int top){
                Style.Star(g,24,top+11,4,Style.Gold);
                Style.Text(g,title,dim,new(36,top,70,22),12,true);
                using var line=new Pen(Style.C("39446F"));
                g.DrawLine(line,87,top+11,166,top+11);
            }
            Section("监测",78); Section("工作区",116+2*NavigationStep(h));
            Style.Text(g,"v2.9.0   /   "+observer,dim,new(26,h-40,151,23),12);
        }
        int x=Side+22;
        if(page>=2){
            string desc=PageCatalog.All[page-2].Caption;
            Style.Star(g,x+8,32,10,Style.Accent);
            Style.Text(g,desc,Style.Ink,new(x+27,9,w-x-178,46),19,true);
            return;
        }
        float start=grid.Top/z;
        if(e.ClipRectangle.Top<grid.Top-D(8))
        {
            Style.Star(g,x+9,start-33,10,Style.Accent);
            float room=(attention.Visible?attention.Left:auto.Left)/z-x-28;
            Style.Text(g,page==0?"进程与执行链":"智能体与本地服务",Style.Ink,new(x+26,start-54,room,42),room<175?15:18,true);
        }
        var running=Current.Count(c=>c.Item.Running);
        if(running>0&&activity.Enabled){
            float range=w-x-25;
            float progress=(Environment.TickCount64%1400)/1400f;
            Style.Box(g,Style.C("D9E2F6"),new(x,start-6,range,3),1.5f);
            Style.Box(g,Style.C("849AE9"),new(x+(range-76)*(.5f-.5f*MathF.Cos(2*MathF.PI*progress)),start-6,76,3),1.5f);
        }
        if(e.ClipRectangle.Bottom<ClientSize.Height-D(38))return;
        string hint=running>0?$"正在检查 {running} 项":auto.Checked?"按需刷新中":"自动刷新已暂停";
        using(var b=new SolidBrush(auto.Checked?Style.C("219777"):Style.Muted))g.FillEllipse(b,x+2,h-23,7,7);
        Style.Text(g,hint+(w>860?"   ·   单次复查不改变目标权限":""),Style.Muted,new(x+17,h-36,w-x-265,32),12.5f);
        Style.Text(g,"F5  刷新     Ctrl + 1–8  直达页面",Style.Muted,new(w-259,h-36,248,32),12.5f);
    }
    bool Wanted(Tile card,bool force){
        bool minimized=WindowState==FormWindowState.Minimized;
        var item=card.Item;
        if(item.Running||item.Paused)return false;
        bool visible=!minimized&&card.Visible;
        if(force)return visible;
        return auto.Checked && Environment.TickCount64>=item.Due &&
            (visible || item.Definition.Id=="Comfy" || !minimized&&(item.Definition.Id=="Shell"||windows.ContainsKey(item)));
    }
    void RefreshDue(bool force){
        if(closing||asked)return;
        var due=tiles.Where(t=>!queued.Contains(t.Item)&&Wanted(t,force)).Select(t=>t.Item);
        foreach(var job in ProbeBatch.Plan(due))Dispatch(job.Item,job.Delay,force);
    }
    async void Dispatch(Slot item,int delay,bool force){
        if(delay>0){
            queued.Add(item);
            await Task.Delay(delay);
            if(!queued.Remove(item)||closing||asked||IsDisposed||
                !Wanted(tiles.First(t=>t.Item==item),force))return;
        }
        Check(item);
    }
    async void Check(Slot item,bool extended=false){
        queued.Remove(item); // A direct click supersedes a queued automatic refresh.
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
        Controls.Add(text);
        if(item.Definition.Id=="Pi")Controls.Add(new PiActivity());
        Controls.Add(actions);Render();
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
        if(text.Text!=body && (!text.Focused || text.SelectionLength==0)){
            int start=text.SelectionStart;
            text.Text=body;text.SelectionStart=Math.Min(start,text.TextLength);
        }
    }
}
