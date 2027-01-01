using System.Drawing.Drawing2D;

internal sealed class Rail : Button
{
    internal static readonly Color Base=Style.C("262747");
    readonly string symbol;
    bool active,hover;
    float blend;
    readonly System.Windows.Forms.Timer animate=new(){Interval=16};
    public bool Active{set{active=value;Invalidate();}}
    internal Rail(string label,string icon){
        symbol=icon;Text=label;AccessibleName=label;Cursor=Cursors.Hand;DoubleBuffered=true;
        BackColor=Base;ForeColor=Color.White;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        animate.Tick+=(_,_)=>{
            blend=Math.Clamp(blend+(hover?0.22f:-0.16f),0f,1f);
            if(blend==0f || blend==1f)animate.Stop();
            Invalidate();
        };
    }
    void Glow(bool hot){
        hover=hot;
        if(SystemInformation.IsMenuAnimationEnabled&&!SystemInformation.HighContrast)animate.Start();
        else{blend=hot?1:0;Invalidate();}
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Glow(true);}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Glow(false);}
    protected override void Dispose(bool disposing){if(disposing)animate.Dispose();base.Dispose(disposing);}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;float z=DeviceDpi/96f,w=Width/z,h=Height/z;
        g.Clear(Base);g.ScaleTransform(z,z);g.SmoothingMode=SmoothingMode.AntiAlias;
        var fg=active?Style.C("FFFFFF"):hover?Color.White:Style.C("CECFEE");
        if(active||blend>0||Focused)Style.Box(g,active?Style.C("605BCF"):Color.FromArgb((int)(25*blend),Color.White),
            new(1,1,w-2,h-2),13,Focused?Style.C("C2BFFF"):null);
        if(active)Style.Box(g,Style.C("FFABC7"),new(4,h/2-9,3,18),1.5f);
        using var f=new Font("Segoe MDL2 Assets",17,GraphicsUnit.Pixel);
        using var b=new SolidBrush(fg);
        using var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        float x=15+blend*2;
        g.DrawString(symbol,f,b,new RectangleF(x,0,25,h),fmt);
        Style.Text(g,Text,fg,new(x+35,0,w-x-37,h),14.7f,active);
    }
}
