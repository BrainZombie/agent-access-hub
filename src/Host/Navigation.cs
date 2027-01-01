using System.Drawing.Drawing2D;

internal sealed class Rail : Button
{
    internal static readonly Color Base=Style.C("192044");
    readonly string symbol;
    bool active,hover;
    float blend;
    readonly System.Windows.Forms.Timer animate=new(){Interval=16};
    long last;
    public bool Active{set{if(active==value)return;active=value;Invalidate();}}
    internal Rail(string label,string icon){
        symbol=icon;Text=label;AccessibleName=label;Cursor=Cursors.Hand;DoubleBuffered=true;
        BackColor=Base;ForeColor=Color.White;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        animate.Tick+=(_,_)=>{
            var now=Environment.TickCount64;
            blend=Math.Clamp(blend+(now-last)*(hover?.009f:-.007f),0f,1f);
            last=now;
            if(blend==0f || blend==1f)animate.Stop();
            Invalidate();
        };
    }
    void Glow(bool hot){
        hover=hot;last=Environment.TickCount64;
        if(SystemInformation.IsMenuAnimationEnabled&&!SystemInformation.HighContrast)animate.Start();
        else{blend=hot?1:0;Invalidate();}
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Glow(true);}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Glow(false);}
    protected override void Dispose(bool disposing){if(disposing)animate.Dispose();base.Dispose(disposing);}
    protected override void OnPaintBackground(PaintEventArgs e){}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;float z=DeviceDpi/96f,w=Width/z,h=Height/z;
        g.Clear(Base);g.ScaleTransform(z,z);g.SmoothingMode=SmoothingMode.AntiAlias;
        var fg=active?Style.C("202747"):hover?Color.White:Style.C("D8DFFB");
        if(active||blend>0||Focused){
            Style.Box(g,active?Style.C("FFF2D6"):Color.FromArgb((int)(29*blend),Color.White),
                new(1,1,w-2,h-2),Math.Min(12,(h-2)/2),Focused&&ShowFocusCues?Style.Gold:null);
        }
        if(active)Style.Star(g,w-14,h/2,6,Style.C("B1803C"));
        using var f=new Font("Segoe MDL2 Assets",17,GraphicsUnit.Pixel);
        using var b=new SolidBrush(fg);
        using var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        float x=15+blend*2;
        g.DrawString(symbol,f,b,new RectangleF(x,0,25,h),fmt);
        Style.Text(g,Text,fg,new(x+35,0,w-x-37,h),14.7f,active);
    }
}
