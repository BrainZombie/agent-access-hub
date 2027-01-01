using System.Drawing.Drawing2D;
using AdminLauncher;

internal sealed class Banner : Control
{
    Bitmap? cached;
    readonly System.Windows.Forms.Timer settle=new(){Interval=115};
    readonly string observer=Review.Observer;
    public int Page,Seen,Warnings;
    public Banner(){
        DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Bg;
        settle.Tick+=(_,_)=>{settle.Stop();Cache();Invalidate();};
        Resize+=(_,_)=>{settle.Stop();if(Visible)settle.Start();};
        VisibleChanged+=(_,_)=>{if(Visible)settle.Start();else settle.Stop();};
    }
    void Cache(){
        if(cached?.Size==Size||Width<4||Height<4||!Visible)return;
        cached?.Dispose();
        cached=new Bitmap(Width,Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g=Graphics.FromImage(cached);
        g.Clear(BackColor);
        float z=DeviceDpi/96f,w=Width/z,h=Height/z;
        g.ScaleTransform(z,z);g.SmoothingMode=SmoothingMode.AntiAlias;
        float r=Math.Min(22,h/3);
        using var path=new GraphicsPath();
        path.AddArc(0,0,2*r,2*r,180,90);path.AddArc(w-2*r,0,2*r,2*r,270,90);
        path.AddArc(w-2*r,h-2*r,2*r,2*r,0,90);path.AddArc(0,h-2*r,2*r,2*r,90,90);path.CloseFigure();
        g.SetClip(path);
        var pale=Style.C("E2E3FF");
        using(var bg=new SolidBrush(pale))g.FillRectangle(bg,0,0,w,h);
        // Keep only the rendered layer. Reopen the full-resolution resource after
        // a settled resize, never for animation frames or status repaints.
        using var asset=typeof(Banner).Assembly.GetManifestResourceStream("sky.png");
        if(asset!=null){
            using var artwork=Image.FromStream(asset);
            float width=Math.Min(w,h*4.45f);
            float height=width*artwork.Height/artwork.Width;
            if(height<h){height=h;width=h*artwork.Width/artwork.Height;}
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(artwork,w-width,(h-height)*.41f,width,height);
            using var shade=new LinearGradientBrush(new PointF(-1,0),new PointF(w+1,0),pale,Color.FromArgb(0,pale)){
                InterpolationColors=new ColorBlend{
                    Positions=[0f,Math.Clamp((w-width)/w+.03f,.12f,.79f),Math.Clamp((w-width*.44f)/w,.54f,.97f),1f],
                    Colors=[pale,pale,Color.FromArgb(0,pale),Color.FromArgb(0,pale)]}};
            g.FillRectangle(shade,0,0,w,h);
        }
    }
    protected override void OnPaint(PaintEventArgs e){
        if(cached==null)Cache();
        var g=e.Graphics;float z=DeviceDpi/96f,w=Width/z,h=Height/z;
        if(cached!=null)g.DrawImage(cached,ClientRectangle);
        g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(z,z);
        bool narrow=w<680;float x=narrow?18:30,y=h/2;
        Style.Text(g,Page==0?"01   /   ACCESS":"02   /   APPS",Style.Accent,new(x+1,y-54,165,21),12.5f,true);
        Style.Text(g,Page==0?"权限概览":"应用状态",Style.Ink,new(x-2,y-31,255,48),narrow?28:34,true);
        Style.Text(g,$"面板 · {observer}     已检查 {Seen}/6     {Warnings} 项需关注",Style.C("484B7E"),new(x,y+24,370,25),narrow?12:14,true);
    }
    protected override void Dispose(bool disposing){
        if(disposing){settle.Dispose();cached?.Dispose();}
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
        int y=Height-D(50),h=D(33),pad=D(16);
        if(admin!=null && standard!=null){
            int gap=D(5),small=D(45),usable=Width-pad*2-3*gap-2*small;
            detail.SetBounds(pad,y,small,h);open.SetBounds(detail.Right+gap,y,small,h);
            standard.SetBounds(open.Right+gap,y,usable/2-D(6),h);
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
        Style.Box(g,Style.C("E9E9FA"),new(2,4,w-4,h-5),18);
        Style.Box(g,Color.White,new(1,1,w-2,h-5),18,Item.Attention?Style.C("F0CCA2"):Style.Line);
        Style.Glyph(g,d.Id,17,16);
        float badgeWidth=w<313?77:87;
        float nameW=w-badgeWidth-89;
        string name=d.Id=="ChatGPT"&&nameW<136?"ChatGPT":d.Name;
        Style.Text(g,name,Style.Ink,new(64,14,nameW+4,40),d.Id=="ChatGPT"&&nameW<174?14f:17f,true);
        string badge=stale?(Item.Incompatible?"待适配":v==null?"检查失败":"数据过期"):v?.title??"检查中";
        Style.Box(g,Style.C(c.Item2),new(w-badgeWidth-15,21,badgeWidth,26),13);
        Style.Text(g,badge,Style.C(c.Item1),new(w-badgeWidth-15,20,badgeWidth,27),badge.Length>5?11.5f:12.5f,true,true);
        var facts=stale?null:v?.readiness;
        bool showTime=h>=(facts==null?218:225);
        float rowTop=h-(showTime?116:83);
        float y=facts==null?58+Math.Max(0,h-184)*.29f:55+Math.Max(0,h-186)*.18f;
        Style.Text(g,feedback==null?Item.Error??v?.primary??"正在读取本机状态…":"ChatGPT  ·  "+(admin?.Enabled==true?"启动结果":"正在检查"),
            stale||feedback!=null&&alert?Style.C("9B382A"):Style.Ink,new(17,y,w-34,26),15.5f,true);
        string description=stale?(v==null?"可单独重试，其他模块可用":"上次成功  "+Item.Sampled?.ToString("HH:mm:ss")+"  ·  "+v.primary):v?.secondary??"";
        using(var f=Style.Font(13.5f))
        using(var b=new SolidBrush(Style.Muted))
        using(var fmt=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.LineLimit})
            g.DrawString(feedback??description,f,b,new RectangleF(17,y+26,w-34,feedback!=null?h-y-80:Math.Min((facts==null?h-58:rowTop)-y-26,46)),fmt);
        if(facts!=null && (feedback==null || rowTop-y>=72))DrawStatus(g,facts,d.Id,w,rowTop);
        if(showTime){
            string time=Item.Paused&&!Item.Running?"已暂停":Item.Running?"检查中…":Item.Checked==null?"等待检查":$"{Item.Checked:HH:mm:ss}    /    {Item.Elapsed} ms";
            using(var brush=new SolidBrush(Item.Running?Style.C("ED759E"):Style.C("B9B8E2")))g.FillEllipse(brush,19,h-79,6,6);
            Style.Text(g,time,Style.Muted,new(30,h-88,w-54,23),12);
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
            Style.Box(g,Style.C(colors.Item2),r,7);
            Style.Text(g,label,Style.C(colors.Item1),r,step<69?10.8f:12f,false,true);
        }
    }
}
