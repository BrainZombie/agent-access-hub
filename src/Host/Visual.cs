using System.Drawing.Drawing2D;

internal static class Style
{
    // Only constant palette keys and type sizes are cached, on the UI thread.
    [ThreadStatic] static Dictionary<string,Color>? palette;
    [ThreadStatic] static Dictionary<(float,bool),Font>? faces;
    [ThreadStatic] static StringFormat? leading,centered;
    public static Color C(string hex){
        var map=palette??=new(StringComparer.Ordinal);
        if(!map.TryGetValue(hex,out Color color))
            map.Add(hex,color=Color.FromArgb(unchecked((int)0xff000000)|Convert.ToInt32(hex,16)));
        return color;
    }
    public static readonly Color Bg=C("EFF2FA"), Ink=C("202748"), Muted=C("586484"), Accent=C("4553A7"), Line=C("D6DDF1"), Gold=C("FFE1A4");
    public static Font Font(float size,bool bold=false)=>new("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
    private static Font Face(float size,bool bold){
        var map=faces??=new();
        if(!map.TryGetValue((size,bold),out var font))map.Add((size,bold),font=Font(size,bold));
        return font;
    }
    public static void ReleaseDrawingResources(){
        if(faces!=null)foreach(var f in faces.Values)f.Dispose();
        faces=null;leading?.Dispose();centered?.Dispose();leading=centered=null;
    }
    private static StringFormat Format(bool center)=>new(){
        LineAlignment=StringAlignment.Center,Alignment=center?StringAlignment.Center:StringAlignment.Near,
        Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
    public static void Star(Graphics g,float x,float y,float r,Color color){
        using var brush=new SolidBrush(color);
        float a=r*.23f;
        g.FillPolygon(brush,(PointF[])[new(x,y-r),new(x+a,y-a),new(x+r*.8f,y),new(x+a,y+a),
            new(x,y+r),new(x-a,y+a),new(x-r*.8f,y),new(x-a,y-a)]);
    }
    public static void Box(Graphics g,Color fill,RectangleF box,float radius,Color? outline=null)
    {
        using var path=new GraphicsPath();
        float d=radius*2;
        path.AddArc(box.Left,box.Top,d,d,180,90);
        path.AddArc(box.Right-d,box.Top,d,d,270,90);
        path.AddArc(box.Right-d,box.Bottom-d,d,d,0,90);
        path.AddArc(box.Left,box.Bottom-d,d,d,90,90);path.CloseFigure();
        using var b=new SolidBrush(fill);
        g.FillPath(b,path);
        if(outline.HasValue){using var p=new Pen(outline.Value,1);g.DrawPath(p,path);}
    }
    public static void Text(Graphics g,string text,Color color,RectangleF rect,float size,bool bold=false,bool center=false)
    {
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var brush=new SolidBrush(color);
        var fmt=center?(centered??=Format(true)):(leading??=Format(false));
        g.DrawString(text,Face(size,bold),brush,rect,fmt);
    }
    public static void Glyph(Graphics g,string id,int x,int y)
    {
        var colors=id switch{
            "Strata"=>("235DB5","EAF1FE"),"Comfy"=>("7652BF","F2EDFF"),
            "Omp"=>("AF6011","FFF2DD"),"Orca"=>("146E88","E2F4FA"),
            "ChatGPT" or "Cua"=>("147655","E3F7EE"),"Claude"=>("A65430","FFF0E8"),
            "Dsh"=>("225AC4","E8F0FF"),"Shell"=>("166B71","E2F4F6"),_=>("495EA3","EBEFFF")};
        Box(g,C(colors.Item2),new(x,y,38,38),12);
        Star(g,x+35,y+3,4,C(colors.Item1));
        using var pen=new Pen(C(colors.Item1),1.9f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
        var old=g.Save();g.TranslateTransform(x+7,y+7);
        switch(id){
            case "Pi":
                g.DrawLine(pen,2,5,22,5);g.DrawLine(pen,8,5,6,20);g.DrawLine(pen,16,5,16,20);g.DrawLine(pen,16,20,20,20);break;
            case "Claude":
                for(int i=0;i<6;i++){double a=i*Math.PI/6;float xx=(float)Math.Cos(a)*10,yy=(float)Math.Sin(a)*10;
                    g.DrawLine(pen,12-xx,12-yy,12+xx,12+yy);}break;
            case "Agy":
                g.DrawLines(pen,(Point[])[new(2,20),new(12,3),new(22,20)]);g.DrawLine(pen,9,16,15,16);break;
            case "Dsh":
                g.DrawBezier(pen,3,11,2,22,20,24,20,10);g.DrawBezier(pen,3,11,12,15,14,2,20,10);
                g.DrawLine(pen,20,10,23,4);g.DrawEllipse(pen,12,11,1,1);break;
            case "Cua":
                g.DrawRectangle(pen,1,3,21,15);g.DrawLine(pen,8,22,16,22);g.DrawLine(pen,12,18,12,22);break;
            case "Shell":
                g.DrawLines(pen,(Point[])[new(3,6),new(10,12),new(3,18)]);g.DrawLine(pen,12,18,21,18);break;
            case "Strata":
                g.DrawPolygon(pen,(Point[])[new Point(2,7),new(12,2),new(22,7),new(12,12)]);
                foreach(int off in new[]{12,17})g.DrawLines(pen,(Point[])[new Point(2,off),new(12,off+5),new(22,off)]);
                break;
            case "Comfy":
                g.DrawRectangle(pen,2,3,20,18);g.DrawEllipse(pen,6,7,3,3);
                g.DrawLines(pen,(Point[])[new Point(3,18),new(9,13),new(12,16),new(17,10),new(21,14)]);break;
            case "Omp":
                g.DrawRectangle(pen,1,4,22,15);
                g.DrawLines(pen,(Point[])[new Point(5,8),new(9,11),new(5,14)]);g.DrawLine(pen,12,14,17,14);break;
            case "Orca":
                g.DrawEllipse(pen,2,9,6,6);g.DrawRectangle(pen,16,2,6,6);g.DrawRectangle(pen,16,16,6,6);
                g.DrawLines(pen,(Point[])[new Point(16,5),new(12,5),new(12,19),new(16,19)]);g.DrawLine(pen,9,12,12,12);break;
            case "ChatGPT":
                g.DrawLines(pen,(Point[])[new Point(8,7),new(2,12),new(8,17)]);g.DrawLines(pen,(Point[])[new Point(16,7),new(22,12),new(16,17)]);
                g.DrawLine(pen,14,4,10,20);break;
            default:
                using(var p=new GraphicsPath()){
                    p.AddLines((Point[])[new Point(12,2),new(21,5),new(21,11)]);
                    p.AddBezier(21,11,21,17,15,21,12,22);p.AddBezier(12,22,9,21,3,17,3,11);p.AddLine(3,11,3,5);p.CloseFigure();
                    g.DrawPath(pen,p);}
                g.DrawLines(pen,(Point[])[new Point(8,12),new(11,15),new(16,9)]);break;
        }
        g.Restore(old);
    }
}

internal sealed class HubButton : Button
{
    bool filled;
    public bool Active{set{filled=value;Invalidate();}}
    bool hover,down;
    public HubButton(string text,bool primary=false)
    {
        Text=text;filled=primary;Cursor=Cursors.Hand;BackColor=Color.White;
        FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0;DoubleBuffered=true;UseVisualStyleBackColor=false;
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;down=false;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=e.Button==MouseButtons.Left;Invalidate();}
    protected override void OnMouseUp(MouseEventArgs e){down=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnPaintBackground(PaintEventArgs e){}
    protected override void OnPaint(PaintEventArgs e)
    {
        float z=DeviceDpi/96f;
        var g=e.Graphics;
        g.Clear(Parent is Tile?Color.White:Parent?.BackColor??Color.White);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(z,z);float w=Width/z,h=Height/z;
        Color fg=!Enabled?Style.Muted:filled?Color.White:Style.Accent;
        Color bg=!Enabled?Style.Bg:filled?Style.C(down?"25346C":hover?"5567CE":"404F9D"):Style.C(down?"D5DDFB":hover?"E2E8FF":"F3F5FC");
        var box=new RectangleF(.7f,.7f,w-1.4f,h-1.4f);
        Style.Box(g,bg,box,Math.Min((h-2)/2,16),filled?null:Style.C("DDE3F7"));
        if(Focused&&ShowFocusCues)Style.Box(g,Color.Transparent,new(3,3,w-6,h-6),Math.Min(h/2-3,14),filled?Style.Gold:Style.Accent);
        Style.Text(g,Text,fg,new(0,down?1:0,w,h),w<76?12f:13f,true,true);
    }
}
