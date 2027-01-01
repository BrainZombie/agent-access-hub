using System.Drawing.Drawing2D;
using AdminLauncher;

internal sealed class Banner : Control
{
    readonly Bitmap?[] layers=new Bitmap?[2];
    bool rendering;
    Bitmap? cached=>layers[Page];
    readonly System.Windows.Forms.Timer settle=new(){Interval=115};
    readonly string observer=Review.Observer;
    public int Page,Seen,Warnings;
    void ClearLayers(){
        for(int i=0;i<layers.Length;i++){layers[i]?.Dispose();layers[i]=null;}
    }
    public Banner(){
        DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Bg;
        settle.Tick+=(_,_)=>{settle.Stop();Cache();Invalidate();};
        Resize+=(_,_)=>{settle.Stop();if(Visible)settle.Start();};
        VisibleChanged+=(_,_)=>{
            if(Visible)settle.Start();
            else{settle.Stop();ClearLayers();}
        };
    }
    // Only one decode at a time. Never let a late result overwrite the
    // current viewport, and keep at most two display-sized, pre-scaled layers.
    async void Cache(){
        if(rendering||IsDisposed||!Visible||Width<4||Height<4||cached?.Size==Size)return;
        var size=Size;int page=Page;float z=DeviceDpi/96f;
        rendering=true;
        try{
            var layer=await Task.Run(()=>DrawLayer(page,size,z));
            if(IsDisposed||Disposing||!Visible||size!=Size){layer.Dispose();return;}
            layers[page]?.Dispose();layers[page]=layer;
            if(Page==page)Invalidate();
        }
        catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or OutOfMemoryException){
            // A missing or invalid illustration must leave the controls usable.
            layers[page]?.Dispose();layers[page]=null;
        }
        finally{
            rendering=false;
            if(!IsDisposed&&!Disposing&&Visible&&(Page!=page||size!=Size))settle.Start();
        }
    }
    static Bitmap DrawLayer(int page,Size size,float z){
        var layer=new Bitmap(size.Width,size.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try{
            using var g=Graphics.FromImage(layer);
            DrawSky(g,page,size.Width/z,size.Height/z,z);
            return layer;
        }catch{layer.Dispose();throw;}
    }
    static void DrawSky(Graphics g,int page,float w,float h,float z){
        g.Clear(Style.Bg);
        g.ScaleTransform(z,z);g.SmoothingMode=SmoothingMode.AntiAlias;
        float r=Math.Min(16,h/3);
        using var path=new GraphicsPath();
        path.AddArc(0,0,2*r,2*r,180,90);path.AddArc(w-2*r,0,2*r,2*r,270,90);
        path.AddArc(w-2*r,h-2*r,2*r,2*r,0,90);path.AddArc(0,h-2*r,2*r,2*r,90,90);path.CloseFigure();
        g.SetClip(path);
        var sky=Style.C("131C55");
        using(var bg=new SolidBrush(sky))g.FillRectangle(bg,0,0,w,h);
        // Keep the horns and gesture in frame. The left edge blends into an
        // extensible night sky on very wide displays. Cache only this viewport.
        using var asset=typeof(Banner).Assembly.GetManifestResourceStream(page==0?"sky.png":"moonlit.jpg");
        if(asset!=null){
            using var artwork=Image.FromStream(asset);
            float width=Math.Max(h*artwork.Width/artwork.Height,Math.Min(w,h*(page==0?3.85f:3.05f)));
            float height=width*artwork.Height/artwork.Width;
            float left=w-width;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(artwork,left,0,width,height);
            var stop=Math.Max(w<700?345:420,left+width*.35f);
            using var shade=new LinearGradientBrush(new PointF(-1,0),new PointF(stop,0),sky,Color.Transparent){
                InterpolationColors=new ColorBlend{
                    Positions=[0f,Math.Clamp((left+6)/stop,.31f,.92f),1f],
                    Colors=[sky,sky,Color.FromArgb(0,sky)]}};
            g.FillRectangle(shade,-1,0,stop+1,h);
        }
        using var orbit=new Pen(Color.FromArgb(61,Style.Gold),.8f);
        g.DrawArc(orbit,-w*.2f,h*.87f,w*.7f,h*1.9f,188,160);
        g.DrawArc(orbit,-w*.1f,-h*2.07f,w*.64f,h*2.2f,12,144);
        foreach(var (u,v,radius) in new[]{(.04f,.14f,2f),(.29f,.19f,4f),(.34f,.81f,3f),(.23f,.74f,1.6f),(.37f,.33f,2f)})
            Style.Star(g,w*u,h*v,radius,Color.FromArgb(185,Style.Gold));
    }
    protected override void OnPaintBackground(PaintEventArgs e){}
    protected override void OnPaint(PaintEventArgs e){
        if(cached==null)Cache();
        var g=e.Graphics;float z=DeviceDpi/96f,w=Width/z,h=Height/z;
        if(cached?.Size==Size)g.DrawImageUnscaled(cached,0,0);
        else if(cached!=null)g.DrawImage(cached,ClientRectangle);
        else g.Clear(Style.C("131C55"));
        g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(z,z);
        bool narrow=w<680 || h<155;
        float x=narrow?21:34,y=h/2,dy=narrow?37:51;
        Style.Star(g,x+7,y-dy,8,Style.Gold);
        Style.Text(g,Page==0?"01   /   ACCESS":"02   /   APPS",Style.Gold,new(x+20,y-dy-11,135,22),12.5f,true);
        using(var line=new Pen(Color.FromArgb(138,Style.Gold),1))g.DrawLine(line,x+131,y-dy,x+185,y-dy);
        Style.Text(g,Page==0?"权限概览":"应用状态",Color.White,new(x-3,y-30,250,55),narrow?30:37,true);
        var data=$"{observer}   ·   已检查  {Seen} / 6";
        Style.Text(g,data,Style.C("E1EBFF"),new(x,y+dy-16,175,25),narrow?13:14,true);
        if(Warnings>0)Style.Text(g,$"{Warnings} 项需关注",Style.Gold,new(x+(narrow?155:171),y+dy-16,112,25),13,true);
    }
    protected override void Dispose(bool disposing){
        if(disposing){settle.Dispose();ClearLayers();}
        base.Dispose(disposing);
    }
}

internal sealed class SmoothGrid:Panel
{
    public SmoothGrid(){DoubleBuffered=true;ResizeRedraw=true;AutoScroll=true;BackColor=Style.Bg;}
}

internal sealed class Tile:Panel
{
    public readonly Slot Item;
    readonly HubButton detail,open,review;
    readonly HubButton? admin,standard;
    readonly System.Windows.Forms.Timer dismiss=new(){Interval=15000};
    string? feedback;
    bool alert;
    public Tile(Slot s,Action inspect,Action activate,Action refresh){
        Item=s;DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Bg;
        AccessibleName=s.Definition.Name;
        Cursor=Cursors.Hand;
        Click+=(_,_)=>inspect();
        detail=new("详情");open=new(s.Definition.Open,true);
        review=new(Review.ActionName){Visible=ReviewContract.Supports(s.Definition.Id)};
        review.AccessibleDescription="只读检查 "+s.Definition.Name+"，不改变目标权限";
        detail.Click+=(_,_)=>inspect();open.Click+=(_,_)=>activate();
        review.Click+=(_,_)=>{using var window=new ReviewWindow(s.Definition);window.ShowDialog(FindForm());};
        Controls.AddRange([detail,review,open]);
        if(s.Definition.Id=="ChatGPT"){
            review.Visible=false;
            open.Active=false;
            admin=new("管理员启动",true){AccessibleName="管理员启动 ChatGPT"};
            standard=new("普通启动"){AccessibleName="普通权限启动 ChatGPT"};
            Controls.AddRange([standard,admin]);
            admin.Click+=async (_,_)=>await Launch(DesktopAction.Admin,refresh);
            standard.Click+=async (_,_)=>await Launch(DesktopAction.Standard,refresh);
            dismiss.Tick+=(_,_)=>{dismiss.Stop();feedback=null;Invalidate();};
        }
    }
    async Task Launch(DesktopAction action,Action refresh){
        if(admin==null||standard==null||!admin.Enabled)return;
        dismiss.Stop();
        admin.Enabled=standard.Enabled=false;
        alert=false;
        feedback=action==DesktopAction.Admin?"正在核对管理员启动条件…":"正在核对普通桌面和现有实例…";
        Invalidate();
        var result=await DesktopCommands.Run(action);
        if(IsDisposed||Disposing)return;
        feedback=result.Text;
        alert=!result.Success;
        admin.Enabled=standard.Enabled=true;
        dismiss.Start();Invalidate();refresh();
    }
    protected override void Dispose(bool disposing){if(disposing)dismiss.Dispose();base.Dispose(disposing);}
    protected override void OnResize(EventArgs e){
        base.OnResize(e);if(detail==null)return;
        int D(int n)=>(int)Math.Round(n*DeviceDpi/96.0);
        int y=Height-D(49),h=D(33),pad=D(15);
        if(admin!=null && standard!=null){
            int gap=D(5),small=D(43),usable=Width-pad*2-3*gap-2*small;
            detail.SetBounds(pad,y,small,h);open.SetBounds(detail.Right+gap,y,small,h);
            standard.SetBounds(open.Right+gap,y,usable/2-D(7),h);
            admin.SetBounds(standard.Right+gap,y,Width-pad-standard.Right-gap,h);
            return;
        }
        detail.SetBounds(pad,y,D(51),h);
        open.SetBounds(Width-pad-D(86),y,D(86),h);
        review.SetBounds(open.Left-D(97),y,D(90),h);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;float z=DeviceDpi/96f,w=Width/z,h=Height/z;
        g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(z,z);
        var d=Item.Definition;var v=Item.Last;
        bool stale=Item.Error!=null;
        string state=stale?"error":v?.state??"idle";
        var c=state switch{
            "ok"=>("177366","E2F8F2"),"busy"=>("345BBA","EAF2FF"),
            "warning"=>("995008","FFF1D9"),"error"=>("A4334A","FFEAF0"),_=>("595F80","EEF0FA")};
        Style.Box(g,Style.C("DEE4F3"),new(1,4,w-2,h-5),15);
        Style.Box(g,Color.White,new(1,1,w-2,h-5),15,Item.Attention?Style.C("E7B667"):Style.Line);
        Style.Glyph(g,d.Id,16,14);
        using(var rule=new Pen(Style.C("E9EDF6")))g.DrawLine(rule,17,h-58,w-17,h-58);
        float badgeWidth=w<313?75:84;
        float nameW=w-badgeWidth-89;
        string name=d.Id=="ChatGPT"&&nameW<136?"ChatGPT":d.Name;
        Style.Text(g,name,Style.Ink,new(62,13,nameW+6,40),d.Id=="ChatGPT"&&nameW<174?14f:17f,true);
        string badge=stale?(Item.Incompatible?"待适配":v==null?"检查失败":"数据过期"):v?.title??"检查中";
        Style.Box(g,Style.C(c.Item2),new(w-badgeWidth-15,20,badgeWidth,26),13);
        if(badge.Length<=4)Style.Star(g,w-badgeWidth-2,33,4.5f,Style.C(c.Item1));
        Style.Text(g,badge,Style.C(c.Item1),new(w-badgeWidth-15+(badge.Length<=4?5:0),19,badgeWidth,27),badge.Length>5?11.5f:12.5f,true,true);
        var facts=stale?null:v?.readiness;
        bool showTime=h>=(facts==null?210:226);
        float rowTop=h-(showTime?111:85);
        float y=55+Math.Clamp((h-190)*.12f,0,19);
        Style.Text(g,feedback==null?Item.Error??v?.primary??"正在读取本机状态…":"ChatGPT  ·  "+(admin?.Enabled==true?"启动结果":"正在检查"),
            stale||feedback!=null&&alert?Style.C("9B382A"):Style.Ink,new(17,y,w-34,26),15.5f,true);
        string description=stale?(v==null?"可单独重试，其他模块可用":"上次成功  "+Item.Sampled?.ToString("HH:mm:ss")+"  ·  "+v.primary):v?.secondary??"";
        using(var f=Style.Font(13f))
        using(var b=new SolidBrush(Style.Muted))
        using(var fmt=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.LineLimit})
            g.DrawString(feedback??description,f,b,new RectangleF(17,y+26,w-34,Math.Max(18,Math.Min((facts==null||feedback!=null&&rowTop-y<72?h-(showTime?84:60):rowTop)-y-26,46))),fmt);
        if(facts!=null && (feedback==null || rowTop-y>=72))DrawStatus(g,facts,d.Id,w,rowTop);
        if(showTime){
            string time=Item.Paused&&!Item.Running?"已暂停":Item.Running?"检查中…":Item.Checked==null?"等待检查":$"{Item.Checked:HH:mm:ss}    /    {Item.Elapsed} ms";
            using(var brush=new SolidBrush(Item.Running?Style.C("4B75D1"):Style.C("A6B4D7")))g.FillEllipse(brush,19,h-75,5,5);
            Style.Text(g,time,Style.Muted,new(30,h-84,w-54,23),12);
        }
        if(d.Id=="Agy")Style.Text(g,"仅计数",Style.Muted,new(74,h-50,w-181,33),12.5f,false,true);
    }
    static void DrawStatus(Graphics g,Readiness facts,string id,float width,float top){
        var labels=facts.Summary();
        Signal[] parts=[facts.installation,facts.configuration,facts.authentication,facts.availability];
        string[] unknown=["安装未知","配置未知","登录未知","未验证"];
        string[] partial=["入口线索","配置线索","凭据线索","局部验证"];
        float step=(width-29)/4;
        for(int i=0;i<4;i++){
            var state=parts[i].state;
            var colors=state switch {
                "yes"=>("16685E","E4F6F1"), "no"=>("955524","FFF0E2"), "partial"=>("5149A1","EDEBFC"),
                _=>("606581","F0F1F9")
            };
            string label=state=="unknown"?unknown[i]:state=="partial"?partial[i]:
                i==2 && id=="ChatGPT" && state is "yes" or "no" ? (state=="yes"?"CLI 已登":"CLI 未登") :
                i==3 && state=="yes"?"接口正常":labels[i];
            var r=new RectangleF(16+step*i,top,step-4,23);
            Style.Box(g,Style.C(colors.Item2),r,5);
            Style.Text(g,label,Style.C(colors.Item1),r,step<69?10.8f:12f,false,true);
        }
    }
}
